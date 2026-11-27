using Rainy75.Core;

namespace Rainy75.App.Lighting;

internal sealed class AudioColorSource(LedPoint[] points, AudioBoardControls controls) : IRealtimeColorSource
{
    private readonly AudioBoardLighting _lighting = new(points, controls);
    private readonly WaveLoopback _audio = new(controls.AudioDeviceId);

    public FrameRange Fill(byte[] frame, double elapsedMs)
    {
        var power = _audio.ReadPower();
        return _lighting.Paint(frame, power.Rms, power.Peak, elapsedMs, power.HasSamples);
    }

    public void Dispose() => _audio.Dispose();
}
