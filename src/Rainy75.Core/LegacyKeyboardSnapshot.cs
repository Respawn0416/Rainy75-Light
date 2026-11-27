namespace Rainy75.Core;

public sealed record LegacyKeyboardSnapshot(
    string Connection, ushort UsbRevision, byte BatteryPercent,
    uint[] KeyAssignments, uint[] FactoryAssignments, byte[] Settings)
{
    public uint[] FnAssignments { get; init; } = new uint[LegacyKeyboardProtocol.KeyCount];
    public byte[] LedIndices { get; init; } = Enumerable.Repeat(byte.MaxValue, LegacyKeyboardProtocol.KeyCount).ToArray();
    public byte[] CustomColors { get; init; } = new byte[LegacyKeyboardProtocol.ColorTableLength];
    public int MacroCapacity { get; init; }
    public byte[] MacroData { get; init; } = [];
    public string? MacroReadError { get; init; }
    public long ConnectionId { get; init; }
    public int LightingMode => Settings[1];
    public string LightingColor => $"#{Settings[6]:X2}{Settings[7]:X2}{Settings[8]:X2}";
    public LegacyLightingSettings Lighting => LegacyLightingSettings.Read(Settings);
}
