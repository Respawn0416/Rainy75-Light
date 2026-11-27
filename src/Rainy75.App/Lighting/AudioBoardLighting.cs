using System.Windows.Media;
using Rainy75.Core;

namespace Rainy75.App.Lighting;

internal readonly record struct FrameRange(int Offset, int Length)
{
    public static FrameRange Full => new(0, LegacyKeyboardProtocol.ColorTableLength);
}

// A new selection is published atomically. Its palette is a private copy of the editable draft.
internal sealed record BoardSelection(LegacyLightingSettings Lighting, byte[] Colors);

internal sealed class AudioBoardControls(BoardSelection board, MeterOptions meter)
{
    public volatile IdleLight Idle = new();
    public volatile BoardSelection Board = board;
    public volatile MeterOptions Meter = meter;
    public volatile MeterPalette Palette = MeterPalette.Classic;
    public volatile CustomGradientSpec CustomGradient = new();
    public volatile string? AudioDeviceId;
    public static bool SupportsLowerMode(byte mode) => mode is 1 or 5 or 6 or 12 or 19 or 20;
}

internal sealed class AudioBoardLighting
{
    private readonly AudioBoardControls _controls;
    private readonly byte[] _top;
    private readonly FrameRange _topRange;
    private readonly BoardEffectRenderer _board;
    private readonly AudioMeter _meter = new();
    private BoardSelection? _previous;
    private byte[] _frame = [];

    public AudioBoardLighting(LedPoint[] points, AudioBoardControls controls)
    {
        _controls = controls;
        _top = points.Where(p => p.Y == 0).OrderBy(p => p.X).Select(p => p.Index).ToArray();
        if (_top.Length == 0) throw new InvalidOperationException("设备缺少顶排 LED 映射。");
        var start = _top.Min();
        _topRange = _top.Max() - start + 1 == _top.Length ? new(start * 3, _top.Length * 3) : FrameRange.Full;
        var indices = points.ToDictionary(p => p.Slot, p => p.Index);
        var coords = points.Select(p => new BoardEffectRenderer.KeyCoord(p.Slot, p.X, p.Y)).ToArray();
        _board = new(coords, (slot, color) =>
        {
            var at = indices[slot] * 3;
            _frame[at] = color.R;
            _frame[at + 1] = color.G;
            _frame[at + 2] = color.B;
        });
    }

    public FrameRange Paint(byte[] frame, double rms, double peak, double elapsedMs, bool hasSamples = true)
    {
        var selection = _controls.Board;
        var light = selection.Lighting;
        var changed = !ReferenceEquals(selection, _previous) || !ReferenceEquals(frame, _frame);
        _frame = frame;
        var mode = AudioBoardControls.SupportsLowerMode(light.Mode) ? light.Mode : (byte)12;
        bool dynamic = mode is 1 or 5 or 12 && light.Brightness > 0;
        if (changed || dynamic)
        {
            _board.Mode = mode;
            _board.Brightness = light.Brightness;
            _board.Speed = light.Speed;
            _board.RightToLeft = light.RightToLeft;
            _board.Multicolor = light.Multicolor;
            _board.BaseColor = Color.FromRgb(light.Red, light.Green, light.Blue);
            _board.Group = light.Group;
            if (light.Mode == 19)
            {
                for (int i = 0; i < frame.Length; i++)
                    frame[i] = (byte)(selection.Colors[i] * light.Brightness / 4);
            }
            else
            {
                if (changed) Array.Clear(frame);
                _board.RenderSingleFrame();
            }
            _previous = selection;
        }
        var meter = _controls.Meter;
        _meter.Update(rms, peak, meter, elapsedMs, hasSamples);
        var palette = _controls.Palette;
        if (palette == MeterPalette.Classic)
        {
            _meter.Paint(frame, _top, meter, _controls.Idle);
        }
        else
        {
            PaintTopBarWithPalette(frame, _top, meter, _controls.Idle, palette);
        }
        return changed || dynamic ? FrameRange.Full : _topRange;
    }

    private void PaintTopBarWithPalette(byte[] frame, ReadOnlySpan<byte> physicalOrder,
        MeterOptions options, IdleLight? idle, MeterPalette palette)
    {
        var length = _meter.Level * physicalOrder.Length;
        var peakPosition = _meter.Peak * physicalOrder.Length - 1;
        var idleColor = idle?.Color ?? 0;
        var idleR = (idleColor >> 16) & 255;
        var idleG = (idleColor >> 8) & 255;
        var idleB = idleColor & 255;
        var glow = (idle?.Brightness ?? 0) / 100.0;
        var dim = options.Brightness / 100.0;

        for (var i = 0; i < physicalOrder.Length; i++)
        {
            var lit = Math.Clamp(length - i, 0.0, 1.0);
            if (options.PeakHoldMs > 0 && peakPosition >= 0)
            {
                lit = Math.Max(lit, 0.65 * Math.Max(0.0, 1.0 - Math.Abs(i - peakPosition)));
            }
            var x = (double)i / Math.Max(1, physicalOrder.Length - 1);
            var (r, g, b) = PaletteSampler.Sample(palette, x, _controls.CustomGradient);
            var at = physicalOrder[i] * 3;
            var bg = glow * (1.0 - lit);
            frame[at] = (byte)Math.Clamp(Math.Round(r * lit * dim + idleR * bg), 0, 255);
            frame[at + 1] = (byte)Math.Clamp(Math.Round(g * lit * dim + idleG * bg), 0, 255);
            frame[at + 2] = (byte)Math.Clamp(Math.Round(b * lit * dim + idleB * bg), 0, 255);
        }
    }
}
