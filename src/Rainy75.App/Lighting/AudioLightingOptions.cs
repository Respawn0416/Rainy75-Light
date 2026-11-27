using Rainy75.Core;

namespace Rainy75.App.Lighting;

internal sealed record AudioStyle(int Sampling, int Phase, int Amplitude)
{
    public MeterOptions? Tuning { get; init; }
}

internal sealed record AudioLightingOptions(int Group, uint Foreground, uint Background, bool Rainbow, AudioStyle[] Styles)
{
    public static AudioLightingOptions Default { get; } =
        new(0, 0xffffff, 0, true, [new(5, 5, 0), new(0, 5, 0), new(0, 0, 5), new(5, 0, 5)]);

    public IdleLight Idle { get; init; } = new();
    public MeterOptions? Meter { get; init; }

    public MeterOptions EffectiveMeter()
    {
        var style = Styles[Group];
        if (style.Tuning is { } tuning) return tuning;
        if (Meter is not null) return Meter;
        return new(GainDb: 6 + style.Amplitude * 1.5, GateDb: -50 - style.Sampling * 2,
            ReleaseMs: 75 + style.Phase * 12);
    }

    public bool IsValid() => Idle is { Color: <= 0xffffff, Brightness: >= 0 and <= 100 } && (Meter is null || Meter.IsValid()) && Group is >= 0 and < 4 && Foreground <= 0xffffff && Background <= 0xffffff &&
        Styles is { Length: 4 } && Styles.All(style => style is not null && (style.Tuning is null || style.Tuning.IsValid()) && style.Sampling is >= 0 and <= 5 &&
            style.Phase is >= 0 and <= 5 && style.Amplitude is >= 0 and <= 5);
}
