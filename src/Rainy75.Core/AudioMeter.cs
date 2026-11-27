namespace Rainy75.Core;

public sealed record MeterOptions(double GainDb = 6, double GateDb = -60, int AttackMs = 25,
    int ReleaseMs = 135, int PeakHoldMs = 75, int Brightness = 100, int Dynamics = 155)
{
    public bool IsValid() => GainDb is >= -24 and <= 36 && GateDb is >= -90 and <= -12 &&
        AttackMs is >= 0 and <= 500 && ReleaseMs is >= 0 and <= 2000 &&
        PeakHoldMs is >= 0 and <= 1500 && Brightness is >= 0 and <= 100 && Dynamics is >= 100 and <= 220;
}

public sealed record IdleLight(uint Color = 0xffffff, int Brightness = 20);

public sealed class AudioMeter
{
    private double _level, _peak, _holdRemaining;
    private bool _playing;
    private double _quietMs, _wakeMs;
    private double _referenceDb = -24;
    private double? _previousDb;

    public double Level => _level;
    public double Peak => _peak;

    public double Update(ReadOnlySpan<float> samples, MeterOptions options, double elapsedMs)
    {
        double sum = 0, peak = 0;
        foreach (var value in samples)
        {
            sum += (double)value * value;
            peak = Math.Max(peak, Math.Abs(value));
        }
        var rms = Math.Sqrt(sum / Math.Max(1, samples.Length));
        return Update(rms, peak, options, elapsedMs);
    }

    public double Update(double rms, double peak, MeterOptions options, double elapsedMs, bool hasSamples = true)
    {
        var amplitude = Math.Max(rms, peak * 0.45);
        var db = 20 * Math.Log10(Math.Max(1e-10, amplitude));
        var aboveGate = hasSamples && db > options.GateDb;
        if (aboveGate)
        {
            _quietMs = 0;
            _wakeMs += elapsedMs;
            if (db >= options.GateDb + 6 || _wakeMs >= 100) _playing = true;
        }
        else
        {
            _wakeMs = 0;
            _quietMs += elapsedMs;
            if (_quietMs >= 300) _playing = false;
        }
        if (!_playing)
        {
            _level = _peak = _holdRemaining = 0;
            _previousDb = null;
            return 0;
        }
        if (!hasSamples) return _level;
        double target = 0;
        var expression = Math.Min(1, (options.Dynamics - 100) / 55.0);
        if (aboveGate)
        {
            var inputDb = db + options.GainDb;
            _referenceDb = Approach(_referenceDb, Math.Clamp(db, options.GateDb + 6, 0), elapsedMs, 3000);
            var normal = Math.Clamp((inputDb - options.GateDb) / -options.GateDb, 0, 1);
            // Shape the bar around recent loudness. At default gain a typical passage sits near the middle.
            var relativeDb = inputDb - _referenceDb - 6;
            var widthDb = 20 * 155.0 / options.Dynamics;
            var spanDb = relativeDb < 0.5 ? widthDb * 1.32 : widthDb;
            var x = Math.Clamp(0.5 + (relativeDb - 0.5) / spanDb, 0, 1);
            // Keep ordinary loud passages below Home and allow deep valleys to uncover the first F keys.
            var curve = (13.0 / 15) * x * x * (3 - 2 * x);
            var riseDb = db - (_previousDb ?? db);
            var prominence = Math.Clamp((db - _referenceDb - 6) / 4, 0, 1);
            var onset = Math.Clamp((riseDb - 8) / 6, 0, 1);
            var accent = 0.36 * prominence * onset;
            var gateWeight = Math.Clamp((inputDb - options.GateDb) / 15, 0, 1);
            var visual = (curve + accent) * gateWeight;
            target = Math.Max(0, normal + expression * (visual - normal));
        }
        _previousDb = Math.Max(db, options.GateDb);
        var responseMs = target > _level ? options.AttackMs : options.ReleaseMs * (1 - 0.55 * expression);
        _level = Math.Min(1, Approach(_level, target, elapsedMs, responseMs));
        target = Math.Min(1, target);
        if (options.PeakHoldMs == 0 || target >= _peak)
        {
            _peak = target;
            _holdRemaining = options.PeakHoldMs;
        }
        else
        {
            _holdRemaining = Math.Min(_holdRemaining, options.PeakHoldMs);
            var decayMs = Math.Max(0, elapsedMs - _holdRemaining);
            _holdRemaining = Math.Max(0, _holdRemaining - elapsedMs);
            _peak = Approach(_peak, _level, decayMs, options.ReleaseMs);
        }
        return _level;
    }

    private static double Approach(double from, double to, double elapsedMs, double timeMs) =>
        elapsedMs <= 0 ? from : timeMs == 0 ? to : to + (from - to) * Math.Exp(-elapsedMs / timeMs);

    public void Paint(Span<byte> frame, ReadOnlySpan<byte> physicalOrder, MeterOptions options, IdleLight? idle = null)
    {
        var length = _level * physicalOrder.Length;
        var peakPosition = _peak * physicalOrder.Length - 1;
        var color = idle?.Color ?? 0;
        var glow = (idle?.Brightness ?? 0) / 100.0;
        for (int i = 0; i < physicalOrder.Length; i++)
        {
            var lit = Math.Clamp(length - i, 0, 1);
            if (options.PeakHoldMs > 0 && peakPosition >= 0)
                lit = Math.Max(lit, 0.55 * Math.Max(0, 1 - Math.Abs(i - peakPosition)));
            var x = (double)i / Math.Max(1, physicalOrder.Length - 1);
            var value = 255 * lit * options.Brightness / 100;
            var at = physicalOrder[i] * 3;
            var background = glow * (1 - lit);
            frame[at] = (byte)Math.Round(value * Math.Min(1, 2 * x) + (color >> 16) * background);
            frame[at + 1] = (byte)Math.Round(value * Math.Min(1, 2 * (1 - x)) + ((color >> 8) & 255) * background);
            frame[at + 2] = (byte)Math.Round((color & 255) * background);
        }
    }
}
