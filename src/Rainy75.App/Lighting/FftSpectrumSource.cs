using Rainy75.Core;

namespace Rainy75.App.Lighting;

internal enum MeterPalette
{
    Classic = 0,      // 绿 -> 黄 -> 红
    Glacier = 1,      // 冰川蓝 -> 靛紫
    Cyber = 2,        // 青霓虹 -> 品红
    Sunset = 3,       // 暖琥珀 -> 珊瑚红
    MinimalWhite = 4, // 纯白极简
    Custom = 5        // 自定义渐变
}

internal sealed record CustomGradientSpec(uint LowColor = 0x00D2FF, uint MidColor = 0x7C4DFF, uint HighColor = 0xFF2A85);

internal enum FftVisualStyle
{
    SpectrumBars = 0, // 15 列多频段均衡器柱
    BassPulse = 1     // 低音中心径向脉冲
}

internal sealed class FftControls
{
    public volatile FftVisualStyle Style = FftVisualStyle.SpectrumBars;
    public volatile MeterPalette Palette = MeterPalette.Glacier;
    public volatile CustomGradientSpec CustomGradient = new();
    public volatile string? AudioDeviceId;
    public volatile int Sensitivity = 65; // 10..150
    public volatile int Brightness = 100; // 0..100
}

internal static class PaletteSampler
{
    public static (byte R, byte G, byte B) Sample(MeterPalette palette, double t, CustomGradientSpec? custom = null)
    {
        t = Math.Clamp(t, 0, 1);
        if (palette == MeterPalette.Custom)
        {
            var spec = custom ?? new CustomGradientSpec();
            var low = Unpack(spec.LowColor);
            var mid = Unpack(spec.MidColor);
            var high = Unpack(spec.HighColor);
            return t < 0.5 ? Lerp(low, mid, t * 2.0) : Lerp(mid, high, (t - 0.5) * 2.0);
        }
        return palette switch
        {
            MeterPalette.Glacier => Lerp((0, 200, 255), (150, 40, 255), t),
            MeterPalette.Cyber => Lerp((0, 255, 220), (255, 16, 130), t),
            MeterPalette.Sunset => Lerp((255, 185, 0), (255, 24, 52), t),
            MeterPalette.MinimalWhite => (240, 248, 255),
            _ => ((byte)Math.Round(255 * Math.Min(1, 2 * t)), (byte)Math.Round(255 * Math.Min(1, 2 * (1 - t))), (byte)0)
        };
    }

    private static (int R, int G, int B) Unpack(uint rgb) =>
        ((int)((rgb >> 16) & 255), (int)((rgb >> 8) & 255), (int)(rgb & 255));

    private static (byte R, byte G, byte B) Lerp((int R, int G, int B) a, (int R, int G, int B) b, double t) =>
        ((byte)Math.Round(a.R + (b.R - a.R) * t),
         (byte)Math.Round(a.G + (b.G - a.G) * t),
         (byte)Math.Round(a.B + (b.B - a.B) * t));
}

/// <summary>
/// Reusable pure C# 512-point radix-2 FFT analyzer shared between standalone FFT Spectrum
/// and Multi-Layer Compositor (avoids opening duplicate WASAPI loopback streams).
/// </summary>
internal sealed class FftBandAnalyzer
{
    private const int FftSize = 512;
    private const int BandCount = 15;

    private readonly float[] _ring = new float[FftSize];
    private readonly double[] _re = new double[FftSize];
    private readonly double[] _im = new double[FftSize];
    private readonly double[] _window = new double[FftSize];
    private readonly double[] _smoothBands = new double[BandCount];
    private double _smoothBass;

    public FftBandAnalyzer()
    {
        for (var i = 0; i < FftSize; i++)
        {
            _window[i] = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
        }
    }

    public void AnalyzeSamples(ReadOnlySpan<float> monoSamples, int sampleRate, int sensitivity, double elapsedMs)
    {
        var count = monoSamples.Length;
        if (count > 0)
        {
            if (count >= FftSize)
            {
                monoSamples.Slice(count - FftSize, FftSize).CopyTo(_ring);
            }
            else
            {
                Array.Copy(_ring, count, _ring, 0, FftSize - count);
                monoSamples.CopyTo(_ring.AsSpan(FftSize - count, count));
            }
        }
        else
        {
            for (var i = 0; i < FftSize; i++) _ring[i] *= 0.85f;
        }

        for (var i = 0; i < FftSize; i++)
        {
            _re[i] = _ring[i] * _window[i];
            _im[i] = 0;
        }

        var j = 0;
        for (var i = 1; i < FftSize; i++)
        {
            var bit = FftSize >> 1;
            while ((j & bit) != 0)
            {
                j ^= bit;
                bit >>= 1;
            }
            j ^= bit;
            if (i < j)
            {
                (_re[i], _re[j]) = (_re[j], _re[i]);
                (_im[i], _im[j]) = (_im[j], _im[i]);
            }
        }

        for (var len = 2; len <= FftSize; len <<= 1)
        {
            var ang = -2.0 * Math.PI / len;
            var wlenRe = Math.Cos(ang);
            var wlenIm = Math.Sin(ang);
            for (var i = 0; i < FftSize; i += len)
            {
                double wRe = 1.0, wIm = 0.0;
                var half = len >> 1;
                for (var k = 0; k < half; k++)
                {
                    var uRe = _re[i + k];
                    var uIm = _im[i + k];
                    var vRe = _re[i + k + half] * wRe - _im[i + k + half] * wIm;
                    var vIm = _re[i + k + half] * wIm + _im[i + k + half] * wRe;
                    _re[i + k] = uRe + vRe;
                    _im[i + k] = uIm + vIm;
                    _re[i + k + half] = uRe - vRe;
                    _im[i + k + half] = uIm - vIm;
                    var nextRe = wRe * wlenRe - wIm * wlenIm;
                    wIm = wRe * wlenIm + wIm * wlenRe;
                    wRe = nextRe;
                }
            }
        }

        var rate = Math.Max(8000, sampleRate);
        var minHz = 48.0;
        var maxHz = Math.Min(11000.0, rate * 0.45);
        var sens = sensitivity / 55.0;
        var attack = 1.0 - Math.Exp(-elapsedMs / 35.0);
        var release = 1.0 - Math.Exp(-elapsedMs / 135.0);

        double bassSum = 0;
        for (var b = 0; b < BandCount; b++)
        {
            var f0 = minHz * Math.Pow(maxHz / minHz, (double)b / BandCount);
            var f1 = minHz * Math.Pow(maxHz / minHz, (double)(b + 1) / BandCount);
            var bin0 = Math.Clamp((int)Math.Floor(f0 * FftSize / rate), 1, FftSize / 2 - 1);
            var bin1 = Math.Clamp((int)Math.Ceiling(f1 * FftSize / rate), bin0 + 1, FftSize / 2);

            double mag = 0;
            for (var k = bin0; k < bin1; k++)
            {
                var m = Math.Sqrt(_re[k] * _re[k] + _im[k] * _im[k]) / (FftSize * 0.25);
                if (m > mag) mag = m;
            }

            var tilt = 1.0 + b * 0.12;
            var level = Math.Clamp(Math.Log10(1.0 + mag * 18.0 * sens * tilt) * 1.15, 0.0, 1.0);
            var coeff = level > _smoothBands[b] ? attack : release;
            _smoothBands[b] += (level - _smoothBands[b]) * coeff;

            if (b < 3) bassSum += _smoothBands[b];
        }

        var bassTarget = Math.Clamp(bassSum / 2.4, 0.0, 1.0);
        _smoothBass += (bassTarget - _smoothBass) * (bassTarget > _smoothBass ? attack : release);
    }

    public void Paint(LedPoint[] points, byte[] frame, FftControls controls)
    {
        Array.Clear(frame);
        var dim = controls.Brightness / 100.0;
        var palette = controls.Palette;
        var style = controls.Style;
        var custom = controls.CustomGradient;

        foreach (var p in points)
        {
            var at = p.Index * 3;
            if (style == FftVisualStyle.SpectrumBars)
            {
                var bandIdx = Math.Clamp((int)Math.Floor(p.X * BandCount), 0, BandCount - 1);
                var height = _smoothBands[bandIdx];
                var rowHeight = 1.0 - p.Y;
                var lit = Math.Clamp((height - rowHeight * 0.85) * 4.2, 0.0, 1.0);
                var (r, g, b) = PaletteSampler.Sample(palette, p.X, custom);
                var factor = (0.06 + 0.94 * lit) * dim;
                frame[at] = (byte)Math.Clamp(r * factor, 0, 255);
                frame[at + 1] = (byte)Math.Clamp(g * factor, 0, 255);
                frame[at + 2] = (byte)Math.Clamp(b * factor, 0, 255);
            }
            else
            {
                var dx = p.X - 0.5;
                var dy = (p.Y - 0.5) * 0.65;
                var dist = Math.Sqrt(dx * dx + dy * dy) * 1.85;
                var lit = Math.Clamp(1.15 - Math.Abs(dist - _smoothBass * 1.15) * 2.2, 0.0, 1.0) * _smoothBass;
                var (r, g, b) = PaletteSampler.Sample(palette, Math.Clamp(dist, 0, 1), custom);
                var factor = (0.08 + 0.92 * lit) * dim;
                frame[at] = (byte)Math.Clamp(r * factor, 0, 255);
                frame[at + 1] = (byte)Math.Clamp(g * factor, 0, 255);
                frame[at + 2] = (byte)Math.Clamp(b * factor, 0, 255);
            }
        }
    }
}

/// <summary>
/// Standalone FFT multi-band audio visualizer using WASAPI loopback.
/// </summary>
internal sealed class FftSpectrumSource(LedPoint[] points, FftControls controls) : IRealtimeColorSource
{
    private readonly WaveLoopback _audio = new(controls.AudioDeviceId);
    private readonly float[] _readBuf = new float[1024];
    private readonly FftBandAnalyzer _analyzer = new();

    public FrameRange Fill(byte[] frame, double elapsedMs)
    {
        var count = _audio.ReadMonoSamples(_readBuf);
        _analyzer.AnalyzeSamples(_readBuf.AsSpan(0, count), _audio.Rate, controls.Sensitivity, elapsedMs);
        _analyzer.Paint(points, frame, controls);
        return FrameRange.Full;
    }

    public void Dispose() => _audio.Dispose();
}
