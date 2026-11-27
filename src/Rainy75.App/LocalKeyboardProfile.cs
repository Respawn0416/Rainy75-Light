using System.IO;
using System.Text.Json;
using Rainy75.App.Lighting;
using Rainy75.Core;

namespace Rainy75.App;

internal sealed record LocalKeyboardProfile(int Schema, ushort UsbRevision, uint[] KeyAssignments, string SettingsHex)
{
    public uint[]? FnAssignments { get; init; }
    public byte[]? LedIndices { get; init; }
    public byte[]? CustomColors { get; init; }
    public MacroDefinition[]? Macros { get; init; }
    public AudioLightingOptions? Audio { get; init; }
    public ScreenOptions? Screen { get; init; }
    public byte RealtimeMode { get; init; }

    public ScreenOptions EffectiveScreen() => Screen ??
        (Schema < 3 && RealtimeMode == 30 ? new(Spatial: false, Saturation: 100, TransitionMs: 0) : new());

    public byte[] GetSettings()
    {
        if (Schema is < 1 or > 3 || UsbRevision == 0 || RealtimeMode is not (0 or 29 or 30 or 31 or 32 or 33 or 34) ||
            KeyAssignments is not { Length: LegacyKeyboardProtocol.KeyCount } ||
            KeyAssignments.Any(code => code > 0xffffff) ||
            FnAssignments is { } fn && (fn.Length != LegacyKeyboardProtocol.KeyCount || fn.Any(code => code > 0xffffff)) ||
            LedIndices is { } leds && (leds.Length != LegacyKeyboardProtocol.KeyCount ||
                leds.Any(index => index >= LegacyKeyboardProtocol.KeyCount && index != byte.MaxValue)) ||
            CustomColors is { Length: not LegacyKeyboardProtocol.ColorTableLength } ||
            Macros is { } macros && (macros.Length > byte.MaxValue || macros.Any(macro => macro is null ||
                string.IsNullOrWhiteSpace(macro.Name) || macro.Steps is null ||
                macro.Steps.Any(step => step is null || step.Type > 0x7f))) ||
            Screen is { } screen && !screen.IsValid() ||
            Audio is { } audio && !audio.IsValid() ||
            SettingsHex is not { Length: LegacyKeyboardProtocol.SettingsLength * 2 })
        {
            throw new InvalidDataException("文件不是有效的 Rainy75 本地配置。");
        }
        return Convert.FromHexString(SettingsHex);
    }

    public static LocalKeyboardProfile FromSnapshot(LegacyKeyboardSnapshot snapshot) =>
        new(3, snapshot.UsbRevision, (uint[])snapshot.KeyAssignments.Clone(), SnapshotSettings(snapshot.Settings))
        {
            FnAssignments = (uint[])snapshot.FnAssignments.Clone(),
            LedIndices = (byte[])snapshot.LedIndices.Clone(),
            CustomColors = (byte[])snapshot.CustomColors.Clone(),
            Macros = LegacyMacros.Decode(snapshot.MacroData, snapshot.MacroCapacity)
                .Select((steps, index) => new MacroDefinition($"板载宏 {index + 1}", steps)).ToArray()
        };

    private static string SnapshotSettings(byte[] settings)
    {
        var initial = (byte[])settings.Clone();
        if (initial[1] is < 1 or > 20)
        {
            initial[1] = 6;
        }
        return Convert.ToHexString(initial);
    }

    public static async Task<(LocalKeyboardProfile Profile, bool IsOriginal)> ReadAsync(
        string path, LegacyKeyboardSnapshot? snapshot)
    {
        await using var stream = File.OpenRead(path);
        using var document = await JsonDocument.ParseAsync(stream);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Device", out var devices))
        {
            return (ImportOriginal(devices, snapshot), true);
        }

        var profile = root.Deserialize<LocalKeyboardProfile>() ?? throw new InvalidDataException("配置文件为空。");
        profile.GetSettings();
        return (profile, false);
    }

    private static LocalKeyboardProfile ImportOriginal(JsonElement devices, LegacyKeyboardSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            throw new InvalidDataException("请先读取 Rainy75，以保留旧文件未包含的设备配置。");
        }
        if (devices.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("原版配置中的设备列表无效。");
        }

        foreach (var device in devices.EnumerateArray())
        {
            if (device.ValueKind != JsonValueKind.Object ||
                !device.TryGetProperty("DeviceBasicInfo", out var info) || info.ValueKind != JsonValueKind.Object ||
                !IsOriginalKeyboard(info))
            {
                continue;
            }

            var profile = FromSnapshot(snapshot);
            if (!device.TryGetProperty("KeyList", out var keys) || keys.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("原版配置缺少有效的按键列表。");
            }

            foreach (var key in LegacyKeyboardLayout.Rows.SelectMany(row => row))
            {
                var source = LegacyKeyboardLayout.OriginalProfileSlot(key.Slot);
                if (source >= keys.GetArrayLength() || !TryInteger(keys[source], "Assignment", out var value) ||
                    value is < 0 or > 0xffffff)
                {
                    throw new InvalidDataException($"原版配置中 {key.Label} 的分配无效。");
                }
                profile.KeyAssignments[key.Slot] = (uint)value;
                if (TryInteger(keys[source], "FnAssignment", out var fn) && fn is >= 0 and <= 0xffffff)
                {
                    // For untouched keys the profile stores the primary default again. The
                    // board represents the corresponding Fn assignment as a transparent slot.
                    var hasDefault = TryInteger(keys[source], "DefaultAssignment", out var defaultCode);
                    profile.FnAssignments![key.Slot] = hasDefault && fn == defaultCode ? 0u : (uint)fn;
                }
            }

            var settings = profile.GetSettings();
            byte realtimeMode = 0;
            if (device.TryGetProperty("LightInfo", out var light))
            {
                if (TryInteger(light, "SelectItem", out var mode))
                {
                    if (mode is >= 1 and <= 20)
                    {
                        settings[1] = (byte)mode;
                    }
                    else if (mode is 29 or 30)
                    {
                        realtimeMode = (byte)mode;
                        if (TryInteger(light, "OldLedmode", out var previous) && previous is >= 1 and <= 20)
                        {
                            settings[1] = (byte)previous;
                        }
                    }
                }
                foreach (var (name, offset) in new[] { ("Red", 6), ("Green", 7), ("Blue", 8) })
                {
                    if (TryInteger(light, name, out var color) && color is >= 0 and <= 255)
                    {
                        settings[offset] = (byte)color;
                    }
                }
                if (TryInteger(light, "Light", out var brightness) && brightness is >= 0 and <= 4)
                {
                    settings[2] = (byte)brightness;
                }
                if (TryFlag(light, "Fx", out var direction))
                {
                    settings[4] = direction ? (byte)1 : (byte)0;
                }
                if (TryFlag(light, "MultiColor", out var multicolor))
                {
                    settings[5] = multicolor ? (byte)1 : (byte)0;
                }
                if (TryInteger(light, "Speed", out var speed) && speed is >= 0 and <= 4)
                {
                    settings[3] = (byte)(4 - speed);
                }
                if (TryInteger(light, "ZZCCLedMode", out var group) && group is >= 0 and <= 3)
                {
                    settings[18] = (byte)group;
                }
            }
            if (device.TryGetProperty("SystemStages", out var system))
            {
                foreach (var (name, offset) in new[] { ("WFlag", 19), ("WinFlag", 21) })
                {
                    if (TryFlag(system, name, out var value))
                    {
                        settings[offset] = value ? (byte)1 : (byte)0;
                    }
                }
                if (TryInteger(system, "PollingRate", out var polling) && polling is >= 0 and <= 3)
                {
                    settings[22] = (byte)polling;
                }
                if (TryInteger(system, "Key6Flag", out var rollover) && rollover is 0 or 1 or 255)
                {
                    settings[20] = (byte)rollover;
                }
            }

            return OriginalProfileFormat.ReadModules(device,
                profile with { SettingsHex = Convert.ToHexString(settings), RealtimeMode = realtimeMode,
                    Screen = realtimeMode == 30 ? new(Spatial: false, Saturation: 100, TransitionMs: 0) : null });
        }

        throw new InvalidDataException("原版配置未包含匹配的 Rainy75 设备。");
    }

    private static bool IsOriginalKeyboard(JsonElement info)
    {
        if (!TryInteger(info, "VID", out var vid) || !TryInteger(info, "PID", out var pid))
        {
            return false;
        }
        if (vid == 0x320f && pid is 0x5055 or 0x5088)
        {
            return true;
        }
        return vid == 3141 && pid == 4103 &&
            info.TryGetProperty("DeviceType", out var deviceType) && deviceType.ValueKind == JsonValueKind.String &&
            deviceType.GetString() == "keyboard" &&
            info.TryGetProperty("DeviceNUMInfo", out var product) && product.ValueKind == JsonValueKind.String &&
            product.GetString() == "eevision_A_kb_001_20180108_ak60";
    }

    internal static bool TryInteger(JsonElement item, string name, out int value)
    {
        value = 0;
        return item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var field) &&
            field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out value);
    }

    internal static bool TryFlag(JsonElement item, string name, out bool enabled)
    {
        enabled = false;
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var value))
        {
            return false;
        }
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            enabled = value.GetBoolean();
            return true;
        }
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number is 0 or 1 or 255)
        {
            enabled = number != 0;
            return true;
        }
        return false;
    }

    public async Task SaveAsync(string path)
    {
        GetSettings();
        await LocalJson.WriteAsync(path, Copy());
    }

    public LocalKeyboardProfile Copy() => this with
    {
        KeyAssignments = (uint[])KeyAssignments.Clone(),
        FnAssignments = FnAssignments is null ? null : (uint[])FnAssignments.Clone(),
        CustomColors = CustomColors is null ? null : (byte[])CustomColors.Clone(),
        LedIndices = LedIndices is null ? null : (byte[])LedIndices.Clone(),
        Macros = Macros?.Select(macro => macro with { Steps = (LegacyMacroStep[])macro.Steps.Clone() }).ToArray(),
        Audio = Audio is null ? null : Audio with { Styles = (AudioStyle[])Audio.Styles.Clone() }
    };
}
