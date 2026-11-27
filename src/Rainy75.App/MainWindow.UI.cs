using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Rainy75.App.Lighting;
using Rainy75.App.UI;
using Rainy75.Core;

namespace Rainy75.App;

public partial class MainWindow
{
    private static readonly string[] PresetHexColors =
    [
        "#00B4FF", "#FE008A", "#FFFFFF", "#FF9F0A", "#30D158", "#BF5AF2",
        "#FF375F", "#0A84FF", "#FFD60A", "#64D2FF", "#A78BFA", "#5E5CE6"
    ];

    private static readonly Geometry MoonIconGeometry = Geometry.Parse("M 10.5 7.2 A 4.8 4.8 0 1 1 5.8 1.5 A 3.8 3.8 0 0 0 10.5 7.2 Z");
    private static readonly Geometry SunIconGeometry = Geometry.Parse("M 7 3.8 A 3.2 3.2 0 1 0 7 10.2 A 3.2 3.2 0 1 0 7 3.8 M 7 0.8 L 7 2.2 M 7 11.8 L 7 13.2 M 0.8 7 L 2.2 7 M 11.8 7 L 13.2 7 M 2.6 2.6 L 3.6 3.6 M 10.4 10.4 L 11.4 11.4 M 11.4 2.6 L 10.4 3.6 M 3.6 10.4 L 2.6 11.4");

    private static readonly Dictionary<uint, string> CodeToActionLabel = BuildActionLookup();

    private readonly Dictionary<int, Button> _previewButtons = [];
    private readonly Dictionary<int, TextBlock> _keySubLabels = [];
    private readonly Dictionary<int, Ellipse> _keyModDots = [];
    private KeyboardLightingPreview? _lightingPreview;
    private SpringPairAnimator? _navPillSpring;
    private SpringPairAnimator? _layerPillSpring;
    private SpringPairAnimator? _pollingPillSpring;
    private DispatcherTimer? _toastTimer;
    private int _activeNavIndex;
    private string _activeLightingLeaf = "BoardDynamic";
    private bool _syncingLightingUi;
    private bool _syncingCustomColorUi;
    private bool _syncingPollingUi;

    private static Dictionary<uint, string> BuildActionLookup()
    {
        var map = new Dictionary<uint, string>();
        foreach (var cat in KeyAssignmentCatalog.Categories)
        {
            foreach (var action in cat.Actions)
            {
                map.TryAdd(action.Code, action.Label);
            }
        }
        return map;
    }

    private void InitializeModernUi()
    {
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this, ThemeManager.IsDark);
        UpdateThemeIcon();

        _navPillSpring = new SpringPairAnimator((x, w) =>
        {
            NavPillTransform.X = x;
            if (w > 1) NavPillIndicator.Width = w;
        }, dampingRatio: 1.0, response: 0.28);

        _layerPillSpring = new SpringPairAnimator((x, w) =>
        {
            LayerPillTransform.X = x;
            if (w > 1) LayerPillIndicator.Width = w;
        }, dampingRatio: 1.0, response: 0.26);

        _pollingPillSpring = new SpringPairAnimator((x, w) =>
        {
            PollingPillTransform.X = x;
            if (w > 1) PollingPillIndicator.Width = w;
        }, dampingRatio: 1.0, response: 0.26);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            MotionEngine.AnimateToastOut(ToastPill);
        };

        BuildColorSwatches(BoardColorSwatches, hex =>
        {
            ColorBox.Text = hex;
            MulticolorBox.IsChecked = false;
            SyncPreviewFromControls();
        });
        BuildColorSwatches(CustomColorSwatches, hex => CustomColorBox.Text = hex);

        BuildPreviewKeyboard();
        RealtimeLowerModeBox.DropDownOpened += (_, _) =>
        {
            _lightingPreview?.Stop();
            Dispatcher.InvokeAsync(() =>
            {
                if (RealtimeLowerModeBox.IsDropDownOpen) RealtimeLowerModeBox.BringIntoView();
            }, DispatcherPriority.Loaded);
        };
        RealtimeLowerModeBox.DropDownClosed += (_, _) => UpdateLightingPreviewLoopState();
        ViewLighting.ScrollChanged += (_, _) => UpdateLightingPreviewLoopState();
        PreviewKeyboardHost.SizeChanged += (_, _) => UpdateLightingPreviewLoopState();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) StopMacroRecording();
            UpdateLightingPreviewLoopState();
        };
        StateChanged += (_, _) =>
        {
            WindowRootGrid.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
            UpdateLightingPreviewLoopState();
        };

        Loaded += (_, _) =>
        {
            SnapSegmentPill(_navPillSpring, NavSegmentGrid, NavKeys);
            SnapSegmentPill(_layerPillSpring, LayerSegmentGrid, MainLayerRadio);
            SnapSegmentPill(_pollingPillSpring, PollingSegmentGrid, Poll1000);
            SyncPreviewFromControls();
        };

        SizeChanged += (_, _) =>
        {
            SnapActivePills();
        };
    }

    private void SnapActivePills()
    {
        RadioButton navTarget = _activeNavIndex switch
        {
            1 => NavLighting, 2 => NavMacros, 3 => NavSystem, 4 => NavProfiles, _ => NavKeys
        };
        SnapSegmentPill(_navPillSpring, NavSegmentGrid, navTarget);
        SnapSegmentPill(_layerPillSpring, LayerSegmentGrid, InFnLayer ? FnLayerRadio : MainLayerRadio);

        RadioButton pollBtn = PollingRateBox.SelectedIndex switch
        {
            1 => Poll500, 2 => Poll250, 3 => Poll125, _ => Poll1000
        };
        SnapSegmentPill(_pollingPillSpring, PollingSegmentGrid, pollBtn);
    }

    private static void SnapSegmentPill(SpringPairAnimator? spring, FrameworkElement container, FrameworkElement target)
    {
        if (spring is null || !target.IsVisible || target.ActualWidth <= 0) return;
        var pt = target.TranslatePoint(new Point(0, 0), container);
        spring.SnapTo(pt.X, target.ActualWidth);
    }

    private static void AnimateSegmentPill(SpringPairAnimator? spring, FrameworkElement container, FrameworkElement target)
    {
        if (spring is null || !target.IsVisible || target.ActualWidth <= 0) return;
        var pt = target.TranslatePoint(new Point(0, 0), container);
        spring.AnimateTo(pt.X, target.ActualWidth);
    }

    private void OnNavTabChecked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || sender is not RadioButton btn || !int.TryParse(btn.Tag?.ToString(), out var nextIndex))
        {
            return;
        }

        var prevIndex = _activeNavIndex;
        _activeNavIndex = nextIndex;
        AnimateSegmentPill(_navPillSpring, NavSegmentGrid, btn);

        FrameworkElement[] views = [ViewKeys, ViewLighting, ViewMacros, ViewSystem, ViewProfiles];
        for (var i = 0; i < views.Length; i++)
        {
            views[i].Visibility = i == nextIndex ? Visibility.Visible : Visibility.Collapsed;
        }

        if (prevIndex != nextIndex)
        {
            var direction = nextIndex > prevIndex ? 16.0 : -16.0;
            MotionEngine.AnimateViewEnter(views[nextIndex], direction, 220);
        }

        UpdateLightingPreviewLoopState();

        // Ensure segment pills inside newly shown tabs snap cleanly once laid out
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, SnapActivePills);
    }

    private void OnLayerSegmentChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || sender is not RadioButton btn) return;
        AnimateSegmentPill(_layerPillSpring, LayerSegmentGrid, btn);
        var isFn = ReferenceEquals(btn, FnLayerRadio);
        if (FnLayerBox.IsChecked != isFn)
        {
            FnLayerBox.IsChecked = isFn;
        }
    }

    private void OnLightingLeafSelected(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || sender is not RadioButton { Tag: string leaf })
        {
            return;
        }

        var prev = _activeLightingLeaf;
        _activeLightingLeaf = leaf;

        (string Key, FrameworkElement Panel)[] panels =
        [
            ("BoardDynamic", PanelBoardDynamic),
            ("BoardCustom", PanelBoardCustom),
            ("AudioMeter", PanelAudioMeter),
            ("AudioFft", PanelAudioFft),
            ("ScreenSync", PanelScreenSync),
            ("Interactive", PanelInteractive),
            ("Dashboard", PanelDashboard),
            ("Composite", PanelComposite)
        ];

        FrameworkElement? activePanel = null;
        foreach (var (key, panel) in panels)
        {
            var match = key == leaf;
            panel.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match) activePanel = panel;
        }

        var isCustomPaint = leaf == "BoardCustom";
        PreviewKeyboardHost.Visibility = isCustomPaint ? Visibility.Collapsed : Visibility.Visible;
        CustomKeyboardHost.Visibility = isCustomPaint ? Visibility.Visible : Visibility.Collapsed;

        if (activePanel is not null && prev != leaf)
        {
            MotionEngine.AnimateViewEnter(activePanel, 10.0, 180);
        }

        if (leaf == "ScreenSync")
        {
            EnsureScreenPreviewInitialized();
        }

        UpdateLightingPreviewLoopState();
        SaveActiveLightingLeaf(leaf);
    }

    private void SelectLightingLeaf(string leaf)
    {
        RadioButton target = leaf switch
        {
            "BoardCustom" => LeafBoardCustom,
            "AudioMeter" => LeafAudioMeter,
            "AudioFft" => LeafAudioFft,
            "ScreenSync" => LeafScreenSync,
            "Interactive" => LeafInteractive,
            "Dashboard" => LeafDashboard,
            "Composite" => LeafComposite,
            _ => LeafBoardDynamic
        };
        target.IsChecked = true;
    }

    private bool ShouldAnimateLightingPreview()
    {
        // When the realtime engine is running, the hero keyboard mirrors live physical LED frames directly.
        if (_realtime is not null) return false;
        if (!PreviewKeyboardHost.IsVisible || WindowState == WindowState.Minimized ||
            RealtimeLowerModeBox.IsDropDownOpen || PreviewKeyboardHost.ActualHeight <= 0) return false;
        var top = PreviewKeyboardHost.TranslatePoint(new Point(), ViewLighting).Y;
        return top < ViewLighting.ViewportHeight && top + PreviewKeyboardHost.ActualHeight > 0;
    }

    internal void ApplyRealtimeFrameToPreview(byte[] frame, byte[] ledIndices)
    {
        if (_closed || !PreviewKeyboardHost.IsVisible || WindowState == WindowState.Minimized) return;
        foreach (var (slot, _) in _previewButtons)
        {
            if (slot >= ledIndices.Length) continue;
            var led = ledIndices[slot];
            if (led >= LegacyKeyboardProtocol.KeyCount) continue;
            var at = led * 3;
            if (at + 2 >= frame.Length) continue;
            ApplyPreviewKeyColor(slot, Color.FromRgb(frame[at], frame[at + 1], frame[at + 2]));
        }
    }

    private void UpdateLightingPreviewLoopState()
    {
        if (_lightingPreview is null) return;
        if (ShouldAnimateLightingPreview())
        {
            _lightingPreview.Start();
        }
        else
        {
            _lightingPreview.Stop();
        }
    }

    private void BuildPreviewKeyboard()
    {
        var coords = new List<KeyboardLightingPreview.KeyCoord>();
        var rows = LegacyKeyboardLayout.Rows;
        var maxWidth = rows.Max(r => r.Sum(k => k.Width));

        for (var r = 0; r < rows.Count; r++)
        {
            var rowPanel = new StackPanel { Orientation = Orientation.Horizontal };
            double x = 0;
            foreach (var key in rows[r])
            {
                var btn = new Button
                {
                    Content = new TextBlock
                    {
                        Text = key.Label,
                        FontSize = key.Label.Length > 4 ? 10.5 : 11.5,
                        FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    Style = (Style)FindResource("KeycapButtonStyle"),
                    Width = key.Width * 52 - 5,
                    Height = 44,
                    Margin = new Thickness(2.5),
                    ToolTip = $"{key.Label} · 点击触发光效波纹"
                };
                var capturedSlot = key.Slot;
                btn.Click += (_, _) => _lightingPreview?.TriggerKeyPulse(capturedSlot);
                _previewButtons[capturedSlot] = btn;
                rowPanel.Children.Add(btn);

                coords.Add(new(capturedSlot, (x + key.Width / 2.0) / maxWidth, (double)r / Math.Max(1, rows.Count - 1)));
                x += key.Width;
            }
            PreviewKeyboardRows.Children.Add(rowPanel);
        }

        _lightingPreview = new KeyboardLightingPreview(coords.ToArray(), ApplyPreviewKeyColor);
    }

    private void ApplyPreviewKeyColor(int slot, Color rgb)
    {
        if (!_previewButtons.TryGetValue(slot, out var btn)) return;

        var isDark = ThemeManager.IsDark;
        if (rgb.R == 0 && rgb.G == 0 && rgb.B == 0)
        {
            btn.Background = (Brush)FindResource("KeycapBgBrush");
            btn.Foreground = (Brush)FindResource("KeycapTextBrush");
            btn.BorderBrush = (Brush)FindResource("KeycapBorderBrush");
            return;
        }

        if (isDark)
        {
            // Dark studio mode: rich matte keycap tinted by backlight + glowing RGB border & vivid legend
            var capBg = Color.FromRgb(
                (byte)Math.Min(255, 28 + rgb.R * 0.28),
                (byte)Math.Min(255, 33 + rgb.G * 0.28),
                (byte)Math.Min(255, 43 + rgb.B * 0.28));
            var legend = Color.FromRgb(
                (byte)Math.Min(255, 165 + rgb.R * 0.36),
                (byte)Math.Min(255, 170 + rgb.G * 0.36),
                (byte)Math.Min(255, 180 + rgb.B * 0.36));
            btn.Background = new SolidColorBrush(capBg);
            btn.BorderBrush = new SolidColorBrush(Color.FromArgb(220, rgb.R, rgb.G, rgb.B));
            btn.Foreground = new SolidColorBrush(legend);
        }
        else
        {
            // Light mode: crisp pastel tint on white keycap + strong colored rim
            var capBg = Color.FromRgb(
                (byte)(255 - (255 - rgb.R) * 0.24),
                (byte)(255 - (255 - rgb.G) * 0.24),
                (byte)(255 - (255 - rgb.B) * 0.24));
            btn.Background = new SolidColorBrush(capBg);
            btn.BorderBrush = new SolidColorBrush(Color.FromArgb(200, rgb.R, rgb.G, rgb.B));
            btn.Foreground = (Brush)FindResource("KeycapTextBrush");
        }
    }

    private void SyncPreviewFromControls()
    {
        if (!_syncingLightingUi && _audioBoard is not null && TryParseHexColor(ColorBox.Text, out _) &&
            LightingModeBox.SelectedValue is byte && BrightnessBox.SelectedItem is int && SpeedBox.SelectedItem is int &&
            TryGetLighting(out var selected)) UpdateAudioBoard(selected);
        if (_lightingPreview is null) return;
        if (LightingModeBox.SelectedValue is byte mode)
        {
            _lightingPreview.Mode = mode;
        }
        _lightingPreview.Brightness = (byte)Math.Clamp((int)Math.Round(BrightnessSlider.Value), 0, 4);
        _lightingPreview.Speed = (byte)Math.Clamp((int)Math.Round(SpeedSlider.Value), 0, 4);
        _lightingPreview.RightToLeft = RightToLeftBox.IsChecked == true;
        _lightingPreview.Multicolor = MulticolorBox.IsChecked == true;
        _lightingPreview.Group = (byte)Math.Clamp(BoardGroupBox.SelectedIndex, 0, 3);

        if (TryParseHexColor(ColorBox.Text, out var col))
        {
            _lightingPreview.BaseColor = col;
            ColorSwatch.Background = new SolidColorBrush(col);
            _syncingLightingUi = true;
            BoardColorPicker.ColorHex = $"#{col.R:X2}{col.G:X2}{col.B:X2}";
            _syncingLightingUi = false;
        }

        // Sync live BoardConfig & Compositor's Layer 1 Hardware Board panel when user explicitly edits controls
        if (!_suppressBoardConfigSync)
        {
            SyncBoardUiToSharedConfig();
            if (!_syncingLightingUi && !_syncingStudioUi)
            {
                SchedulePreferencesSave();
            }
        }

        if (ShouldAnimateLightingPreview())
        {
            _lightingPreview.RenderSingleFrame();
        }
    }

    private void OnBrightnessSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || _syncingLightingUi) return;
        var val = Math.Clamp((int)Math.Round(e.NewValue), 0, 4);
        BrightnessValueText.Text = $"{val} 档";
        BrightnessBox.SelectedItem = val;
        SyncPreviewFromControls();
    }

    private void OnSpeedSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || _syncingLightingUi) return;
        var val = Math.Clamp((int)Math.Round(e.NewValue), 0, 4);
        SpeedValueText.Text = $"{val} 档";
        SpeedBox.SelectedItem = val;
        SyncPreviewFromControls();
    }

    private void OnPreviewParamChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized && !_syncingLightingUi)
        {
            SyncPreviewFromControls();
        }
    }

    private void OnBoardHueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || _syncingLightingUi) return;
        var color = KeyboardLightingPreview.HsvToRgb(e.NewValue, 0.92, 1.0);
        _syncingLightingUi = true;
        var hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        ColorBox.Text = hex;
        BoardColorPicker.ColorHex = hex;
        ColorSwatch.Background = new SolidColorBrush(color);
        MulticolorBox.IsChecked = false;
        _syncingLightingUi = false;
        SyncPreviewFromControls();
    }

    private void OnBoardPickerColorChanged(object? sender, Color color)
    {
        if (!IsInitialized || _syncingLightingUi) return;
        _syncingLightingUi = true;
        ColorBox.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        ColorSwatch.Background = new SolidColorBrush(color);
        var (h, _, _) = KeyboardLightingPreview.RgbToHsv(color);
        BoardHueSlider.Value = h;
        MulticolorBox.IsChecked = false;
        _syncingLightingUi = false;
        SyncPreviewFromControls();
    }

    private void OnBoardColorTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _syncingLightingUi) return;
        if (TryParseHexColor(ColorBox.Text, out var color))
        {
            _syncingLightingUi = true;
            ColorSwatch.Background = new SolidColorBrush(color);
            BoardColorPicker.ColorHex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
            var (h, _, _) = KeyboardLightingPreview.RgbToHsv(color);
            BoardHueSlider.Value = h;
            _syncingLightingUi = false;
            SyncPreviewFromControls();
        }
    }

    private void OnCustomHueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || _syncingCustomColorUi) return;
        var color = KeyboardLightingPreview.HsvToRgb(e.NewValue, 0.92, 1.0);
        _syncingCustomColorUi = true;
        var hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        CustomColorBox.Text = hex;
        CustomColorPicker.ColorHex = hex;
        _syncingCustomColorUi = false;
        SchedulePreferencesSave();
    }

    private void OnCustomPickerColorChanged(object? sender, Color color)
    {
        if (!IsInitialized || _syncingCustomColorUi) return;
        _syncingCustomColorUi = true;
        CustomColorBox.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        var (h, _, _) = KeyboardLightingPreview.RgbToHsv(color);
        CustomHueSlider.Value = h;
        _syncingCustomColorUi = false;
        SchedulePreferencesSave();
    }

    private void OnCustomColorTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _syncingCustomColorUi) return;
        if (TryParseHexColor(CustomColorBox.Text, out var color))
        {
            _syncingCustomColorUi = true;
            CustomColorPicker.ColorHex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
            var (h, _, _) = KeyboardLightingPreview.RgbToHsv(color);
            CustomHueSlider.Value = h;
            _syncingCustomColorUi = false;
            SchedulePreferencesSave();
        }
    }

    private void BuildColorSwatches(Panel host, Action<string> onPick)
    {
        foreach (var hex in PresetHexColors)
        {
            var col = (Color)ColorConverter.ConvertFromString(hex);
            var btn = new Button
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 0, 7, 6),
                Padding = new Thickness(0),
                MinHeight = 24,
                ToolTip = hex,
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = new SolidColorBrush(col),
                BorderBrush = (Brush)FindResource("BorderStrongBrush"),
                BorderThickness = new Thickness(1)
            };
            btn.Template = CreateSwatchTemplate();
            btn.Click += (_, _) => onPick(hex);
            MotionEngine.AttachPressFeedback(btn, 0.90);
            host.Children.Add(btn);
        }
    }

    private static ControlTemplate CreateSwatchTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var factory = new FrameworkElementFactory(typeof(Border));
        factory.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
        factory.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        factory.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        factory.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        template.VisualTree = factory;
        return template;
    }

    private void OnPollingSegmentChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingPollingUi || sender is not RadioButton btn || !int.TryParse(btn.Tag?.ToString(), out var idx))
        {
            return;
        }
        AnimateSegmentPill(_pollingPillSpring, PollingSegmentGrid, btn);
        PollingRateBox.SelectedIndex = idx;
    }

    private void SyncPollingRateSegment(int index)
    {
        _syncingPollingUi = true;
        RadioButton target = index switch
        {
            1 => Poll500, 2 => Poll250, 3 => Poll125, _ => Poll1000
        };
        target.IsChecked = true;
        _syncingPollingUi = false;
        SnapSegmentPill(_pollingPillSpring, PollingSegmentGrid, target);
    }

    internal void ToggleThemeFromTray() => ToggleTheme(this, new RoutedEventArgs());

    private void ToggleTheme(object sender, RoutedEventArgs e)
    {
        // Ease dark <-> light transition smoothly (Apple WWDC: avoid abrupt brightness jumps)
        ThemeFadeVeil.Background = (Brush)FindResource("ThemeFadeBrush");
        ThemeFadeVeil.Opacity = 0.82;
        ThemeFadeVeil.Visibility = Visibility.Visible;

        ThemeManager.SetTheme(!ThemeManager.IsDark, this);
        UpdateThemeIcon();

        var fade = MotionEngine.CreateEaseOut(0.82, 0.0, 230);
        fade.Completed += (_, _) => ThemeFadeVeil.Visibility = Visibility.Collapsed;
        ThemeFadeVeil.BeginAnimation(OpacityProperty, fade);

        // Refresh keycap visuals for new theme
        RenderKeymap();
        RenderCustomLighting();
        SyncPreviewFromControls();
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void ToggleMaximizeWindow(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindow(object sender, RoutedEventArgs e) => Close();

    private void UpdateThemeIcon()
    {
        ThemeIconPath.Data = ThemeManager.IsDark ? SunIconGeometry : MoonIconGeometry;
        ThemeToggleButton.ToolTip = ThemeManager.IsDark ? "切换为浅色主题" : "切换为深色主题";
    }

    private void UpdateStatusIndicator(DeviceState state)
    {
        var key = state switch
        {
            DeviceState.Connected => "SuccessBrush",
            DeviceState.Disabled => "AccentBrush",
            DeviceState.Faulted => "DangerBrush",
            _ => "TextTertiaryBrush"
        };
        StatusDot.Fill = (Brush)FindResource(key);
    }

    internal void ShowToast(string message, ToastKind kind = ToastKind.Info)
    {
        FeedbackText.Text = message;
        if (string.IsNullOrWhiteSpace(message)) return;

        var inferredKind = kind != ToastKind.Info ? kind : InferToastKind(message);
        var brushKey = inferredKind switch
        {
            ToastKind.Success => "SuccessBrush",
            ToastKind.Warning => "WarningBrush",
            ToastKind.Error => "DangerBrush",
            _ => "AccentBrush"
        };
        ToastDot.Fill = (Brush)FindResource(brushKey);

        _toastTimer?.Stop();
        MotionEngine.AnimateToastIn(ToastPill);
        _toastTimer?.Start();
    }

    private static ToastKind InferToastKind(string text)
    {
        if (text.Contains("失败") || text.Contains("未能") || text.Contains("无法") || text.Contains("未确认") || text.Contains("错误") || text.Contains("无效"))
        {
            return ToastKind.Error;
        }
        if (text.Contains("请先") || text.Contains("请选择") || text.Contains("请输入") || text.Contains("须为") || text.Contains("上限") || text.Contains("已关联其他"))
        {
            return ToastKind.Warning;
        }
        if (text.Contains("一致") || text.Contains("已保存") || text.Contains("已暂存") || text.Contains("已写入") || text.Contains("已读取") || text.Contains("已重新读取") || text.Contains("已建立") || text.Contains("已导入") || text.Contains("已导出") || text.Contains("已切换") || text.Contains("已更新") || text.Contains("已复制") || text.Contains("已删除") || text.Contains("已关联") || text.Contains("运行中"))
        {
            return ToastKind.Success;
        }
        return ToastKind.Info;
    }

    private void CreateOfflinePreviewDraft(object sender, RoutedEventArgs e)
    {
        var keys = new uint[LegacyKeyboardProtocol.KeyCount];
        var leds = new byte[LegacyKeyboardProtocol.KeyCount];
        Array.Fill(leds, byte.MaxValue);
        byte ledIndex = 0;

        foreach (var row in LegacyKeyboardLayout.Rows)
        {
            foreach (var key in row)
            {
                leds[key.Slot] = ledIndex++;
                keys[key.Slot] = DefaultCodeForLabel(key.Label);
            }
        }

        var settings = new byte[LegacyKeyboardProtocol.SettingsLength];
        new LegacyLightingSettings(1, 4, 2, false, true, 0, 180, 255).Write(settings);
        new LegacySystemSettings(false, false, true, 0).Write(settings);

        var colors = new byte[LegacyKeyboardProtocol.ColorTableLength];
        for (var i = 0; i < ledIndex; i++)
        {
            var c = KeyboardLightingPreview.HsvToRgb(i * 4.5, 0.85, 1.0);
            colors[i * 3] = c.R;
            colors[i * 3 + 1] = c.G;
            colors[i * 3 + 2] = c.B;
        }

        _draft = new LocalKeyboardProfile(2, 0x0100, keys, Convert.ToHexString(settings))
        {
            FnAssignments = new uint[LegacyKeyboardProtocol.KeyCount],
            LedIndices = leds,
            CustomColors = colors,
            Macros = [],
            Audio = AudioLightingOptions.Default
        };
        LoadMacros();
        RenderDraft();
        OfflineDemoButton.Visibility = Visibility.Collapsed;
        ShowToast("已进入离线草稿预览模式，可自由体验改键、单键调色与宏编辑。", ToastKind.Success);
    }

    private static uint DefaultCodeForLabel(string label)
    {
        var normalized = label switch
        {
            "Del" => "Delete",
            "PgUp" => "Page Up",
            "PgDn" => "Page Down",
            "Caps" => "Caps Lock",
            "Ctrl" => "左 Ctrl",
            "Shift" => "左 Shift",
            "Alt" => "左 Alt",
            "Win" => "左 Win",
            _ => label
        };
        var found = KeyAssignmentCatalog.Standard.FirstOrDefault(a =>
            string.Equals(a.Label, normalized, StringComparison.OrdinalIgnoreCase));
        return found?.Code ?? 0x200004u;
    }

    private static string DescribeAssignment(uint code, IReadOnlyList<MacroDefinition> macros, bool isFn)
    {
        if (code == 0) return isFn ? "默认" : "";
        if (LegacyMacros.IsBinding(code))
        {
            var idx = LegacyMacros.BindingIndex(code);
            return idx < macros.Count ? $"宏:{macros[idx].Name}" : $"宏 #{idx + 1}";
        }
        if ((code & 0xff0000) == 0x140000) return "火力键";
        if (CodeToActionLabel.TryGetValue(code, out var label)) return label;
        return $"0x{code:X6}";
    }

    private static bool TryParseHexColor(string? text, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var clean = text.Trim().TrimStart('#');
        if (clean.Length != 6 || !uint.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            return false;
        }
        color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }

    private void DisposeModernUi()
    {
        _lightingPreview?.Dispose();
        _navPillSpring?.Dispose();
        _layerPillSpring?.Dispose();
        _pollingPillSpring?.Dispose();
        _toastTimer?.Stop();
    }

    internal enum ToastKind
    {
        Info,
        Success,
        Warning,
        Error
    }
}
