using System.Globalization;
using System.IO;
using System.Text.Json;
using Rainy75.Core;

namespace Rainy75.App;

internal sealed record MacroDefinition(string Name, LegacyMacroStep[] Steps);

internal static class MacroFile
{
    public static async Task<MacroDefinition> OpenAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        using var document = await JsonDocument.ParseAsync(stream);
        return Read(document.RootElement, Path.GetFileNameWithoutExtension(path));
    }

    public static MacroDefinition Read(JsonElement document, string fallbackName)
    {
        if (document.ValueKind != JsonValueKind.Object || !document.TryGetProperty("Events", out var events) ||
            events.ValueKind != JsonValueKind.Array || events.GetArrayLength() > LegacyMacros.MaximumLength / 4)
        {
            throw new InvalidDataException("原版宏缺少有效的 Events 列表。");
        }
        var steps = new List<LegacyMacroStep>(events.GetArrayLength());
        foreach (var step in events.EnumerateArray())
        {
            if (step.ValueKind != JsonValueKind.Object || !step.TryGetProperty("Action", out var action) ||
                action.ValueKind != JsonValueKind.String || action.GetString() is not ("up" or "down") ||
                !step.TryGetProperty("Button", out var button) || button.ValueKind != JsonValueKind.Number ||
                !button.TryGetUInt32(out var code) || code > 0xffffff ||
                !step.TryGetProperty("Type", out var type) || type.ValueKind != JsonValueKind.Number ||
                !type.TryGetByte(out var kind) || kind > 0x7f ||
                !step.TryGetProperty("Delay", out var delay) ||
                !ushort.TryParse(delay.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var interval))
            {
                throw new InvalidDataException($"第 {steps.Count + 1} 个宏动作无效。");
            }
            steps.Add(new(interval, kind, (byte)code, action.GetString() == "down"));
        }

        var name = document.TryGetProperty("MacroName", out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString() : null;
        return new(string.IsNullOrWhiteSpace(name) ? fallbackName : name, steps.ToArray());
    }

    public static Task SaveAsync(MacroDefinition macro, string path) => LocalJson.WriteAsync(path, CreateDocument(
        macro, DateTime.Now.ToString("yyyy_MM_dd_HH_mm_ss_fff", CultureInfo.InvariantCulture)));

    internal static object CreateDocument(MacroDefinition macro, string id) =>
        new
        {
            Events = macro.Steps.Select(step => new
            {
                Action = step.Down ? "down" : "up",
                Button = step.Button,
                Delay = step.Delay.ToString(CultureInfo.InvariantCulture),
                Type = step.Type
            }),
            Guid = id,
            MacroName = macro.Name,
            Version = 64
        };
}
