using System.Diagnostics;
using System.Windows.Media;

namespace Rainy75.App.Lighting;

internal class BoardEffectRenderer
{
    internal sealed record KeyCoord(int Slot, double Nx, double Ny);

    private readonly KeyCoord[] _coords;
    private readonly Action<int, Color> _applyColor;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<int, double> _reactiveHits = [];
    private double _rippleX = 0.5, _rippleY = 0.5, _rippleStart = -10.0;

    public byte Mode { get; set; } = 1;
    public byte Brightness { get; set; } = 4;
    public byte Speed { get; set; } = 2;
    public bool RightToLeft { get; set; }
    public bool Multicolor { get; set; } = true;
    public Color BaseColor { get; set; } = Color.FromRgb(0, 180, 255);
    public byte Group { get; set; }

    public BoardEffectRenderer(KeyCoord[] coords, Action<int, Color> applyColor)
    {
        _coords = coords;
        _applyColor = applyColor;
    }

    public void TriggerKeyPulse(int slot)
    {
        var now = _clock.Elapsed.TotalSeconds;
        _reactiveHits[slot] = now;
        var coord = Array.Find(_coords, c => c.Slot == slot);
        if (coord is not null)
        {
            _rippleX = coord.Nx;
            _rippleY = coord.Ny;
            _rippleStart = now;
        }
    }

    public void RenderSingleFrame() => RenderAt(_clock.Elapsed.TotalSeconds);

    private void RenderAt(double now)
    {
        var dim = Brightness / 4.0;
        if (Mode == 20 || Brightness == 0)
        {
            var off = Color.FromRgb(0, 0, 0);
            foreach (var c in _coords) _applyColor(c.Slot, off);
            return;
        }

        var speedScale = 0.45 + Speed * 0.42;
        var t = now * speedScale;
        var dir = RightToLeft ? 1.0 : -1.0;

        foreach (var c in _coords)
        {
            var rgb = SampleKey(c, t, now, dir);
            _applyColor(c.Slot, Color.FromRgb(
                (byte)Math.Clamp(rgb.R * dim, 0, 255),
                (byte)Math.Clamp(rgb.G * dim, 0, 255),
                (byte)Math.Clamp(rgb.B * dim, 0, 255)));
        }
    }

    private Color SampleKey(KeyCoord k, double t, double now, double dir)
    {
        var cx = k.Nx - 0.5;
        var cy = k.Ny - 0.5;
        var dist = Math.Sqrt(cx * cx + cy * cy);

        return Mode switch
        {
            // 1 波纹 (Horizontal RGB wave)
            1 => Multicolor
                ? HsvToRgb((k.Nx * 360.0 + dir * t * 110.0), 0.92, 1.0)
                : ScaleColor(BaseColor, 0.35 + 0.65 * (0.5 + 0.5 * Math.Sin(k.Nx * 6.5 + dir * t * 3.5))),

            // 2 彩云纷飞 (Diagonal drifting clouds)
            2 => Multicolor
                ? HsvToRgb(((k.Nx * 0.8 + k.Ny * 0.6) * 320.0 + dir * t * 95.0), 0.85, 0.95)
                : ScaleColor(BaseColor, 0.3 + 0.7 * (0.5 + 0.5 * Math.Sin((k.Nx + k.Ny) * 5.0 + dir * t * 3.0))),

            // 3 峰回路转 (Snake / winding hue)
            3 => HsvToRgb((k.Ny * 180.0 + (k.Ny > 0.5 ? -k.Nx : k.Nx) * 200.0 + dir * t * 120.0), Multicolor ? 0.9 : 0.75, 1.0),

            // 4 光谱 (Full-board spectrum cycle)
            4 => HsvToRgb(t * 55.0, 0.9, 1.0),

            // 5 呼吸 (Breathing)
            5 => ScaleColor(Multicolor ? HsvToRgb(Math.Floor(t * 0.25) * 65.0 + t * 15.0, 0.88, 1.0) : BaseColor,
                0.15 + 0.85 * Math.Pow(0.5 + 0.5 * Math.Sin(t * 2.2), 1.6)),

            // 6 常亮 (Static)
            6 => Multicolor ? HsvToRgb(k.Nx * 300.0, 0.82, 1.0) : BaseColor,

            // 7 按键反应 (Reactive per-key glow)
            7 => SampleReactive(k, now),

            // 8 涟漪 (Ripple outward from hit or center)
            8 => SampleRipple(k, now, t),

            // 9 奔逸绝尘 (Horizontal racing comet)
            9 => SampleComet(k, t, dir),

            // 10 繁星点点 (Twinkling stars)
            10 => SampleStars(k, t),

            // 11 百花齐放 (Blooming radial petals)
            11 => HsvToRgb((Math.Atan2(cy, cx) * 180.0 / Math.PI + dist * 220.0 + dir * t * 100.0), 0.88,
                0.55 + 0.45 * Math.Sin(dist * 10.0 - t * 3.2)),

            // 12 滚动 (Vertical scroll)
            12 => Multicolor
                ? HsvToRgb(k.Ny * 340.0 + dir * t * 120.0, 0.9, 1.0)
                : ScaleColor(BaseColor, 0.3 + 0.7 * (0.5 + 0.5 * Math.Sin(k.Ny * 7.0 + dir * t * 3.8))),

            // 13 大鹏展翅 (Symmetric center wings)
            13 => HsvToRgb((Math.Abs(cx) * 380.0 - t * 115.0 * (RightToLeft ? -1 : 1)), Multicolor ? 0.9 : 0.85,
                0.45 + 0.55 * (0.5 + 0.5 * Math.Cos(Math.Abs(cx) * 9.0 - t * 3.5))),

            // 14 厚积薄发 (Row-by-row accumulation)
            14 => ScaleColor(Multicolor ? HsvToRgb(k.Nx * 260.0 + t * 40.0, 0.88, 1.0) : BaseColor,
                0.25 + 0.75 * (0.5 + 0.5 * Math.Sin((k.Nx * 4.0 + k.Ny * 3.0) - t * 2.8))),

            // 15 雨中漫步 (Raindrops falling down columns)
            15 => SampleRain(k, t),

            // 16 扫描 (Scanner sweep)
            16 => SampleScan(k, t),

            // 17 众志成城 (Grouped zone highlight)
            17 => SampleGroup(k, t),

            // 18 速度激情 (Radial inward/outward neon)
            18 => HsvToRgb((dist * 420.0 + (RightToLeft ? 1 : -1) * t * 150.0), 0.95, 1.0),

            _ => BaseColor
        };
    }

    private Color SampleReactive(KeyCoord k, double now)
    {
        var intensity = 0.14;
        if (_reactiveHits.TryGetValue(k.Slot, out var hit))
        {
            var age = now - hit;
            if (age < 1.1)
            {
                intensity = Math.Max(intensity, 1.0 - age / 1.1);
            }
        }
        // Subtle ambient demo pulse so the preview feels alive even before clicking
        var autoSlot = ((int)(now * 3.2) * 17) % _coords.Length;
        if (_coords[autoSlot].Slot == k.Slot)
        {
            var frac = (now * 3.2) % 1.0;
            intensity = Math.Max(intensity, 1.0 - frac * 0.75);
        }
        var col = Multicolor ? HsvToRgb(k.Slot * 29.0 + now * 40.0, 0.9, 1.0) : BaseColor;
        return ScaleColor(col, intensity);
    }

    private Color SampleRipple(KeyCoord k, double now, double t)
    {
        var age = now - _rippleStart;
        var ox = age < 1.8 ? _rippleX : 0.5;
        var oy = age < 1.8 ? _rippleY : 0.5;
        var phase = age < 1.8 ? age * 1.4 : (t * 0.55) % 1.25;
        var d = Math.Sqrt(Math.Pow(k.Nx - ox, 2) + Math.Pow(k.Ny - oy, 2));
        var ring = Math.Exp(-Math.Pow((d - phase) * 8.5, 2));
        var col = Multicolor ? HsvToRgb(d * 300.0 + now * 70.0, 0.92, 1.0) : BaseColor;
        return ScaleColor(col, 0.14 + 0.86 * ring);
    }

    private Color SampleComet(KeyCoord k, double t, double dir)
    {
        var head = ((t * 0.55) % 1.0);
        if (dir > 0) head = 1.0 - head;
        var dist = Math.Abs(k.Nx - head);
        if (dist > 0.5) dist = 1.0 - dist;
        var glow = Math.Exp(-dist * 9.0);
        var col = Multicolor ? HsvToRgb(head * 360.0 + k.Ny * 60.0, 0.9, 1.0) : BaseColor;
        return ScaleColor(col, 0.16 + 0.84 * glow);
    }

    private Color SampleStars(KeyCoord k, double t)
    {
        var hash = Math.Sin(k.Slot * 12.9898) * 43758.5453;
        var phase = (hash - Math.Floor(hash)) * Math.PI * 2.0;
        var v = Math.Pow(0.5 + 0.5 * Math.Sin(t * 2.4 + phase), 4.0);
        var col = Multicolor ? HsvToRgb((hash * 360.0) % 360.0, 0.85, 1.0) : BaseColor;
        return ScaleColor(col, 0.12 + 0.88 * v);
    }

    private Color SampleRain(KeyCoord k, double t)
    {
        var colSeed = Math.Floor(k.Nx * 15.0) * 1.37;
        var dropY = (t * 0.75 + colSeed) % 1.35;
        var delta = dropY - k.Ny;
        var glow = delta >= 0 && delta < 0.45 ? 1.0 - delta / 0.45 : 0.1;
        var col = Multicolor ? HsvToRgb(195.0 + colSeed * 25.0, 0.85, 1.0) : BaseColor;
        return ScaleColor(col, glow);
    }

    private Color SampleScan(KeyCoord k, double t)
    {
        var pos = 0.5 + 0.48 * Math.Sin(t * 2.2);
        var beam = Math.Exp(-Math.Pow((k.Nx - pos) * 10.0, 2));
        var col = Multicolor ? HsvToRgb(t * 60.0 + k.Nx * 120.0, 0.9, 1.0) : BaseColor;
        return ScaleColor(col, 0.15 + 0.85 * beam);
    }

    private Color SampleGroup(KeyCoord k, double t)
    {
        var zone = (int)(k.Nx * 4.0);
        var active = zone == Group;
        var col = Multicolor ? HsvToRgb(zone * 85.0 + t * 25.0, 0.88, 1.0) : BaseColor;
        return ScaleColor(col, active ? 1.0 : 0.22);
    }

    private static Color ScaleColor(Color c, double factor) =>
        Color.FromRgb(
            (byte)Math.Clamp(c.R * factor, 0, 255),
            (byte)Math.Clamp(c.G * factor, 0, 255),
            (byte)Math.Clamp(c.B * factor, 0, 255));

    public static Color HsvToRgb(double h, double s, double v)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        var c = v * s;
        var x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        var m = v - c;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        return Color.FromRgb(
            (byte)Math.Round((r + m) * 255.0),
            (byte)Math.Round((g + m) * 255.0),
            (byte)Math.Round((b + m) * 255.0));
    }

    public static (double H, double S, double V) RgbToHsv(Color color)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        double h = 0;
        if (delta > 0.0001)
        {
            if (max == r) h = 60.0 * (((g - b) / delta) % 6.0);
            else if (max == g) h = 60.0 * (((b - r) / delta) + 2.0);
            else h = 60.0 * (((r - g) / delta) + 4.0);
        }
        if (h < 0) h += 360.0;
        var s = max <= 0.0001 ? 0.0 : delta / max;
        return (h, s, max);
    }

}
