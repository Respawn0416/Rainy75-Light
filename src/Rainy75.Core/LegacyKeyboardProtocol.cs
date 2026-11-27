using System.IO;

namespace Rainy75.Core;

public sealed partial class LegacyKeyboardProtocol(Stream stream, Action? flushInput = null)
{
    public const int KeyCount = 128;
    public const int SettingsLength = 39;
    public const int ColorTableLength = KeyCount * 3;
    private const int ReportLength = 64;
    private const int PrefixLength = 8;
    private const int ChunkLength = ReportLength - PrefixLength;
    private const int MapLength = 384;
    private static readonly TimeSpan IoTimeout = TimeSpan.FromMilliseconds(1300);
    private sealed record ConfigurationBlock(byte ReadCommand, byte WriteCommand, byte[] Before, byte[] Desired);

    public async Task<LegacyKeyboardSnapshot> ReadSnapshotAsync(
        string connection, ushort usbRevision, CancellationToken cancellationToken)
    {
        var identity = await QueryAsync(3, 34, 0, cancellationToken).ConfigureAwait(false);
        if (identity[0] != 0xaa || identity[1] != 0x55)
        {
            throw new InvalidDataException("设备没有返回 Rainy75 原厂配置握手。");
        }

        var settings = await ReadSettingsAsync(cancellationToken).ConfigureAwait(false);
        var battery = await ReadBatteryAsync(cancellationToken).ConfigureAwait(false);
        var factory = await ReadKeymapAsync(7, cancellationToken).ConfigureAwait(false);
        var assignments = await ReadKeymapAsync(8, cancellationToken).ConfigureAwait(false);
        var fn = await ReadKeymapAsync(0x26, cancellationToken).ConfigureAwait(false);
        var ledIndices = await ReadBlockAsync(0x1b, KeyCount, cancellationToken).ConfigureAwait(false);
        var customColors = await ReadBlockAsync(0x0a, ColorTableLength, cancellationToken).ConfigureAwait(false);
        var macroCapacity = identity[6] * 128;
        byte[] macroData = [];
        string? macroError = null;
        if (macroCapacity > 0)
        {
            try
            {
                macroData = await ReadMacroDataAsync(macroCapacity, cancellationToken).ConfigureAwait(false);
                LegacyMacros.Decode(macroData, macroCapacity);
            }
            catch (InvalidDataException error)
            {
                macroData = [];
                macroError = error.Message;
            }
        }

        return new(connection, usbRevision, battery, assignments, factory, settings)
        {
            FnAssignments = fn,
            LedIndices = ledIndices,
            CustomColors = customColors,
            MacroCapacity = macroCapacity,
            MacroData = macroData,
            MacroReadError = macroError
        };
    }

    public Task<byte[]> ReadSettingsAsync(CancellationToken cancellationToken) =>
        QueryAsync(0x05, SettingsLength, 0, cancellationToken);

    public async Task<byte[]> UpdateSettingsAsync(Action<byte[]> update, CancellationToken cancellationToken)
    {
        var before = await ReadSettingsAsync(cancellationToken).ConfigureAwait(false);
        var expected = (byte[])before.Clone();
        update(expected);
        await ApplyBlocksAsync([new(0x05, 0x06, before, expected)], transactional: true, cancellationToken)
            .ConfigureAwait(false);
        return expected;
    }

    public async Task<(uint[] Main, uint[] Fn)> UpdateKeymapsAsync(
        Action<uint[], uint[]> update, CancellationToken cancellationToken)
    {
        var beforeMain = await ReadBlockAsync(0x08, MapLength, cancellationToken).ConfigureAwait(false);
        var beforeFn = await ReadBlockAsync(0x26, MapLength, cancellationToken).ConfigureAwait(false);
        var main = DecodeKeymap(beforeMain);
        var fn = DecodeKeymap(beforeFn);
        update(main, fn);
        await ApplyBlocksAsync([
            new(0x08, 0x09, beforeMain, EncodeKeymap(main)),
            new(0x26, 0x27, beforeFn, EncodeKeymap(fn))],
            transactional: true, cancellationToken).ConfigureAwait(false);
        return (main, fn);
    }

    public async Task<byte[]> UpdateCustomColorsAsync(Action<byte[]> update, CancellationToken cancellationToken)
    {
        var before = await ReadBlockAsync(0x0a, ColorTableLength, cancellationToken).ConfigureAwait(false);
        var desired = (byte[])before.Clone();
        update(desired);
        await ApplyBlocksAsync([new(0x0a, 0x0b, before, desired)], transactional: false, cancellationToken)
            .ConfigureAwait(false);
        return desired;
    }

    public async Task WriteRealtimeColorsAsync(byte[] colors, CancellationToken cancellationToken)
    {
        if (colors.Length != ColorTableLength)
        {
            throw new ArgumentException("实时灯光需要完整的 RGB 表。", nameof(colors));
        }
        await WriteRealtimeRangeAsync(colors, 0, colors.Length, cancellationToken).ConfigureAwait(false);
    }

    public async Task WriteRealtimeRangeAsync(byte[] colors, int start, int length, CancellationToken cancellationToken)
    {
        if (colors.Length != ColorTableLength || length <= 0 || start < 0 || start > colors.Length - length)
            throw new ArgumentOutOfRangeException(nameof(length));
        var end = start + length;
        for (var offset = start; offset < end; offset += ChunkLength)
        {
            var count = Math.Min(ChunkLength, end - offset);
            await SendAsync(Frame(0x12, count, offset, colors.AsSpan(offset, count)), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public async Task<(byte[] Colors, byte[] Settings)> UpdateCustomLightingAsync(
        byte[] desired, LegacyLightingSettings settings, CancellationToken cancellationToken)
    {
        if (desired.Length != ColorTableLength || settings.Mode != 19)
        {
            throw new ArgumentException("单键灯光需要完整的 RGB 表和自定义模式。");
        }
        cancellationToken.ThrowIfCancellationRequested();
        var before = await ReadBlockAsync(0x0a, ColorTableLength, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        cancellationToken = CancellationToken.None;
        var block = new ConfigurationBlock(0x0a, 0x0b, before, desired);
        await ApplyBlocksAsync([block], transactional: false, cancellationToken).ConfigureAwait(false);
        try
        {
            var applied = await UpdateSettingsAsync(bytes => settings.Write(bytes), cancellationToken).ConfigureAwait(false);
            return (desired, applied);
        }
        catch (Exception error) when (IsTransferError(error))
        {
            await RestoreBlocksAsync([block], transactional: false, error).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<(byte[] Data, uint[] Main, uint[] Fn)> UpdateMacrosAsync(
        IReadOnlyList<LegacyMacroStep[]> macros, int capacity, Action<uint[], uint[]> setBindings,
        CancellationToken cancellationToken)
    {
        var desired = LegacyMacros.Encode(macros, capacity);
        var block = await PrepareMacroWriteAsync(desired, capacity, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await ApplyBlocksAsync([block], transactional: true, CancellationToken.None).ConfigureAwait(false);
        try
        {
            var (main, fn) = await UpdateKeymapsAsync(setBindings, CancellationToken.None).ConfigureAwait(false);
            return (desired, main, fn);
        }
        catch (Exception error) when (IsTransferError(error) || error is ArgumentException)
        {
            await RestoreBlocksAsync([block], transactional: true, error).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<ConfigurationBlock> PrepareMacroWriteAsync(
        byte[] desired, int capacity, CancellationToken cancellationToken)
    {
        var beforeData = await ReadMacroDataAsync(capacity, cancellationToken).ConfigureAwait(false);
        // Preserve the entire region touched by the transfer, including the uninitialized
        // space after the previous table. A shorter update leaves the unused tail alone.
        var before = await ReadBlockAsync(0x14, Math.Max(beforeData.Length, desired.Length), cancellationToken)
            .ConfigureAwait(false);
        var expected = (byte[])before.Clone();
        desired.CopyTo(expected, 0);
        return new ConfigurationBlock(0x14, 0x15, before, expected);
    }

    private async Task<byte[]> ReadMacroDataAsync(int capacity, CancellationToken cancellationToken)
    {
        var header = await QueryAsync(0x14, LegacyMacros.HeaderLength, 0, cancellationToken).ConfigureAwait(false);
        var length = LegacyMacros.ReadLength(header, capacity);
        return length switch
        {
            0 => [],
            LegacyMacros.HeaderLength => header,
            _ => await ReadBlockAsync(0x14, length, cancellationToken).ConfigureAwait(false)
        };
    }

    public async Task<byte> ReadBatteryAsync(CancellationToken cancellationToken)
    {
        var report = await QueryAsync(26, 6, 0, cancellationToken).ConfigureAwait(false);
        return report[0] <= 100 ? report[0] : throw new InvalidDataException("设备返回了无效的电量。");
    }

    private async Task<uint[]> ReadKeymapAsync(byte command, CancellationToken cancellationToken) =>
        DecodeKeymap(await ReadBlockAsync(command, MapLength, cancellationToken).ConfigureAwait(false));

    private static uint[] DecodeKeymap(byte[] bytes)
    {
        var keys = new uint[KeyCount];
        for (var slot = 0; slot < keys.Length; slot++)
        {
            var at = slot * 3;
            keys[slot] = (uint)(bytes[at] << 16 | bytes[at + 1] << 8 | bytes[at + 2]);
        }
        return keys;
    }

    private static byte[] EncodeKeymap(uint[] keys)
    {
        var bytes = new byte[MapLength];
        for (var slot = 0; slot < keys.Length; slot++)
        {
            var code = keys[slot];
            if (code > 0xffffff)
            {
                throw new ArgumentOutOfRangeException(nameof(keys), "原厂键位分配必须是 24 位数值。");
            }
            var at = slot * 3;
            bytes[at] = (byte)(code >> 16);
            bytes[at + 1] = (byte)(code >> 8);
            bytes[at + 2] = (byte)code;
        }
        return bytes;
    }

    private async Task ApplyBlocksAsync(
        ConfigurationBlock[] blocks, bool transactional, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (blocks.All(block => block.Before.AsSpan().SequenceEqual(block.Desired)))
        {
            return;
        }

        try
        {
            await WriteAndVerifyAsync(blocks, transactional, restore: false, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception writeError) when (IsTransferError(writeError))
        {
            await RestoreBlocksAsync(blocks, transactional, writeError).ConfigureAwait(false);
            throw new InvalidDataException("键盘写入未通过读回校验，已恢复写入前的配置。", writeError);
        }
    }

    private async Task RestoreBlocksAsync(ConfigurationBlock[] blocks, bool transactional, Exception writeError)
    {
        try
        {
            await WriteAndVerifyAsync(blocks, transactional, restore: true, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception restoreError) when (IsTransferError(restoreError))
        {
            throw new IOException("键盘写入中断，未能确认是否恢复了写入前的配置。",
                new AggregateException(writeError, restoreError));
        }
    }

    private static bool IsTransferError(Exception error) => error is IOException or InvalidDataException or TimeoutException;

    private async Task WriteAndVerifyAsync(ConfigurationBlock[] blocks, bool transactional,
        bool restore, CancellationToken cancellationToken)
    {
        await WriteBlocksAsync(blocks.Select(block =>
            (block.WriteCommand, restore ? block.Before : block.Desired)).ToArray(), transactional, cancellationToken)
            .ConfigureAwait(false);
        foreach (var block in blocks)
        {
            var expected = restore ? block.Before : block.Desired;
            var actual = await ReadBlockAsync(block.ReadCommand, expected.Length, cancellationToken).ConfigureAwait(false);
            if (!actual.AsSpan().SequenceEqual(expected))
            {
                throw new InvalidDataException($"设备返回的数据块 0x{block.ReadCommand:X2} 与预期不一致。");
            }
        }
    }

    private async Task<byte[]> ReadBlockAsync(byte command, int length, CancellationToken cancellationToken)
    {
        var bytes = new byte[length];
        for (var offset = 0; offset < bytes.Length; offset += ChunkLength)
        {
            var count = Math.Min(ChunkLength, bytes.Length - offset);
            var chunk = await QueryAsync(command, count, offset, cancellationToken).ConfigureAwait(false);
            chunk.CopyTo(bytes, offset);
        }
        return bytes;
    }

    private async Task<byte[]> QueryAsync(byte command, int count, int offset, CancellationToken cancellationToken)
    {
        var request = Frame(command, count, offset, []);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(IoTimeout);
        var response = new byte[ReportLength];
        try
        {
            timeout.Token.ThrowIfCancellationRequested();
            flushInput?.Invoke();
            await stream.WriteAsync(request, timeout.Token).ConfigureAwait(false);
            while (await stream.ReadAsync(response, timeout.Token).ConfigureAwait(false) is int received && received > 0)
            {
                if (received == ReportLength && response.AsSpan(0, PrefixLength).SequenceEqual(request.AsSpan(0, PrefixLength)))
                {
                    return response.AsSpan(PrefixLength, count).ToArray();
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"设备未确认读取请求 0x{command:X2}。");
        }

        throw new EndOfStreamException("设备配置通道已关闭。");
    }

    private async Task WriteBlocksAsync(
        (byte Command, byte[] Data)[] blocks, bool transactional, CancellationToken cancellationToken)
    {
        // The original app sends 01, blocks spaced by about 4 ms, then 02. Its write
        // calls do not receive a distinct firmware acknowledgement. Read back after 02.
        if (transactional)
        {
            await SendAsync(Frame(0x01, 0, 0, []), cancellationToken).ConfigureAwait(false);
        }
        try
        {
            foreach (var (command, data) in blocks)
            {
                for (var offset = 0; offset < data.Length; offset += ChunkLength)
                {
                    await Task.Delay(4, cancellationToken).ConfigureAwait(false);
                    var count = Math.Min(ChunkLength, data.Length - offset);
                    await SendAsync(Frame(command, count, offset, data.AsSpan(offset, count)), cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            if (transactional)
            {
                await Task.Delay(12, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            // Close firmware write mode even when the UI is closing.
            if (transactional)
            {
                await SendAsync(Frame(0x02, 0, 0, []), CancellationToken.None).ConfigureAwait(false);
            }
        }
        await Task.Delay(20, cancellationToken).ConfigureAwait(false);
    }

    private async Task SendAsync(byte[] request, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(IoTimeout);
        try
        {
            await stream.WriteAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"发送配置请求 0x{request[3]:X2} 超时。");
        }
    }

    private static byte[] Frame(byte command, int count, int offset, ReadOnlySpan<byte> data)
    {
        var request = new byte[ReportLength];
        request[0] = 4;
        request[3] = command;
        request[4] = (byte)count;
        request[5] = (byte)offset;
        request[6] = (byte)(offset >> 8);
        request[7] = (byte)(offset >> 16);
        data.CopyTo(request.AsSpan(PrefixLength));

        var checksum = 0;
        foreach (var value in request.AsSpan(3))
        {
            checksum += value;
        }
        request[1] = (byte)checksum;
        request[2] = (byte)(checksum >> 8);
        return request;
    }
}
