using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using Rainy75.App.Hid;
using Rainy75.Core;

namespace Rainy75.App;

public partial class MainWindow : Window
{
    private readonly DeviceSessionController _controller;
    private readonly LegacyDeviceSession _device;
    private readonly ApplicationLog _log;
    private readonly DeviceStatusViewModel _viewModel = new();
    private readonly Dictionary<int, Button> _keyButtons = [];
    private LegacyKeyboardSnapshot? _snapshot;
    private LocalKeyboardProfile? _draft;
    private PhysicalKey? _selectedKey;
    private bool _closed;
    private bool _refreshRequested;
    private bool _writing;
    private bool InFnLayer => FnLayerBox.IsChecked == true;
    private uint[]? DraftMap => InFnLayer ? _draft?.FnAssignments : _draft?.KeyAssignments;

    private sealed record LightingMode(byte Id, string Label);

    private static readonly LightingMode[] BoardModes =
    [
        new(1, "波纹"), new(2, "彩云纷飞"), new(3, "峰回路转"), new(4, "光谱"), new(5, "呼吸"),
        new(6, "常亮"), new(7, "按键反应"), new(8, "涟漪"), new(9, "奔逸绝尘"), new(10, "繁星点点"),
        new(11, "百花齐放"), new(12, "滚动"), new(13, "大鹏展翅"), new(14, "厚积薄发"),
        new(15, "雨中漫步"), new(16, "扫描"), new(17, "众志成城"), new(18, "速度激情"),
        new(19, "自定义"), new(20, "全灭")
    ];

    internal MainWindow(DeviceSessionController controller, LegacyDeviceSession device, ApplicationLog log)
    {
        InitializeComponent();
        _controller = controller;
        _device = device;
        _log = log;
        DataContext = _viewModel;
        LightingModeBox.ItemsSource = BoardModes;
        LightingModeBox.SelectedValue = (byte)1;
        BrightnessBox.ItemsSource = Enumerable.Range(0, 5);
        BrightnessBox.SelectedItem = 4;
        SpeedBox.ItemsSource = Enumerable.Range(0, 5);
        SpeedBox.SelectedItem = 2;
        KeyCategoryBox.ItemsSource = KeyAssignmentCatalog.Categories;
        KeyCategoryBox.SelectedIndex = 0;
        PollingRateBox.ItemsSource = new[] { "1000 Hz", "500 Hz", "250 Hz", "125 Hz" };
        PollingRateBox.SelectedIndex = 0;
        InitializeMacroControls();
        InitializeRealtimeControls();
        BuildKeymapKeyboard();
        BuildLedKeyboard();
        InitializeModernUi();
        InitializeStudioFeatures();
        _controller.StatusChanged += OnDeviceStatusChanged;
        _device.SnapshotChanged += OnSnapshotChanged;
        Loaded += OnProfilesLoaded;
    }

    private void BuildKeymapKeyboard()
    {
        foreach (var row in LegacyKeyboardLayout.Rows)
        {
            var rowPanel = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var key in row)
            {
                var grid = new Grid { Width = key.Width * 52 - 14, Height = 36 };
                var mainLabel = new TextBlock
                {
                    Text = key.Label,
                    FontSize = key.Label.Length > 4 ? 10.5 : 12,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                var subLabel = new TextBlock
                {
                    Text = "",
                    FontSize = 9,
                    FontWeight = FontWeights.Medium,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 1),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Visibility = Visibility.Collapsed
                };
                subLabel.SetResourceReference(TextBlock.ForegroundProperty, "KeycapSubTextBrush");

                var modDot = new Ellipse
                {
                    Width = 5,
                    Height = 5,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 2, 2, 0),
                    Visibility = Visibility.Collapsed
                };
                modDot.SetResourceReference(Shape.FillProperty, "AccentBrush");

                grid.Children.Add(mainLabel);
                grid.Children.Add(subLabel);
                grid.Children.Add(modDot);

                var button = new Button
                {
                    Content = grid,
                    Style = (Style)FindResource("KeycapButtonStyle"),
                    Width = key.Width * 52 - 5,
                    Height = 44,
                    Margin = new Thickness(2.5),
                    IsEnabled = false
                };
                var isModifier = key.Width > 1.05 || key.Slot is 0 or 13 or 14 or 30 or 62 or 63 or 78 or 93 or 94 or 95;
                if (isModifier)
                {
                    button.SetResourceReference(BackgroundProperty, "KeycapModBgBrush");
                }

                var captured = key;
                button.AllowDrop = true;
                button.Click += (_, _) =>
                {
                    _selectedKey = captured;
                    RenderSelection();
                };
                button.PreviewMouseLeftButtonDown += (s, args) => OnKeycapDragStart(captured, args);
                button.MouseMove += (s, args) => OnKeycapDragMove(captured, button, args);
                button.DragOver += (_, args) => OnKeycapDragOver(captured, args);
                button.Drop += (_, args) => OnKeycapDrop(captured, args);
                _keyButtons.Add(key.Slot, button);
                _keySubLabels.Add(key.Slot, subLabel);
                _keyModDots.Add(key.Slot, modDot);
                rowPanel.Children.Add(button);
            }
            KeyboardRows.Children.Add(rowPanel);
        }
    }

    private void BuildLedKeyboard()
    {
        foreach (var row in LegacyKeyboardLayout.Rows)
        {
            var rowPanel = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var key in row)
            {
                var button = new Button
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
                    IsEnabled = false
                };
                var captured = key;
                button.Click += (_, _) => SelectLed(captured);
                _ledButtons.Add(key.Slot, button);
                rowPanel.Children.Add(button);
            }
            LedKeyboardRows.Children.Add(rowPanel);
        }
    }

    private void OnDeviceStatusChanged(DeviceStatus status)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_closed)
            {
                return;
            }
            if (status.Error is not null)
            {
                _log.Write("Device session failed.", status.Error);
            }
            if (_refreshRequested && status.State is DeviceState.Faulted or DeviceState.Disconnected)
            {
                _refreshRequested = false;
                ShowToast(status.Error?.Message ?? "未找到可读的 Rainy75 配置接口。", ToastKind.Warning);
            }
            _viewModel.Update(status.State);
            UpdateStatusIndicator(status.State);
        });
    }

    private void OnSnapshotChanged(LegacyKeyboardSnapshot? snapshot)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_closed)
            {
                return;
            }

            _snapshot = snapshot;
            OnSnapshotStudioSync(snapshot);
            UpdateWriteButtons();
            UseDeviceButton.IsEnabled = snapshot is not null;
            FactoryDraftButton.IsEnabled = snapshot is not null;
            ConnectionText.Text = snapshot is null ? "未检测到 Rainy75 · 可使用离线预览草稿" :
                $"{snapshot.Connection}  ·  电量 {snapshot.BatteryPercent}%  ·  USB {snapshot.UsbRevision:X4}";
            LiveLightingText.Text = snapshot is null ? "板载灯效实时预览" :
                snapshot.LightingMode == 0xfe ? "当前设备 · 主机实时模式" :
                $"当前设备 · 模式 {snapshot.LightingMode} · {snapshot.LightingColor}";
            if (_refreshRequested)
            {
                _refreshRequested = false;
                ShowToast(snapshot is null ? "未能读取 Rainy75 配置。" : "已重新读取设备。");
            }
            if (_draft is null && snapshot is not null)
            {
                UseSnapshot(snapshot);
            }
            if (snapshot is not null)
            {
                TryAutoResumeRealtimeOnce();
            }
        });
    }

    private void UseSnapshot(LegacyKeyboardSnapshot snapshot)
    {
        StopMacroRecording();
        _draft = LocalKeyboardProfile.FromSnapshot(snapshot);
        OfflineDemoButton.Visibility = Visibility.Collapsed;
        LoadMacros();
        ShowToast("已读取设备配置，并建立本地草稿。", ToastKind.Success);
        _suppressBoardConfigSync = true;
        try
        {
            RenderDraft();
        }
        finally
        {
            _suppressBoardConfigSync = false;
        }
    }

    private void UseDeviceProfile(object sender, RoutedEventArgs e)
    {
        if (_snapshot is { } snapshot)
        {
            UseSnapshot(snapshot);
        }
    }

    private void RefreshDevice(object sender, RoutedEventArgs e)
    {
        _refreshRequested = true;
        ShowToast("正在重新读取设备...", ToastKind.Info);
        _device.RequestRefresh();
    }

    private void RenderDraft()
    {
        if (_draft is null)
        {
            return;
        }

        OfflineDemoButton.Visibility = Visibility.Collapsed;
        var settings = _draft.GetSettings();
        RenderLighting(settings);
        ExportButton.IsEnabled = true;
        ExportOriginalButton.IsEnabled = true;
        ChangeColorButton.IsEnabled = true;
        var system = LegacySystemSettings.Read(settings);
        WindowsLockBox.IsChecked = system.WindowsLock;
        SwapWasdBox.IsChecked = system.SwapWasd;
        NKeyBox.IsChecked = system.NKeyRollover;
        PollingRateBox.SelectedIndex = system.PollingRateIndex;
        SyncPollingRateSegment(system.PollingRateIndex);
        RenderKeymap();
        RenderCustomLighting();
        SyncBoardCustomColorsToShared();
        LoadRealtimeOptions(_draft.Audio);
        _screenOptions = _draft.Screen ?? BuildScreenOptionsFromPrefs(_appPrefs.Screen);
        SyncScreenOptionControls(_screenOptions);
        UpdateWriteButtons();
    }

    private void RenderLighting(byte[] settings)
    {
        var lighting = LegacyLightingSettings.Read(settings);
        var color = $"#{lighting.Color:X6}";
        var modeLabel = BoardModes.FirstOrDefault(m => m.Id == lighting.Mode)?.Label ?? $"模式 {settings[1]}";
        LightingText.Text = $"当前草稿 · {modeLabel} · 亮度 {lighting.Brightness} 档 · 速度 {lighting.Speed} 档 · {color}";

        _syncingLightingUi = true;
        LightingModeBox.SelectedValue = lighting.Mode;
        BrightnessBox.SelectedItem = (int)lighting.Brightness;
        BrightnessSlider.Value = lighting.Brightness;
        BrightnessValueText.Text = $"{lighting.Brightness} 档";
        SpeedBox.SelectedItem = (int)lighting.Speed;
        SpeedSlider.Value = lighting.Speed;
        SpeedValueText.Text = $"{lighting.Speed} 档";
        RightToLeftBox.IsChecked = lighting.RightToLeft;
        MulticolorBox.IsChecked = lighting.Multicolor;
        BoardGroupBox.SelectedIndex = lighting.Group <= 3 ? lighting.Group : 0;
        ColorBox.Text = color;
        var rgb = Color.FromRgb(lighting.Red, lighting.Green, lighting.Blue);
        ColorSwatch.Background = new SolidColorBrush(rgb);
        var (h, _, _) = UI.KeyboardLightingPreview.RgbToHsv(rgb);
        BoardHueSlider.Value = h;
        _syncingLightingUi = false;

        SyncPreviewFromControls();
    }

    private void RenderKeymap()
    {
        var map = DraftMap;
        MapSourceText.Text = map is null
            ? (InFnLayer ? "Fn 层 · 等待读取设备" : "主键层 · 等待读取设备")
            : (InFnLayer ? "Fn 层 · 本地草稿" : "主键层 · 本地草稿");

        foreach (var row in LegacyKeyboardLayout.Rows)
        {
            foreach (var key in row)
            {
                var slot = key.Slot;
                var button = _keyButtons[slot];
                button.IsEnabled = map is not null && slot != 90;
                if (map is null)
                {
                    button.ToolTip = null;
                    _keySubLabels[slot].Visibility = Visibility.Collapsed;
                    _keyModDots[slot].Visibility = Visibility.Collapsed;
                    continue;
                }

                var code = map[slot];
                var friendly = DescribeAssignment(code, _macros, InFnLayer);
                button.ToolTip = string.IsNullOrEmpty(friendly)
                    ? $"{key.Label} · 0x{code:X6}"
                    : $"{key.Label} → {friendly} (0x{code:X6})";

                var isModified = InFnLayer
                    ? code != 0
                    : (_snapshot is not null
                        ? code != _snapshot.FactoryAssignments[slot]
                        : code != DefaultCodeForLabel(key.Label) && code != 0);

                _keyModDots[slot].Visibility = isModified && slot != 90 ? Visibility.Visible : Visibility.Collapsed;
                button.Opacity = _diffOnlyMode && !isModified && slot != 90 ? 0.32 : 1.0;
                if (isModified && slot != 90 && !string.IsNullOrEmpty(friendly))
                {
                    _keySubLabels[slot].Text = friendly;
                    _keySubLabels[slot].Visibility = Visibility.Visible;
                }
                else
                {
                    _keySubLabels[slot].Visibility = Visibility.Collapsed;
                }
            }
        }
        RenderSelection();
    }

    private void RenderSelection()
    {
        ChangeKeyButton.IsEnabled = DraftMap is not null && _selectedKey is { Slot: not 90 };
        RestoreKeyButton.IsEnabled = ChangeKeyButton.IsEnabled && _snapshot?.UsbRevision == _draft?.UsbRevision;

        foreach (var (slot, button) in _keyButtons)
        {
            var isSelected = _selectedKey is { } sel && sel.Slot == slot;
            if (isSelected)
            {
                button.SetResourceReference(BorderBrushProperty, "AccentBrush");
                button.BorderThickness = new Thickness(2);
            }
            else
            {
                button.SetResourceReference(BorderBrushProperty, "KeycapBorderBrush");
                button.BorderThickness = new Thickness(1);
            }
        }

        if (_selectedKey is not { } key || DraftMap is not { } map)
        {
            SelectedKeyBadgeText.Text = "—";
            SelectedKeyText.Text = "点击上方键盘中的任意按键查看或修改分配";
            SelectedKeyDiffText.Visibility = Visibility.Collapsed;
            KeyCodeBox.Clear();
            return;
        }

        var value = map[key.Slot];
        SelectedKeyBadgeText.Text = key.Label;
        KeyCodeBox.Text = $"{value:X6}";
        var desc = DescribeAssignment(value, _macros, InFnLayer);
        SelectedKeyText.Text = InFnLayer && value == 0
            ? $"{key.Label} · 固件默认 Fn 功能"
            : $"{key.Label} → {desc} (0x{value:X6})";

        var defaultCode = InFnLayer ? 0u : (_snapshot?.FactoryAssignments[key.Slot] ?? DefaultCodeForLabel(key.Label));
        if (value != defaultCode && key.Slot != 90)
        {
            var defDesc = InFnLayer ? "固件默认 Fn" : DescribeAssignment(defaultCode, _macros, false);
            SelectedKeyDiffText.Text = $"对比原厂默认：{defDesc} (0x{defaultCode:X6}) → 已修改为 {desc}";
            SelectedKeyDiffText.Visibility = Visibility.Visible;
        }
        else
        {
            SelectedKeyDiffText.Visibility = Visibility.Collapsed;
        }
    }

    private void KeyLayerChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized)
        {
            RenderKeymap();
        }
    }

    private void KeyCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (KeyActionBox is null || KeyCategoryBox.SelectedItem is not KeyCategory category)
        {
            return;
        }
        var fire = category.Label == "火力键";
        FireOptions.Visibility = fire ? Visibility.Visible : Visibility.Collapsed;
        KeyActionPanel.Visibility = fire ? Visibility.Collapsed : Visibility.Visible;
        KeyActionBox.ItemsSource = category.Actions;
        if (fire)
        {
            FireOptionsChanged(sender, e);
        }
    }

    private void KeyActionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (KeyActionBox.SelectedItem is KeyAction action)
        {
            KeyCodeBox.Text = $"{action.Code:X6}";
        }
    }

    private void FireOptionsChanged(object sender, RoutedEventArgs e)
    {
        if (KeyCodeBox is null || FireOptions.Visibility != Visibility.Visible)
        {
            return;
        }
        KeyCodeBox.Text = byte.TryParse(FireIntervalBox.Text, out var interval) && interval > 0 &&
            byte.TryParse(FireRepeatBox.Text, out var repeats) && repeats > 0
            ? $"{KeyAssignmentCatalog.Fire(interval, repeats):X6}"
            : "";
    }

    private void ChangeDraftKey(object sender, RoutedEventArgs e)
    {
        if (DraftMap is not { } map || _selectedKey is not { Slot: not 90 } key)
        {
            return;
        }

        var input = KeyCodeBox.Text.Trim();
        if (input.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            input = input[2..];
        }
        if (input.Length != 6 || !uint.TryParse(input, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
        {
            ShowToast("请输入六位十六进制分配值。", ToastKind.Warning);
            return;
        }

        map[key.Slot] = code;
        ShowToast($"{key.Label} 已暂存。", ToastKind.Success);
        RenderKeymap();
    }

    private void RestoreDraftKey(object sender, RoutedEventArgs e)
    {
        if (_draft is { } draft && DraftMap is { } map && _selectedKey is { Slot: not 90 } key && _snapshot is { } snapshot &&
            draft.UsbRevision == snapshot.UsbRevision)
        {
            map[key.Slot] = InFnLayer ? 0 : snapshot.FactoryAssignments[key.Slot];
            ShowToast($"{key.Label} 的出厂分配已暂存。", ToastKind.Success);
            RenderKeymap();
        }
    }

    private async void ApplyKeys(object sender, RoutedEventArgs e)
    {
        if (_draft is not { } draft)
        {
            return;
        }
        var main = (uint[])draft.KeyAssignments.Clone();
        var fn = draft.FnAssignments is null ? null : (uint[])draft.FnAssignments.Clone();
        await ApplyDeviceAsync(draft.UsbRevision, async (protocol, snapshot, token) =>
        {
            var maps = await protocol.UpdateKeymapsAsync((currentMain, currentFn) =>
            {
                foreach (var key in LegacyKeyboardLayout.Rows.SelectMany(row => row))
                {
                    if (key.Slot == 90)
                    {
                        continue;
                    }
                    ValidateMacroKey(main[key.Slot], snapshot);
                    currentMain[key.Slot] = main[key.Slot];
                    if (fn is not null)
                    {
                        ValidateMacroKey(fn[key.Slot], snapshot);
                        currentFn[key.Slot] = fn[key.Slot];
                    }
                }
            }, token);
            return snapshot with { KeyAssignments = maps.Main, FnAssignments = maps.Fn };
        }, "已写入主键和 Fn 层，读回一致。", _ => { });
    }

    private async void ApplySystem(object sender, RoutedEventArgs e)
    {
        if (_draft is not { } draft || GetSystemSettings() is not { } system)
        {
            return;
        }
        await ApplyDeviceAsync(draft.UsbRevision, async (protocol, snapshot, token) =>
            snapshot with { Settings = await protocol.UpdateSettingsAsync(bytes => system.Write(bytes), token) },
            "已写入功能设置，读回一致。", _ =>
            {
                if (ReferenceEquals(_draft, draft))
                {
                    var settings = draft.GetSettings();
                    system.Write(settings);
                    _draft = draft with { SettingsHex = Convert.ToHexString(settings) };
                }
            });
    }

    private LegacySystemSettings? GetSystemSettings() => PollingRateBox.SelectedIndex is >= 0 and <= 3
        ? new(WindowsLockBox.IsChecked == true, SwapWasdBox.IsChecked == true, NKeyBox.IsChecked == true,
            (byte)PollingRateBox.SelectedIndex)
        : null;

    private void StageSystem(object sender, RoutedEventArgs e)
    {
        if (_draft is { } draft && GetSystemSettings() is { } system)
        {
            var settings = draft.GetSettings();
            system.Write(settings);
            _draft = draft with { SettingsHex = Convert.ToHexString(settings) };
            ShowToast("功能设置已暂存。", ToastKind.Success);
        }
    }

    private void OpenWindowsKeyboard(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("control.exe", "keyboard") { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception error)
        {
            _log.Write("Windows keyboard settings failed to open.", error);
            ShowToast($"无法打开 Windows 键盘属性。{error.Message}", ToastKind.Error);
        }
    }

    private void ChangeDraftColor(object sender, RoutedEventArgs e)
    {
        if (_draft is { } draft && TryGetLighting(out var lighting))
        {
            var settings = draft.GetSettings();
            lighting.Write(settings);
            _draft = draft with { SettingsHex = Convert.ToHexString(settings), RealtimeMode = _audioBoard is null ? (byte)0 : (byte)29 };
            ShowToast("灯光已暂存。", ToastKind.Success);
            RenderLighting(settings);
        }
    }

    private bool TryGetLighting(out LegacyLightingSettings lighting)
    {
        lighting = null!;
        var color = ColorBox.Text.Trim().TrimStart('#');
        if (color.Length != 6 || !uint.TryParse(color, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            ShowToast("请输入六位 RGB 颜色，例如 #FE008A。", ToastKind.Warning);
            return false;
        }

        if (LightingModeBox.SelectedValue is not byte mode ||
            BrightnessBox.SelectedItem is not int brightness || SpeedBox.SelectedItem is not int speed)
        {
            ShowToast("请选择可用的灯效、亮度和速度。", ToastKind.Warning);
            return false;
        }
        lighting = new(mode, (byte)brightness, (byte)speed,
            RightToLeftBox.IsChecked == true, MulticolorBox.IsChecked == true,
            (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, (byte)Math.Max(0, BoardGroupBox.SelectedIndex));
        return true;
    }

    private async void ApplyLighting(object sender, RoutedEventArgs e)
    {
        if (_draft is not { } draft || !TryGetLighting(out var lighting))
        {
            return;
        }
        if (UpdateAudioBoard(lighting, refreshPalette: lighting.Mode == 19))
        {
            ShowToast("下方灯效已更新。", ToastKind.Success);
            return;
        }
        SaveActiveRealtimeMode(0);
        await StopRealtimeAsync();
        if (lighting.Mode == 19)
        {
            await ApplyCustomLightingAsync(draft, lighting);
            return;
        }

        await ApplyDeviceAsync(draft.UsbRevision, async (protocol, snapshot, token) =>
            snapshot with { Settings = await protocol.UpdateSettingsAsync(bytes => lighting.Write(bytes), token) },
            "已写入板载灯光，读回一致。", snapshot =>
            {
                if (ReferenceEquals(_draft, draft))
                {
                    var settings = draft.GetSettings();
                    snapshot.Lighting.Write(settings);
                    _draft = draft with { SettingsHex = Convert.ToHexString(settings), RealtimeMode = 0 };
                    RenderLighting(settings);
                }
            });
    }

    private async Task<bool> ApplyDeviceAsync(
        ushort revision,
        Func<LegacyKeyboardProtocol, LegacyKeyboardSnapshot, CancellationToken, Task<LegacyKeyboardSnapshot>> write,
        string success, Action<LegacyKeyboardSnapshot> render)
    {
        if (_writing)
        {
            return false;
        }
        _writing = true;
        UpdateWriteButtons();
        ShowToast("正在写入键盘并校验读数...", ToastKind.Info);
        try
        {
            var snapshot = await _device.ApplyAsync(revision, write);
            if (!_closed)
            {
                render(snapshot);
                ShowToast(success, ToastKind.Success);
            }
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or TimeoutException
            or UnauthorizedAccessException or ArgumentException or InvalidOperationException or OperationCanceledException)
        {
            if (!_closed)
            {
                _log.Write("Device write failed.", error);
                ShowToast($"写入未确认。{error.Message}", ToastKind.Error);
            }
            return false;
        }
        finally
        {
            _writing = false;
            if (!_closed)
            {
                UpdateWriteButtons();
            }
        }
    }

    private void UpdateWriteButtons()
    {
        var canWrite = !_writing && _snapshot is { } snapshot && _draft?.UsbRevision == snapshot.UsbRevision;
        ApplyLightingButton.IsEnabled = canWrite;
        ApplyKeysButton.IsEnabled = canWrite;
        ApplySystemButton.IsEnabled = canWrite;
        ApplyProfileButton.IsEnabled = canWrite;
        RestoreKeyButton.IsEnabled = canWrite && DraftMap is not null && _selectedKey is { Slot: not 90 };
        ApplyCustomButton.IsEnabled = canWrite && _draft?.CustomColors is not null &&
            _draft?.LedIndices is not null && _snapshot!.LedIndices.SequenceEqual(_draft.LedIndices);
        RefreshMacroButtons();
        RefreshRealtimeButtons();
    }

    private async void ImportProfile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Rainy75 配置|*.rainy75.json|JSON 文件|*.json" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            var imported = await LocalKeyboardProfile.ReadAsync(dialog.FileName, _snapshot);
            StopMacroRecording();
            _draft = imported.Profile;
            LoadMacros();
            ShowToast(imported.IsOriginal ? "已将原版配置导入本地草稿。" :
                $"已打开本地草稿 {System.IO.Path.GetFileName(dialog.FileName)}。", ToastKind.Success);
            RenderDraft();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or FormatException)
        {
            ShowToast($"打开配置失败。{error.Message}", ToastKind.Error);
        }
    }

    private async void ExportProfile(object sender, RoutedEventArgs e)
    {
        if (GetCurrentProfile() is not { } draft)
        {
            return;
        }
        var dialog = new SaveFileDialog { Filter = "Rainy75 配置|*.rainy75.json", FileName = "Rainy75.rainy75.json" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            await draft.SaveAsync(dialog.FileName);
            ShowToast($"已保存 {System.IO.Path.GetFileName(dialog.FileName)}。", ToastKind.Success);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowToast($"保存配置失败。{error.Message}", ToastKind.Error);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        FlushPreferencesSave();
        DisposeModernUi();
        DisposeStudioFeatures();
        _pomodoroUiTimer?.Stop();
        StopMacroRecording();
        _appSwitchTimer?.Stop();
        _closed = true;
        _device.SnapshotChanged -= OnSnapshotChanged;
        _controller.StatusChanged -= OnDeviceStatusChanged;
        base.OnClosed(e);
    }
}
