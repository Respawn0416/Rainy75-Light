using System.Windows.Media;
using System.Windows.Threading;
using Rainy75.App.Lighting;

namespace Rainy75.App.UI;

internal sealed class KeyboardLightingPreview(BoardEffectRenderer.KeyCoord[] coords, Action<int, Color> applyColor)
    : BoardEffectRenderer(coords, applyColor), IDisposable
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(33)
    };

    public void Start()
    {
        if (_timer.IsEnabled) return;
        _timer.Tick += OnRender;
        _timer.Start();
    }

    public void Stop()
    {
        _timer.Stop();
        _timer.Tick -= OnRender;
    }

    private void OnRender(object? sender, EventArgs e) => RenderSingleFrame();

    public void Dispose() => Stop();
}
