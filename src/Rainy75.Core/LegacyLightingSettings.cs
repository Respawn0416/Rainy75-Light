namespace Rainy75.Core;

public sealed record LegacyLightingSettings(byte Mode, byte Brightness, byte Speed, bool RightToLeft,
    bool Multicolor, byte Red, byte Green, byte Blue, byte Group = 0)
{
    public uint Color => (uint)(Red << 16 | Green << 8 | Blue);

    public static LegacyLightingSettings Read(ReadOnlySpan<byte> settings) =>
        new(settings[1], settings[2], (byte)(4 - Math.Min(4, (int)settings[3])),
            settings[4] != 0, settings[5] != 0, settings[6], settings[7], settings[8], settings[18]);

    public void Write(Span<byte> settings)
    {
        if (Mode is < 1 or > 20 || Brightness > 4 || Speed > 4 || Mode == 17 && Group > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "灯效或档位超出板载范围。");
        }
        settings[1] = Mode;
        settings[2] = Brightness;
        settings[3] = (byte)(4 - Speed);
        settings[4] = RightToLeft ? (byte)1 : (byte)0;
        settings[5] = Multicolor ? (byte)1 : (byte)0;
        settings[6] = Red;
        settings[7] = Green;
        settings[8] = Blue;
        if (Mode == 17)
        {
            settings[18] = Group;
        }
    }
}
