namespace Rainy75.Core;

public readonly record struct LedPoint(int Slot, byte Index, double X, double Y);

public sealed record ScreenOptions(bool Spatial = true, int Left = 0, int Top = 0, int Right = 100,
    int Bottom = 100, int Brightness = 100, int Saturation = 120, int TransitionMs = 85)
{
    public (int X, int Y, int Width, int Height) CaptureRectangle(int width, int height)
    {
        var x = width * Left / 100;
        var y = height * Top / 100;
        return (x, y, Math.Max(1, width * Right / 100 - x), Math.Max(1, height * Bottom / 100 - y));
    }

    public bool IsValid() => Left >= 0 && Left < Right && Right <= 100 && Top >= 0 && Top < Bottom &&
        Bottom <= 100 && Brightness is >= 0 and <= 200 && Saturation is >= 0 and <= 200 &&
        TransitionMs is >= 0 and <= 2000;
}

public sealed class ScreenLighting(LedPoint[] points)
{
    private readonly double[] _last = new double[LegacyKeyboardProtocol.ColorTableLength];
    private bool _initialized;

    // Input is a top-down BGRA thumbnail of the selected rectangle on the primary display.
    public void Paint(ReadOnlySpan<byte> pixels, int width, int height, Span<byte> frame,
        ScreenOptions options, double elapsedMs)
    {
        var mix = !_initialized || options.TransitionMs == 0 ? 1 : 1 - Math.Exp(-elapsedMs / options.TransitionMs);
        var average = options.Spatial ? default : Mean(pixels, width, 0, 0, width, height);
        foreach (var led in points)
        {
            var color = average;
            if (options.Spatial)
            {
                // One physical key covers about 1/16 of the width and 1/6 of the height.
                var left = Math.Clamp((int)Math.Floor((led.X - 1.0 / 32) * width), 0, width - 1);
                var right = Math.Clamp((int)Math.Ceiling((led.X + 1.0 / 32) * width), left + 1, width);
                var top = Math.Clamp((int)Math.Floor((led.Y - 1.0 / 12) * height), 0, height - 1);
                var bottom = Math.Clamp((int)Math.Ceiling((led.Y + 1.0 / 12) * height), top + 1, height);
                color = Mean(pixels, width, left, top, right, bottom);
            }
            var luma = 0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B;
            var at = led.Index * 3;
            frame[at] = Channel(color.R, luma, at, options, mix);
            frame[at + 1] = Channel(color.G, luma, at + 1, options, mix);
            frame[at + 2] = Channel(color.B, luma, at + 2, options, mix);
        }
        _initialized = true;
    }

    private byte Channel(double value, double luma, int index, ScreenOptions options, double mix)
    {
        var target = Math.Clamp((luma + (value - luma) * options.Saturation / 100) * options.Brightness / 100, 0, 255);
        _last[index] += (target - _last[index]) * mix;
        return (byte)Math.Round(_last[index]);
    }

    private static (double R, double G, double B) Mean(ReadOnlySpan<byte> pixels, int stride, int left,
        int top, int right, int bottom)
    {
        int r = 0, g = 0, b = 0;
        for (var y = top; y < bottom; y++)
            for (var x = left; x < right; x++)
            {
                var pos = (y * stride + x) * 4;
                b += pixels[pos];
                g += pixels[pos + 1];
                r += pixels[pos + 2];
            }
        double count = (right - left) * (bottom - top);
        return (r / count, g / count, b / count);
    }
}
