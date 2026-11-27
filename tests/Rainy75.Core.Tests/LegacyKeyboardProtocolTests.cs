using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rainy75.Core;

namespace Rainy75.Core.Tests;

[TestClass]
public sealed class LegacyKeyboardProtocolTests
{
    [TestMethod]
    public async Task SnapshotReadsBothMapsAndDecodesSplitAssignments()
    {
        using var stream = new ReportStream();
        var snapshot = await new LegacyKeyboardProtocol(stream).ReadSnapshotAsync("USB", 0x0111, CancellationToken.None);

        Assert.AreEqual((byte)100, snapshot.BatteryPercent);
        Assert.AreEqual(6, snapshot.LightingMode);
        Assert.AreEqual("#FE008A", snapshot.LightingColor);
        Assert.AreEqual(0x200029u, snapshot.FactoryAssignments[0]);
        Assert.AreEqual(0x200029u, snapshot.KeyAssignments[0]);
        Assert.AreEqual(0xA00100u, snapshot.KeyAssignments[18]);
        Assert.AreEqual(0x200052u, snapshot.KeyAssignments[127]);
        Assert.AreEqual(34, stream.Requests);
    }

    [TestMethod]
    public async Task UnpairedReceiverIsRejectedBeforeReadingSettings()
    {
        using var stream = new ReportStream { Paired = false };
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            new LegacyKeyboardProtocol(stream).ReadSnapshotAsync("2.4 GHz", 0x0101, CancellationToken.None));
        Assert.AreEqual(1, stream.Requests);
    }

    [TestMethod]
    public async Task LightingWriteUsesOriginalFramingAndPreservesOtherSettings()
    {
        using var stream = new ReportStream();
        var flushes = 0;
        var protocol = new LegacyKeyboardProtocol(stream, () => flushes++);
        var output = await protocol.UpdateSettingsAsync(bytes =>
            new LegacyLightingSettings(17, 2, 3, true, false, 0x1a, 0xb1, 0x26, 3).Write(bytes),
            CancellationToken.None);

        CollectionAssert.AreEqual(new byte[] { 5, 1, 6, 2, 5 }, stream.Commands);
        Assert.AreEqual(2, flushes);
        Assert.AreEqual((byte)1, output[3]);
        Assert.AreEqual((byte)3, output[18]);
        Assert.AreEqual((byte)0xff, output[20]);
        Assert.AreEqual((byte)0x02, output[30]);
    }

    [TestMethod]
    public async Task RejectedSettingsAreRestoredAndVerified()
    {
        using var stream = new ReportStream { RejectNextSettingsWrite = true };
        var protocol = new LegacyKeyboardProtocol(stream);
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            protocol.UpdateSettingsAsync(bytes => bytes[1] = 20, CancellationToken.None));
        StringAssert.Contains(error.Message, "已恢复");
        CollectionAssert.AreEqual(new byte[] { 5, 1, 6, 2, 5, 1, 6, 2, 5 }, stream.Commands);
        Assert.AreEqual((byte)6, stream.Settings[1]);
    }

    [TestMethod]
    public async Task RealtimeRangesCarryTheRightBytesOffsetsAndChecksums()
    {
        var colors = Enumerable.Range(0, 384).Select(i => (byte)(i % 251)).ToArray();
        using var wire = new MemoryStream();
        var protocol = new LegacyKeyboardProtocol(wire);
        await protocol.WriteRealtimeColorsAsync(colors, CancellationToken.None);
        await protocol.WriteRealtimeRangeAsync(colors, 0, 45, CancellationToken.None);
        await protocol.WriteRealtimeRangeAsync(colors, 300, 3, CancellationToken.None);
        var reports = wire.ToArray().Chunk(64).ToArray();
        Assert.AreEqual(9, reports.Length);
        int[] starts = [0, 56, 112, 168, 224, 280, 336, 0, 300];
        int[] lengths = [56, 56, 56, 56, 56, 56, 48, 45, 3];
        for (var i = 0; i < reports.Length; i++)
        {
            var report = reports[i];
            Assert.AreEqual((byte)4, report[0]);
            Assert.AreEqual((byte)0x12, report[3]);
            Assert.AreEqual(lengths[i], (int)report[4]);
            Assert.AreEqual(starts[i], report[5] | report[6] << 8 | report[7] << 16);
            Assert.AreEqual(report.Skip(3).Sum(b => (int)b), report[1] | report[2] << 8);
            CollectionAssert.AreEqual(colors[starts[i]..(starts[i] + lengths[i])], report[8..(8 + lengths[i])]);
        }
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() =>
            protocol.WriteRealtimeRangeAsync(colors, 383, 2, CancellationToken.None));
    }

    private sealed class ReportStream : Stream
    {
        private byte[] _response = [];
        private bool _sendUnrelatedFrame;
        public int Requests { get; private set; }
        public bool Paired { get; init; } = true;
        public bool RejectNextSettingsWrite { get; set; }
        public List<byte> Commands { get; } = [];
        public byte[] Settings { get; private set; } =
            Convert.FromHexString("000604040000FE008A000000002C01FF00FF0000FF00000000000000000402FF00000000000000");

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Requests++;
            _response = buffer.ToArray();
            _sendUnrelatedFrame = true;
            Assert.AreEqual(64, _response.Length);
            Assert.AreEqual((byte)4, _response[0]);
            var checksum = (int)_response[1] | _response[2] << 8;
            Assert.AreEqual(checksum, _response[3..].Sum(value => (int)value));
            var payload = _response.AsSpan(8);
            Commands.Add(_response[3]);
            switch (_response[3])
            {
                case 3:
                    if (Paired) { payload[0] = 0xaa; payload[1] = 0x55; }
                    break;
                case 5:
                    Settings.CopyTo(payload);
                    break;
                case 6:
                    if (!RejectNextSettingsWrite)
                    {
                        Settings = payload[..LegacyKeyboardProtocol.SettingsLength].ToArray();
                    }
                    RejectNextSettingsWrite = false;
                    break;
                case 26:
                    payload[0] = 100;
                    break;
                case 7:
                case 8:
                case 0x26:
                    var map = new byte[384];
                    new byte[] { 0x20, 0, 0x29 }.CopyTo(map, 0);
                    new byte[] { 0xa0, 1, 0 }.CopyTo(map, 54);
                    new byte[] { 0x20, 0, 0x52 }.CopyTo(map, 381);
                    map.AsSpan(_response[5] | _response[6] << 8, _response[4]).CopyTo(payload);
                    break;
            }
            return ValueTask.CompletedTask;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _response.CopyTo(buffer);
            if (_sendUnrelatedFrame)
            {
                buffer.Span[3] = 0x7f;
                _sendUnrelatedFrame = false;
            }
            return ValueTask.FromResult(_response.Length);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
