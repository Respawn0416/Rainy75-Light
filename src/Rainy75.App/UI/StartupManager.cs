using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace Rainy75.App.UI;

internal enum CloseBehavior
{
    Ask = 0,
    MinimizeToTray = 1,
    Exit = 2
}

internal sealed record StatusIndicatorSettings
{
    public string ImeChineseColor { get; init; } = "#30B2FF";
    public string ImeEnglishColor { get; init; } = "#E0E8F5";
    public bool ImeEnglishTransparent { get; init; }
    public int ImeBrightness { get; init; } = 100; // 20..100
    public int ImeKeySlot { get; init; } = 88;     // Default Space

    public string CapsActiveColor { get; init; } = "#FFA20C";
    public bool CapsBreathing { get; init; }
    public int CapsBrightness { get; init; } = 100; // 20..100

    public string LowBatteryColor { get; init; } = "#FF4800";
    public int LowBatteryKeySlot { get; init; } = 0; // Default Esc
    public double LowBatteryPulseHz { get; init; } = 1.2;

    public int TelemetryWarnThreshold { get; init; } = 85;
    public string TelemetryWarnColor { get; init; } = "#FF2A2A";
}

internal sealed record CompositorSettings
{
    public int BaseLayerIndex { get; init; } = 0;
    public int TopLayerIndex { get; init; } = 1;
    public string GradStartColor { get; init; } = "#0A3466";
    public string GradEndColor { get; init; } = "#3D186B";
    public int GradDirectionIndex { get; init; } = 0;
    public int BreathSpeed { get; init; } = 100;
    public int BaseBrightness { get; init; } = 85;
    public bool AudioIdleTransparent { get; init; } = true;
    public int TopBrightness { get; init; } = 100;
    public bool ShowImeIndicator { get; init; } = true;
    public bool ShowCapsIndicator { get; init; } = true;
    public bool ShowLowBatteryAlert { get; init; } = true;

    public byte BoardMode { get; init; } = 1;
    public byte BoardBrightness { get; init; } = 4;
    public byte BoardSpeed { get; init; } = 2;
    public bool BoardMulticolor { get; init; } = true;
    public bool BoardRightToLeft { get; init; }
    public byte BoardGroup { get; init; }
    public string BoardColorHex { get; init; } = "#00B4FF";
}

internal sealed record AudioStylePrefs
{
    public int Sampling { get; init; } = 5;
    public int Phase { get; init; } = 5;
    public int Amplitude { get; init; }
    public double GainDb { get; init; } = 6;
    public double GateDb { get; init; } = -60;
    public int ReleaseMs { get; init; } = 135;
    public int AttackMs { get; init; } = 25;
    public int PeakHoldMs { get; init; } = 75;
    public int Dynamics { get; init; } = 155;
    public int Brightness { get; init; } = 100;
}

internal sealed record AudioTuningSettings
{
    public int Group { get; init; }
    public string IdleColorHex { get; init; } = "#FFFFFF";
    public int IdleBrightness { get; init; } = 20;
    public AudioStylePrefs[] Styles { get; init; } =
    [
        new AudioStylePrefs { Sampling = 5, Phase = 5, Amplitude = 0 },
        new AudioStylePrefs { Sampling = 0, Phase = 5, Amplitude = 0 },
        new AudioStylePrefs { Sampling = 0, Phase = 0, Amplitude = 5 },
        new AudioStylePrefs { Sampling = 5, Phase = 0, Amplitude = 5 }
    ];
}

internal sealed record FftSettings
{
    public int StyleIndex { get; init; } = 0;
    public int PaletteIndex { get; init; } = 1;
    public int Sensitivity { get; init; } = 65;
    public int Brightness { get; init; } = 100;
}

internal sealed record ScreenAmbilightSettings
{
    public bool Spatial { get; init; } = true;
    public int Left { get; init; } = 0;
    public int Top { get; init; } = 0;
    public int Right { get; init; } = 100;
    public int Bottom { get; init; } = 100;
    public int Brightness { get; init; } = 100;
    public int Saturation { get; init; } = 150;
    public int TransitionMs { get; init; } = 85;
}

internal sealed record InteractiveSettings
{
    public int StyleIndex { get; init; } = 0;
    public string BaseColor { get; init; } = "#102238";
    public string AccentColor { get; init; } = "#00D4FF";
    public bool RainbowAccent { get; init; } = true;
    public int Speed { get; init; } = 100;
    public int DecayMs { get; init; } = 900;
    public int CooldownSeconds { get; init; } = 6;
    public int Brightness { get; init; } = 100;
}

internal sealed record DashboardSettings
{
    public int MetricIndex { get; init; } = 1;
    public bool EnableHeatmap { get; init; }
    public int HeatmapPaletteIndex { get; init; } = 0;
    public string HeatmapIdleColor { get; init; } = "#16243A";
    public int PomodoroMinutes { get; init; } = 25;
}

internal sealed record CustomToolSettings
{
    public string CustomColorHex { get; init; } = "#FFFFFF";
    public string GradientStartHex { get; init; } = "#00B4FF";
    public string GradientEndHex { get; init; } = "#BF5AF2";
    public int GradientDirectionIndex { get; init; } = 0;
    public int ZonePresetIndex { get; init; } = 0;
    public string CompCustomStartHex { get; init; } = "#00B4FF";
    public string CompCustomEndHex { get; init; } = "#BF5AF2";
}

internal sealed record AppPreferences
{
    public bool StartMinimized { get; init; }
    public CloseBehavior CloseBehavior { get; init; } = CloseBehavior.Ask;
    public bool LowBatteryAlert { get; init; } = true;
    public bool FullBatteryAlert { get; init; } = true;
    public int LowBatteryThreshold { get; init; } = 20;
    public bool AutoIdleDim { get; init; }
    public int IdleDimMinutes { get; init; } = 5;
    public bool NightEyeCare { get; init; }

    // Lighting & Ecosystem persistence
    public int AudioPaletteIndex { get; init; }
    public string CustomGradLow { get; init; } = "#00D2FF";
    public string CustomGradMid { get; init; } = "#7C4DFF";
    public string CustomGradHigh { get; init; } = "#FF2A85";
    public string AudioDeviceId { get; init; } = "";
    public int ScreenMonitorIndex { get; init; } = -1;
    public int ScreenHueBoost { get; init; } = 58;
    public int ScreenContrastGamma { get; init; } = 138;
    public bool EnableGlobalHotkeys { get; init; }
    public bool EnableSmartScenes { get; init; }

    // Full per-feature state preserved across builds & restarts
    public StatusIndicatorSettings Indicators { get; init; } = new();
    public CompositorSettings Compositor { get; init; } = new();
    public AudioTuningSettings AudioTuning { get; init; } = new();
    public FftSettings Fft { get; init; } = new();
    public ScreenAmbilightSettings Screen { get; init; } = new();
    public InteractiveSettings Interactive { get; init; } = new();
    public DashboardSettings Dashboard { get; init; } = new();
    public CustomToolSettings CustomTools { get; init; } = new();
    public string ActiveLightingLeaf { get; init; } = "BoardDynamic";
    public byte ActiveRealtimeMode { get; init; }
}

internal static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "Rainy75";
    private static readonly object IoLock = new();
    private static readonly JsonSerializerOptions JsonReadOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly JsonSerializerOptions JsonWriteOptions = new() { WriteIndented = true };

    internal static string UserPrefsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Rainy75Rebuild", "app-prefs.json");

    private static string PortablePrefsPath => Path.Combine(AppContext.BaseDirectory, "data", "app-prefs.json");

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(AppValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetAutoStart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null) return false;
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe)) return false;
                key.SetValue(AppValueName, $"\"{exe}\" --autostart");
            }
            else
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// If Windows auto-start is already enabled pointing to an older release's Rainy75.exe,
    /// point it to the newly launched version without changing the user's opt-in preference.
    /// </summary>
    public static void RefreshAutoStartPathIfEnabled()
    {
        try
        {
            var currentExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExe)) return;

            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            if (key?.GetValue(AppValueName) is not string existing || string.IsNullOrWhiteSpace(existing)) return;
            if (existing.Contains(currentExe, StringComparison.OrdinalIgnoreCase)) return;
            if (existing.Contains("Rainy75.exe", StringComparison.OrdinalIgnoreCase))
            {
                SetAutoStart(true);
            }
        }
        catch
        {
            // Non-fatal registry check.
        }
    }

    public static AppPreferences LoadPreferences()
    {
        lock (IoLock)
        {
            string[] candidates =
            [
                UserPrefsPath,
                UserPrefsPath + ".bak",
                PortablePrefsPath,
                PortablePrefsPath + ".bak"
            ];
            foreach (var path in candidates)
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    var json = File.ReadAllText(path);
                    if (string.IsNullOrWhiteSpace(json)) continue;
                    var parsed = JsonSerializer.Deserialize<AppPreferences>(json, JsonReadOptions);
                    if (parsed is not null)
                    {
                        return EnsureNonNullNested(parsed);
                    }
                }
                catch
                {
                    // Try backup or fallback path.
                }
            }
            return new AppPreferences();
        }
    }

    public static void SavePreferences(AppPreferences prefs)
    {
        var json = JsonSerializer.Serialize(EnsureNonNullNested(prefs), JsonWriteOptions);
        lock (IoLock)
        {
            foreach (var path in new[] { UserPrefsPath, PortablePrefsPath })
            {
                try
                {
                    var dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    if (File.Exists(path))
                    {
                        File.Copy(path, path + ".bak", overwrite: true);
                    }
                    var temp = path + ".tmp";
                    File.WriteAllText(temp, json);
                    File.Move(temp, path, overwrite: true);
                    return;
                }
                catch
                {
                    // Try fallback path.
                }
            }
        }
    }

    private static AppPreferences EnsureNonNullNested(AppPreferences p) => p with
    {
        Indicators = p.Indicators ?? new(),
        Compositor = p.Compositor ?? new(),
        AudioTuning = p.AudioTuning ?? new(),
        Fft = p.Fft ?? new(),
        Screen = p.Screen ?? new(),
        Interactive = p.Interactive ?? new(),
        Dashboard = p.Dashboard ?? new(),
        CustomTools = p.CustomTools ?? new(),
        ActiveLightingLeaf = string.IsNullOrWhiteSpace(p.ActiveLightingLeaf) ? "BoardDynamic" : p.ActiveLightingLeaf
    };
}
