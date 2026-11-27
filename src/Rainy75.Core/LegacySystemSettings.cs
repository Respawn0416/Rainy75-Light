namespace Rainy75.Core;

public sealed record LegacySystemSettings(bool WindowsLock, bool SwapWasd, bool NKeyRollover, byte PollingRateIndex)
{
    public static LegacySystemSettings Read(ReadOnlySpan<byte> bytes) =>
        new(bytes[21] != 0, bytes[19] != 0, bytes[20] != 0, bytes[22]);

    public void Write(Span<byte> bytes)
    {
        if (PollingRateIndex > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(bytes), "请选择 1000、500、250 或 125 Hz。");
        }
        bytes[19] = SwapWasd ? (byte)1 : (byte)0;
        bytes[20] = NKeyRollover ? (byte)Math.Max(bytes[20], (byte)1) : (byte)0;
        bytes[21] = WindowsLock ? (byte)1 : (byte)0;
        bytes[22] = PollingRateIndex;
    }
}
