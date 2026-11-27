using System.IO;
using System.Text.Json;

namespace Rainy75.App.UI;

internal sealed record BatterySample(DateTimeOffset Timestamp, int Percent);

/// <summary>
/// Tracks 24-hour wireless battery history, estimates remaining runtime, and detects 100% full-charge completion.
/// </summary>
internal sealed class BatteryHistoryTracker
{
    private static string UserPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Rainy75Rebuild", "battery-history.json");

    private static string PortablePath => Path.Combine(AppContext.BaseDirectory, "data", "battery-history.json");

    private readonly List<BatterySample> _samples = [];
    private int _lastRecordedPercent = -1;
    private DateTimeOffset _lastRecordedAt = DateTimeOffset.MinValue;
    private bool _seenBelowFull;
    private bool _fullNotified;

    public IReadOnlyList<BatterySample> Samples => _samples;

    public BatteryHistoryTracker()
    {
        Load();
    }

    public bool Record(int percent)
    {
        if (percent is <= 0 or > 100) return false;
        var now = DateTimeOffset.Now;

        var fullChargeReached = false;
        if (percent <= 97)
        {
            _seenBelowFull = true;
            _fullNotified = false;
        }
        else if (percent == 100 && _seenBelowFull && !_fullNotified)
        {
            _fullNotified = true;
            fullChargeReached = true;
        }

        if (percent != _lastRecordedPercent || (now - _lastRecordedAt) >= TimeSpan.FromMinutes(2))
        {
            _samples.Add(new BatterySample(now, percent));
            _lastRecordedPercent = percent;
            _lastRecordedAt = now;

            // Prune entries older than 24h
            var cutoff = now - TimeSpan.FromHours(24);
            _samples.RemoveAll(s => s.Timestamp < cutoff);
            if (_samples.Count > 360)
            {
                _samples.RemoveRange(0, _samples.Count - 360);
            }
            Save();
        }
        return fullChargeReached;
    }

    public string EstimateRuntimeSummary()
    {
        if (_samples.Count < 2) return "采样累计中（约 5 分钟后自动估算续航）";
        var latest = _samples[^1];
        // Look back up to 3 hours for a meaningful discharge trend
        var anchor = _samples.FirstOrDefault(s => latest.Timestamp - s.Timestamp <= TimeSpan.FromHours(3)) ?? _samples[0];
        var elapsedHours = (latest.Timestamp - anchor.Timestamp).TotalHours;
        var drop = anchor.Percent - latest.Percent;

        if (drop < 0)
        {
            return latest.Percent >= 100 ? "已充满 (100%)" : $"充电中 · 当前 {latest.Percent}%";
        }
        if (elapsedHours < 0.08 || drop < 1)
        {
            return $"电量平稳 · 当前 {latest.Percent}%（持续采样中）";
        }

        var drainPerHour = drop / elapsedHours;
        if (drainPerHour <= 0.1) return $"极低功耗 · 当前 {latest.Percent}%";
        var remainingHours = latest.Percent / drainPerHour;
        return remainingHours >= 24
            ? $"当前 {latest.Percent}% · 预计剩余约 {remainingHours / 24.0:0.0} 天（{drainPerHour:0.0}%/h）"
            : $"当前 {latest.Percent}% · 预计剩余约 {remainingHours:0.0} 小时（{drainPerHour:0.0}%/h）";
    }

    private void Load()
    {
        foreach (var path in new[] { UserPath, PortablePath })
        {
            try
            {
                if (!File.Exists(path)) continue;
                var loaded = JsonSerializer.Deserialize<List<BatterySample>>(File.ReadAllText(path));
                if (loaded is { Count: > 0 })
                {
                    var cutoff = DateTimeOffset.Now - TimeSpan.FromHours(24);
                    _samples.AddRange(loaded.Where(s => s.Timestamp >= cutoff && s.Percent is >= 1 and <= 100));
                    if (_samples.Count > 0)
                    {
                        _lastRecordedPercent = _samples[^1].Percent;
                        _lastRecordedAt = _samples[^1].Timestamp;
                    }
                    return;
                }
            }
            catch
            {
                // Ignore corrupt cache.
            }
        }
    }

    private void Save()
    {
        var json = JsonSerializer.Serialize(_samples);
        foreach (var path in new[] { UserPath, PortablePath })
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, json);
                return;
            }
            catch
            {
                // Try fallback path.
            }
        }
    }
}
