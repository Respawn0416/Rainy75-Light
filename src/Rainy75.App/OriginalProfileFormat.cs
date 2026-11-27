using System.Globalization;
using System.IO;
using System.Text.Json;
using Rainy75.App.Lighting;
using Rainy75.Core;

namespace Rainy75.App;

internal static class OriginalProfileFormat
{
    private const int OriginalColorSlots = 170;
    private const int OriginalKeySlots = 126;
    private static readonly PhysicalKey[] Keys = LegacyKeyboardLayout.Rows.SelectMany(row => row).ToArray();

    public static LocalKeyboardProfile ReadModules(JsonElement device, LocalKeyboardProfile profile)
    {
        if (device.TryGetProperty("CustomLightMode", out var custom) && custom.ValueKind == JsonValueKind.Object &&
            custom.TryGetProperty("LightColorInfo", out var groups) && groups.ValueKind == JsonValueKind.Array &&
            groups.GetArrayLength() > 0 && profile.CustomColors is { } colors && profile.LedIndices is { } mapping)
        {
            var group = LocalKeyboardProfile.TryInteger(custom, "CustomLightModeGroupIndex", out var selected) &&
                selected >= 0 && selected < groups.GetArrayLength() ? selected : 0;
            var palette = groups[group];
            if (palette.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("原版配置的自定义灯光无效。");
            }
            foreach (var key in Keys)
            {
                var source = LegacyKeyboardLayout.OriginalProfileSlot(key.Slot);
                var led = mapping[key.Slot];
                if (source >= palette.GetArrayLength() || led >= LegacyKeyboardProtocol.KeyCount)
                {
                    continue;
                }
                var rgb = ReadColor(palette[source], "Red", "Green", "Blue", 0);
                colors[led * 3] = (byte)(rgb >> 16);
                colors[led * 3 + 1] = (byte)(rgb >> 8);
                colors[led * 3 + 2] = (byte)rgb;
            }
        }

        if (device.TryGetProperty("AudioLightInfo", out var audio) && audio.ValueKind == JsonValueKind.Object)
        {
            var defaults = AudioLightingOptions.Default;
            var group = LocalKeyboardProfile.TryInteger(audio, "AudioMode", out var mode) && mode is >= 0 and <= 3 ? mode : defaults.Group;
            var rainbow = !LocalKeyboardProfile.TryFlag(audio, "7ColorFlags", out var flag) || flag;
            profile = profile with
            {
                Audio = new(group, ReadColor(audio, "FgColorR", "FgColorG", "FgColorB", defaults.Foreground),
                    ReadColor(audio, "BkColorR", "BkColorG", "BkColorB", defaults.Background), rainbow, defaults.Styles)
            };
        }

        if (device.TryGetProperty("MacroInfo", out var macroInfo) && macroInfo.ValueKind == JsonValueKind.Array && macroInfo.GetArrayLength() > 0)
        {
            var macros = macroInfo.EnumerateArray().Select((item, index) => MacroFile.Read(item, $"宏 {index + 1}")).ToArray();
            profile = profile with { Macros = macros };
        }
        profile.GetSettings();
        return profile;
    }

    public static Task SaveAsync(string path, string name, string? application, LocalKeyboardProfile profile,
        LegacyKeyboardSnapshot? snapshot)
    {
        var today = DateTime.Now.ToString("yyyy_MM_dd_HH_mm_ss_fff", CultureInfo.InvariantCulture);
        var settings = profile.GetSettings();
        var lighting = LegacyLightingSettings.Read(settings);
        var system = LegacySystemSettings.Read(settings);
        var audio = profile.Audio ?? AudioLightingOptions.Default;
        var keyList = Enumerable.Repeat(new ProfileKey(0x200000, 0x200000, 0x200000), OriginalKeySlots).ToArray();
        var colors = Enumerable.Range(0, OriginalColorSlots)
            .Select(index => new ProfileColor(index < OriginalKeySlots ? 255 : 0, 0, 0, 0)).ToArray();
        foreach (var key in Keys)
        {
            var index = LegacyKeyboardLayout.OriginalProfileSlot(key.Slot);
            var defaultCode = snapshot?.FactoryAssignments[key.Slot] ?? profile.KeyAssignments[key.Slot];
            var fn = profile.FnAssignments?[key.Slot] ?? 0;
            keyList[index] = new(profile.KeyAssignments[key.Slot], defaultCode, fn == 0 ? defaultCode : fn);
            if (profile.CustomColors is { } table && profile.LedIndices is { } mapping && mapping[key.Slot] < LegacyKeyboardProtocol.KeyCount)
            {
                var at = mapping[key.Slot] * 3;
                colors[index] = new(255, table[at], table[at + 1], table[at + 2]);
            }
        }
        var lightInfo = new
        {
            SelectItem = profile.RealtimeMode == 0 ? lighting.Mode : profile.RealtimeMode, OldLedmode = lighting.Mode,
            Light = lighting.Brightness, Speed = lighting.Speed, Fx = lighting.RightToLeft ? 1 : 0,
            MultiColor = lighting.Multicolor ? 1 : 0, lighting.Red, lighting.Green, lighting.Blue,
            ZZCCLedMode = lighting.Group, CustomGroup = 0, byVoiceLedmode = 0, byVoiceLedmodeSwith = 0, byVoiceSensitivity = 48
        };
        var output = new
        {
            AppLink = !string.IsNullOrEmpty(application),
            AppName = application is null ? "" : Path.GetFileName(application),
            AppPath = application ?? "",
            profilename = name,
            profileUUID = today,
            SynchroLight = new { LightInfo = (object?)null, deviceinfo = Array.Empty<object>() },
            Device = new[]
            {
                new
                {
                    DeviceBasicInfo = new
                    {
                        VID = 3141, PID = 4103, DeviceNUMInfo = "eevision_A_kb_001_20180108_ak60", DeviceName = "keyboard",
                        DeviceType = "keyboard", DevciesChipmodel = "VS11K09A", SensorModel = 0
                    },
                    KeyList = keyList,
                    LightInfo = lightInfo,
                    LightList = (object?)null,
                    CustomLightMode = new { CustomLightModeGroupIndex = 0, LightColorInfo = new[] { colors } },
                    AudioLightInfo = new Dictionary<string, int>
                    {
                        ["7ColorFlags"] = audio.Rainbow ? 1 : 0, ["AudioMode"] = audio.Group, ["ColorTypeFlags"] = 1,
                        ["BkColorR"] = (byte)(audio.Background >> 16), ["BkColorG"] = (byte)(audio.Background >> 8),
                        ["BkColorB"] = (byte)audio.Background, ["FgColorR"] = (byte)(audio.Foreground >> 16),
                        ["FgColorG"] = (byte)(audio.Foreground >> 8), ["FgColorB"] = (byte)audio.Foreground
                    },
                    SystemStages = new
                    {
                        WFlag = system.SwapWasd ? 1 : 0, WinFlag = system.WindowsLock ? 1 : 0,
                        Key6Flag = system.NKeyRollover ? 255 : 0, PollingRate = system.PollingRateIndex,
                        Repeat = 16, RepeatDelay = 0
                    },
                    MacroInfo = profile.Macros?.Select((macro, index) => MacroFile.CreateDocument(macro, $"{today}_{index}")).ToArray(),
                    FnKeysetFlag = 0,
                    DPIStages = (object?)null
                }
            }
        };
        return LocalJson.WriteAsync(path, output);
    }

    private static uint ReadColor(JsonElement element, string red, string green, string blue, uint fallback)
    {
        return TryChannel(red, out var r) && TryChannel(green, out var g) && TryChannel(blue, out var b)
            ? (uint)(r << 16 | g << 8 | b)
            : fallback;

        bool TryChannel(string name, out int value) =>
            LocalKeyboardProfile.TryInteger(element, name, out value) && value is >= 0 and <= 255;
    }

    private sealed record ProfileKey(uint Assignment, uint DefaultAssignment, uint FnAssignment);
    private sealed record ProfileColor(int Alpha, int Red, int Green, int Blue);
}
