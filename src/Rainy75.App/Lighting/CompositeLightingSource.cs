using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows.Media;
using Rainy75.App.UI;
using Rainy75.Core;

namespace Rainy75.App.Lighting;

internal enum CompositeBaseLayer
{
    AmbientGradient = 0,
    BoardEffect = 1,
    CustomPerKey = 2,
    ScreenAmbilight = 3,
    InteractiveTyping = 4,
    FftSpectrum = 5,
    KeyHeatmap = 6
}

internal enum CompositeTopLayer
{
    None = 0,
    AudioMeter = 1,
    CpuUsage = 2,
    MemoryUsage = 3,
    Pomodoro = 4
}

/// <summary>
/// Shared live state for onboard 1..20 effects &amp; custom per-key RGB,
/// edited synchronously by both standalone Hardware Board page and Multi-Layer Compositor.
/// </summary>
internal sealed class BoardLiveConfig
{
    public volatile byte Mode = 1; // 1..20
    public volatile byte Brightness = 4; // 0..4
    public volatile byte Speed = 2; // 0..4
    public volatile bool RightToLeft;
    public volatile bool Multicolor = true;
    public volatile uint BaseColor = 0x00B4FF;
    public volatile byte Group;
    public volatile byte[] CustomColors = new byte[LegacyKeyboardProtocol.ColorTableLength];

    private readonly ConcurrentQueue<int> _reactiveHits = new();

    public void TriggerKey(int slot)
    {
        if (slot is >= 0 and < LegacyKeyboardProtocol.KeyCount)
        {
            _reactiveHits.Enqueue(slot);
        }
    }

    public bool TryDequeueKey(out int slot) => _reactiveHits.TryDequeue(out slot);
}

internal sealed class CompositeControls
{
    public volatile CompositeBaseLayer BaseLayer = CompositeBaseLayer.AmbientGradient;
    public volatile CompositeTopLayer TopLayer = CompositeTopLayer.AudioMeter;

    // Layer 1: Ambient Gradient options
    public volatile uint BaseColorStart = 0x0A3466;
    public volatile uint BaseColorEnd = 0x3D186B;
    public volatile int GradientDirection;    // 0=H, 1=V, 2=Diag
    public volatile int BreathSpeed = 100;    // 0..200%
    public volatile int BaseBrightness = 85;  // 10..100%

    // Layer 2: Unified Audio & Top Overlay options (synced with AudioMeter/Dashboard pages)
    public volatile MeterPalette TopPalette = MeterPalette.Classic;
    public volatile CustomGradientSpec CustomGradient = new();
    public volatile string? AudioDeviceId;
    public volatile bool AudioIdleTransparent = true;
    public volatile int TopBrightness = 100; // 10..100%

    // Global post-process options
    public volatile bool EnableNightEyeCare;
    public volatile bool EnableIdleAutoOff;
    public volatile int IdleOffMinutes = 5;
}

/// <summary>
/// Multi-layer realtime lighting compositor with Single Source of Truth:
/// Layer 1 (Base: 7 Categories incl. all 20 Board Modes, Custom RGB, Screen, Typing, FFT, Heatmap)
/// -> Layer 2 (Top Row F1-F12: Volume Meter / CPU / RAM / Pomodoro, sharing WASAPI loopback when FFT+Audio both active)
/// -> Layer 3 (Customizable Status Indicators: IME, Caps Lock, Low Battery)
/// -> Layer 4 (Night Eye-Care Warm Tint &amp; Idle Auto-Off Smooth Fade).
/// </summary>
internal sealed class CompositeLightingSource : IRealtimeColorSource
{
    private readonly LedPoint[] _points;
    private readonly Dictionary<int, byte> _slotToLed;
    private readonly byte[] _topRowLeds;
    private readonly byte[] _fRowLeds;
    private readonly CompositeControls _controls;
    private readonly BoardLiveConfig _boardConfig;
    private readonly Func<ScreenOptions> _screenOptions;
    private readonly ScreenEnhanceControls _screenEnhance;
    private readonly InteractiveControls _interactiveControls;
    private readonly FftControls _fftControls;
    private readonly Func<MeterOptions> _meterOptions;
    private readonly Func<IdleLight> _idleLight;
    private readonly DashboardControls _dashboardControls;
    private readonly SystemTelemetry _telemetry = new();
    private readonly AudioMeter _audioMeter = new();
    private readonly FftBandAnalyzer _fftAnalyzer = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly float[] _audioSampleBuf = new float[1024];

    private BoardEffectRenderer? _boardRenderer;
    private byte[] _workingFrame = [];
    private ScreenColorSource? _screenSource;
    private InteractiveTypingSource? _interactiveSource;
    private WaveLoopback? _audioLoopback;
    private string? _openedAudioDeviceId;

    private double _telemetryElapsedMs = 1000;
    private double _imeElapsedMs = 300;
    private double _metricValue;
    private bool _chineseIme;
    private bool _capsOn;
    private double _idleFade = 1.0;

    public CompositeLightingSource(
        LedPoint[] points,
        CompositeControls controls,
        BoardLiveConfig boardConfig,
        Func<ScreenOptions> screenOptions,
        ScreenEnhanceControls screenEnhance,
        InteractiveControls interactiveControls,
        FftControls fftControls,
        Func<MeterOptions> meterOptions,
        Func<IdleLight> idleLight,
        DashboardControls dashboardControls)
    {
        _points = points;
        _controls = controls;
        _boardConfig = boardConfig;
        _screenOptions = screenOptions;
        _screenEnhance = screenEnhance;
        _interactiveControls = interactiveControls;
        _fftControls = fftControls;
        _meterOptions = meterOptions;
        _idleLight = idleLight;
        _dashboardControls = dashboardControls;
        _slotToLed = points.ToDictionary(p => p.Slot, p => p.Index);
        _topRowLeds = points.Where(p => p.Y == 0).OrderBy(p => p.X).Select(p => p.Index).ToArray();
        _fRowLeds = Enumerable.Range(1, 12).Where(_slotToLed.ContainsKey).Select(s => _slotToLed[s]).ToArray();
    }

    public FrameRange Fill(byte[] frame, double elapsedMs)
    {
        var now = _clock.Elapsed.TotalSeconds;
        _workingFrame = frame;

        // 0. Idle Auto-Off smooth fade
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

        // Single audio read per tick shared by FFT (Layer 1) and/or AudioMeter (Layer 2)
        var needAudio = _controls.BaseLayer == CompositeBaseLayer.FftSpectrum ||
                        _controls.TopLayer == CompositeTopLayer.AudioMeter;
        int monoCount = 0;
        int audioRate = 48000;
        if (needAudio)
        {
            EnsureAudioLoopback();
            if (_audioLoopback is { } audio)
            {
                monoCount = audio.ReadMonoSamples(_audioSampleBuf);
                audioRate = audio.Rate;
            }
        }

        // 1. Layer 1: Base Visual (7 Categories, all individually configurable)
        switch (_controls.BaseLayer)
        {
            case CompositeBaseLayer.BoardEffect:
                PaintBoardEffect(frame);
                break;

            case CompositeBaseLayer.CustomPerKey:
                PaintCustomPerKey(frame, _controls.BaseBrightness / 100.0);
                break;

            case CompositeBaseLayer.ScreenAmbilight:
                _screenSource ??= new ScreenColorSource(_points, _screenOptions, _screenEnhance);
                _screenSource.Fill(frame, elapsedMs);
                break;

            case CompositeBaseLayer.InteractiveTyping:
                _interactiveSource ??= new InteractiveTypingSource(_points, _interactiveControls);
                _interactiveSource.Fill(frame, elapsedMs);
                break;

            case CompositeBaseLayer.FftSpectrum:
                _fftAnalyzer.AnalyzeSamples(_audioSampleBuf.AsSpan(0, monoCount), audioRate, _fftControls.Sensitivity, elapsedMs);
                _fftAnalyzer.Paint(_points, frame, _fftControls);
                break;

            case CompositeBaseLayer.KeyHeatmap:
                PaintHeatmap(frame, _controls.BaseBrightness / 100.0);
                break;

            default:
                PaintAmbientGradient(frame, now);
                break;
        }

        // 2. Layer 2: Top Row Overlay Layer
        var topLayer = _controls.TopLayer;
        var topDim = _controls.TopBrightness / 100.0;
        if (topLayer == CompositeTopLayer.AudioMeter && _topRowLeds.Length > 0)
        {
            var opts = _meterOptions();
            var samples = _audioSampleBuf.AsSpan(0, monoCount);
            if (monoCount > 0)
            {
                _audioMeter.Update(samples, opts, elapsedMs);
            }
            else
            {
                _audioMeter.Update(0, 0, opts, elapsedMs, hasSamples: _audioLoopback is not null);
            }
            PaintMeterBar(frame, _topRowLeds, _audioMeter.Level, _audioMeter.Peak, opts, topDim);
        }
        else if (topLayer is CompositeTopLayer.CpuUsage or CompositeTopLayer.MemoryUsage && _fRowLeds.Length > 0)
        {
            _telemetryElapsedMs += elapsedMs;
            if (_telemetryElapsedMs >= 500)
            {
                _telemetryElapsedMs = 0;
                _metricValue = topLayer == CompositeTopLayer.CpuUsage
                    ? _telemetry.ReadCpuPercent()
                    : SystemTelemetry.ReadMemoryPercent();
            }
            PaintRatioBar(frame, _fRowLeds, _metricValue / 100.0, topDim);
            if (_metricValue >= _dashboardControls.Indicators.TelemetryWarnThreshold &&
                _slotToLed.TryGetValue(0, out var warnEsc))
            {
                var warn = 0.35 + 0.65 * (0.5 + 0.5 * Math.Sin(now * 5.0));
                IndicatorRuntimeConfig.SetScaled(frame, warnEsc, _dashboardControls.Indicators.TelemetryWarnColor, warn * topDim);
            }
        }
        else if (topLayer == CompositeTopLayer.Pomodoro && _fRowLeds.Length > 0)
        {
            var pomo = _dashboardControls.SamplePomodoro();
            if (pomo.Active)
            {
                if (pomo.JustFinished)
                {
                    var pulse = 0.35 + 0.65 * (0.5 + 0.5 * Math.Sin(now * 4.5));
                    foreach (var led in _fRowLeds)
                        SetLed(frame, led, (byte)(36 * pulse * topDim), (byte)(220 * pulse * topDim), (byte)(128 * pulse * topDim));
                }
                else
                {
                    PaintRatioBar(frame, _fRowLeds, pomo.RemainingRatio, topDim);
                }
            }
        }

        // 3. Layer 3: Customizable Status Indicator Overlays
        _imeElapsedMs += elapsedMs;
        if (_imeElapsedMs >= 200)
        {
            _imeElapsedMs = 0;
            if (_dashboardControls.Indicators.ShowImeIndicator) _chineseIme = SystemTelemetry.IsChineseImeActive();
            if (_dashboardControls.Indicators.ShowCapsIndicator) _capsOn = SystemTelemetry.IsCapsLockOn();
        }

        _dashboardControls.Indicators.RenderOverlays(
            frame, _slotToLed, _chineseIme, _capsOn, _dashboardControls.BatteryPercent, now);

        // 4. Layer 4: Night Eye-Care Warm Tint + Idle Fade
        var nightActive = _controls.EnableNightEyeCare && (DateTime.Now.Hour >= 22 || DateTime.Now.Hour < 7);
        var scale = _idleFade * (nightActive ? 0.58 : 1.0);
        if (nightActive || _idleFade < 0.999)
        {
            for (var i = 0; i + 2 < frame.Length; i += 3)
            {
                var r = frame[i] * scale;
                var g = frame[i + 1] * scale * (nightActive ? 0.86 : 1.0);
                var b = frame[i + 2] * scale * (nightActive ? 0.52 : 1.0);
                frame[i] = (byte)Math.Clamp(Math.Round(r), 0, 255);
                frame[i + 1] = (byte)Math.Clamp(Math.Round(g), 0, 255);
                frame[i + 2] = (byte)Math.Clamp(Math.Round(b), 0, 255);
            }
        }

        return FrameRange.Full;
    }

    private void PaintBoardEffect(byte[] frame)
    {
        if (_boardConfig.Mode == 19)
        {
            PaintCustomPerKey(frame, _boardConfig.Brightness / 4.0);
            return;
        }

        if (_boardRenderer is null)
        {
            var coords = _points.Select(p => new BoardEffectRenderer.KeyCoord(p.Slot, p.X, p.Y)).ToArray();
            _boardRenderer = new BoardEffectRenderer(coords, (slot, c) =>
            {
                if (_slotToLed.TryGetValue(slot, out var led))
                {
                    SetLed(frame, led, c.R, c.G, c.B);
                }
            });
        }

        while (_boardConfig.TryDequeueKey(out var hitSlot))
        {
            _boardRenderer.TriggerKeyPulse(hitSlot);
        }

        var rgb = _boardConfig.BaseColor;
        _boardRenderer.Mode = _boardConfig.Mode;
        _boardRenderer.Brightness = _boardConfig.Brightness;
        _boardRenderer.Speed = _boardConfig.Speed;
        _boardRenderer.RightToLeft = _boardConfig.RightToLeft;
        _boardRenderer.Multicolor = _boardConfig.Multicolor;
        _boardRenderer.Group = _boardConfig.Group;
        _boardRenderer.BaseColor = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        _boardRenderer.RenderSingleFrame();
    }

    private void PaintCustomPerKey(byte[] frame, double dim)
    {
        var src = _boardConfig.CustomColors;
        if (src.Length < frame.Length) return;
        dim = Math.Clamp(dim, 0, 1);
        for (var i = 0; i < frame.Length; i++)
        {
            frame[i] = (byte)Math.Clamp(Math.Round(src[i] * dim), 0, 255);
        }
    }

    private void PaintHeatmap(byte[] frame, double dim)
    {
        var counts = _dashboardControls.HeatmapSnapshot;
        var maxCount = Math.Max(1, counts.Values.DefaultIfEmpty(1).Max());
        var idleRgb = _dashboardControls.HeatmapIdleColor;
        var ir = (byte)((idleRgb >> 16) & 255);
        var ig = (byte)((idleRgb >> 8) & 255);
        var ib = (byte)(idleRgb & 255);

        foreach (var p in _points)
        {
            counts.TryGetValue(p.Slot, out var hits);
            var heat = Math.Clamp(Math.Log(1 + hits) / Math.Log(1 + maxCount), 0, 1);
            var (r, g, b) = hits == 0
                ? (ir, ig, ib)
                : PaletteSampler.Sample(_dashboardControls.HeatmapPalette, heat, _controls.CustomGradient);
            SetLed(frame, p.Index, (byte)(r * dim), (byte)(g * dim), (byte)(b * dim));
        }
    }

    private void EnsureAudioLoopback()
    {
        var desired = _controls.AudioDeviceId ?? "";
        if (_audioLoopback is not null && string.Equals(_openedAudioDeviceId, desired, StringComparison.Ordinal))
        {
            return;
        }
        _audioLoopback?.Dispose();
        _audioLoopback = null;
        try
        {
            _audioLoopback = new WaveLoopback(desired);
            _openedAudioDeviceId = desired;
        }
        catch
        {
            _openedAudioDeviceId = desired;
        }
    }

    private void PaintAmbientGradient(byte[] frame, double now)
    {
        var dim = _controls.BaseBrightness / 100.0;
        var s = _controls.BaseColorStart;
        var e = _controls.BaseColorEnd;
        double sr = (s >> 16) & 255, sg = (s >> 8) & 255, sb = s & 255;
        double er = (e >> 16) & 255, eg = (e >> 8) & 255, eb = e & 255;
        var speedScale = _controls.BreathSpeed / 100.0;
        var breathe = speedScale <= 0.01 ? 1.0 : 0.80 + 0.20 * Math.Sin(now * 1.3 * speedScale);
        var dir = _controls.GradientDirection;

        foreach (var p in _points)
        {
            var t = dir switch
            {
                1 => p.Y,
                2 => Math.Clamp((p.X + p.Y) * 0.5, 0.0, 1.0),
                _ => p.X
            };
            SetLed(frame, p.Index,
                (byte)Math.Clamp((sr + (er - sr) * t) * dim * breathe, 0, 255),
                (byte)Math.Clamp((sg + (eg - sg) * t) * dim * breathe, 0, 255),
                (byte)Math.Clamp((sb + (eb - sb) * t) * dim * breathe, 0, 255));
        }
    }

    private void PaintMeterBar(byte[] frame, byte[] leds, double level, double peak, MeterOptions opts, double topDim)
    {
        var length = level * leds.Length;
        var peakPos = peak * leds.Length - 1;
        var pal = _controls.TopPalette;
        var custom = _controls.CustomGradient;
        var showPeak = opts.PeakHoldMs > 0;
        var dim = (opts.Brightness / 100.0) * topDim;
        var idle = _idleLight();
        var transparentIdle = _controls.AudioIdleTransparent;
        var ir = (byte)((idle.Color >> 16) & 255);
        var ig = (byte)((idle.Color >> 8) & 255);
        var ib = (byte)(idle.Color & 255);
        var glow = (idle.Brightness / 100.0) * topDim;

        for (var i = 0; i < leds.Length; i++)
        {
            var lit = Math.Clamp(length - i, 0.0, 1.0);
            if (showPeak && peakPos >= 0)
            {
                lit = Math.Max(lit, 0.65 * Math.Max(0.0, 1.0 - Math.Abs(i - peakPos)));
            }
            var x = (double)i / Math.Max(1, leds.Length - 1);
            var (r, g, b) = PaletteSampler.Sample(pal, x, custom);

            if (transparentIdle)
            {
                if (lit <= 0.02) continue;
                BlendLed(frame, leds[i], (byte)(r * dim), (byte)(g * dim), (byte)(b * dim), lit);
            }
            else
            {
                var bg = glow * (1.0 - lit);
                SetLed(frame, leds[i],
                    (byte)Math.Clamp(Math.Round(r * lit * dim + ir * bg), 0, 255),
                    (byte)Math.Clamp(Math.Round(g * lit * dim + ig * bg), 0, 255),
                    (byte)Math.Clamp(Math.Round(b * lit * dim + ib * bg), 0, 255));
            }
        }
    }

    private void PaintRatioBar(byte[] frame, byte[] leds, double ratio, double topDim)
    {
        var filled = Math.Clamp(ratio, 0, 1) * leds.Length;
        var pal = _controls.TopPalette;
        var custom = _controls.CustomGradient;
        for (var i = 0; i < leds.Length; i++)
        {
            var lit = Math.Clamp(filled - i, 0, 1.0);
            var t = (double)i / Math.Max(1, leds.Length - 1);
            var (r, g, b) = PaletteSampler.Sample(pal, t, custom);
            if (lit > 0.02)
                BlendLed(frame, leds[i], (byte)(r * topDim), (byte)(g * topDim), (byte)(b * topDim), 0.18 + 0.82 * lit);
        }
    }

    private static void BlendLed(byte[] frame, byte index, byte r, byte g, byte b, double alpha)
    {
        var at = index * 3;
        if (at + 2 >= frame.Length) return;
        alpha = Math.Clamp(alpha, 0, 1);
        frame[at] = (byte)Math.Clamp(frame[at] * (1 - alpha) + r * alpha, 0, 255);
        frame[at + 1] = (byte)Math.Clamp(frame[at + 1] * (1 - alpha) + g * alpha, 0, 255);
        frame[at + 2] = (byte)Math.Clamp(frame[at + 2] * (1 - alpha) + b * alpha, 0, 255);
    }

    private static void SetLed(byte[] frame, byte index, byte r, byte g, byte b)
    {
        var at = index * 3;
        if (at + 2 >= frame.Length) return;
        frame[at] = r;
        frame[at + 1] = g;
        frame[at + 2] = b;
    }

    public void Dispose()
    {
        _screenSource?.Dispose();
        _interactiveSource?.Dispose();
        _audioLoopback?.Dispose();
    }
}
