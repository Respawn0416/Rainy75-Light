using System.Collections.Concurrent;
using System.Diagnostics;
using Rainy75.App.UI;
using Rainy75.Core;

namespace Rainy75.App.Lighting;

internal enum TelemetryMetric
{
    None = 0,
    Cpu = 1,
    Memory = 2
}

/// <summary>
/// Single source of truth for status indicator overlays (IME, Caps Lock, Low Battery, High Load Warn),
/// shared cleanly between Desktop Dashboard and Multi-Layer Compositor.
/// </summary>
internal sealed class IndicatorRuntimeConfig
{
    public volatile bool ShowImeIndicator = true;
    public volatile uint ImeChineseColor = 0x30B2FF;
    public volatile uint ImeEnglishColor = 0xE0E8F5;
    public volatile bool ImeEnglishTransparent;
    public volatile int ImeBrightness = 100; // 20..100
    public volatile int ImeKeySlot = 88;     // Default Space

    public volatile bool ShowCapsIndicator = true;
    public volatile uint CapsActiveColor = 0xFFA20C;
    public volatile bool CapsBreathing;
    public volatile int CapsBrightness = 100; // 20..100

    public volatile bool ShowLowBatteryAlert = true;
    public volatile uint LowBatteryColor = 0xFF4800;
    public volatile int LowBatteryThreshold = 20;
    public volatile int LowBatteryKeySlot = 0; // Default Esc
    public volatile float LowBatteryPulseHz = 1.2f;

    public volatile int TelemetryWarnThreshold = 85;
    public volatile uint TelemetryWarnColor = 0xFF2A2A;

    public void RenderOverlays(
        byte[] frame,
        IReadOnlyDictionary<int, byte> slotToLed,
        bool chineseIme,
        bool capsOn,
        int batteryPercent,
        double nowSec,
        double masterDim = 1.0)
    {
        if (ShowImeIndicator && slotToLed.TryGetValue(ImeKeySlot, out var imeLed))
        {
            if (chineseIme)
            {
                var dim = (ImeBrightness / 100.0) * masterDim;
                SetScaled(frame, imeLed, ImeChineseColor, dim);
            }
            else if (!ImeEnglishTransparent)
            {
                var dim = (ImeBrightness / 100.0) * masterDim;
                SetScaled(frame, imeLed, ImeEnglishColor, dim);
            }
        }

        if (ShowCapsIndicator && capsOn && slotToLed.TryGetValue(CapsKeySlotSafe(48), out var capsLed))
        {
            var pulse = CapsBreathing ? (0.30 + 0.70 * (0.5 + 0.5 * Math.Sin(nowSec * 3.8))) : 1.0;
            var dim = (CapsBrightness / 100.0) * pulse * masterDim;
            SetScaled(frame, capsLed, CapsActiveColor, dim);
        }

        if (ShowLowBatteryAlert && batteryPercent > 0 &&
            batteryPercent <= LowBatteryThreshold &&
            slotToLed.TryGetValue(LowBatteryKeySlot, out var batLed))
        {
            var omega = Math.Clamp(LowBatteryPulseHz, 0.3, 4.0) * Math.PI * 2.0;
            var pulse = 0.22 + 0.78 * (0.5 + 0.5 * Math.Sin(nowSec * omega));
            SetScaled(frame, batLed, LowBatteryColor, pulse * masterDim);
        }
    }

    private static int CapsKeySlotSafe(int fallback) => fallback;

    public static void SetScaled(byte[] frame, byte ledIndex, uint rgb, double dim)
    {
        var at = ledIndex * 3;
        if (at + 2 >= frame.Length) return;
        dim = Math.Clamp(dim, 0.0, 1.0);
        frame[at] = (byte)Math.Clamp(Math.Round(((rgb >> 16) & 255) * dim), 0, 255);
        frame[at + 1] = (byte)Math.Clamp(Math.Round(((rgb >> 8) & 255) * dim), 0, 255);
        frame[at + 2] = (byte)Math.Clamp(Math.Round((rgb & 255) * dim), 0, 255);
    }
}

internal sealed class DashboardControls
{
    public volatile TelemetryMetric Telemetry = TelemetryMetric.Cpu;
    public volatile MeterPalette TopPalette = MeterPalette.Classic;
    public volatile CustomGradientSpec CustomGradient = new();
    public volatile bool EnableHeatmap;
    public volatile uint HeatmapIdleColor = 0x16243A;
    public volatile MeterPalette HeatmapPalette = MeterPalette.Sunset;
    public volatile bool EnableNightEyeCare;
    public volatile bool EnableIdleAutoOff;
    public volatile int IdleOffMinutes = 5;
    public volatile int Brightness = 80; // 0..100
    public volatile int TopBarBrightness = 100; // 10..100
    public volatile int BatteryPercent = 100;
    public IndicatorRuntimeConfig Indicators { get; } = new();

    // Pomodoro state
    private readonly Lock _pomoLock = new();
    private DateTimeOffset? _pomoEndUtc;
    private TimeSpan _pomoDuration = TimeSpan.FromMinutes(25);
    private bool _pomoFinishedNotified;

    public event Action? PomodoroCompleted;

    // Key press heatmap counts by physical slot (0..127)
    private readonly ConcurrentDictionary<int, int> _heatCounts = new();

    public void RecordKeyHit(int slot) => _heatCounts.AddOrUpdate(slot, 1, (_, c) => Math.Min(c + 1, 9999));

    public void ResetHeatmap() => _heatCounts.Clear();

    public IReadOnlyDictionary<int, int> HeatmapSnapshot => _heatCounts;

    public void StartPomodoro(int minutes)
    {
        lock (_pomoLock)
        {
            _pomoDuration = TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 180));
            _pomoEndUtc = DateTimeOffset.UtcNow + _pomoDuration;
            _pomoFinishedNotified = false;
        }
    }

    public void StopPomodoro()
    {
        lock (_pomoLock)
        {
            _pomoEndUtc = null;
            _pomoFinishedNotified = false;
        }
    }

    public (bool Active, double RemainingRatio, TimeSpan Remaining, bool JustFinished) SamplePomodoro()
    {
        bool fireCompleted = false;
        (bool Active, double RemainingRatio, TimeSpan Remaining, bool JustFinished) result;
        lock (_pomoLock)
        {
            if (_pomoEndUtc is null)
            {
                return (false, 0, TimeSpan.Zero, false);
            }
            var rem = _pomoEndUtc.Value - DateTimeOffset.UtcNow;
            if (rem <= TimeSpan.Zero)
            {
                if (!_pomoFinishedNotified)
                {
                    _pomoFinishedNotified = true;
                    fireCompleted = true;
                }
                result = (true, 0, TimeSpan.Zero, true);
            }
            else
            {
                var ratio = Math.Clamp(rem.TotalSeconds / Math.Max(1, _pomoDuration.TotalSeconds), 0, 1);
                result = (true, ratio, rem, false);
            }
        }
        if (fireCompleted)
        {
            PomodoroCompleted?.Invoke();
        }
        return result;
    }
}

/// <summary>
/// Multi-layer desktop dashboard realtime lighting engine:
/// Base (Ambient / Night Eye-Care / Key Heatmap) + F1-F12 Progress (Pomodoro or CPU/RAM)
/// + Customizable Status Overlays (IME, Caps Lock, Low Battery) + Wireless Idle Auto-Off.
/// </summary>
internal sealed class DashboardLightingSource : IRealtimeColorSource
{
    private readonly LedPoint[] _points;
    private readonly Dictionary<int, byte> _slotToLed;
    private readonly byte[] _fRowLeds;
    private readonly DashboardControls _controls;
    private readonly SystemTelemetry _telemetry = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private double _telemetryElapsedMs = 1000;
    private double _imeElapsedMs = 300;
    private double _metricValue;
    private bool _chineseIme;
    private bool _capsOn;
    private double _idleFade = 1.0;

    public DashboardLightingSource(LedPoint[] points, DashboardControls controls)
    {
        _points = points;
        _controls = controls;
        _slotToLed = points.ToDictionary(p => p.Slot, p => p.Index);
        _fRowLeds = Enumerable.Range(1, 12)
            .Where(_slotToLed.ContainsKey)
            .Select(slot => _slotToLed[slot])
            .ToArray();
    }

    public FrameRange Fill(byte[] frame, double elapsedMs)
    {
        var now = _clock.Elapsed.TotalSeconds;

        // Idle auto-off smooth fade (wireless battery saver)
        var isIdle = _controls.EnableIdleAutoOff &&
                     SystemTelemetry.ReadIdleSeconds() >= Math.Max(1, _controls.IdleOffMinutes) * 60.0;
        var targetFade = isIdle ? 0.0 : 1.0;
        var fadeRate = 1.0 - Math.Exp(-elapsedMs / (isIdle ? 450.0 : 120.0));
        _idleFade += (targetFade - _idleFade) * fadeRate;

        if (_idleFade < 0.01)
        {
            Array.Clear(frame);
            return FrameRange.Full;
        }

        // Poll CPU / RAM at 2 Hz
        _telemetryElapsedMs += elapsedMs;
        if (_telemetryElapsedMs >= 500)
        {
            _telemetryElapsedMs = 0;
            _metricValue = _controls.Telemetry switch
            {
                TelemetryMetric.Cpu => _telemetry.ReadCpuPercent(),
                TelemetryMetric.Memory => SystemTelemetry.ReadMemoryPercent(),
                _ => 0
            };
        }

        // Poll IME & Caps Lock at ~5 Hz
        _imeElapsedMs += elapsedMs;
        if (_imeElapsedMs >= 200)
        {
            _imeElapsedMs = 0;
            if (_controls.Indicators.ShowImeIndicator) _chineseIme = SystemTelemetry.IsChineseImeActive();
            if (_controls.Indicators.ShowCapsIndicator) _capsOn = SystemTelemetry.IsCapsLockOn();
        }

        var dim = (_controls.Brightness / 100.0) * _idleFade;
        var nightActive = _controls.EnableNightEyeCare && (DateTime.Now.Hour >= 22 || DateTime.Now.Hour < 7);
        if (nightActive) dim *= 0.55;

        // 1. Base Layer: Heatmap or Calm Studio Ambient / Night Warm Amber
        PaintBase(frame, dim, nightActive);

        // 2. Top Row (F1-F12): Pomodoro takes priority over CPU/RAM bar
        var topDim = dim * (_controls.TopBarBrightness / 100.0);
        var pomo = _controls.SamplePomodoro();
        if (pomo.Active)
        {
            if (pomo.JustFinished)
            {
                var pulse = 0.3 + 0.7 * (0.5 + 0.5 * Math.Sin(now * 4.2));
                foreach (var p in _points)
                {
                    SetLed(frame, p.Index, (byte)(34 * pulse * dim), (byte)(215 * pulse * dim), (byte)(125 * pulse * dim));
                }
            }
            else
            {
                PaintBar(frame, _fRowLeds, pomo.RemainingRatio, _controls.TopPalette, _controls.CustomGradient, topDim);
            }
        }
        else if (_controls.Telemetry != TelemetryMetric.None && _fRowLeds.Length > 0)
        {
            PaintBar(frame, _fRowLeds, _metricValue / 100.0, _controls.TopPalette, _controls.CustomGradient, topDim);
            if (_metricValue >= _controls.Indicators.TelemetryWarnThreshold && _slotToLed.TryGetValue(0, out var escLed))
            {
                var warn = 0.35 + 0.65 * (0.5 + 0.5 * Math.Sin(now * 5.0));
                IndicatorRuntimeConfig.SetScaled(frame, escLed, _controls.Indicators.TelemetryWarnColor, warn * topDim);
            }
        }

        // 3. Customizable Status Overlays
        _controls.Indicators.RenderOverlays(
            frame, _slotToLed, _chineseIme, _capsOn, _controls.BatteryPercent, now, dim);

        return FrameRange.Full;
    }

    private void PaintBase(byte[] frame, double dim, bool nightActive)
    {
        if (_controls.EnableHeatmap)
        {
            var counts = _controls.HeatmapSnapshot;
            var maxCount = Math.Max(1, counts.Values.DefaultIfEmpty(1).Max());
            var idleRgb = _controls.HeatmapIdleColor;
            var ir = (byte)((idleRgb >> 16) & 255);
            var ig = (byte)((idleRgb >> 8) & 255);
            var ib = (byte)(idleRgb & 255);

            foreach (var p in _points)
            {
                counts.TryGetValue(p.Slot, out var hits);
                var heat = Math.Clamp(Math.Log(1 + hits) / Math.Log(1 + maxCount), 0, 1);
                var (r, g, b) = hits == 0
                    ? (ir, ig, ib)
                    : PaletteSampler.Sample(_controls.HeatmapPalette, heat, _controls.CustomGradient);
                SetLed(frame, p.Index, (byte)(r * dim), (byte)(g * dim), (byte)(b * dim));
            }
            return;
        }

        var (baseR, baseG, baseB) = nightActive
            ? ((byte)255, (byte)168, (byte)76)
            : ((byte)86, (byte)132, (byte)196);

        foreach (var p in _points)
        {
            SetLed(frame, p.Index, (byte)(baseR * 0.35 * dim), (byte)(baseG * 0.35 * dim), (byte)(baseB * 0.35 * dim));
        }
    }

    private static void PaintBar(byte[] frame, byte[] leds, double ratio, MeterPalette palette,
        CustomGradientSpec custom, double dim)
    {
        var filled = Math.Clamp(ratio, 0, 1) * leds.Length;
        for (var i = 0; i < leds.Length; i++)
        {
            var lit = Math.Clamp(filled - i, 0, 1);
            var t = (double)i / Math.Max(1, leds.Length - 1);
            var (r, g, b) = PaletteSampler.Sample(palette, t, custom);
            var intensity = (0.08 + 0.92 * lit) * dim;
            SetLed(frame, leds[i], (byte)(r * intensity), (byte)(g * intensity), (byte)(b * intensity));
        }
    }

    private static void SetLed(byte[] frame, byte index, byte r, byte g, byte b)
    {
        var at = index * 3;
        if (at + 2 >= frame.Length) return;
        frame[at] = r;
        frame[at + 1] = g;
        frame[at + 2] = b;
    }

    public void Dispose() { }
}
