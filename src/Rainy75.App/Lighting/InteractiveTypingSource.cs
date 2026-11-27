using System.Collections.Concurrent;
using System.Diagnostics;
using Rainy75.Core;

namespace Rainy75.App.Lighting;

internal enum InteractiveStyle
{
    Ripple = 0,         // 逐键水波纹扩散
    LaserCross = 1,     // 十字激光射线
    PerKeyThermal = 2   // 逐键打字热能（带单键缓慢冷却恢复）
}

internal sealed class InteractiveControls
{
    public volatile InteractiveStyle Style = InteractiveStyle.Ripple;
    public volatile uint BaseColor = 0x102238;
    public volatile uint AccentColor = 0x00D4FF;
    public volatile bool RainbowAccent = true;
    public volatile int Speed = 100;           // 30..220 (%)
    public volatile int DecayMs = 900;         // 250..2500 (for ripple & laser)
    public volatile int CooldownSeconds = 6;   // 2..20 (per-key thermal slow recovery)
    public volatile int Brightness = 100;      // 10..100

    private readonly ConcurrentQueue<int> _pendingHits = new();
    private long _totalHits;

    public void RecordKeyPress(int slot)
    {
        if (slot is < 0 or >= LegacyKeyboardProtocol.KeyCount) return;
        _pendingHits.Enqueue(slot);
        Interlocked.Increment(ref _totalHits);
    }

    public bool TryDequeueHit(out int slot) => _pendingHits.TryDequeue(out slot);
}

/// <summary>
/// Full-system interactive typing lighting engine (Ripple, Laser Cross, Per-Key Thermal with smooth per-key cooldown).
/// </summary>
internal sealed class InteractiveTypingSource : IRealtimeColorSource
{
    private sealed class WavePulse
    {
        public double X, Y;
        public double AgeMs;
        public double HueOffset;
    }

    private readonly LedPoint[] _points;
    private readonly Dictionary<int, LedPoint> _slotPoint;
    private readonly InteractiveControls _controls;
    private readonly List<WavePulse> _pulses = new(32);
    private readonly double[] _keyHeat = new double[LegacyKeyboardProtocol.KeyCount];
    private readonly Queue<double> _recentHitTimes = new(64);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _colorCycle;

    public InteractiveTypingSource(LedPoint[] points, InteractiveControls controls)
    {
        _points = points;
        _controls = controls;
        _slotPoint = points.GroupBy(p => p.Slot).ToDictionary(g => g.Key, g => g.First());
    }

    public FrameRange Fill(byte[] frame, double elapsedMs)
    {
        var nowSec = _clock.Elapsed.TotalSeconds;
        var dtSec = Math.Clamp(elapsedMs / 1000.0, 0.001, 0.25);

        // Drain recent keystrokes & compute rolling 5-second typing cadence (WPM)
        while (_recentHitTimes.Count > 0 && nowSec - _recentHitTimes.Peek() > 5.0)
        {
            _recentHitTimes.Dequeue();
        }
        var currentWpm = (_recentHitTimes.Count / 5.0) * 12.0; // 5 chars = 1 word -> chars/sec * 12

        while (_controls.TryDequeueHit(out var slot))
        {
            _recentHitTimes.Enqueue(nowSec);
            if (_slotPoint.TryGetValue(slot, out var pt))
            {
                _pulses.Add(new WavePulse
                {
                    X = pt.X,
                    Y = pt.Y,
                    AgeMs = 0,
                    HueOffset = (_colorCycle++ * 42) % 360
                });
                if (_pulses.Count > 24) _pulses.RemoveAt(0);
            }

            // Per-key thermal accumulation boosted gently by typing speed
            var wpmBonus = Math.Clamp(currentWpm / 140.0, 0.0, 0.22);
            _keyHeat[slot] = Math.Min(1.0, _keyHeat[slot] + 0.30 + wpmBonus);
        }

        // Advance ripple/laser pulses
        var decayMs = Math.Max(200.0, _controls.DecayMs);
        for (var i = _pulses.Count - 1; i >= 0; i--)
        {
            _pulses[i].AgeMs += elapsedMs;
            if (_pulses[i].AgeMs > decayMs)
            {
                _pulses.RemoveAt(i);
            }
        }

        // Exponential per-key thermal cooldown: unused keys slowly cool down and recover to base color
        var coolTau = Math.Max(1.0, _controls.CooldownSeconds * 0.45);
        var coolFactor = Math.Exp(-dtSec / coolTau);
        for (var s = 0; s < _keyHeat.Length; s++)
        {
            if (_keyHeat[s] > 0.0005)
            {
                _keyHeat[s] *= coolFactor;
                if (_keyHeat[s] < 0.002) _keyHeat[s] = 0;
            }
        }

        RenderFrame(frame, decayMs);
        return FrameRange.Full;
    }

    private void RenderFrame(byte[] frame, double decayMs)
    {
        var dim = _controls.Brightness / 100.0;
        var baseRgb = _controls.BaseColor;
        double baseR = (baseRgb >> 16) & 255u;
        double baseG = (baseRgb >> 8) & 255u;
        double baseB = baseRgb & 255u;

        var accRgb = _controls.AccentColor;
        double accR = (accRgb >> 16) & 255u;
        double accG = (accRgb >> 8) & 255u;
        double accB = accRgb & 255u;

        var style = _controls.Style;
        var speedFactor = _controls.Speed / 100.0;
        var rainbow = _controls.RainbowAccent;

        foreach (var p in _points)
        {
            double r = baseR, g = baseG, b = baseB;

            if (style == InteractiveStyle.PerKeyThermal)
            {
                var heat = _keyHeat[p.Slot];
                if (heat > 0.001)
                {
                    var (hr, hg, hb) = SampleThermalColor(heat);
                    // Smooth blend from idle base color -> thermal gradient as heat rises, and slowly back as it cools
                    var blend = Math.Clamp(Math.Pow(heat, 0.72), 0.0, 1.0);
                    r = baseR + (hr - baseR) * blend;
                    g = baseG + (hg - baseG) * blend;
                    b = baseB + (hb - baseB) * blend;
                }
            }
            else
            {
                foreach (var pulse in _pulses)
                {
                    var t = pulse.AgeMs / decayMs; // 0..1
                    var fade = (1.0 - t) * (1.0 - t);
                    double intensity;

                    if (style == InteractiveStyle.Ripple)
                    {
                        var dx = p.X - pulse.X;
                        var dy = (p.Y - pulse.Y) * 0.42;
                        var dist = Math.Sqrt(dx * dx + dy * dy);
                        var radius = t * 1.15 * speedFactor;
                        var ring = Math.Max(0.0, 1.0 - Math.Abs(dist - radius) / 0.14);
                        intensity = ring * fade;
                    }
                    else
                    {
                        // LaserCross: crisp horizontal + vertical beam shooting outward from pressed key
                        var dx = Math.Abs(p.X - pulse.X);
                        var dy = Math.Abs(p.Y - pulse.Y);
                        var reachX = t * 1.25 * speedFactor;
                        var reachY = t * 1.40 * speedFactor;
                        var onRow = dy < 0.09 ? Math.Max(0.0, 1.0 - Math.Abs(dx - reachX * 0.75) / 0.24) : 0.0;
                        var onCol = dx < 0.048 ? Math.Max(0.0, 1.0 - Math.Abs(dy - reachY * 0.75) / 0.30) : 0.0;
                        intensity = Math.Max(onRow, onCol) * fade;
                    }

                    if (intensity <= 0.005) continue;

                    double pr = accR, pg = accG, pb = accB;
                    if (rainbow)
                    {
                        var c = BoardEffectRenderer.HsvToRgb((pulse.HueOffset + t * 110.0) % 360.0, 0.92, 1.0);
                        pr = c.R; pg = c.G; pb = c.B;
                    }

                    r = Math.Min(255.0, r + pr * intensity);
                    g = Math.Min(255.0, g + pg * intensity);
                    b = Math.Min(255.0, b + pb * intensity);
                }
            }

            var at = p.Index * 3;
            frame[at] = (byte)Math.Clamp(Math.Round(r * dim), 0, 255);
            frame[at + 1] = (byte)Math.Clamp(Math.Round(g * dim), 0, 255);
            frame[at + 2] = (byte)Math.Clamp(Math.Round(b * dim), 0, 255);
        }
    }

    /// <summary>
    /// Thermal palette: Ice Blue -> Emerald -> Warm Amber -> Blazing Red.
    /// </summary>
    private static (double R, double G, double B) SampleThermalColor(double heat)
    {
        heat = Math.Clamp(heat, 0.0, 1.0);
        if (heat < 0.33)
        {
            var t = heat / 0.33;
            return (0 + 28 * t, 185 + 45 * t, 255 - 125 * t); // Ice Blue -> Emerald
        }
        if (heat < 0.66)
        {
            var t = (heat - 0.33) / 0.33;
            return (28 + 227 * t, 230 - 50 * t, 130 - 120 * t); // Emerald -> Warm Amber
        }
        var u = (heat - 0.66) / 0.34;
        return (255, 180 - 154 * u, 10 + 18 * u); // Warm Amber -> Blazing Red
    }

    public void Dispose() { }
}
