using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Rainy75.App.UI;

/// <summary>
/// Visual HSV spectrum + hue slider + quick swatches color picker button.
/// Replaces raw hex-only text inputs while still offering an optional compact hex box inside the popup.
/// </summary>
public sealed class ColorPickerButton : UserControl
{
    public static readonly DependencyProperty ColorHexProperty = DependencyProperty.Register(
        nameof(ColorHex), typeof(string), typeof(ColorPickerButton),
        new FrameworkPropertyMetadata("#00B4FF", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnColorHexChanged));

    public static readonly DependencyProperty CompactProperty = DependencyProperty.Register(
        nameof(Compact), typeof(bool), typeof(ColorPickerButton),
        new PropertyMetadata(false, OnCompactChanged));

    private static readonly string[] QuickSwatches =
    [
        "#00B4FF", "#00E5FF", "#30D158", "#FFD60A",
        "#FF9F0A", "#FF375F", "#FE008A", "#BF5AF2",
        "#5E5CE6", "#FFFFFF", "#FF5252", "#102238"
    ];

    private const int SpecWidth = 216;
    private const int SpecHeight = 144;
    private const int HueWidth = 216;
    private const int HueHeight = 14;

    private readonly Border _triggerBorder;
    private readonly Border _swatchChip;
    private readonly TextBlock _hexLabel;
    private readonly Popup _popup;
    private readonly Image _spectrumImage;
    private readonly Canvas _spectrumCanvas;
    private readonly Ellipse _specCursor;
    private readonly Image _hueImage;
    private readonly Canvas _hueCanvas;
    private readonly Border _hueThumb;
    private readonly Border _popupPreview;
    private readonly TextBox _popupHexBox;

    private double _hue = 198;
    private double _sat = 1.0;
    private double _val = 1.0;
    private bool _internalSync;
    private bool _draggingSpec;
    private bool _draggingHue;

    public event EventHandler<Color>? ColorChanged;

    public string ColorHex
    {
        get => (string)GetValue(ColorHexProperty);
        set => SetValue(ColorHexProperty, value);
    }

    public bool Compact
    {
        get => (bool)GetValue(CompactProperty);
        set => SetValue(CompactProperty, value);
    }

    public Color SelectedColor => Lighting.BoardEffectRenderer.HsvToRgb(_hue, _sat, _val);

    public uint SelectedRgb => (uint)(SelectedColor.R << 16 | SelectedColor.G << 8 | SelectedColor.B);

    public ColorPickerButton()
    {
        MinHeight = 32;
        Cursor = Cursors.Hand;

        _swatchChip = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromRgb(0x00, 0xB4, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center
        };
        _swatchChip.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");

        _hexLabel = new TextBlock
        {
            Text = "#00B4FF",
            FontFamily = new FontFamily("Consolas, Segoe UI"),
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(7, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        _hexLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var contentStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        contentStack.Children.Add(_swatchChip);
        contentStack.Children.Add(_hexLabel);

        _triggerBorder = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(6, 5, 8, 5),
            BorderThickness = new Thickness(1),
            Child = contentStack
        };
        _triggerBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceSubtleBrush");
        _triggerBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
        _triggerBorder.MouseEnter += (_, _) => _triggerBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceHoverBrush");
        _triggerBorder.MouseLeave += (_, _) => _triggerBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceSubtleBrush");
        _triggerBorder.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (_popup is not null)
                _popup.IsOpen = !_popup.IsOpen;
        };

        Content = _triggerBorder;

        // Build Popup Visual Tree
        _spectrumImage = new Image { Width = SpecWidth, Height = SpecHeight, Stretch = Stretch.Fill, IsHitTestVisible = false };
        _specCursor = new Ellipse
        {
            Width = 12,
            Height = 12,
            Stroke = Brushes.White,
            StrokeThickness = 2,
            Fill = Brushes.Transparent,
            IsHitTestVisible = false
        };
        _spectrumCanvas = new Canvas { Width = SpecWidth, Height = SpecHeight, Cursor = Cursors.Cross, ClipToBounds = true };
        _spectrumCanvas.Children.Add(_spectrumImage);
        _spectrumCanvas.Children.Add(_specCursor);
        _spectrumCanvas.MouseLeftButtonDown += OnSpectrumDown;
        _spectrumCanvas.MouseMove += OnSpectrumMove;
        _spectrumCanvas.MouseLeftButtonUp += OnSpectrumUp;

        var specFrame = new Border
        {
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 10),
            Child = _spectrumCanvas
        };
        specFrame.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

        _hueImage = new Image { Width = HueWidth, Height = HueHeight, Stretch = Stretch.Fill, IsHitTestVisible = false, Source = BuildHueStrip() };
        _hueThumb = new Border
        {
            Width = 8,
            Height = HueHeight + 2,
            CornerRadius = new CornerRadius(4),
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xAA, 0x00, 0x00, 0x00)),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false
        };
        _hueCanvas = new Canvas { Width = HueWidth, Height = HueHeight, Cursor = Cursors.Hand };
        _hueCanvas.Children.Add(_hueImage);
        _hueCanvas.Children.Add(_hueThumb);
        _hueCanvas.MouseLeftButtonDown += OnHueDown;
        _hueCanvas.MouseMove += OnHueMove;
        _hueCanvas.MouseLeftButtonUp += OnHueUp;

        var hueFrame = new Border
        {
            CornerRadius = new CornerRadius(7),
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 0, 10),
            Child = _hueCanvas
        };

        var swatchGrid = new UniformGrid { Columns = 6, Margin = new Thickness(0, 0, 0, 10) };
        foreach (var hex in QuickSwatches)
        {
            var col = (Color)ColorConverter.ConvertFromString(hex);
            var chip = new Border
            {
                Width = 24,
                Height = 20,
                Margin = new Thickness(2),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(col),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = hex
            };
            chip.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
            var captured = col;
            chip.MouseLeftButtonUp += (_, _) => ApplyColor(captured, updateHue: true, notify: true);
            swatchGrid.Children.Add(chip);
        }

        _popupPreview = new Border
        {
            Width = 30,
            Height = 28,
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 8, 0)
        };
        _popupPreview.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");

        _popupHexBox = new TextBox
        {
            Width = 104,
            MinHeight = 28,
            Padding = new Thickness(8, 3, 8, 3),
            MaxLength = 7,
            FontFamily = new FontFamily("Consolas, Segoe UI"),
            FontSize = 12,
            Text = "#00B4FF"
        };
        _popupHexBox.TextChanged += OnPopupHexEdited;

        var doneBtn = new Button
        {
            Content = "确定",
            Padding = new Thickness(12, 4, 12, 4),
            MinHeight = 28,
            FontSize = 12
        };
        doneBtn.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        doneBtn.Click += (_, _) =>
        {
            if (_popup is not null)
                _popup.IsOpen = false;
        };

        var footerDock = new DockPanel();
        DockPanel.SetDock(doneBtn, Dock.Right);
        footerDock.Children.Add(doneBtn);
        var prevRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        prevRow.Children.Add(_popupPreview);
        prevRow.Children.Add(_popupHexBox);
        footerDock.Children.Add(prevRow);

        var popupStack = new StackPanel { Width = SpecWidth };
        popupStack.Children.Add(specFrame);
        popupStack.Children.Add(hueFrame);
        popupStack.Children.Add(swatchGrid);
        popupStack.Children.Add(footerDock);

        var popupCard = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12),
            Child = popupStack
        };
        popupCard.SetResourceReference(Border.BackgroundProperty, "SurfaceElevatedBrush");
        popupCard.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
        popupCard.SetResourceReference(EffectProperty, "CardShadowEffect");

        _popup = new Popup
        {
            PlacementTarget = _triggerBorder,
            Placement = PlacementMode.Bottom,
            VerticalOffset = 6,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            Child = popupCard
        };

        ApplyColor(Color.FromRgb(0x00, 0xB4, 0xFF), updateHue: true, notify: false);
    }

    public void SetRgb(uint rgb, bool notify = false)
    {
        var c = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        ApplyColor(c, updateHue: true, notify: notify);
    }

    private static void OnCompactChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ColorPickerButton ctrl)
        {
            var compact = (bool)e.NewValue;
            ctrl._hexLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            ctrl._triggerBorder.Padding = compact ? new Thickness(5) : new Thickness(6, 5, 8, 5);
        }
    }

    private static void OnColorHexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ColorPickerButton ctrl && !ctrl._internalSync && e.NewValue is string hex &&
            TryParseHex(hex, out var col))
        {
            ctrl.ApplyColor(col, updateHue: true, notify: false);
        }
    }

    private void OnPopupHexEdited(object sender, TextChangedEventArgs e)
    {
        if (_internalSync) return;
        if (TryParseHex(_popupHexBox.Text, out var col))
        {
            ApplyColor(col, updateHue: true, notify: true);
        }
    }

    private void OnSpectrumDown(object sender, MouseButtonEventArgs e)
    {
        _draggingSpec = true;
        _spectrumCanvas.CaptureMouse();
        UpdateSpectrumFromPoint(e.GetPosition(_spectrumCanvas));
    }

    private void OnSpectrumMove(object sender, MouseEventArgs e)
    {
        if (_draggingSpec) UpdateSpectrumFromPoint(e.GetPosition(_spectrumCanvas));
    }

    private void OnSpectrumUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingSpec) return;
        _draggingSpec = false;
        _spectrumCanvas.ReleaseMouseCapture();
        UpdateSpectrumFromPoint(e.GetPosition(_spectrumCanvas));
    }

    private void UpdateSpectrumFromPoint(Point pt)
    {
        _sat = Math.Clamp(pt.X / SpecWidth, 0.0, 1.0);
        _val = Math.Clamp(1.0 - pt.Y / SpecHeight, 0.0, 1.0);
        ApplyColor(SelectedColor, updateHue: false, notify: true);
    }

    private void OnHueDown(object sender, MouseButtonEventArgs e)
    {
        _draggingHue = true;
        _hueCanvas.CaptureMouse();
        UpdateHueFromPoint(e.GetPosition(_hueCanvas));
    }

    private void OnHueMove(object sender, MouseEventArgs e)
    {
        if (_draggingHue) UpdateHueFromPoint(e.GetPosition(_hueCanvas));
    }

    private void OnHueUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingHue) return;
        _draggingHue = false;
        _hueCanvas.ReleaseMouseCapture();
        UpdateHueFromPoint(e.GetPosition(_hueCanvas));
    }

    private void UpdateHueFromPoint(Point pt)
    {
        _hue = Math.Clamp(pt.X / HueWidth, 0.0, 1.0) * 359.5;
        ApplyColor(SelectedColor, updateHue: false, notify: true);
    }

    private void ApplyColor(Color color, bool updateHue, bool notify)
    {
        if (updateHue)
        {
            var (h, s, v) = Lighting.BoardEffectRenderer.RgbToHsv(color);
            if (s > 0.02) _hue = h;
            _sat = s;
            _val = v;
        }

        _internalSync = true;
        var hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        ColorHex = hex;
        _hexLabel.Text = hex;
        if (_popupHexBox.Text != hex) _popupHexBox.Text = hex;

        var brush = new SolidColorBrush(color);
        _swatchChip.Background = brush;
        _popupPreview.Background = brush;

        _spectrumImage.Source = BuildSpectrumBitmap(_hue);
        Canvas.SetLeft(_specCursor, Math.Clamp(_sat * SpecWidth, 0, SpecWidth) - 6);
        Canvas.SetTop(_specCursor, Math.Clamp((1.0 - _val) * SpecHeight, 0, SpecHeight) - 6);
        Canvas.SetLeft(_hueThumb, Math.Clamp(_hue / 360.0 * HueWidth, 0, HueWidth - 8));
        _internalSync = false;

        if (notify)
        {
            ColorChanged?.Invoke(this, color);
        }
    }

    private static BitmapSource BuildSpectrumBitmap(double hue)
    {
        const int w = 72;
        const int h = 48;
        var pixels = new byte[w * h * 4];
        var pure = Lighting.BoardEffectRenderer.HsvToRgb(hue, 1.0, 1.0);

        for (var y = 0; y < h; y++)
        {
            var v = 1.0 - (double)y / (h - 1);
            for (var x = 0; x < w; x++)
            {
                var s = (double)x / (w - 1);
                var r = (byte)Math.Clamp(Math.Round((255 + (pure.R - 255) * s) * v), 0, 255);
                var g = (byte)Math.Clamp(Math.Round((255 + (pure.G - 255) * s) * v), 0, 255);
                var b = (byte)Math.Clamp(Math.Round((255 + (pure.B - 255) * s) * v), 0, 255);
                var at = (y * w + x) * 4;
                pixels[at] = b;
                pixels[at + 1] = g;
                pixels[at + 2] = r;
                pixels[at + 3] = 255;
            }
        }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        bmp.Freeze();
        return bmp;
    }

    private static BitmapSource BuildHueStrip()
    {
        const int w = 180;
        const int h = 2;
        var pixels = new byte[w * h * 4];
        for (var x = 0; x < w; x++)
        {
            var c = Lighting.BoardEffectRenderer.HsvToRgb((double)x / (w - 1) * 360.0, 1.0, 1.0);
            for (var y = 0; y < h; y++)
            {
                var at = (y * w + x) * 4;
                pixels[at] = c.B;
                pixels[at + 1] = c.G;
                pixels[at + 2] = c.R;
                pixels[at + 3] = 255;
            }
        }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        bmp.Freeze();
        return bmp;
    }

    private static bool TryParseHex(string? text, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var clean = text.Trim().TrimStart('#');
        if (clean.Length != 6 || !uint.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return false;
        color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }
}
