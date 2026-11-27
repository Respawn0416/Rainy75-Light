namespace Rainy75.App;

internal sealed record PhysicalKey(int Slot, string Label, double Width = 1);

internal static class LegacyKeyboardLayout
{
    public static IReadOnlyList<PhysicalKey[]> Rows { get; } =
    [
        Row(0, ["Esc", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12", "Del", "Home"]),
        [.. Row(16, ["`", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "="]), new(29, "Backspace", 2), new(30, "End")],
        [new(32, "Tab", 1.45), .. Row(33, ["Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P", "[", "]"]),
            new(45, "\\", 1.55), new(62, "PgUp")],
        [new(48, "Caps", 1.75), .. Row(49, ["A", "S", "D", "F", "G", "H", "J", "K", "L", ";", "'"]),
            new(61, "Enter", 2.25), new(63, "PgDn")],
        [new(64, "Shift", 2.25), .. Row(66, ["Z", "X", "C", "V", "B", "N", "M", ",", ".", "/"]),
            new(77, "Shift", 1.75), new(78, "↑")],
        [new(80, "Ctrl", 1.25), new(81, "Win", 1.25), new(82, "Alt", 1.25), new(88, "Space", 6.25),
            new(90, "Fn", 1.25), new(91, "Ctrl", 1.25), new(93, "←"), new(94, "↓"), new(95, "→")]
    ];

    public static int OriginalProfileSlot(int slot) => slot switch
    {
        >= 0 and <= 12 => slot,
        13 => 56, 14 => 36,
        >= 16 and <= 29 => slot + 5, 30 => 57,
        >= 32 and <= 45 => slot + 10, 62 => 37,
        >= 48 and <= 59 => slot + 15, 61 => 75, 63 => 58,
        64 => 84, >= 66 and <= 75 => slot + 19, 77 => 95, 78 => 96,
        80 => 105, 81 => 106, 82 => 107, 88 => 108, 90 => 110,
        91 => 112, 93 => 113, 94 => 114, 95 => 115,
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };

    private static PhysicalKey[] Row(int start, string[] labels) =>
        labels.Select((label, i) => new PhysicalKey(start + i, label)).ToArray();
}
