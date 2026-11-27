using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Rainy75.App.UI;

/// <summary>
/// Fluid, interruptible spring &amp; curve motion primitives modeled after
/// Apple WWDC Fluid Interfaces and Emil Kowalski's design-engineering curves.
/// </summary>
internal static class MotionEngine
{
    // Emil's strong ease-out: cubic-bezier(0.23, 1, 0.32, 1)
    public static KeySpline EaseOutSpline { get; } = CreateFrozenSpline(0.23, 1.0, 0.32, 1.0);

    // Strong ease-in-out for on-screen morphing: cubic-bezier(0.77, 0, 0.175, 1)
    public static KeySpline EaseInOutSpline { get; } = CreateFrozenSpline(0.77, 0.0, 0.175, 1.0);

    private static KeySpline CreateFrozenSpline(double x1, double y1, double x2, double y2)
    {
        var spline = new KeySpline(x1, y1, x2, y2);
        spline.Freeze();
        return spline;
    }

    public static DoubleAnimationUsingKeyFrames CreateEaseOut(double? from, double to, double durationMs)
    {
        var anim = new DoubleAnimationUsingKeyFrames();
        if (from.HasValue)
        {
            anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(from.Value, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        }
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(durationMs)), EaseOutSpline));
        return anim;
    }

    /// <summary>
    /// Directional view entrance (opacity 0 -&gt; 1, translateX offset -&gt; 0).
    /// Always uses strong ease-out and keeps duration under 250ms for crisp product UI.
    /// </summary>
    public static void AnimateViewEnter(FrameworkElement element, double fromOffsetX, double durationMs = 220)
    {
        var transform = EnsureTranslateTransform(element);
        element.BeginAnimation(UIElement.OpacityProperty, CreateEaseOut(0.0, 1.0, durationMs));
        transform.BeginAnimation(TranslateTransform.XProperty, CreateEaseOut(fromOffsetX, 0.0, durationMs));
    }

    /// <summary>
    /// Attaches instant pointer-down scale(0.97) feedback and smooth ease-out release.
    /// Responds on pointer-down (kill latency), never blocks normal click handling.
    /// </summary>
    public static void AttachPressFeedback(FrameworkElement element, double pressedScale = 0.97, double pressY = 0.0)
    {
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        var group = EnsureTransformGroup(element, out var scale, out var translate);

        element.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (!element.IsEnabled) return;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, CreateEaseOut(null, pressedScale, 95));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, CreateEaseOut(null, pressedScale, 95));
            if (Math.Abs(pressY) > 0.01)
            {
                translate.BeginAnimation(TranslateTransform.YProperty, CreateEaseOut(null, pressY, 95));
            }
        };

        void Release()
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, CreateEaseOut(null, 1.0, 160));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, CreateEaseOut(null, 1.0, 160));
            if (Math.Abs(pressY) > 0.01)
            {
                translate.BeginAnimation(TranslateTransform.YProperty, CreateEaseOut(null, 0.0, 160));
            }
        }

        element.PreviewMouseLeftButtonUp += (_, _) => Release();
        element.MouseLeave += (_, _) => Release();
        _ = group;
    }

    /// <summary>
    /// Subtle Sonner-style floating toast enter: scale(0.96) + translateY(12px) + opacity 0 -&gt; resting.
    /// Never animates from scale(0).
    /// </summary>
    public static void AnimateToastIn(FrameworkElement toast)
    {
        toast.RenderTransformOrigin = new Point(0.5, 0.5);
        EnsureTransformGroup(toast, out var scale, out var translate);
        toast.Visibility = Visibility.Visible;
        toast.BeginAnimation(UIElement.OpacityProperty, CreateEaseOut(null, 1.0, 220));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, CreateEaseOut(0.96, 1.0, 240));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, CreateEaseOut(0.96, 1.0, 240));
        translate.BeginAnimation(TranslateTransform.YProperty, CreateEaseOut(12.0, 0.0, 240));
    }

    /// <summary>
    /// Symmetric toast exit: leaves downward the same way it entered, slightly faster than entry.
    /// </summary>
    public static void AnimateToastOut(FrameworkElement toast, Action? onCompleted = null)
    {
        toast.RenderTransformOrigin = new Point(0.5, 0.5);
        EnsureTransformGroup(toast, out var scale, out var translate);
        var fade = CreateEaseOut(null, 0.0, 180);
        fade.Completed += (_, _) =>
        {
            if (toast.Opacity < 0.05)
            {
                toast.Visibility = Visibility.Collapsed;
                onCompleted?.Invoke();
            }
        };
        toast.BeginAnimation(UIElement.OpacityProperty, fade);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, CreateEaseOut(null, 0.96, 180));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, CreateEaseOut(null, 0.96, 180));
        translate.BeginAnimation(TranslateTransform.YProperty, CreateEaseOut(null, 10.0, 180));
    }

    private static TranslateTransform EnsureTranslateTransform(FrameworkElement element)
    {
        if (element.RenderTransform is TranslateTransform existing && !existing.IsFrozen)
        {
            return existing;
        }
        var translate = new TranslateTransform();
        element.RenderTransform = translate;
        return translate;
    }

    private static TransformGroup EnsureTransformGroup(
        FrameworkElement element, out ScaleTransform scale, out TranslateTransform translate)
    {
        if (element.RenderTransform is TransformGroup existing && !existing.IsFrozen &&
            existing.Children.Count >= 2 &&
            existing.Children[0] is ScaleTransform s &&
            existing.Children[1] is TranslateTransform t)
        {
            scale = s;
            translate = t;
            return existing;
        }

        scale = new ScaleTransform(1, 1);
        translate = new TranslateTransform(0, 0);
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(translate);
        element.RenderTransform = group;
        return group;
    }
}

/// <summary>
/// Display-synced, interruptible 1D/2D spring animator parameterized with Apple's
/// damping ratio (1.0 = critically damped, no overshoot) and response time in seconds.
/// Carries velocity seamlessly across mid-flight target changes.
/// </summary>
internal sealed class SpringPairAnimator : IDisposable
{
    private readonly double _dampingRatio;
    private readonly double _response;
    private readonly Action<double, double> _apply;
    private double _x, _vx, _targetX;
    private double _y, _vy, _targetY;
    private bool _running;
    private bool _initialized;
    private long _lastTicks;

    public SpringPairAnimator(Action<double, double> apply, double dampingRatio = 1.0, double response = 0.28)
    {
        _apply = apply;
        _dampingRatio = Math.Max(0.4, dampingRatio);
        _response = Math.Max(0.08, response);
    }

    public void SnapTo(double x, double y)
    {
        _x = _targetX = x;
        _y = _targetY = y;
        _vx = _vy = 0;
        _initialized = true;
        StopLoop();
        _apply(_x, _y);
    }

    public void AnimateTo(double targetX, double targetY)
    {
        if (!_initialized)
        {
            SnapTo(targetX, targetY);
            return;
        }

        _targetX = targetX;
        _targetY = targetY;

        if (!_running)
        {
            _running = true;
            _lastTicks = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnRender;
        }
    }

    private void OnRender(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        var dt = (double)(now - _lastTicks) / Stopwatch.Frequency;
        _lastTicks = now;
        // Clamp dt so tab switching or pauses never cause spring explosion
        dt = Math.Clamp(dt, 0.001, 0.05);

        var omega = 2.0 * Math.PI / _response;
        var stiffness = omega * omega;
        var damping = 2.0 * _dampingRatio * omega;

        // Semi-implicit Euler sub-stepped twice for unconditionally crisp accuracy
        var step = dt * 0.5;
        for (var i = 0; i < 2; i++)
        {
            var ax = stiffness * (_targetX - _x) - damping * _vx;
            _vx += ax * step;
            _x += _vx * step;

            var ay = stiffness * (_targetY - _y) - damping * _vy;
            _vy += ay * step;
            _y += _vy * step;
        }

        var settled =
            Math.Abs(_targetX - _x) < 0.15 && Math.Abs(_vx) < 0.5 &&
            Math.Abs(_targetY - _y) < 0.15 && Math.Abs(_vy) < 0.5;

        if (settled)
        {
            _x = _targetX;
            _y = _targetY;
            _vx = _vy = 0;
            StopLoop();
        }

        _apply(_x, _y);
    }

    private void StopLoop()
    {
        if (_running)
        {
            _running = false;
            CompositionTarget.Rendering -= OnRender;
        }
    }

    public void Dispose() => StopLoop();
}
