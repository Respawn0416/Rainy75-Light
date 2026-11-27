using System.Buffers.Binary;
using System.IO;

namespace Rainy75.Core;

public sealed record LegacyMacroStep(ushort Delay, byte Type, byte Button, bool Down);

public static class LegacyMacros
{
    public const int HeaderLength = 16;
    public const int MaximumLength = 32768;

    public static int ReadLength(ReadOnlySpan<byte> header, int capacity)
    {
        if (header.Length < HeaderLength)
        {
            throw new InvalidDataException("宏数据表缺少头部。");
        }
        if ((header[0] == 0 && header[1] == 0) || (header[0] == 0xff && header[1] == 0xff))
        {
            return 0;
        }
        var length = BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
        if (header[0] != 0xaa || header[1] != 0x55 || length < HeaderLength || length > capacity)
        {
            throw new InvalidDataException("键盘返回了无效的宏数据表。");
        }
        return length;
    }

    public static LegacyMacroStep[][] Decode(ReadOnlySpan<byte> data, int capacity)
    {
        if (data.IsEmpty)
        {
            return [];
        }
        var length = ReadLength(data, capacity);
        if (length == 0)
        {
            return [];
        }
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        var indexEnd = HeaderLength + count * 2;
        if (count > byte.MaxValue || indexEnd > length || length > data.Length)
        {
            throw new InvalidDataException("宏索引表超出已读取的数据范围。");
        }

        var macros = new LegacyMacroStep[count][];
        var previousEnd = indexEnd;
        for (var i = 0; i < count; i++)
        {
            var start = BinaryPrimitives.ReadUInt16LittleEndian(data[(HeaderLength + i * 2)..]);
            if (start < previousEnd || start + 4 > length)
            {
                throw new InvalidDataException("宏步骤的偏移无效。");
            }
            var actions = BinaryPrimitives.ReadUInt16LittleEndian(data[start..]);
            previousEnd = start + 4 + actions * 4;
            if (previousEnd > length)
            {
                throw new InvalidDataException("宏的步骤数超出板载数据。");
            }
            var steps = new LegacyMacroStep[actions];
            for (var action = 0; action < steps.Length; action++)
            {
                var span = data[(start + 4 + action * 4)..];
                steps[action] = new(BinaryPrimitives.ReadUInt16LittleEndian(span), (byte)(span[2] & 0x7f),
                    span[3], (span[2] & 0x80) != 0);
            }
            macros[i] = steps;
        }
        return macros;
    }

    public static byte[] Encode(IReadOnlyList<LegacyMacroStep[]> macros, int capacity)
    {
        var length = HeaderLength + macros.Sum(macro => 6L + 4L * macro.Length);
        if (macros.Count > byte.MaxValue || length > Math.Min(capacity, MaximumLength))
        {
            throw new ArgumentException($"板载宏需要 {length} 字节，当前设备提供 {capacity} 字节。");
        }

        var data = new byte[(int)length];
        data[0] = 0xaa;
        data[1] = 0x55;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), (ushort)length);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)macros.Count);
        var position = HeaderLength + macros.Count * 2;
        for (var i = 0; i < macros.Count; i++)
        {
            var steps = macros[i];
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(HeaderLength + i * 2), (ushort)position);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(position), (ushort)steps.Length);
            position += 4;
            foreach (var step in steps)
            {
                if (step.Type > 0x7f)
                {
                    throw new ArgumentException("宏事件类型无效。");
                }
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(position), step.Delay);
                data[position + 2] = (byte)(step.Type | (step.Down ? 0x80 : 0));
                data[position + 3] = step.Button;
                position += 4;
            }
        }
        return data;
    }

    public static bool IsBinding(uint assignment) => (assignment >> 16) is 0x70 or 0x71;
    public static int BindingIndex(uint assignment) => (int)(assignment >> 8 & 0xff);
    public static uint Bind(byte boardIndex, byte playback, byte repeats = 0) =>
        (playback == 4 ? 0x710000u | repeats : 0x700000u | playback) | (uint)boardIndex << 8;
}
