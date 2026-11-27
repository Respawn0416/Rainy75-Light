namespace Rainy75.Core;

internal static class PartialColors
{
    internal static Task SendTestSlice(this LegacyKeyboardProtocol protocol, int offset, byte[] colors, CancellationToken token)
    {
        var frame = new byte[LegacyKeyboardProtocol.ColorTableLength];
        colors.CopyTo(frame, offset);
        return protocol.WriteRealtimeRangeAsync(frame, offset, colors.Length, token);
    }
}
