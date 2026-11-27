using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Rainy75.App.Lighting;
using Rainy75.App.UI;
using Rainy75.Core;

namespace Rainy75.App;

/// <summary>
/// Studio feature extensions for Rainy75 1.9.1:
/// - Visual ColorPickerButton integration across every color setting
/// - Full 7-category Multi-Layer Compositor Layer 1 (incl. all 20 individual Board modes) &amp;
///   single-source-of-truth Layer 2 + fully customizable Layer 3 Status Indicators
/// - Ctrl+Space Windows IME protection + enhanced OpenStatus/ConversionMode detection
/// - Multi-monitor screen capture, visual draggable crop, global hotkeys, battery curve &amp; diagnostics
/// </summary>
public partial class MainWindow
{
    private sealed record SlotChoice(int Slot, string Label);

    private static readonly string[] PaletteNames = ["经典绿红", "冰川蓝紫", "赛博霓虹", "暖日落", "纯白极简", "自定义渐变"];
    private static readonly string[] HeatmapPaletteNames = ["冰川→日落热度", "赛博霓虹热度", "自定义三段热度"];
    private static readonly string[] FftStyleNames = ["15 列频谱柱", "低音中心脉冲"];
    private static readonly string[] ScreenModeNames = ["分区取色", "全屏平均色"];
    private static readonly string[] ScreenCropNames = ["全屏 (16:9)", "电影去黑边 (21:9)", "居中聚焦", "自定义拖拽区域"];
    private static readonly string[] InteractiveStyleNames = ["逐键水波纹扩散", "十字激光射线", "逐键打字热能（带单键冷却）"];
    private static readonly string[] DashboardMetricNames = ["关闭监控", "CPU 占用率", "内存占用率"];
    private static readonly string[] CompBaseNames =
    [
        "柔和双色渐变呼吸",
        "硬件板载（20 种独立模式）",
        "单键自定义配色",
        "如影随行 · 屏幕取色",
        "全系统打字互动",
        "FFT 多频段音乐频谱",
        "敲击热力图底色"
    ];
    private static readonly string[] CompTopNames = ["不叠加顶排", "顶排音量检测条", "CPU 占用率灯条", "内存占用率灯条", "番茄钟专注倒计时"];
    private static readonly string[] GradientDirNames = ["横向渐变", "纵向渐变", "对角渐变"];
    private static readonly string[] ZonePresetNames = ["FPS 竞技高亮", "MOBA 常用键区", "剪辑与办公"];
    private static readonly string[] CloseBehaviorNames = ["每次询问", "最小化到托盘", "直接退出程序"];

    private static readonly SlotChoice[] ImeKeyChoices =
    [
        new(88, "空格 Space"),
        new(48, "Caps Lock"),
        new(32, "Tab"),
        new(91, "右 Ctrl"),
        new(0, "Esc")
    ];

    private static readonly SlotChoice[] LowBatteryKeyChoices =
    [
        new(0, "Esc"),
        new(29, "Backspace"),
        new(13, "Delete"),
        new(48, "Caps Lock")
    ];

    private readonly FftControls _fftControls = new();
    private readonly DashboardControls _dashboardControls = new();
    private readonly InteractiveControls _interactiveControls = new();
    private readonly CompositeControls _compositeControls = new();
    private readonly BoardLiveConfig _boardConfig = new();
    private readonly ScreenEnhanceControls _screenEnhance = new();
    private readonly BatteryHistoryTracker _batteryHistory = new();
    private readonly GlobalHotkeyManager _hotkeyManager = new();
    private readonly Dictionary<int, int> _testerCounts = [];

    private GlobalKeyHook? _globalKeyHook;
    private AppPreferences _appPrefs = new();
    private CustomGradientSpec _customGradient = new();
    private string _selectedAudioDeviceId = "";
    private MeterPalette _selectedAudioPalette = MeterPalette.Classic;
    private DispatcherTimer? _pomodoroUiTimer;
    private DispatcherTimer? _prefsSaveTimer;
    private bool _prefsDirty;
    private bool _suppressBoardConfigSync;
    private bool _autoResumedRealtimeOnce;
    private bool _syncingStudioUi;
    private bool _keyTesterActive;
    private bool _capturingShortcut;
    private bool _lowBatteryNotified;
    private bool _screenPreviewLoaded;

    // Visual Screen Crop Drag state
    private bool _cropDragging;
    private Point _cropDragStart;

    // Keymap Drag-Swap & Diff Filter state
    private bool _dragSwapMode;
    private bool _diffOnlyMode;
    private Point _keyDragStart;
    private int _keyDragSlot = -1;

    // Smart Fullscreen Scene auto-switch state
    private bool _smartSceneFullscreenActive;
    private byte _smartScenePrevMode;

    private void InitializeStudioFeatures()
    {
        _syncingStudioUi = true;

        StartupManager.RefreshAutoStartPathIfEnabled();
        _appPrefs = StartupManager.LoadPreferences();

        _prefsSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _prefsSaveTimer.Tick += (_, _) =>
        {
            _prefsSaveTimer.Stop();
            FlushPreferencesSave();
        };

        // Palettes & Custom 3-stop Gradient (shared between AudioMeter, FFT & Compositor Layer 2)
        AudioPaletteBox.ItemsSource = PaletteNames;
        AudioPaletteBox.SelectedIndex = Math.Clamp(_appPrefs.AudioPaletteIndex, 0, PaletteNames.Length - 1);
        _selectedAudioPalette = (MeterPalette)AudioPaletteBox.SelectedIndex;
        _compositeControls.TopPalette = _selectedAudioPalette;
        _dashboardControls.TopPalette = _selectedAudioPalette;

        CustomGradLowPicker.ColorHex = _appPrefs.CustomGradLow;
        CustomGradMidPicker.ColorHex = _appPrefs.CustomGradMid;
        CustomGradHighPicker.ColorHex = _appPrefs.CustomGradHigh;
        CompTopGradLowPicker.ColorHex = _appPrefs.CustomGradLow;
        CompTopGradMidPicker.ColorHex = _appPrefs.CustomGradMid;
        CompTopGradHighPicker.ColorHex = _appPrefs.CustomGradHigh;
        RebuildCustomGradientFromPickers();
        CustomAudioGradientPanel.Visibility = _selectedAudioPalette == MeterPalette.Custom ? Visibility.Visible : Visibility.Collapsed;
        CompTopCustomGradRow.Visibility = _selectedAudioPalette == MeterPalette.Custom ? Visibility.Visible : Visibility.Collapsed;

        // Audio Output Devices & Tuned Meter/Idle Options
        _selectedAudioDeviceId = _appPrefs.AudioDeviceId ?? "";
        PopulateAudioDevices();
        LoadRealtimeOptions(BuildAudioOptionsFromPrefs(_appPrefs.AudioTuning));

        // FFT Spectrum
        var fft = _appPrefs.Fft;
        FftStyleBox.ItemsSource = FftStyleNames;
        FftStyleBox.SelectedIndex = Math.Clamp(fft.StyleIndex, 0, FftStyleNames.Length - 1);
        FftPaletteBox.ItemsSource = PaletteNames;
        FftPaletteBox.SelectedIndex = Math.Clamp(fft.PaletteIndex, 0, PaletteNames.Length - 1);
        FftSensSlider.Value = Math.Clamp(fft.Sensitivity, 15, 150);
        FftBrightSlider.Value = Math.Clamp(fft.Brightness, 10, 100);
        _fftControls.Style = (FftVisualStyle)FftStyleBox.SelectedIndex;
        _fftControls.Palette = (MeterPalette)FftPaletteBox.SelectedIndex;
        _fftControls.Sensitivity = (int)Math.Round(FftSensSlider.Value);
        _fftControls.Brightness = (int)Math.Round(FftBrightSlider.Value);
        FftSensText.Text = $"{_fftControls.Sensitivity}";
        FftBrightText.Text = $"{_fftControls.Brightness}%";

        // Screen Ambilight & Multi-Monitor (incl. saved custom crop rectangle)
        ScreenModeBox.ItemsSource = ScreenModeNames;
        ScreenCropBox.ItemsSource = ScreenCropNames;
        PopulateMonitors();
        _screenOptions = BuildScreenOptionsFromPrefs(_appPrefs.Screen);
        ScreenHueBoostSlider.Value = Math.Clamp(_appPrefs.ScreenHueBoost, 0, 100);
        ScreenContrastSlider.Value = Math.Clamp(_appPrefs.ScreenContrastGamma, 100, 220);
        _screenEnhance.HueBoostPercent = (int)Math.Round(ScreenHueBoostSlider.Value);
        _screenEnhance.ContrastGammaPercent = (int)Math.Round(ScreenContrastSlider.Value);
        ScreenHueBoostText.Text = $"{_screenEnhance.HueBoostPercent}%";
        ScreenContrastText.Text = $"{_screenEnhance.ContrastGammaPercent}%";

        // Global Interactive Typing
        var inter = _appPrefs.Interactive;
        InteractiveStyleBox.ItemsSource = InteractiveStyleNames;
        InteractiveStyleBox.SelectedIndex = Math.Clamp(inter.StyleIndex, 0, InteractiveStyleNames.Length - 1);
        InteractiveBasePicker.ColorHex = inter.BaseColor;
        InteractiveAccentPicker.ColorHex = inter.AccentColor;
        InteractiveRainbowBox.IsChecked = inter.RainbowAccent;
        InteractiveSpeedSlider.Value = Math.Clamp(inter.Speed, 30, 220);
        InteractiveDecaySlider.Value = Math.Clamp(inter.DecayMs, 250, 2500);
        InteractiveCooldownSlider.Value = Math.Clamp(inter.CooldownSeconds, 2, 20);
        InteractiveBrightSlider.Value = Math.Clamp(inter.Brightness, 10, 100);
        _interactiveControls.Style = (InteractiveStyle)InteractiveStyleBox.SelectedIndex;
        _interactiveControls.BaseColor = InteractiveBasePicker.SelectedRgb;
        _interactiveControls.AccentColor = InteractiveAccentPicker.SelectedRgb;
        _interactiveControls.RainbowAccent = inter.RainbowAccent;
        _interactiveControls.Speed = (int)Math.Round(InteractiveSpeedSlider.Value);
        _interactiveControls.DecayMs = (int)Math.Round(InteractiveDecaySlider.Value);
        _interactiveControls.CooldownSeconds = (int)Math.Round(InteractiveCooldownSlider.Value);
        _interactiveControls.Brightness = (int)Math.Round(InteractiveBrightSlider.Value);
        InteractiveSpeedText.Text = $"{_interactiveControls.Speed}%";
        InteractiveDecayText.Text = $"{_interactiveControls.DecayMs} ms";
        InteractiveCooldownText.Text = $"{_interactiveControls.CooldownSeconds} 秒";
        InteractiveBrightText.Text = $"{_interactiveControls.Brightness}%";

        // Desktop Dashboard, Heatmap & Pomodoro
        var dash = _appPrefs.Dashboard;
        DashboardMetricBox.ItemsSource = DashboardMetricNames;
        DashboardMetricBox.SelectedIndex = Math.Clamp(dash.MetricIndex, 0, DashboardMetricNames.Length - 1);
        _dashboardControls.Telemetry = (TelemetryMetric)DashboardMetricBox.SelectedIndex;
        HeatmapModeBox.IsChecked = dash.EnableHeatmap;
        _dashboardControls.EnableHeatmap = dash.EnableHeatmap;
        CompHeatmapPaletteBox.ItemsSource = HeatmapPaletteNames;
        CompHeatmapPaletteBox.SelectedIndex = Math.Clamp(dash.HeatmapPaletteIndex, 0, HeatmapPaletteNames.Length - 1);
        _dashboardControls.HeatmapPalette = CompHeatmapPaletteBox.SelectedIndex switch
        {
            1 => MeterPalette.Cyber,
            2 => MeterPalette.Custom,
            _ => MeterPalette.Sunset
        };
        DashHeatmapIdlePicker.ColorHex = dash.HeatmapIdleColor;
        CompHeatmapIdlePicker.ColorHex = dash.HeatmapIdleColor;
        _dashboardControls.HeatmapIdleColor = CompHeatmapIdlePicker.SelectedRgb;
        var pomoMins = Math.Clamp(dash.PomodoroMinutes, 1, 180);
        PomodoroMinutesBox.Text = pomoMins.ToString();
        CompPomodoroMinutesBox.Text = pomoMins.ToString();

        // Multi-Layer Compositor (Layer 1, Layer 2, Layer 3 + Synced Controls)
        var comp = _appPrefs.Compositor;
        CompBaseBox.ItemsSource = CompBaseNames;
        CompBaseBox.SelectedIndex = Math.Clamp(comp.BaseLayerIndex, 0, CompBaseNames.Length - 1);
        _compositeControls.BaseLayer = (CompositeBaseLayer)CompBaseBox.SelectedIndex;

        CompBoardModeBox.ItemsSource = BoardModes;
        var savedBoardMode = comp.BoardMode is >= 1 and <= 20 ? comp.BoardMode : (byte)1;
        _boardConfig.Mode = savedBoardMode;
        _boardConfig.Brightness = Math.Clamp(comp.BoardBrightness, (byte)0, (byte)4);
        _boardConfig.Speed = Math.Clamp(comp.BoardSpeed, (byte)0, (byte)4);
        _boardConfig.Multicolor = comp.BoardMulticolor;
        _boardConfig.RightToLeft = comp.BoardRightToLeft;
        _boardConfig.Group = (byte)Math.Clamp((int)comp.BoardGroup, 0, 3);
        _boardConfig.BaseColor = ParseHexRgbOr(comp.BoardColorHex, 0x00B4FF);
        CompBoardGroupBox.ItemsSource = LightingGroups;

        CompGradStartPicker.ColorHex = comp.GradStartColor;
        CompGradEndPicker.ColorHex = comp.GradEndColor;
        _compositeControls.BaseColorStart = CompGradStartPicker.SelectedRgb;
        _compositeControls.BaseColorEnd = CompGradEndPicker.SelectedRgb;
        CompGradDirBox.ItemsSource = GradientDirNames;
        CompGradDirBox.SelectedIndex = Math.Clamp(comp.GradDirectionIndex, 0, GradientDirNames.Length - 1);
        _compositeControls.GradientDirection = CompGradDirBox.SelectedIndex;
        CompBreathSpeedSlider.Value = Math.Clamp(comp.BreathSpeed, 0, 200);
        _compositeControls.BreathSpeed = (int)Math.Round(CompBreathSpeedSlider.Value);
        CompBreathSpeedText.Text = $"{_compositeControls.BreathSpeed}%";
        var compBright = Math.Clamp(comp.BaseBrightness, 10, 100);
        _compositeControls.BaseBrightness = compBright;
        CompBrightSlider.Value = compBright; CompBrightText.Text = $"{compBright}%";
        CompCustomBrightSlider.Value = compBright; CompCustomBrightText.Text = $"{compBright}%";
        CompHeatBrightSlider.Value = compBright; CompHeatBrightText.Text = $"{compBright}%";

        CompScreenModeBox.ItemsSource = ScreenModeNames;
        CompScreenCropBox.ItemsSource = ScreenCropNames;

        CompInterStyleBox.ItemsSource = InteractiveStyleNames;
        CompInterStyleBox.SelectedIndex = InteractiveStyleBox.SelectedIndex;
        CompInterBasePicker.ColorHex = InteractiveBasePicker.ColorHex;
        CompInterAccentPicker.ColorHex = InteractiveAccentPicker.ColorHex;
        CompInterRainbowBox.IsChecked = _interactiveControls.RainbowAccent;
        CompInterSpeedSlider.Value = _interactiveControls.Speed; CompInterSpeedText.Text = $"{_interactiveControls.Speed}%";
        CompInterCoolSlider.Value = _interactiveControls.CooldownSeconds; CompInterCoolText.Text = $"{_interactiveControls.CooldownSeconds} 秒";
        CompInterBrightSlider.Value = _interactiveControls.Brightness; CompInterBrightText.Text = $"{_interactiveControls.Brightness}%";

        CompFftStyleBox.ItemsSource = FftStyleNames;
        CompFftStyleBox.SelectedIndex = FftStyleBox.SelectedIndex;
        CompFftPaletteBox.ItemsSource = PaletteNames;
        CompFftPaletteBox.SelectedIndex = FftPaletteBox.SelectedIndex;
        CompFftSensSlider.Value = _fftControls.Sensitivity; CompFftSensText.Text = $"{_fftControls.Sensitivity}";
        CompFftBrightSlider.Value = _fftControls.Brightness; CompFftBrightText.Text = $"{_fftControls.Brightness}%";

        CompTopBox.ItemsSource = CompTopNames;
        CompTopBox.SelectedIndex = Math.Clamp(comp.TopLayerIndex, 0, CompTopNames.Length - 1);
        _compositeControls.TopLayer = (CompositeTopLayer)CompTopBox.SelectedIndex;
        CompPaletteBox.ItemsSource = PaletteNames;
        CompPaletteBox.SelectedIndex = Math.Clamp(_appPrefs.AudioPaletteIndex, 0, PaletteNames.Length - 1);
        CompAudioIdleTransBox.IsChecked = comp.AudioIdleTransparent;
        _compositeControls.AudioIdleTransparent = comp.AudioIdleTransparent;
        CompTopBrightSlider.Value = Math.Clamp(comp.TopBrightness, 10, 100);
        _compositeControls.TopBrightness = (int)Math.Round(CompTopBrightSlider.Value);
        CompTopBrightText.Text = $"{_compositeControls.TopBrightness}%";
        _dashboardControls.TopBarBrightness = _compositeControls.TopBrightness;

        CompImeBox.IsChecked = comp.ShowImeIndicator;
        ImeIndicatorBox.IsChecked = comp.ShowImeIndicator;
        _dashboardControls.Indicators.ShowImeIndicator = comp.ShowImeIndicator;
        CompCapsBox.IsChecked = comp.ShowCapsIndicator;
        CapsIndicatorBox.IsChecked = comp.ShowCapsIndicator;
        _dashboardControls.Indicators.ShowCapsIndicator = comp.ShowCapsIndicator;
        CompLowBatBox.IsChecked = comp.ShowLowBatteryAlert;
        _dashboardControls.Indicators.ShowLowBatteryAlert = comp.ShowLowBatteryAlert;

        // Per-Key Custom tools
        var custom = _appPrefs.CustomTools;
        _syncingCustomColorUi = true;
        CustomColorBox.Text = custom.CustomColorHex;
        CustomColorPicker.ColorHex = custom.CustomColorHex;
        _syncingCustomColorUi = false;
        GradientStartPicker.ColorHex = custom.GradientStartHex;
        GradientEndPicker.ColorHex = custom.GradientEndHex;
        CompCustomStartPicker.ColorHex = custom.CompCustomStartHex;
        CompCustomEndPicker.ColorHex = custom.CompCustomEndHex;
        GradientDirectionBox.ItemsSource = GradientDirNames;
        GradientDirectionBox.SelectedIndex = Math.Clamp(custom.GradientDirectionIndex, 0, GradientDirNames.Length - 1);
        ZonePresetBox.ItemsSource = ZonePresetNames;
        ZonePresetBox.SelectedIndex = Math.Clamp(custom.ZonePresetIndex, 0, ZonePresetNames.Length - 1);
        CompCustomZoneBox.ItemsSource = ZonePresetNames;
        CompCustomZoneBox.SelectedIndex = ZonePresetBox.SelectedIndex;

        // Status Indicator ComboBoxes & Saved Customization
        DashImeKeyBox.ItemsSource = ImeKeyChoices;
        DashImeKeyBox.DisplayMemberPath = "Label";
        IndImeKeyBox.ItemsSource = ImeKeyChoices;
        IndImeKeyBox.DisplayMemberPath = "Label";
        IndLowBatKeyBox.ItemsSource = LowBatteryKeyChoices;
        IndLowBatKeyBox.DisplayMemberPath = "Label";

        // Startup, Close Behavior & Ecosystem preferences
        AutoStartBox.IsChecked = StartupManager.IsAutoStartEnabled();
        StartMinimizedBox.IsChecked = _appPrefs.StartMinimized;
        CloseBehaviorBox.ItemsSource = CloseBehaviorNames;
        CloseBehaviorBox.SelectedIndex = Math.Clamp((int)_appPrefs.CloseBehavior, 0, CloseBehaviorNames.Length - 1);
        LowBatteryAlertBox.IsChecked = _appPrefs.LowBatteryAlert;
        FullBatteryAlertBox.IsChecked = _appPrefs.FullBatteryAlert;
        IdleAutoOffBox.IsChecked = _appPrefs.AutoIdleDim;
        IdleMinutesBox.Text = _appPrefs.IdleDimMinutes.ToString();
        NightEyeCareBox.IsChecked = _appPrefs.NightEyeCare;
        GlobalHotkeysBox.IsChecked = _appPrefs.EnableGlobalHotkeys;
        SmartScenesBox.IsChecked = _appPrefs.EnableSmartScenes;

        ApplyPrefsToLightingEngines();
        SyncIndicatorUiFromSettings(_appPrefs.Indicators);
        SyncScreenOptionControls(_screenOptions);
        SyncCompAudioControlsFromMeter(CurrentMeterOptions);
        SyncCompBoardControlsFromMain();
        UpdateCompBasePanels(CompBaseBox.SelectedIndex);
        UpdateCompTopPanels(CompTopBox.SelectedIndex);
        SelectLightingLeaf(_appPrefs.ActiveLightingLeaf);

        _syncingStudioUi = false;

        // Global Hotkeys (attached once HWND exists)
        _hotkeyManager.Triggered += OnGlobalHotkeyTriggered;
        SourceInitialized += (_, _) =>
        {
            _hotkeyManager.Attach(this);
            if (_appPrefs.EnableGlobalHotkeys)
            {
                _hotkeyManager.SetEnabled(true);
            }
        };

        // Render initial 24h wireless battery chart
        BatteryChartCanvas.SizeChanged += (_, _) => RenderBatteryChart();
        RenderBatteryChart();

        // Hook Pomodoro completion & UI countdown ticker (synced between Dashboard & Compositor)
        _dashboardControls.PomodoroCompleted += () => Dispatcher.InvokeAsync(() =>
        {
            if (_closed) return;
            SetPomodoroUiStatus("专注完成！", "开始专注");
            ShowToast("番茄钟专注时间已到，休息一下吧！", ToastKind.Success);
            (Application.Current as App)?.ShowTrayBalloon("Rainy75 番茄钟完成", "本轮专注已结束，键盘已亮起柔和绿光提醒。");
        });

        _pomodoroUiTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _pomodoroUiTimer.Tick += (_, _) =>
        {
            var pomo = _dashboardControls.SamplePomodoro();
            if (!pomo.Active)
            {
                _pomodoroUiTimer.Stop();
                SetPomodoroUiStatus("未开始", "开始专注");
                return;
            }
            var status = pomo.JustFinished
                ? "已完成"
                : $"{(int)pomo.Remaining.TotalMinutes:00}:{pomo.Remaining.Seconds:00}";
            SetPomodoroUiStatus(status, "停止专注");
        };

        // Wire Key Tester + Shortcut Recorder + Heatmap hits + Ctrl+Space guard
        PreviewKeyDown += OnStudioPreviewKeyDown;
        PreviewKeyUp += OnStudioPreviewKeyUp;

        // Wire Brush Drag Painting on LED keyboard buttons
        foreach (var (slot, btn) in _ledButtons)
        {
            var capturedSlot = slot;
            btn.MouseEnter += (_, _) =>
            {
                if (BrushPaintCheckBox.IsChecked != true) return;
                if (Mouse.LeftButton == MouseButtonState.Pressed) PaintSingleLedSlot(capturedSlot, erase: false);
                else if (Mouse.RightButton == MouseButtonState.Pressed) PaintSingleLedSlot(capturedSlot, erase: true);
            };
            btn.PreviewMouseRightButtonDown += (_, args) =>
            {
                if (BrushPaintCheckBox.IsChecked == true)
                {
                    args.Handled = true;
                    PaintSingleLedSlot(capturedSlot, erase: true);
                }
            };
        }

        UpdateScreenCropVisual(_screenOptions);
    }

    private void DisposeStudioFeatures()
    {
        _prefsSaveTimer?.Stop();
        _globalKeyHook?.Dispose();
        _globalKeyHook = null;
        _hotkeyManager.Dispose();
    }

    // ==================== FULL PERSISTENCE ACROSS REBUILDS & RESTARTS ====================

    private static AudioLightingOptions BuildAudioOptionsFromPrefs(AudioTuningSettings s)
    {
        var baseStyles = AudioLightingOptions.Default.Styles;
        var styles = new AudioStyle[4];
        for (var i = 0; i < 4; i++)
        {
            var p = s.Styles is { Length: > 0 } && i < s.Styles.Length ? s.Styles[i] : new AudioStylePrefs();
            var meter = new MeterOptions(
                GainDb: Math.Clamp(p.GainDb, -24, 36),
                GateDb: Math.Clamp(p.GateDb, -90, -12),
                ReleaseMs: Math.Clamp(p.ReleaseMs, 0, 2000),
                AttackMs: Math.Clamp(p.AttackMs, 0, 500),
                PeakHoldMs: Math.Clamp(p.PeakHoldMs, 0, 1500),
                Dynamics: Math.Clamp(p.Dynamics, 100, 220),
                Brightness: Math.Clamp(p.Brightness, 0, 100));
            styles[i] = new AudioStyle(
                Math.Clamp(p.Sampling, 0, 5),
                Math.Clamp(p.Phase, 0, 5),
                Math.Clamp(p.Amplitude, 0, 5)) { Tuning = meter };
        }
        if (styles.Length != baseStyles.Length) Array.Resize(ref styles, baseStyles.Length);
        var idle = new IdleLight(ParseHexRgbOr(s.IdleColorHex, 0xFFFFFF), Math.Clamp(s.IdleBrightness, 0, 100));
        return AudioLightingOptions.Default with
        {
            Group = Math.Clamp(s.Group, 0, 3),
            Idle = idle,
            Styles = styles
        };
    }

    private static AudioTuningSettings BuildAudioTuningFromOptions(AudioLightingOptions opt)
    {
        var styles = new AudioStylePrefs[4];
        for (var i = 0; i < 4; i++)
        {
            var st = opt.Styles[i];
            var m = st.Tuning ?? new MeterOptions(
                GainDb: 6 + st.Amplitude * 1.5,
                GateDb: -50 - st.Sampling * 2,
                ReleaseMs: 75 + st.Phase * 12);
            styles[i] = new AudioStylePrefs
            {
                Sampling = st.Sampling,
                Phase = st.Phase,
                Amplitude = st.Amplitude,
                GainDb = m.GainDb,
                GateDb = m.GateDb,
                ReleaseMs = m.ReleaseMs,
                AttackMs = m.AttackMs,
                PeakHoldMs = m.PeakHoldMs,
                Dynamics = m.Dynamics,
                Brightness = m.Brightness
            };
        }
        return new AudioTuningSettings
        {
            Group = opt.Group,
            IdleColorHex = $"#{opt.Idle.Color:X6}",
            IdleBrightness = opt.Idle.Brightness,
            Styles = styles
        };
    }

    private static ScreenOptions BuildScreenOptionsFromPrefs(ScreenAmbilightSettings s)
    {
        var left = Math.Clamp(s.Left, 0, 94);
        var right = Math.Clamp(s.Right, left + 6, 100);
        var top = Math.Clamp(s.Top, 0, 94);
        var bottom = Math.Clamp(s.Bottom, top + 6, 100);
        return new ScreenOptions(
            Spatial: s.Spatial,
            Left: left,
            Top: top,
            Right: right,
            Bottom: bottom,
            Brightness: Math.Clamp(s.Brightness, 10, 200),
            Saturation: Math.Clamp(s.Saturation, 0, 200),
            TransitionMs: Math.Clamp(s.TransitionMs, 0, 500));
    }

    private void SchedulePreferencesSave()
    {
        if (!IsInitialized || _syncingStudioUi || _closed) return;
        _prefsDirty = true;
        _prefsSaveTimer?.Stop();
        _prefsSaveTimer?.Start();
    }

    private void FlushPreferencesSave()
    {
        _prefsSaveTimer?.Stop();
        if (!_prefsDirty) return;
        _prefsDirty = false;
        CaptureAllPreferencesFromState();
        StartupManager.SavePreferences(_appPrefs);
    }

    private void SaveActiveLightingLeaf(string leaf)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        _appPrefs = _appPrefs with { ActiveLightingLeaf = leaf };
        SchedulePreferencesSave();
    }

    private void SaveActiveRealtimeMode(byte modeCode)
    {
        if (!IsInitialized || _closed) return;
        _appPrefs = _appPrefs with { ActiveRealtimeMode = modeCode };
        _prefsDirty = true;
        FlushPreferencesSave();
    }

    private void TryAutoResumeRealtimeOnce()
    {
        if (_autoResumedRealtimeOnce || _closed || _snapshot is null) return;
        _autoResumedRealtimeOnce = true;
        var mode = _appPrefs.ActiveRealtimeMode;
        if (mode is < 29 or > 34 || _realtime is not null) return;

        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            if (_closed || _snapshot is null || _realtime is not null) return;
            StartRealtimeByModeCode(mode);
        });
    }

    private void CaptureAllPreferencesFromState()
    {
        var pomoMins = int.TryParse(PomodoroMinutesBox.Text.Trim(), out var pm) && pm is >= 1 and <= 180 ? pm : 25;
        var idleMins = int.TryParse(IdleMinutesBox.Text.Trim(), out var im) && im is >= 1 and <= 240 ? im : _appPrefs.IdleDimMinutes;
        var ind = _appPrefs.Indicators with
        {
            ImeChineseColor = IndImeCnPicker.ColorHex,
            ImeEnglishColor = IndImeEnPicker.ColorHex,
            ImeEnglishTransparent = IndImeEnTransBox.IsChecked == true,
            ImeBrightness = (int)Math.Round(IndImeBrightSlider.Value),
            ImeKeySlot = (IndImeKeyBox.SelectedItem as SlotChoice)?.Slot ?? _appPrefs.Indicators.ImeKeySlot,
            CapsActiveColor = IndCapsColorPicker.ColorHex,
            CapsBreathing = IndCapsBreathBox.IsChecked == true,
            CapsBrightness = (int)Math.Round(IndCapsBrightSlider.Value),
            LowBatteryColor = IndLowBatColorPicker.ColorHex,
            LowBatteryKeySlot = (IndLowBatKeyBox.SelectedItem as SlotChoice)?.Slot ?? _appPrefs.Indicators.LowBatteryKeySlot,
            TelemetryWarnThreshold = (int)Math.Round(CompTelemetryWarnSlider.Value),
            TelemetryWarnColor = CompTelemetryWarnPicker.ColorHex
        };

        _appPrefs = _appPrefs with
        {
            StartMinimized = StartMinimizedBox.IsChecked == true,
            CloseBehavior = CloseBehaviorBox.SelectedIndex is >= 0 and <= 2 ? (CloseBehavior)CloseBehaviorBox.SelectedIndex : _appPrefs.CloseBehavior,
            LowBatteryAlert = LowBatteryAlertBox.IsChecked == true,
            FullBatteryAlert = FullBatteryAlertBox.IsChecked == true,
            LowBatteryThreshold = (int)Math.Round(IndLowBatThreshSlider.Value),
            AutoIdleDim = IdleAutoOffBox.IsChecked == true,
            IdleDimMinutes = idleMins,
            NightEyeCare = NightEyeCareBox.IsChecked == true,
            AudioPaletteIndex = Math.Clamp(AudioPaletteBox.SelectedIndex, 0, PaletteNames.Length - 1),
            CustomGradLow = CustomGradLowPicker.ColorHex,
            CustomGradMid = CustomGradMidPicker.ColorHex,
            CustomGradHigh = CustomGradHighPicker.ColorHex,
            AudioDeviceId = _selectedAudioDeviceId,
            ScreenMonitorIndex = _screenEnhance.MonitorIndex,
            ScreenHueBoost = _screenEnhance.HueBoostPercent,
            ScreenContrastGamma = _screenEnhance.ContrastGammaPercent,
            EnableGlobalHotkeys = GlobalHotkeysBox.IsChecked == true,
            EnableSmartScenes = SmartScenesBox.IsChecked == true,
            Indicators = ind,
            Compositor = new CompositorSettings
            {
                BaseLayerIndex = Math.Clamp(CompBaseBox.SelectedIndex, 0, CompBaseNames.Length - 1),
                TopLayerIndex = Math.Clamp(CompTopBox.SelectedIndex, 0, CompTopNames.Length - 1),
                GradStartColor = CompGradStartPicker.ColorHex,
                GradEndColor = CompGradEndPicker.ColorHex,
                GradDirectionIndex = Math.Clamp(CompGradDirBox.SelectedIndex, 0, GradientDirNames.Length - 1),
                BreathSpeed = (int)Math.Round(CompBreathSpeedSlider.Value),
                BaseBrightness = (int)Math.Round(CompBrightSlider.Value),
                AudioIdleTransparent = CompAudioIdleTransBox.IsChecked == true,
                TopBrightness = (int)Math.Round(CompTopBrightSlider.Value),
                ShowImeIndicator = CompImeBox.IsChecked == true,
                ShowCapsIndicator = CompCapsBox.IsChecked == true,
                ShowLowBatteryAlert = CompLowBatBox.IsChecked == true,
                BoardMode = _boardConfig.Mode,
                BoardBrightness = _boardConfig.Brightness,
                BoardSpeed = _boardConfig.Speed,
                BoardMulticolor = _boardConfig.Multicolor,
                BoardRightToLeft = _boardConfig.RightToLeft,
                BoardGroup = _boardConfig.Group,
                BoardColorHex = $"#{_boardConfig.BaseColor:X6}"
            },
            AudioTuning = BuildAudioTuningFromOptions(_audioOptions),
            Fft = new FftSettings
            {
                StyleIndex = Math.Clamp(FftStyleBox.SelectedIndex, 0, FftStyleNames.Length - 1),
                PaletteIndex = Math.Clamp(FftPaletteBox.SelectedIndex, 0, PaletteNames.Length - 1),
                Sensitivity = (int)Math.Round(FftSensSlider.Value),
                Brightness = (int)Math.Round(FftBrightSlider.Value)
            },
            Screen = new ScreenAmbilightSettings
            {
                Spatial = _screenOptions.Spatial,
                Left = _screenOptions.Left,
                Top = _screenOptions.Top,
                Right = _screenOptions.Right,
                Bottom = _screenOptions.Bottom,
                Brightness = _screenOptions.Brightness,
                Saturation = _screenOptions.Saturation,
                TransitionMs = _screenOptions.TransitionMs
            },
            Interactive = new InteractiveSettings
            {
                StyleIndex = Math.Clamp(InteractiveStyleBox.SelectedIndex, 0, InteractiveStyleNames.Length - 1),
                BaseColor = InteractiveBasePicker.ColorHex,
                AccentColor = InteractiveAccentPicker.ColorHex,
                RainbowAccent = InteractiveRainbowBox.IsChecked == true,
                Speed = (int)Math.Round(InteractiveSpeedSlider.Value),
                DecayMs = (int)Math.Round(InteractiveDecaySlider.Value),
                CooldownSeconds = (int)Math.Round(InteractiveCooldownSlider.Value),
                Brightness = (int)Math.Round(InteractiveBrightSlider.Value)
            },
            Dashboard = new DashboardSettings
            {
                MetricIndex = Math.Clamp(DashboardMetricBox.SelectedIndex, 0, DashboardMetricNames.Length - 1),
                EnableHeatmap = HeatmapModeBox.IsChecked == true,
                HeatmapPaletteIndex = Math.Clamp(CompHeatmapPaletteBox.SelectedIndex, 0, HeatmapPaletteNames.Length - 1),
                HeatmapIdleColor = CompHeatmapIdlePicker.ColorHex,
                PomodoroMinutes = pomoMins
            },
            CustomTools = new CustomToolSettings
            {
                CustomColorHex = CustomColorPicker.ColorHex,
                GradientStartHex = GradientStartPicker.ColorHex,
                GradientEndHex = GradientEndPicker.ColorHex,
                GradientDirectionIndex = Math.Clamp(GradientDirectionBox.SelectedIndex, 0, GradientDirNames.Length - 1),
                ZonePresetIndex = Math.Clamp(ZonePresetBox.SelectedIndex, 0, ZonePresetNames.Length - 1),
                CompCustomStartHex = CompCustomStartPicker.ColorHex,
                CompCustomEndHex = CompCustomEndPicker.ColorHex
            },
            ActiveLightingLeaf = _activeLightingLeaf
        };
    }

    private void OnCustomToolPickerChanged(object? sender, Color color) => SchedulePreferencesSave();

    private void OnCustomToolSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        _syncingStudioUi = true;
        if (ReferenceEquals(sender, CompCustomZoneBox) && CompCustomZoneBox.SelectedIndex >= 0)
            ZonePresetBox.SelectedIndex = CompCustomZoneBox.SelectedIndex;
        else if (ReferenceEquals(sender, ZonePresetBox) && ZonePresetBox.SelectedIndex >= 0)
            CompCustomZoneBox.SelectedIndex = ZonePresetBox.SelectedIndex;
        _syncingStudioUi = false;
        SchedulePreferencesSave();
    }

    private void OnPomodoroMinutesChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        _syncingStudioUi = true;
        CompPomodoroMinutesBox.Text = PomodoroMinutesBox.Text;
        _syncingStudioUi = false;
        SchedulePreferencesSave();
    }

    private void EnsureGlobalKeyHookStarted()
    {
        if (_globalKeyHook is not null) return;
        _globalKeyHook = new GlobalKeyHook();
        _globalKeyHook.KeyPressed += slot =>
        {
            _interactiveControls.RecordKeyPress(slot);
            _dashboardControls.RecordKeyHit(slot);
            _boardConfig.TriggerKey(slot);
        };
    }

    // ==================== TRAY INTEGRATION, BATTERY CURVE & DIAGNOSTICS ====================

    internal (bool RealtimeRunning, IReadOnlyList<(Guid Id, string Name)> Profiles) GetTrayMenuState()
    {
        var profiles = _catalog.Profiles.Select(p => (p.Id, p.Name)).ToArray();
        return (_realtime is not null, profiles);
    }

    internal void StopRealtimeFromTray() => StopRealtime(this, new RoutedEventArgs());

    internal async void ApplyManagedProfileFromTray(Guid profileId)
    {
        var match = _catalog.Profiles.FirstOrDefault(p => p.Id == profileId);
        if (match is null) return;
        UseProfile(match.Settings);
        ProfileListBox.SelectedItem = match;
        if (_snapshot is not null && match.Settings.UsbRevision == _snapshot.UsbRevision)
        {
            if (await ApplyProfileAsync(match.Settings.Copy(), $"已通过托盘切换到「{match.Name}」。"))
            {
                StartProfileRealtime(match.Settings);
                (Application.Current as App)?.ShowTrayBalloon("已切换配置档", $"当前生效：{match.Name}");
            }
        }
        else
        {
            ShowToast($"已载入草稿「{match.Name}」。", ToastKind.Success);
        }
    }

    private void OnSnapshotStudioSync(LegacyKeyboardSnapshot? snapshot)
    {
        var app = Application.Current as App;
        if (snapshot is null)
        {
            app?.UpdateTrayTooltip("Rainy75 键盘驱动 · 未连接");
            _lowBatteryNotified = false;
            DiagSummaryText.Text = "设备未连接";
            DiagSettingsHexBox.Text = "等待连接 Rainy75...";
            return;
        }

        app?.UpdateTrayTooltip($"Rainy75 · {snapshot.Connection} · 电量 {snapshot.BatteryPercent}%");
        _dashboardControls.BatteryPercent = snapshot.BatteryPercent;

        if (_appPrefs.LowBatteryAlert && snapshot.BatteryPercent > 0 &&
            snapshot.BatteryPercent <= _appPrefs.LowBatteryThreshold)
        {
            if (!_lowBatteryNotified)
            {
                _lowBatteryNotified = true;
                app?.ShowTrayBalloon("Rainy75 电量偏低", $"当前无线剩余电量 {snapshot.BatteryPercent}%，请及时充电。");
            }
        }
        else if (snapshot.BatteryPercent > _appPrefs.LowBatteryThreshold + 5)
        {
            _lowBatteryNotified = false;
        }

        if (_batteryHistory.Record(snapshot.BatteryPercent) && _appPrefs.FullBatteryAlert)
        {
            app?.ShowTrayBalloon("Rainy75 已充满电 (100%)", "无线电池已充满，可以拔下充电线保护电池寿命。");
        }
        RenderBatteryChart();

        var mappedLeds = snapshot.LedIndices.Count(i => i < LegacyKeyboardProtocol.KeyCount);
        var macroCount = snapshot.MacroReadError is null && snapshot.MacroCapacity > 0
            ? LegacyMacros.Decode(snapshot.MacroData, snapshot.MacroCapacity).Length : 0;
        DiagSummaryText.Text =
            $"连接方式：{snapshot.Connection}  ·  USB 修订：0x{snapshot.UsbRevision:X4}  ·  电量：{snapshot.BatteryPercent}%  ·  " +
            $"有效 LED 映射：{mappedLeds} 颗  ·  板载宏：{macroCount} 组（容量 {snapshot.MacroCapacity} 字节）";
        DiagSettingsHexBox.Text = string.Join(' ', snapshot.Settings.Select(b => $"{b:X2}"));
    }

    private void RenderBatteryChart()
    {
        if (BatteryChartCanvas is null || BatteryEstimateText is null) return;
        BatteryEstimateText.Text = _batteryHistory.EstimateRuntimeSummary();
        BatteryChartCanvas.Children.Clear();

        var w = BatteryChartCanvas.ActualWidth;
        var h = BatteryChartCanvas.ActualHeight;
        if (w < 40 || h < 24) return;

        var guide = new Line
        {
            X1 = 0, X2 = w, Y1 = h * 0.5, Y2 = h * 0.5,
            Stroke = (Brush)FindResource("BorderSubtleBrush"),
            StrokeDashArray = [3, 3],
            StrokeThickness = 1
        };
        BatteryChartCanvas.Children.Add(guide);

        var samples = _batteryHistory.Samples;
        if (samples.Count == 0)
        {
            var hint = new TextBlock
            {
                Text = "连接键盘后将自动记录近 24 小时电量曲线",
                FontSize = 11.5,
                Foreground = (Brush)FindResource("TextTertiaryBrush")
            };
            Canvas.SetLeft(hint, 8);
            Canvas.SetTop(hint, h * 0.5 - 8);
            BatteryChartCanvas.Children.Add(hint);
            return;
        }

        var poly = new Polyline
        {
            Stroke = (Brush)FindResource("AccentBrush"),
            StrokeThickness = 2.2,
            StrokeLineJoin = PenLineJoin.Round
        };

        var start = samples[0].Timestamp;
        var spanSec = Math.Max(60.0, (samples[^1].Timestamp - start).TotalSeconds);
        for (var i = 0; i < samples.Count; i++)
        {
            var x = samples.Count == 1 ? w * 0.5 : ((samples[i].Timestamp - start).TotalSeconds / spanSec) * (w - 16) + 8;
            var y = (1.0 - Math.Clamp(samples[i].Percent, 0, 100) / 100.0) * (h - 16) + 8;
            poly.Points.Add(new Point(x, y));
        }
        BatteryChartCanvas.Children.Add(poly);

        var lastPt = poly.Points[^1];
        var dot = new Ellipse { Width = 7, Height = 7, Fill = (Brush)FindResource("SuccessBrush") };
        Canvas.SetLeft(dot, lastPt.X - 3.5);
        Canvas.SetTop(dot, lastPt.Y - 3.5);
        BatteryChartCanvas.Children.Add(dot);
    }

    // ==================== AUDIO DEVICES, PALETTES & CUSTOM 3-STOP GRADIENT ====================

    private void PopulateAudioDevices()
    {
        var devices = WaveLoopback.EnumerateOutputDevices();
        var matchIdx = 0;
        if (!string.IsNullOrWhiteSpace(_selectedAudioDeviceId))
        {
            for (var i = 0; i < devices.Count; i++)
            {
                if (string.Equals(devices[i].Id, _selectedAudioDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    matchIdx = i;
                    break;
                }
            }
        }
        AudioDeviceBox.ItemsSource = devices;
        AudioDeviceBox.SelectedIndex = matchIdx;
        CompTopAudioDeviceBox.ItemsSource = devices;
        CompTopAudioDeviceBox.SelectedIndex = matchIdx;
        CompFftAudioDeviceBox.ItemsSource = devices;
        CompFftAudioDeviceBox.SelectedIndex = matchIdx;

        _selectedAudioDeviceId = devices[matchIdx].Id;
        _fftControls.AudioDeviceId = _selectedAudioDeviceId;
        _compositeControls.AudioDeviceId = _selectedAudioDeviceId;
    }

    private void RefreshAudioDevices(object sender, RoutedEventArgs e)
    {
        _syncingStudioUi = true;
        PopulateAudioDevices();
        _syncingStudioUi = false;
        ShowToast("已刷新系统音频输出设备列表。", ToastKind.Info);
    }

    private void OnAudioDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi || AudioDeviceBox.SelectedItem is not AudioEndpointInfo info) return;
        ApplySelectedAudioDevice(info);
    }

    private void OnCompAudioDeviceSyncChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi || sender is not ComboBox { SelectedItem: AudioEndpointInfo info }) return;
        ApplySelectedAudioDevice(info);
    }

    private void ApplySelectedAudioDevice(AudioEndpointInfo info)
    {
        _selectedAudioDeviceId = info.Id;
        _fftControls.AudioDeviceId = info.Id;
        _compositeControls.AudioDeviceId = info.Id;

        _syncingStudioUi = true;
        AudioDeviceBox.SelectedItem = info;
        CompTopAudioDeviceBox.SelectedItem = info;
        CompFftAudioDeviceBox.SelectedItem = info;
        _syncingStudioUi = false;

        _appPrefs = _appPrefs with { AudioDeviceId = info.Id };
        StartupManager.SavePreferences(_appPrefs);

        if (_realtime is not null)
        {
            if (_activeRealtimeMode == 29 && _draft is not null) _ = StartAudioAsync(_draft);
            else if (_activeRealtimeMode == 31) StartFftSpectrum(this, new RoutedEventArgs());
        }
        ShowToast($"音频监听设备已切换为「{info.Name}」。", ToastKind.Success);
    }

    private void SyncAudioAdvancedSliders(MeterOptions meter)
    {
        if (AudioAttackSlider is null) return;
        _syncingStudioUi = true;
        AudioAttackSlider.Value = meter.AttackMs;
        AudioPeakHoldSlider.Value = meter.PeakHoldMs;
        AudioDynamicsSlider.Value = meter.Dynamics;
        AudioMeterBrightSlider.Value = meter.Brightness;
        AudioAttackText.Text = $"{meter.AttackMs} ms";
        AudioPeakHoldText.Text = $"{meter.PeakHoldMs} ms";
        AudioDynamicsText.Text = $"{meter.Dynamics}%";
        AudioMeterBrightText.Text = $"{meter.Brightness}%";
        _syncingStudioUi = false;
    }

    private void OnAudioAdvancedChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || _syncingStudioUi || _loadingAudioOptions) return;
        var current = CurrentMeterOptions;
        var updated = current with
        {
            AttackMs = (int)Math.Round(AudioAttackSlider.Value),
            PeakHoldMs = (int)Math.Round(AudioPeakHoldSlider.Value),
            Dynamics = (int)Math.Round(AudioDynamicsSlider.Value),
            Brightness = (int)Math.Round(AudioMeterBrightSlider.Value)
        };
        AudioAttackText.Text = $"{updated.AttackMs} ms";
        AudioPeakHoldText.Text = $"{updated.PeakHoldMs} ms";
        AudioDynamicsText.Text = $"{updated.Dynamics}%";
        AudioMeterBrightText.Text = $"{updated.Brightness}%";
        SetMeterOptions(updated);
    }

    private void OnAudioPaletteChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi || AudioPaletteBox.SelectedIndex < 0) return;
        ApplySharedTopPalette(AudioPaletteBox.SelectedIndex, notifyToast: _audioBoard is not null);
    }

    private void OnCompTopPaletteSyncChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi || CompPaletteBox.SelectedIndex < 0) return;
        ApplySharedTopPalette(CompPaletteBox.SelectedIndex, notifyToast: false);
    }

    private void ApplySharedTopPalette(int index, bool notifyToast)
    {
        _selectedAudioPalette = (MeterPalette)index;
        _compositeControls.TopPalette = _selectedAudioPalette;
        _dashboardControls.TopPalette = _selectedAudioPalette;

        _syncingStudioUi = true;
        AudioPaletteBox.SelectedIndex = index;
        CompPaletteBox.SelectedIndex = index;
        _syncingStudioUi = false;

        var isCustom = _selectedAudioPalette == MeterPalette.Custom;
        CustomAudioGradientPanel.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
        CompTopCustomGradRow.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;

        _appPrefs = _appPrefs with { AudioPaletteIndex = index };
        StartupManager.SavePreferences(_appPrefs);

        if (_audioBoard is { } board)
        {
            board.Palette = _selectedAudioPalette;
            board.CustomGradient = _customGradient;
            if (notifyToast) ShowToast($"音量条配色已切换为「{PaletteNames[index]}」。", ToastKind.Success);
        }
    }

    private void OnCustomGradientPickerChanged(object? sender, Color color)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        _syncingStudioUi = true;
        CompTopGradLowPicker.ColorHex = CustomGradLowPicker.ColorHex;
        CompTopGradMidPicker.ColorHex = CustomGradMidPicker.ColorHex;
        CompTopGradHighPicker.ColorHex = CustomGradHighPicker.ColorHex;
        _syncingStudioUi = false;
        CommitCustomGradientFromPickers();
    }

    private void OnCompCustomGradPickerChanged(object? sender, Color color)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        _syncingStudioUi = true;
        CustomGradLowPicker.ColorHex = CompTopGradLowPicker.ColorHex;
        CustomGradMidPicker.ColorHex = CompTopGradMidPicker.ColorHex;
        CustomGradHighPicker.ColorHex = CompTopGradHighPicker.ColorHex;
        _syncingStudioUi = false;
        CommitCustomGradientFromPickers();
    }

    private void CommitCustomGradientFromPickers()
    {
        RebuildCustomGradientFromPickers();
        _appPrefs = _appPrefs with
        {
            CustomGradLow = CustomGradLowPicker.ColorHex,
            CustomGradMid = CustomGradMidPicker.ColorHex,
            CustomGradHigh = CustomGradHighPicker.ColorHex
        };
        StartupManager.SavePreferences(_appPrefs);
    }

    private void RebuildCustomGradientFromPickers()
    {
        _customGradient = new CustomGradientSpec(
            CustomGradLowPicker.SelectedRgb,
            CustomGradMidPicker.SelectedRgb,
            CustomGradHighPicker.SelectedRgb);
        _fftControls.CustomGradient = _customGradient;
        _compositeControls.CustomGradient = _customGradient;
        _dashboardControls.CustomGradient = _customGradient;
        if (_audioBoard is { } board) board.CustomGradient = _customGradient;
    }

    private static uint PackRgb(Color c) => (uint)(c.R << 16 | c.G << 8 | c.B);

    // ==================== FFT MULTI-BAND SPECTRUM (SHARED WITH COMPOSITOR) ====================

    private void OnFftControlChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        if (FftStyleBox.SelectedIndex >= 0) _fftControls.Style = (FftVisualStyle)FftStyleBox.SelectedIndex;
        if (FftPaletteBox.SelectedIndex >= 0) _fftControls.Palette = (MeterPalette)FftPaletteBox.SelectedIndex;
        _fftControls.CustomGradient = _customGradient;
        _fftControls.AudioDeviceId = _selectedAudioDeviceId;
        _fftControls.Sensitivity = (int)Math.Round(FftSensSlider.Value);
        _fftControls.Brightness = (int)Math.Round(FftBrightSlider.Value);
        FftSensText.Text = $"{_fftControls.Sensitivity}";
        FftBrightText.Text = $"{_fftControls.Brightness}%";

        _syncingStudioUi = true;
        CompFftStyleBox.SelectedIndex = (int)_fftControls.Style;
        CompFftPaletteBox.SelectedIndex = (int)_fftControls.Palette;
        CompFftSensSlider.Value = _fftControls.Sensitivity;
        CompFftBrightSlider.Value = _fftControls.Brightness;
        CompFftSensText.Text = $"{_fftControls.Sensitivity}";
        CompFftBrightText.Text = $"{_fftControls.Brightness}%";
        _syncingStudioUi = false;
        SchedulePreferencesSave();
    }

    private void OnCompFftSyncChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        if (CompFftStyleBox.SelectedIndex >= 0) _fftControls.Style = (FftVisualStyle)CompFftStyleBox.SelectedIndex;
        if (CompFftPaletteBox.SelectedIndex >= 0) _fftControls.Palette = (MeterPalette)CompFftPaletteBox.SelectedIndex;
        _fftControls.CustomGradient = _customGradient;
        _fftControls.AudioDeviceId = _selectedAudioDeviceId;
        _fftControls.Sensitivity = (int)Math.Round(CompFftSensSlider.Value);
        _fftControls.Brightness = (int)Math.Round(CompFftBrightSlider.Value);
        CompFftSensText.Text = $"{_fftControls.Sensitivity}";
        CompFftBrightText.Text = $"{_fftControls.Brightness}%";

        _syncingStudioUi = true;
        FftStyleBox.SelectedIndex = (int)_fftControls.Style;
        FftPaletteBox.SelectedIndex = (int)_fftControls.Palette;
        FftSensSlider.Value = _fftControls.Sensitivity;
        FftBrightSlider.Value = _fftControls.Brightness;
        FftSensText.Text = $"{_fftControls.Sensitivity}";
        FftBrightText.Text = $"{_fftControls.Brightness}%";
        _syncingStudioUi = false;
        SchedulePreferencesSave();
    }

    private async void StartFftSpectrum(object sender, RoutedEventArgs e)
    {
        OnFftControlChanged(sender, e);
        if (_draft is not null) _draft = _draft with { RealtimeMode = 31 };
        await StartRealtimeAsync("FFT 多频段频谱", 31, points => new FftSpectrumSource(points, _fftControls));
    }

    // ==================== SCREEN AMBILIGHT: MULTI-MONITOR, VISUAL CROP & SYNC ====================

    private void PopulateMonitors()
    {
        var monitors = ScreenColorSource.EnumerateMonitors();
        var idx = _appPrefs.ScreenMonitorIndex is >= 0 && _appPrefs.ScreenMonitorIndex < monitors.Count
            ? _appPrefs.ScreenMonitorIndex
            : Math.Max(0, monitors.ToList().FindIndex(m => m.IsPrimary));
        ScreenMonitorBox.ItemsSource = monitors;
        ScreenMonitorBox.SelectedIndex = idx;
        CompScreenMonitorBox.ItemsSource = monitors;
        CompScreenMonitorBox.SelectedIndex = idx;
        _screenEnhance.MonitorIndex = idx;
    }

    private void OnScreenMonitorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi || ScreenMonitorBox.SelectedIndex < 0) return;
        ApplySelectedMonitor(ScreenMonitorBox.SelectedIndex);
    }

    private void ApplySelectedMonitor(int idx)
    {
        _screenEnhance.MonitorIndex = idx;
        _syncingStudioUi = true;
        ScreenMonitorBox.SelectedIndex = idx;
        CompScreenMonitorBox.SelectedIndex = idx;
        _syncingStudioUi = false;
        _appPrefs = _appPrefs with { ScreenMonitorIndex = idx };
        StartupManager.SavePreferences(_appPrefs);
        RefreshScreenPreview(this, new RoutedEventArgs());
    }

    private void EnsureScreenPreviewInitialized()
    {
        if (_screenPreviewLoaded) return;
        _screenPreviewLoaded = true;
        RefreshScreenPreview(this, new RoutedEventArgs());
    }

    private void RefreshScreenPreview(object sender, RoutedEventArgs e)
    {
        if (ScreenPreviewImage is null) return;
        var bmp = ScreenColorSource.TryCapturePreviewBitmap(_screenEnhance.MonitorIndex);
        if (bmp is not null) ScreenPreviewImage.Source = bmp;
        UpdateScreenCropVisual(_screenOptions);
    }

    private void ResetScreenCrop(object sender, RoutedEventArgs e)
    {
        _syncingStudioUi = true;
        ScreenCropBox.SelectedIndex = 0;
        CompScreenCropBox.SelectedIndex = 0;
        _syncingStudioUi = false;
        SetScreenOptions(_screenOptions with { Left = 0, Top = 0, Right = 100, Bottom = 100 });
        UpdateScreenCropVisual(_screenOptions);
    }

    private void OnScreenCropMouseDown(object sender, MouseButtonEventArgs e)
    {
        _cropDragging = true;
        _cropDragStart = e.GetPosition(ScreenCropCanvas);
        ScreenCropCanvas.CaptureMouse();
    }

    private void OnScreenCropMouseMove(object sender, MouseEventArgs e)
    {
        if (!_cropDragging) return;
        ApplyDragCrop(e.GetPosition(ScreenCropCanvas));
    }

    private void OnScreenCropMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_cropDragging) return;
        _cropDragging = false;
        ScreenCropCanvas.ReleaseMouseCapture();
        ApplyDragCrop(e.GetPosition(ScreenCropCanvas));
    }

    private void ApplyDragCrop(Point current)
    {
        var cw = Math.Max(1.0, ScreenCropCanvas.ActualWidth);
        var ch = Math.Max(1.0, ScreenCropCanvas.ActualHeight);
        var x1 = Math.Clamp(_cropDragStart.X, 0, cw);
        var y1 = Math.Clamp(_cropDragStart.Y, 0, ch);
        var x2 = Math.Clamp(current.X, 0, cw);
        var y2 = Math.Clamp(current.Y, 0, ch);

        var left = (int)Math.Round(Math.Min(x1, x2) / cw * 100.0);
        var right = (int)Math.Round(Math.Max(x1, x2) / cw * 100.0);
        var top = (int)Math.Round(Math.Min(y1, y2) / ch * 100.0);
        var bottom = (int)Math.Round(Math.Max(y1, y2) / ch * 100.0);

        if (right - left < 6 || bottom - top < 6) return;
        left = Math.Clamp(left, 0, 94);
        right = Math.Clamp(right, left + 6, 100);
        top = Math.Clamp(top, 0, 94);
        bottom = Math.Clamp(bottom, top + 6, 100);

        _syncingStudioUi = true;
        ScreenCropBox.SelectedIndex = 3;
        CompScreenCropBox.SelectedIndex = 3;
        _syncingStudioUi = false;

        var updated = _screenOptions with { Left = left, Top = top, Right = right, Bottom = bottom };
        SetScreenOptions(updated);
        UpdateScreenCropVisual(updated);
    }

    private void UpdateScreenCropVisual(ScreenOptions opt)
    {
        if (ScreenCropRectBorder is null || ScreenCropBoundsText is null) return;
        const double cw = 256.0, ch = 144.0;
        Canvas.SetLeft(ScreenCropRectBorder, cw * opt.Left / 100.0);
        Canvas.SetTop(ScreenCropRectBorder, ch * opt.Top / 100.0);
        ScreenCropRectBorder.Width = Math.Max(8, cw * (opt.Right - opt.Left) / 100.0);
        ScreenCropRectBorder.Height = Math.Max(8, ch * (opt.Bottom - opt.Top) / 100.0);
        ScreenCropBoundsText.Text = $"当前范围：左 {opt.Left}% · 上 {opt.Top}% · 右 {opt.Right}% · 下 {opt.Bottom}%";
    }

    private void SyncScreenOptionControls(ScreenOptions options)
    {
        if (ScreenModeBox is null) return;
        _syncingStudioUi = true;
        var modeIdx = options.Spatial ? 0 : 1;
        var cropIdx = (options.Left, options.Top, options.Right, options.Bottom) switch
        {
            (0, 0, 100, 100) => 0,
            (0, 12, 100, 88) => 1,
            (15, 15, 85, 85) => 2,
            _ => 3
        };
        ScreenModeBox.SelectedIndex = modeIdx;
        ScreenCropBox.SelectedIndex = cropIdx;
        ScreenBrightSlider.Value = options.Brightness;
        ScreenSatSlider.Value = options.Saturation;
        ScreenSmoothSlider.Value = options.TransitionMs;
        ScreenBrightText.Text = $"{options.Brightness}%";
        ScreenSatText.Text = $"{options.Saturation}%";
        ScreenSmoothText.Text = $"{options.TransitionMs} ms";
        SyncCompScreenControlsFromOptions(options);
        _syncingStudioUi = false;
        UpdateScreenCropVisual(options);
    }

    private void SyncCompScreenControlsFromOptions(ScreenOptions options)
    {
        if (CompScreenModeBox is null) return;
        CompScreenModeBox.SelectedIndex = options.Spatial ? 0 : 1;
        CompScreenCropBox.SelectedIndex = (options.Left, options.Top, options.Right, options.Bottom) switch
        {
            (0, 0, 100, 100) => 0,
            (0, 12, 100, 88) => 1,
            (15, 15, 85, 85) => 2,
            _ => 3
        };
        CompScreenSatSlider.Value = options.Saturation;
        CompScreenSatText.Text = $"{options.Saturation}%";
        CompScreenHueSlider.Value = _screenEnhance.HueBoostPercent;
        CompScreenHueText.Text = $"{_screenEnhance.HueBoostPercent}%";
        CompScreenContrastSlider.Value = _screenEnhance.ContrastGammaPercent;
        CompScreenContrastText.Text = $"{_screenEnhance.ContrastGammaPercent}%";
    }

    private void OnScreenOptionsChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        var spatial = ScreenModeBox.SelectedIndex != 1;
        var (left, top, right, bottom) = ScreenCropBox.SelectedIndex switch
        {
            0 => (0, 0, 100, 100),
            1 => (0, 12, 100, 88),
            2 => (15, 15, 85, 85),
            _ => (_screenOptions.Left, _screenOptions.Top, _screenOptions.Right, _screenOptions.Bottom)
        };
        var bright = (int)Math.Round(ScreenBrightSlider.Value);
        var sat = (int)Math.Round(ScreenSatSlider.Value);
        var smooth = (int)Math.Round(ScreenSmoothSlider.Value);

        ScreenBrightText.Text = $"{bright}%";
        ScreenSatText.Text = $"{sat}%";
        ScreenSmoothText.Text = $"{smooth} ms";

        var updated = new ScreenOptions(spatial, left, top, right, bottom, bright, sat, smooth);
        SetScreenOptions(updated);
        _syncingStudioUi = true;
        SyncCompScreenControlsFromOptions(updated);
        _syncingStudioUi = false;
        UpdateScreenCropVisual(updated);
    }

    private void OnScreenEnhanceChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        _screenEnhance.HueBoostPercent = (int)Math.Round(ScreenHueBoostSlider.Value);
        _screenEnhance.ContrastGammaPercent = (int)Math.Round(ScreenContrastSlider.Value);
        ScreenHueBoostText.Text = $"{_screenEnhance.HueBoostPercent}%";
        ScreenContrastText.Text = $"{_screenEnhance.ContrastGammaPercent}%";

        _syncingStudioUi = true;
        CompScreenHueSlider.Value = _screenEnhance.HueBoostPercent;
        CompScreenHueText.Text = $"{_screenEnhance.HueBoostPercent}%";
        CompScreenContrastSlider.Value = _screenEnhance.ContrastGammaPercent;
        CompScreenContrastText.Text = $"{_screenEnhance.ContrastGammaPercent}%";
        _syncingStudioUi = false;

        _appPrefs = _appPrefs with
        {
            ScreenHueBoost = _screenEnhance.HueBoostPercent,
            ScreenContrastGamma = _screenEnhance.ContrastGammaPercent
        };
        StartupManager.SavePreferences(_appPrefs);
    }

    private void OnCompScreenSyncChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        if (ReferenceEquals(sender, CompScreenMonitorBox) && CompScreenMonitorBox.SelectedIndex >= 0)
        {
            ApplySelectedMonitor(CompScreenMonitorBox.SelectedIndex);
            return;
        }

        var spatial = CompScreenModeBox.SelectedIndex != 1;
        var (left, top, right, bottom) = CompScreenCropBox.SelectedIndex switch
        {
            0 => (0, 0, 100, 100),
            1 => (0, 12, 100, 88),
            2 => (15, 15, 85, 85),
            _ => (_screenOptions.Left, _screenOptions.Top, _screenOptions.Right, _screenOptions.Bottom)
        };
        var sat = (int)Math.Round(CompScreenSatSlider.Value);
        var updated = _screenOptions with
        {
            Spatial = spatial, Left = left, Top = top, Right = right, Bottom = bottom, Saturation = sat
        };
        _screenEnhance.HueBoostPercent = (int)Math.Round(CompScreenHueSlider.Value);
        _screenEnhance.ContrastGammaPercent = (int)Math.Round(CompScreenContrastSlider.Value);

        _syncingStudioUi = true;
        CompScreenSatText.Text = $"{sat}%";
        CompScreenHueText.Text = $"{_screenEnhance.HueBoostPercent}%";
        CompScreenContrastText.Text = $"{_screenEnhance.ContrastGammaPercent}%";
        ScreenHueBoostSlider.Value = _screenEnhance.HueBoostPercent;
        ScreenHueBoostText.Text = $"{_screenEnhance.HueBoostPercent}%";
        ScreenContrastSlider.Value = _screenEnhance.ContrastGammaPercent;
        ScreenContrastText.Text = $"{_screenEnhance.ContrastGammaPercent}%";
        _syncingStudioUi = false;

        SetScreenOptions(updated);
        SyncScreenOptionControls(updated);
        _appPrefs = _appPrefs with
        {
            ScreenHueBoost = _screenEnhance.HueBoostPercent,
            ScreenContrastGamma = _screenEnhance.ContrastGammaPercent
        };
        StartupManager.SavePreferences(_appPrefs);
    }

    // ==================== GLOBAL INTERACTIVE TYPING (SHARED WITH COMPOSITOR) ====================

    private void OnInteractivePickerChanged(object? sender, Color color)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        _interactiveControls.BaseColor = InteractiveBasePicker.SelectedRgb;
        _interactiveControls.AccentColor = InteractiveAccentPicker.SelectedRgb;

        _syncingStudioUi = true;
        CompInterBasePicker.ColorHex = InteractiveBasePicker.ColorHex;
        CompInterAccentPicker.ColorHex = InteractiveAccentPicker.ColorHex;
        _syncingStudioUi = false;
        SchedulePreferencesSave();
    }

    private void OnCompInterPickerChanged(object? sender, Color color)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        _interactiveControls.BaseColor = CompInterBasePicker.SelectedRgb;
        _interactiveControls.AccentColor = CompInterAccentPicker.SelectedRgb;

        _syncingStudioUi = true;
        InteractiveBasePicker.ColorHex = CompInterBasePicker.ColorHex;
        InteractiveAccentPicker.ColorHex = CompInterAccentPicker.ColorHex;
        _syncingStudioUi = false;
        SchedulePreferencesSave();
    }

    private void OnInteractiveChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        if (InteractiveStyleBox.SelectedIndex >= 0)
            _interactiveControls.Style = (InteractiveStyle)InteractiveStyleBox.SelectedIndex;
        _interactiveControls.RainbowAccent = InteractiveRainbowBox.IsChecked == true;
        _interactiveControls.Speed = (int)Math.Round(InteractiveSpeedSlider.Value);
        _interactiveControls.DecayMs = (int)Math.Round(InteractiveDecaySlider.Value);
        _interactiveControls.CooldownSeconds = (int)Math.Round(InteractiveCooldownSlider.Value);
        _interactiveControls.Brightness = (int)Math.Round(InteractiveBrightSlider.Value);
        _interactiveControls.BaseColor = InteractiveBasePicker.SelectedRgb;
        _interactiveControls.AccentColor = InteractiveAccentPicker.SelectedRgb;

        InteractiveSpeedText.Text = $"{_interactiveControls.Speed}%";
        InteractiveDecayText.Text = $"{_interactiveControls.DecayMs} ms";
        InteractiveCooldownText.Text = $"{_interactiveControls.CooldownSeconds} 秒";
        InteractiveBrightText.Text = $"{_interactiveControls.Brightness}%";

        _syncingStudioUi = true;
        CompInterStyleBox.SelectedIndex = (int)_interactiveControls.Style;
        CompInterRainbowBox.IsChecked = _interactiveControls.RainbowAccent;
        CompInterSpeedSlider.Value = _interactiveControls.Speed;
        CompInterCoolSlider.Value = _interactiveControls.CooldownSeconds;
        CompInterBrightSlider.Value = _interactiveControls.Brightness;
        CompInterSpeedText.Text = $"{_interactiveControls.Speed}%";
        CompInterCoolText.Text = $"{_interactiveControls.CooldownSeconds} 秒";
        CompInterBrightText.Text = $"{_interactiveControls.Brightness}%";
        _syncingStudioUi = false;
        SchedulePreferencesSave();
    }

    private void OnCompInterSyncChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        if (CompInterStyleBox.SelectedIndex >= 0)
            _interactiveControls.Style = (InteractiveStyle)CompInterStyleBox.SelectedIndex;
        _interactiveControls.RainbowAccent = CompInterRainbowBox.IsChecked == true;
        _interactiveControls.Speed = (int)Math.Round(CompInterSpeedSlider.Value);
        _interactiveControls.CooldownSeconds = (int)Math.Round(CompInterCoolSlider.Value);
        _interactiveControls.Brightness = (int)Math.Round(CompInterBrightSlider.Value);
        _interactiveControls.BaseColor = CompInterBasePicker.SelectedRgb;
        _interactiveControls.AccentColor = CompInterAccentPicker.SelectedRgb;

        CompInterSpeedText.Text = $"{_interactiveControls.Speed}%";
        CompInterCoolText.Text = $"{_interactiveControls.CooldownSeconds} 秒";
        CompInterBrightText.Text = $"{_interactiveControls.Brightness}%";

        _syncingStudioUi = true;
        InteractiveStyleBox.SelectedIndex = (int)_interactiveControls.Style;
        InteractiveRainbowBox.IsChecked = _interactiveControls.RainbowAccent;
        InteractiveSpeedSlider.Value = _interactiveControls.Speed;
        InteractiveCooldownSlider.Value = _interactiveControls.CooldownSeconds;
        InteractiveBrightSlider.Value = _interactiveControls.Brightness;
        InteractiveSpeedText.Text = $"{_interactiveControls.Speed}%";
        InteractiveCooldownText.Text = $"{_interactiveControls.CooldownSeconds} 秒";
        InteractiveBrightText.Text = $"{_interactiveControls.Brightness}%";
        _syncingStudioUi = false;
        SchedulePreferencesSave();
    }

    private async void StartInteractiveLighting(object sender, RoutedEventArgs e)
    {
        OnInteractiveChanged(sender, e);
        EnsureGlobalKeyHookStarted();
        if (_draft is not null) _draft = _draft with { RealtimeMode = 33 };
        await StartRealtimeAsync("全系统打字互动", 33, points => new InteractiveTypingSource(points, _interactiveControls));
    }

    // ==================== DESKTOP DASHBOARD, POMODORO & STATUS INDICATOR CUSTOMIZATION ====================

    private void OnDashboardOptionChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        if (DashboardMetricBox.SelectedIndex >= 0)
        {
            _dashboardControls.Telemetry = (TelemetryMetric)DashboardMetricBox.SelectedIndex;
        }
        _dashboardControls.Indicators.ShowImeIndicator = ImeIndicatorBox.IsChecked == true;
        _dashboardControls.Indicators.ShowCapsIndicator = CapsIndicatorBox.IsChecked == true;
        _dashboardControls.EnableHeatmap = HeatmapModeBox.IsChecked == true;

        _syncingStudioUi = true;
        CompImeBox.IsChecked = _dashboardControls.Indicators.ShowImeIndicator;
        CompCapsBox.IsChecked = _dashboardControls.Indicators.ShowCapsIndicator;
        _syncingStudioUi = false;
        SchedulePreferencesSave();
    }

    private void OnCompLayer3ToggleChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        _dashboardControls.Indicators.ShowImeIndicator = CompImeBox.IsChecked == true;
        _dashboardControls.Indicators.ShowCapsIndicator = CompCapsBox.IsChecked == true;
        _dashboardControls.Indicators.ShowLowBatteryAlert = CompLowBatBox.IsChecked == true;

        _syncingStudioUi = true;
        ImeIndicatorBox.IsChecked = _dashboardControls.Indicators.ShowImeIndicator;
        CapsIndicatorBox.IsChecked = _dashboardControls.Indicators.ShowCapsIndicator;
        _syncingStudioUi = false;
        SchedulePreferencesSave();
    }

    private void OnIndicatorPickerChanged(object? sender, Color color)
    {
        if (!IsInitialized || _syncingStudioUi) return;

        // Sync matching pickers across Dashboard and Compositor
        _syncingStudioUi = true;
        if (ReferenceEquals(sender, DashImeCnPicker)) IndImeCnPicker.ColorHex = DashImeCnPicker.ColorHex;
        else if (ReferenceEquals(sender, IndImeCnPicker)) DashImeCnPicker.ColorHex = IndImeCnPicker.ColorHex;
        else if (ReferenceEquals(sender, DashImeEnPicker)) IndImeEnPicker.ColorHex = DashImeEnPicker.ColorHex;
        else if (ReferenceEquals(sender, IndImeEnPicker)) DashImeEnPicker.ColorHex = IndImeEnPicker.ColorHex;
        else if (ReferenceEquals(sender, DashCapsPicker)) IndCapsColorPicker.ColorHex = DashCapsPicker.ColorHex;
        else if (ReferenceEquals(sender, IndCapsColorPicker)) DashCapsPicker.ColorHex = IndCapsColorPicker.ColorHex;
        else if (ReferenceEquals(sender, DashLowBatPicker)) IndLowBatColorPicker.ColorHex = DashLowBatPicker.ColorHex;
        else if (ReferenceEquals(sender, IndLowBatColorPicker)) DashLowBatPicker.ColorHex = IndLowBatColorPicker.ColorHex;
        else if (ReferenceEquals(sender, DashHeatmapIdlePicker)) CompHeatmapIdlePicker.ColorHex = DashHeatmapIdlePicker.ColorHex;
        else if (ReferenceEquals(sender, CompHeatmapIdlePicker)) DashHeatmapIdlePicker.ColorHex = CompHeatmapIdlePicker.ColorHex;
        _syncingStudioUi = false;

        CommitIndicatorCustomization();
    }

    private void OnIndicatorOptionChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;

        _syncingStudioUi = true;
        if (ReferenceEquals(sender, DashImeEnTransBox)) IndImeEnTransBox.IsChecked = DashImeEnTransBox.IsChecked;
        else if (ReferenceEquals(sender, IndImeEnTransBox)) DashImeEnTransBox.IsChecked = IndImeEnTransBox.IsChecked;
        else if (ReferenceEquals(sender, DashCapsBreathBox)) IndCapsBreathBox.IsChecked = DashCapsBreathBox.IsChecked;
        else if (ReferenceEquals(sender, IndCapsBreathBox)) DashCapsBreathBox.IsChecked = IndCapsBreathBox.IsChecked;
        else if (ReferenceEquals(sender, DashImeKeyBox)) IndImeKeyBox.SelectedIndex = DashImeKeyBox.SelectedIndex;
        else if (ReferenceEquals(sender, IndImeKeyBox)) DashImeKeyBox.SelectedIndex = IndImeKeyBox.SelectedIndex;
        _syncingStudioUi = false;

        CommitIndicatorCustomization();
    }

    private void OnIndicatorSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        IndImeBrightText.Text = $"{(int)Math.Round(IndImeBrightSlider.Value)}%";
        IndCapsBrightText.Text = $"{(int)Math.Round(IndCapsBrightSlider.Value)}%";
        IndLowBatThreshText.Text = $"{(int)Math.Round(IndLowBatThreshSlider.Value)}%";
        CommitIndicatorCustomization();
    }

    private void CommitIndicatorCustomization()
    {
        var imeSlot = (IndImeKeyBox.SelectedItem as SlotChoice)?.Slot ?? 88;
        var lowBatSlot = (IndLowBatKeyBox.SelectedItem as SlotChoice)?.Slot ?? 0;
        var lowThresh = (int)Math.Round(IndLowBatThreshSlider.Value);
        var warnThresh = (int)Math.Round(CompTelemetryWarnSlider.Value);

        var next = _appPrefs.Indicators with
        {
            ImeChineseColor = IndImeCnPicker.ColorHex,
            ImeEnglishColor = IndImeEnPicker.ColorHex,
            ImeEnglishTransparent = IndImeEnTransBox.IsChecked == true,
            ImeBrightness = (int)Math.Round(IndImeBrightSlider.Value),
            ImeKeySlot = imeSlot,
            CapsActiveColor = IndCapsColorPicker.ColorHex,
            CapsBreathing = IndCapsBreathBox.IsChecked == true,
            CapsBrightness = (int)Math.Round(IndCapsBrightSlider.Value),
            LowBatteryColor = IndLowBatColorPicker.ColorHex,
            LowBatteryKeySlot = lowBatSlot,
            TelemetryWarnThreshold = warnThresh,
            TelemetryWarnColor = CompTelemetryWarnPicker.ColorHex
        };

        _dashboardControls.HeatmapIdleColor = CompHeatmapIdlePicker.SelectedRgb;
        _appPrefs = _appPrefs with { Indicators = next, LowBatteryThreshold = lowThresh };
        StartupManager.SavePreferences(_appPrefs);
        ApplyPrefsToLightingEngines();
    }

    private void SyncIndicatorUiFromSettings(StatusIndicatorSettings s)
    {
        var was = _syncingStudioUi;
        _syncingStudioUi = true;

        IndImeCnPicker.ColorHex = s.ImeChineseColor;
        DashImeCnPicker.ColorHex = s.ImeChineseColor;
        IndImeEnPicker.ColorHex = s.ImeEnglishColor;
        DashImeEnPicker.ColorHex = s.ImeEnglishColor;
        IndImeEnTransBox.IsChecked = s.ImeEnglishTransparent;
        DashImeEnTransBox.IsChecked = s.ImeEnglishTransparent;
        IndImeBrightSlider.Value = Math.Clamp(s.ImeBrightness, 20, 100);
        IndImeBrightText.Text = $"{(int)IndImeBrightSlider.Value}%";

        var imeIdx = Math.Max(0, Array.FindIndex(ImeKeyChoices, c => c.Slot == s.ImeKeySlot));
        IndImeKeyBox.SelectedIndex = imeIdx;
        DashImeKeyBox.SelectedIndex = imeIdx;

        IndCapsColorPicker.ColorHex = s.CapsActiveColor;
        DashCapsPicker.ColorHex = s.CapsActiveColor;
        IndCapsBreathBox.IsChecked = s.CapsBreathing;
        DashCapsBreathBox.IsChecked = s.CapsBreathing;
        IndCapsBrightSlider.Value = Math.Clamp(s.CapsBrightness, 20, 100);
        IndCapsBrightText.Text = $"{(int)IndCapsBrightSlider.Value}%";

        IndLowBatColorPicker.ColorHex = s.LowBatteryColor;
        DashLowBatPicker.ColorHex = s.LowBatteryColor;
        var batIdx = Math.Max(0, Array.FindIndex(LowBatteryKeyChoices, c => c.Slot == s.LowBatteryKeySlot));
        IndLowBatKeyBox.SelectedIndex = batIdx;
        IndLowBatThreshSlider.Value = Math.Clamp(_appPrefs.LowBatteryThreshold, 5, 50);
        IndLowBatThreshText.Text = $"{(int)IndLowBatThreshSlider.Value}%";

        CompTelemetryWarnSlider.Value = Math.Clamp(s.TelemetryWarnThreshold, 50, 98);
        CompTelemetryWarnText.Text = $"{(int)CompTelemetryWarnSlider.Value}%";
        CompTelemetryWarnPicker.ColorHex = s.TelemetryWarnColor;

        _syncingStudioUi = was;
    }

    private void ResetHeatmap(object sender, RoutedEventArgs e)
    {
        _dashboardControls.ResetHeatmap();
        ShowToast("敲击热力图计数已清空。", ToastKind.Info);
    }

    private void SetPomodoroUiStatus(string status, string buttonText)
    {
        PomodoroStatusText.Text = status;
        PomodoroToggleButton.Content = buttonText;
        if (CompPomodoroStatusText is not null) CompPomodoroStatusText.Text = status;
        if (CompPomodoroToggleButton is not null) CompPomodoroToggleButton.Content = buttonText;
    }

    private void OnCompPomodoroMinutesChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        _syncingStudioUi = true;
        PomodoroMinutesBox.Text = CompPomodoroMinutesBox.Text;
        _syncingStudioUi = false;
        SchedulePreferencesSave();
    }

    private void TogglePomodoro(object sender, RoutedEventArgs e)
    {
        var state = _dashboardControls.SamplePomodoro();
        if (state.Active)
        {
            _dashboardControls.StopPomodoro();
            _pomodoroUiTimer?.Stop();
            SetPomodoroUiStatus("未开始", "开始专注");
            ShowToast("已停止番茄钟计时。", ToastKind.Info);
            return;
        }

        var box = ReferenceEquals(sender, CompPomodoroToggleButton) ? CompPomodoroMinutesBox : PomodoroMinutesBox;
        if (!int.TryParse(box.Text.Trim(), out var mins) || mins is < 1 or > 180)
        {
            ShowToast("请输入 1 至 180 分钟的专注时长。", ToastKind.Warning);
            return;
        }

        _syncingStudioUi = true;
        PomodoroMinutesBox.Text = mins.ToString();
        CompPomodoroMinutesBox.Text = mins.ToString();
        _syncingStudioUi = false;

        _dashboardControls.StartPomodoro(mins);
        SetPomodoroUiStatus($"{mins:00}:00", "停止专注");
        _pomodoroUiTimer?.Start();
        ShowToast($"已开始 {mins} 分钟番茄钟，仪表盘或合成器顶排均可显示进度。", ToastKind.Success);
    }

    private async void StartDashboardLighting(object sender, RoutedEventArgs e)
    {
        OnDashboardOptionChanged(sender, e);
        ApplyPrefsToLightingEngines();
        EnsureGlobalKeyHookStarted();
        if (_draft is not null) _draft = _draft with { RealtimeMode = 32 };
        await StartRealtimeAsync("桌面状态仪表盘", 32, points => new DashboardLightingSource(points, _dashboardControls));
    }

    // ==================== MULTI-LAYER COMPOSITOR: LAYER 1 & LAYER 2 SYNCED CONTROLS ====================

    private void OnCompBaseSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || CompBaseBox.SelectedIndex < 0) return;
        var idx = CompBaseBox.SelectedIndex;
        _compositeControls.BaseLayer = (CompositeBaseLayer)idx;
        UpdateCompBasePanels(idx);
        SchedulePreferencesSave();
    }

    private void UpdateCompBasePanels(int idx)
    {
        if (CompBasePanel_0 is null) return;
        StackPanel[] panels =
        [
            CompBasePanel_0, CompBasePanel_1, CompBasePanel_2,
            CompBasePanel_3, CompBasePanel_4, CompBasePanel_5, CompBasePanel_6
        ];
        for (var i = 0; i < panels.Length; i++)
        {
            panels[i].Visibility = i == idx ? Visibility.Visible : Visibility.Collapsed;
        }
        CompBoardModeHost.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
        CompBaseSubCol.Width = idx == 1 ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    }

    private void OnCompTopSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || CompTopBox.SelectedIndex < 0) return;
        var idx = CompTopBox.SelectedIndex;
        _compositeControls.TopLayer = (CompositeTopLayer)idx;
        UpdateCompTopPanels(idx);
        SchedulePreferencesSave();
    }

    private void UpdateCompTopPanels(int idx)
    {
        if (CompTopPanel_Audio is null) return;
        CompTopPaletteHost.Visibility = idx == 0 ? Visibility.Collapsed : Visibility.Visible;
        CompTopPanel_Audio.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
        CompTopPanel_Telemetry.Visibility = idx is 2 or 3 ? Visibility.Visible : Visibility.Collapsed;
        CompTopPanel_Pomodoro.Visibility = idx == 4 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCompGradientPickerChanged(object? sender, Color color)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        _compositeControls.BaseColorStart = CompGradStartPicker.SelectedRgb;
        _compositeControls.BaseColorEnd = CompGradEndPicker.SelectedRgb;
        SchedulePreferencesSave();
    }

    private void OnCompAmbientParamChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        _compositeControls.GradientDirection = Math.Clamp(CompGradDirBox.SelectedIndex, 0, 2);
        SchedulePreferencesSave();
    }

    private void OnCompAmbientSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        if (ReferenceEquals(sender, CompBreathSpeedSlider))
        {
            _compositeControls.BreathSpeed = (int)Math.Round(CompBreathSpeedSlider.Value);
            CompBreathSpeedText.Text = $"{_compositeControls.BreathSpeed}%";
            SchedulePreferencesSave();
            return;
        }

        var bright = (int)Math.Round(((Slider)sender).Value);
        _compositeControls.BaseBrightness = bright;
        _syncingStudioUi = true;
        CompBrightSlider.Value = bright; CompBrightText.Text = $"{bright}%";
        CompCustomBrightSlider.Value = bright; CompCustomBrightText.Text = $"{bright}%";
        CompHeatBrightSlider.Value = bright; CompHeatBrightText.Text = $"{bright}%";
        _syncingStudioUi = false;
        SchedulePreferencesSave();
    }

    // Layer 1 = BoardEffect (All 20 Modes individually selectable & synced with PanelBoardDynamic)
    private void OnCompBoardModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi || CompBoardModeBox.SelectedValue is not byte mode) return;
        _boardConfig.Mode = mode;
        CompBoardGroupPanel.Visibility = mode == 17 ? Visibility.Visible : Visibility.Collapsed;
        CompJumpCustomBtn.Visibility = mode == 19 ? Visibility.Visible : Visibility.Collapsed;
        CompBoardRtlBox.Content = mode == 18 ? "由外至内" : "从右到左";

        _syncingLightingUi = true;
        LightingModeBox.SelectedValue = mode;
        BoardGroupPanel.Visibility = mode == 17 ? Visibility.Visible : Visibility.Collapsed;
        RightToLeftBox.Content = mode == 18 ? "由外至内" : "从右到左";
        _syncingLightingUi = false;
        _suppressBoardConfigSync = true;
        SyncPreviewFromControls();
        _suppressBoardConfigSync = false;
        SchedulePreferencesSave();
    }

    private void OnCompBoardColorChanged(object? sender, Color color)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        _boardConfig.BaseColor = PackRgb(color);
        _boardConfig.Multicolor = false;
        _syncingStudioUi = true;
        CompBoardMultiBox.IsChecked = false;
        _syncingStudioUi = false;

        _syncingLightingUi = true;
        ColorBox.Text = CompBoardColorPicker.ColorHex;
        BoardColorPicker.ColorHex = CompBoardColorPicker.ColorHex;
        ColorSwatch.Background = new SolidColorBrush(color);
        var (h, _, _) = KeyboardLightingPreview.RgbToHsv(color);
        BoardHueSlider.Value = h;
        MulticolorBox.IsChecked = false;
        _syncingLightingUi = false;
        _suppressBoardConfigSync = true;
        SyncPreviewFromControls();
        _suppressBoardConfigSync = false;
        SchedulePreferencesSave();
    }

    private void OnCompBoardParamChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        var br = (byte)Math.Clamp((int)Math.Round(CompBoardBrightSlider.Value), 0, 4);
        var sp = (byte)Math.Clamp((int)Math.Round(CompBoardSpeedSlider.Value), 0, 4);
        var mc = CompBoardMultiBox.IsChecked == true;
        var rtl = CompBoardRtlBox.IsChecked == true;
        var grp = (byte)Math.Clamp(CompBoardGroupBox.SelectedIndex, 0, 3);

        _boardConfig.Brightness = br;
        _boardConfig.Speed = sp;
        _boardConfig.Multicolor = mc;
        _boardConfig.RightToLeft = rtl;
        _boardConfig.Group = grp;
        CompBoardBrightText.Text = $"{br} 档";
        CompBoardSpeedText.Text = $"{sp} 档";

        _syncingLightingUi = true;
        BrightnessSlider.Value = br; BrightnessValueText.Text = $"{br} 档"; BrightnessBox.SelectedItem = (int)br;
        SpeedSlider.Value = sp; SpeedValueText.Text = $"{sp} 档"; SpeedBox.SelectedItem = (int)sp;
        MulticolorBox.IsChecked = mc;
        RightToLeftBox.IsChecked = rtl;
        BoardGroupBox.SelectedIndex = grp;
        _syncingLightingUi = false;
        _suppressBoardConfigSync = true;
        SyncPreviewFromControls();
        _suppressBoardConfigSync = false;
        SchedulePreferencesSave();
    }

    internal void SyncBoardUiToSharedConfig()
    {
        if (LightingModeBox?.SelectedValue is byte mode) _boardConfig.Mode = mode;
        _boardConfig.Brightness = (byte)Math.Clamp((int)Math.Round(BrightnessSlider.Value), 0, 4);
        _boardConfig.Speed = (byte)Math.Clamp((int)Math.Round(SpeedSlider.Value), 0, 4);
        _boardConfig.Multicolor = MulticolorBox.IsChecked == true;
        _boardConfig.RightToLeft = RightToLeftBox.IsChecked == true;
        _boardConfig.Group = (byte)Math.Clamp(BoardGroupBox.SelectedIndex, 0, 3);
        _boardConfig.BaseColor = BoardColorPicker.SelectedRgb;
        SyncCompBoardControlsFromMain();
    }

    private void SyncCompBoardControlsFromMain()
    {
        if (CompBoardModeBox is null) return;
        var was = _syncingStudioUi;
        _syncingStudioUi = true;
        CompBoardModeBox.SelectedValue = _boardConfig.Mode;
        CompBoardGroupPanel.Visibility = _boardConfig.Mode == 17 ? Visibility.Visible : Visibility.Collapsed;
        CompJumpCustomBtn.Visibility = _boardConfig.Mode == 19 ? Visibility.Visible : Visibility.Collapsed;
        CompBoardRtlBox.Content = _boardConfig.Mode == 18 ? "由外至内" : "从右到左";
        CompBoardBrightSlider.Value = _boardConfig.Brightness;
        CompBoardBrightText.Text = $"{_boardConfig.Brightness} 档";
        CompBoardSpeedSlider.Value = _boardConfig.Speed;
        CompBoardSpeedText.Text = $"{_boardConfig.Speed} 档";
        CompBoardMultiBox.IsChecked = _boardConfig.Multicolor;
        CompBoardRtlBox.IsChecked = _boardConfig.RightToLeft;
        CompBoardGroupBox.SelectedIndex = _boardConfig.Group;
        CompBoardColorPicker.SetRgb(_boardConfig.BaseColor, notify: false);
        _syncingStudioUi = was;
    }

    private void SyncBoardCustomColorsToShared()
    {
        if (_draft?.CustomColors is { } cc && cc.Length == _boardConfig.CustomColors.Length)
        {
            Array.Copy(cc, _boardConfig.CustomColors, cc.Length);
        }
    }

    private void JumpToCustomLeaf(object sender, RoutedEventArgs e) => LeafBoardCustom.IsChecked = true;

    private void ApplyCompCustomGradient(object sender, RoutedEventArgs e)
    {
        _syncingStudioUi = true;
        GradientStartPicker.ColorHex = CompCustomStartPicker.ColorHex;
        GradientEndPicker.ColorHex = CompCustomEndPicker.ColorHex;
        GradientDirectionBox.SelectedIndex = 0;
        _syncingStudioUi = false;
        ApplyCustomGradient(sender, e);
        SyncBoardCustomColorsToShared();
    }

    private void ApplyCompCustomZone(object sender, RoutedEventArgs e)
    {
        _syncingStudioUi = true;
        ZonePresetBox.SelectedIndex = CompCustomZoneBox.SelectedIndex;
        _syncingStudioUi = false;
        ApplyZonePreset(sender, e);
        SyncBoardCustomColorsToShared();
    }

    private void OnCompHeatmapParamChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi || CompHeatmapPaletteBox.SelectedIndex < 0) return;
        _dashboardControls.HeatmapPalette = CompHeatmapPaletteBox.SelectedIndex switch
        {
            1 => MeterPalette.Cyber,
            2 => MeterPalette.Custom,
            _ => MeterPalette.Sunset
        };
        SchedulePreferencesSave();
    }

    // Layer 2: AudioMeter / Telemetry synced handlers
    private void SyncCompAudioControlsFromMeter(MeterOptions meter)
    {
        if (CompAudioSensSlider is null) return;
        var was = _syncingStudioUi;
        _syncingStudioUi = true;
        CompAudioSensSlider.Value = Math.Clamp(-meter.GateDb, 12, 90);
        CompAudioRelSlider.Value = Math.Clamp(meter.ReleaseMs, 0, 2000);
        CompAudioGainSlider.Value = Math.Clamp(meter.GainDb, -24, 36);
        CompAudioBrightSlider.Value = Math.Clamp(meter.Brightness, 0, 100);
        CompAudioSensText.Text = $"{meter.GateDb:0.#} dB";
        CompAudioRelText.Text = $"{meter.ReleaseMs} ms";
        CompAudioGainText.Text = $"{meter.GainDb:+0.#;-0.#;0} dB";
        CompAudioBrightText.Text = $"{meter.Brightness}%";
        _syncingStudioUi = was;
    }

    private void OnCompTopAudioSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || _syncingStudioUi || _loadingAudioOptions) return;
        var gate = -Math.Round(CompAudioSensSlider.Value);
        var rel = (int)Math.Round(CompAudioRelSlider.Value);
        var gain = Math.Round(CompAudioGainSlider.Value * 2) / 2.0;
        var br = (int)Math.Round(CompAudioBrightSlider.Value);

        CompAudioSensText.Text = $"{gate:0.#} dB";
        CompAudioRelText.Text = $"{rel} ms";
        CompAudioGainText.Text = $"{gain:+0.#;-0.#;0} dB";
        CompAudioBrightText.Text = $"{br}%";

        SetMeterOptions(CurrentMeterOptions with { GateDb = gate, ReleaseMs = rel, GainDb = gain, Brightness = br });
    }

    private void OnCompTopAudioOptionChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        _compositeControls.AudioIdleTransparent = CompAudioIdleTransBox.IsChecked == true;
        SchedulePreferencesSave();
    }

    private void OnCompTelemetryOptionChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        var warn = (int)Math.Round(CompTelemetryWarnSlider.Value);
        var br = (int)Math.Round(CompTopBrightSlider.Value);
        CompTelemetryWarnText.Text = $"{warn}%";
        CompTopBrightText.Text = $"{br}%";
        _compositeControls.TopBrightness = br;
        _dashboardControls.TopBarBrightness = br;
        CommitIndicatorCustomization();
    }

    private void OnCompositeChanged(object sender, RoutedEventArgs e) => SyncCompositeControlsBeforeStart();

    private void SyncCompositeControlsBeforeStart()
    {
        _compositeControls.BaseLayer = (CompositeBaseLayer)Math.Clamp(CompBaseBox.SelectedIndex, 0, CompBaseNames.Length - 1);
        _compositeControls.TopLayer = (CompositeTopLayer)Math.Clamp(CompTopBox.SelectedIndex, 0, CompTopNames.Length - 1);
        _compositeControls.TopPalette = (MeterPalette)Math.Clamp(CompPaletteBox.SelectedIndex, 0, PaletteNames.Length - 1);
        _compositeControls.CustomGradient = _customGradient;
        _compositeControls.AudioDeviceId = _selectedAudioDeviceId;
        _compositeControls.BaseColorStart = CompGradStartPicker.SelectedRgb;
        _compositeControls.BaseColorEnd = CompGradEndPicker.SelectedRgb;
        _compositeControls.GradientDirection = Math.Clamp(CompGradDirBox.SelectedIndex, 0, 2);
        _compositeControls.BreathSpeed = (int)Math.Round(CompBreathSpeedSlider.Value);
        _compositeControls.BaseBrightness = (int)Math.Round(CompBrightSlider.Value);
        _compositeControls.AudioIdleTransparent = CompAudioIdleTransBox.IsChecked == true;
        _compositeControls.TopBrightness = (int)Math.Round(CompTopBrightSlider.Value);
        _dashboardControls.Indicators.ShowImeIndicator = CompImeBox.IsChecked == true;
        _dashboardControls.Indicators.ShowCapsIndicator = CompCapsBox.IsChecked == true;
        _dashboardControls.Indicators.ShowLowBatteryAlert = CompLowBatBox.IsChecked == true;
        SyncBoardUiToSharedConfig();
        SyncBoardCustomColorsToShared();
        SchedulePreferencesSave();
    }

    private async void StartCompositeLighting(object sender, RoutedEventArgs e)
    {
        SyncCompositeControlsBeforeStart();
        ApplyPrefsToLightingEngines();
        EnsureGlobalKeyHookStarted();
        if (_draft is not null) _draft = _draft with { RealtimeMode = 34 };
        await StartRealtimeAsync("多图层灯效合成", 34, points => new CompositeLightingSource(
            points, _compositeControls, _boardConfig, () => _screenOptions, _screenEnhance,
            _interactiveControls, _fftControls, () => CurrentMeterOptions, () => _audioOptions.Idle, _dashboardControls));
    }

    // ==================== GLOBAL HOTKEYS & SMART SCENES ====================

    private void OnGlobalHotkeyTriggered(GlobalHotkeyAction action)
    {
        if (_closed) return;
        switch (action)
        {
            case GlobalHotkeyAction.Profile1:
            case GlobalHotkeyAction.Profile2:
            case GlobalHotkeyAction.Profile3:
            case GlobalHotkeyAction.Profile4:
                var idx = (int)action - (int)GlobalHotkeyAction.Profile1;
                if (idx >= 0 && idx < _catalog.Profiles.Length)
                    ApplyManagedProfileFromTray(_catalog.Profiles[idx].Id);
                break;

            case GlobalHotkeyAction.ToggleRealtime:
                if (_realtime is not null) StopRealtime(this, new RoutedEventArgs());
                else if (_snapshot is not null) StartRealtimeByModeCode(_lastRealtimeMode);
                break;

            case GlobalHotkeyAction.ToggleNightCare:
                NightEyeCareBox.IsChecked = !(NightEyeCareBox.IsChecked == true);
                break;

            case GlobalHotkeyAction.TogglePomodoro:
                TogglePomodoro(this, new RoutedEventArgs());
                break;
        }
    }

    private void EvaluateSmartSceneTick()
    {
        if (!_appPrefs.EnableSmartScenes || _snapshot is null || _writing || _closed) return;
        var isFull = SystemTelemetry.IsForegroundFullscreen();
        if (isFull && !_smartSceneFullscreenActive)
        {
            _smartSceneFullscreenActive = true;
            _smartScenePrevMode = _realtime is not null ? _activeRealtimeMode : (byte)0;
            if (_activeRealtimeMode != 30) _ = StartScreenAsync();
        }
        else if (!isFull && _smartSceneFullscreenActive)
        {
            _smartSceneFullscreenActive = false;
            if (_smartScenePrevMode != 0 && _smartScenePrevMode != 30)
                StartRealtimeByModeCode(_smartScenePrevMode);
            else if (_smartScenePrevMode == 0 && _activeRealtimeMode == 30)
                StopRealtime(this, new RoutedEventArgs());
        }
    }

    // ==================== KEYMAP DRAG-SWAP, DIFF FILTER & PNG EXPORT ====================

    private void ToggleDragSwapMode(object sender, RoutedEventArgs e)
    {
        _dragSwapMode = !_dragSwapMode;
        DragSwapToggleButton.Content = _dragSwapMode ? "退出拖拽互换" : "拖拽互换";
        DragSwapToggleButton.Style = (Style)FindResource(_dragSwapMode ? "PrimaryButtonStyle" : "GhostButtonStyle");
        ShowToast(_dragSwapMode
            ? "拖拽互换已开启：按住任意键帽拖到另一个键帽上松开即可互换。"
            : "已退出键位拖拽互换模式。", ToastKind.Info);
    }

    private void ToggleKeyDiffFilter(object sender, RoutedEventArgs e)
    {
        _diffOnlyMode = !_diffOnlyMode;
        DiffOnlyToggleButton.Content = _diffOnlyMode ? "显示全部键位" : "仅看已改键";
        DiffOnlyToggleButton.Style = (Style)FindResource(_diffOnlyMode ? "PrimaryButtonStyle" : "GhostButtonStyle");
        RenderKeymap();
    }

    private void OnKeycapDragStart(PhysicalKey key, MouseButtonEventArgs e)
    {
        if (!_dragSwapMode || key.Slot == 90 || DraftMap is null) return;
        _keyDragStart = e.GetPosition(this);
        _keyDragSlot = key.Slot;
    }

    private void OnKeycapDragMove(PhysicalKey key, Button button, MouseEventArgs e)
    {
        if (!_dragSwapMode || _keyDragSlot != key.Slot || e.LeftButton != MouseButtonState.Pressed) return;
        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _keyDragStart.X) > 6 || Math.Abs(pos.Y - _keyDragStart.Y) > 6)
        {
            _keyDragSlot = -1;
            DragDrop.DoDragDrop(button, new DataObject("Rainy75KeySlot", key.Slot), DragDropEffects.Move);
        }
    }

    private void OnKeycapDragOver(PhysicalKey target, DragEventArgs e)
    {
        if (_dragSwapMode && target.Slot != 90 && e.Data.GetDataPresent("Rainy75KeySlot"))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
    }

    private void OnKeycapDrop(PhysicalKey target, DragEventArgs e)
    {
        if (!_dragSwapMode || target.Slot == 90 || DraftMap is not { } map) return;
        if (e.Data.GetData("Rainy75KeySlot") is not int sourceSlot || sourceSlot == target.Slot || sourceSlot == 90) return;

        (map[sourceSlot], map[target.Slot]) = (map[target.Slot], map[sourceSlot]);
        _selectedKey = target;
        RenderKeymap();
        var srcLabel = LegacyKeyboardLayout.Rows.SelectMany(r => r).FirstOrDefault(k => k.Slot == sourceSlot)?.Label ?? $"#{sourceSlot}";
        ShowToast($"已互换「{srcLabel}」与「{target.Label}」，点击「写入键盘」生效。", ToastKind.Success);
    }

    private void ExportKeymapImage(object sender, RoutedEventArgs e)
    {
        if (_draft is null)
        {
            ShowToast("请先读取键盘或启用离线预览草稿。", ToastKind.Warning);
            return;
        }
        var dialog = new SaveFileDialog
        {
            Filter = "PNG 图片|*.png",
            FileName = $"Rainy75-Keymap-{DateTime.Now:yyyyMMdd}.png"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var profileName = SelectedProfile?.Name ?? "当前本地草稿";
            var asm = Assembly.GetExecutingAssembly();
            var ver = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? asm.GetName().Version?.ToString(3) ?? "2.0.0 开发版";
            KeymapExporter.ExportPng(dialog.FileName, profileName, ver, ThemeManager.IsDark, (slot, isFn) =>
            {
                var map = isFn ? _draft.FnAssignments : _draft.KeyAssignments;
                if (map is null) return ("", false);
                var code = map[slot];
                var label = DescribeAssignment(code, _macros, isFn);
                var key = LegacyKeyboardLayout.Rows.SelectMany(r => r).FirstOrDefault(k => k.Slot == slot);
                var mod = isFn
                    ? code != 0
                    : (_snapshot is not null
                        ? code != _snapshot.FactoryAssignments[slot]
                        : key is not null && code != DefaultCodeForLabel(key.Label) && code != 0);
                return (mod ? label : "", mod);
            });
            ShowToast($"已导出高清键位备忘图 {System.IO.Path.GetFileName(dialog.FileName)}。", ToastKind.Success);
        }
        catch (Exception ex)
        {
            ShowToast($"导出键位图失败：{ex.Message}", ToastKind.Error);
        }
    }

    // ==================== PER-KEY BRUSH, GRADIENT & ZONE PRESETS ====================

    private void PaintSingleLedSlot(int slot, bool erase)
    {
        if (_draft?.CustomColors is not { } colors || _draft.LedIndices is not { } mapping) return;
        var led = mapping[slot];
        if (led >= LegacyKeyboardProtocol.KeyCount) return;

        uint rgb = 0;
        if (!erase && !TryParseHexColor(CustomColorBox.Text, out _)) return;
        if (!erase && TryParseHexColor(CustomColorBox.Text, out var c)) rgb = PackRgb(c);

        colors[led * 3] = (byte)(rgb >> 16);
        colors[led * 3 + 1] = (byte)(rgb >> 8);
        colors[led * 3 + 2] = (byte)rgb;

        var settings = _draft.GetSettings();
        settings[1] = 19;
        _draft = _draft with { SettingsHex = Convert.ToHexString(settings), RealtimeMode = 0 };
        LightingModeBox.SelectedValue = (byte)19;
        if (_audioBoard is not null && TryGetLighting(out var lighting)) UpdateAudioBoard(lighting, refreshPalette: true);
        SyncBoardCustomColorsToShared();
        RenderCustomLighting();
    }

    private void ApplyCustomGradient(object sender, RoutedEventArgs e)
    {
        if (_draft?.CustomColors is not { } colors || _draft.LedIndices is not { } mapping)
        {
            ShowToast("请先读取键盘或启用离线预览草稿。", ToastKind.Warning);
            return;
        }
        var start = GradientStartPicker.SelectedColor;
        var end = GradientEndPicker.SelectedColor;

        var dir = GradientDirectionBox.SelectedIndex;
        var rows = LegacyKeyboardLayout.Rows;
        var maxW = rows.Max(r => r.Sum(k => k.Width));
        for (var r = 0; r < rows.Count; r++)
        {
            double x = 0;
            var ny = (double)r / Math.Max(1, rows.Count - 1);
            foreach (var key in rows[r])
            {
                var nx = (x + key.Width / 2.0) / maxW;
                x += key.Width;
                var led = mapping[key.Slot];
                if (led >= LegacyKeyboardProtocol.KeyCount) continue;
                var t = dir switch { 1 => ny, 2 => (nx + ny) * 0.5, _ => nx };
                colors[led * 3] = (byte)Math.Round(start.R + (end.R - start.R) * t);
                colors[led * 3 + 1] = (byte)Math.Round(start.G + (end.G - start.G) * t);
                colors[led * 3 + 2] = (byte)Math.Round(start.B + (end.B - start.B) * t);
            }
        }

        var settings = _draft.GetSettings();
        settings[1] = 19;
        _draft = _draft with { SettingsHex = Convert.ToHexString(settings), RealtimeMode = 0 };
        LightingModeBox.SelectedValue = (byte)19;
        if (_audioBoard is not null && TryGetLighting(out var lighting)) UpdateAudioBoard(lighting, refreshPalette: true);
        SyncBoardCustomColorsToShared();
        RenderCustomLighting();
        ShowToast("已生成渐变单键配色草稿。", ToastKind.Success);
    }

    private void ApplyZonePreset(object sender, RoutedEventArgs e)
    {
        if (_draft?.CustomColors is not { } colors || _draft.LedIndices is not { } mapping)
        {
            ShowToast("请先读取键盘或启用离线预览草稿。", ToastKind.Warning);
            return;
        }

        foreach (var slot in _ledButtons.Keys)
        {
            var led = mapping[slot];
            if (led >= LegacyKeyboardProtocol.KeyCount) continue;
            colors[led * 3] = 28; colors[led * 3 + 1] = 38; colors[led * 3 + 2] = 56;
        }

        void PaintLabels(IEnumerable<string> labels, byte r, byte g, byte b)
        {
            var set = new HashSet<string>(labels, StringComparer.OrdinalIgnoreCase);
            foreach (var key in LegacyKeyboardLayout.Rows.SelectMany(row => row))
            {
                if (!set.Contains(key.Label)) continue;
                var led = mapping[key.Slot];
                if (led >= LegacyKeyboardProtocol.KeyCount) continue;
                colors[led * 3] = r; colors[led * 3 + 1] = g; colors[led * 3 + 2] = b;
            }
        }

        switch (ZonePresetBox.SelectedIndex)
        {
            case 0:
                PaintLabels(["W", "A", "S", "D"], 0, 212, 255);
                PaintLabels(["1", "2", "3", "4", "R", "E", "F", "G"], 255, 168, 20);
                PaintLabels(["Shift", "Ctrl", "Space", "Esc"], 255, 62, 118);
                break;
            case 1:
                PaintLabels(["Q", "W", "E", "R"], 191, 90, 242);
                PaintLabels(["D", "F"], 255, 198, 10);
                PaintLabels(["1", "2", "3", "4", "5", "6", "B", "Tab", "Space"], 0, 196, 255);
                break;
            default:
                PaintLabels(["C", "V", "X", "Z", "S", "A", "F"], 48, 209, 88);
                PaintLabels(["Ctrl", "Shift", "Alt", "Enter", "Backspace", "Del"], 10, 132, 255);
                PaintLabels(["↑", "↓", "←", "→"], 255, 159, 10);
                break;
        }

        var settings = _draft.GetSettings();
        settings[1] = 19;
        _draft = _draft with { SettingsHex = Convert.ToHexString(settings), RealtimeMode = 0 };
        LightingModeBox.SelectedValue = (byte)19;
        if (_audioBoard is not null && TryGetLighting(out var lighting)) UpdateAudioBoard(lighting, refreshPalette: true);
        SyncBoardCustomColorsToShared();
        RenderCustomLighting();
        ShowToast($"已套用「{ZonePresetNames[Math.Clamp(ZonePresetBox.SelectedIndex, 0, ZonePresetNames.Length - 1)]}」分区模板。", ToastKind.Success);
    }

    // ==================== SHORTCUT RECORDER, KEY TESTER & CTRL+SPACE GUARD ====================

    private void ToggleShortcutCapture(object sender, RoutedEventArgs e)
    {
        _capturingShortcut = !_capturingShortcut;
        if (_capturingShortcut)
        {
            RecordShortcutButton.Content = "请按下组合键...";
            RecordShortcutButton.Style = (Style)FindResource("DangerButtonStyle");
            ShowToast("请直接按下目标按键或组合键（例如 Ctrl + Shift + S），按 Esc 取消。", ToastKind.Info);
        }
        else StopShortcutCapture();
    }

    private void StopShortcutCapture()
    {
        _capturingShortcut = false;
        RecordShortcutButton.Content = "录制快捷键";
        RecordShortcutButton.Style = (Style)FindResource("SecondaryButtonStyle");
    }

    private void ToggleKeyTester(object sender, RoutedEventArgs e)
    {
        _keyTesterActive = !_keyTesterActive;
        KeyTesterToggleButton.Content = _keyTesterActive ? "退出按键测试" : "按键测试";
        KeyTesterToggleButton.Style = (Style)FindResource(_keyTesterActive ? "PrimaryButtonStyle" : "GhostButtonStyle");
        KeyTesterResetButton.Visibility = _keyTesterActive ? Visibility.Visible : Visibility.Collapsed;

        if (!_keyTesterActive)
        {
            RenderKeymap();
            ShowToast("已退出按键测试模式。", ToastKind.Info);
        }
        else ShowToast("按键测试已开启：按下实体键盘任意键即可实时点亮并计数。", ToastKind.Success);
    }

    private void ResetKeyTester(object sender, RoutedEventArgs e)
    {
        _testerCounts.Clear();
        RenderKeymap();
        ShowToast("按键测试计数已清空。", ToastKind.Info);
    }

    private void OnStudioPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_recordClock is not null) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        // Always allow Windows Ctrl+Space IME toggle cleanly when not recording shortcuts
        if (!_capturingShortcut && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) &&
            (key == Key.Space || e.ImeProcessedKey == Key.Space))
        {
            e.Handled = false;
            return;
        }

        if (_capturingShortcut)
        {
            e.Handled = true;
            if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
            {
                StopShortcutCapture();
                ShowToast("已取消快捷键录制。", ToastKind.Info);
                return;
            }
            if (IsModifierOnlyKey(key)) return;

            if (MacroKeyUsage.FromKey(key) is byte usage && usage != 0)
            {
                byte modMask = 0;
                var mods = Keyboard.Modifiers;
                if (mods.HasFlag(ModifierKeys.Control)) modMask |= 0x01;
                if (mods.HasFlag(ModifierKeys.Shift)) modMask |= 0x02;
                if (mods.HasFlag(ModifierKeys.Alt)) modMask |= 0x04;
                if (mods.HasFlag(ModifierKeys.Windows)) modMask |= 0x08;

                uint code = 0x200000u | ((uint)modMask << 8) | usage;
                KeyCodeBox.Text = $"{code:X6}";
                StopShortcutCapture();
                ShowToast($"已录入 {FormatModifierPrefix(mods)}{key} (0x{code:X6})，点击「暂存改键」即可应用。", ToastKind.Success);
            }
            return;
        }

        if (!e.IsRepeat && TryFindPhysicalSlot(key, out var slot))
        {
            _dashboardControls.RecordKeyHit(slot);
            if (_globalKeyHook is null)
            {
                _interactiveControls.RecordKeyPress(slot);
                _boardConfig.TriggerKey(slot);
            }

            if (_keyTesterActive && _activeNavIndex == 0 && _keyButtons.TryGetValue(slot, out var btn))
            {
                _testerCounts.TryGetValue(slot, out var c);
                _testerCounts[slot] = c + 1;
                btn.SetResourceReference(BackgroundProperty, "AccentBrush");
                btn.SetResourceReference(ForegroundProperty, "TextOnAccentBrush");
                if (_keySubLabels.TryGetValue(slot, out var sub))
                {
                    sub.Text = $"×{_testerCounts[slot]}";
                    sub.Visibility = Visibility.Visible;
                }
            }
        }
    }

    private void OnStudioPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (!_keyTesterActive || _activeNavIndex != 0) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (TryFindPhysicalSlot(key, out var slot) && _keyButtons.TryGetValue(slot, out var btn))
        {
            btn.SetResourceReference(BackgroundProperty, "AccentSoftBrush");
            btn.SetResourceReference(ForegroundProperty, "KeycapTextBrush");
        }
    }

    private static bool IsModifierOnlyKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or
        Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    private static string FormatModifierPrefix(ModifierKeys mods)
    {
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        return parts.Count == 0 ? "" : string.Join(" + ", parts) + " + ";
    }

    private static bool TryFindPhysicalSlot(Key key, out int slot)
    {
        slot = key switch
        {
            Key.Escape => 0, Key.F1 => 1, Key.F2 => 2, Key.F3 => 3, Key.F4 => 4, Key.F5 => 5, Key.F6 => 6,
            Key.F7 => 7, Key.F8 => 8, Key.F9 => 9, Key.F10 => 10, Key.F11 => 11, Key.F12 => 12,
            Key.Delete => 13, Key.Home => 14,
            Key.Oem3 => 16, Key.D1 => 17, Key.D2 => 18, Key.D3 => 19, Key.D4 => 20, Key.D5 => 21,
            Key.D6 => 22, Key.D7 => 23, Key.D8 => 24, Key.D9 => 25, Key.D0 => 26,
            Key.OemMinus => 27, Key.OemPlus => 28, Key.Back => 29, Key.End => 30,
            Key.Tab => 32, Key.Q => 33, Key.W => 34, Key.E => 35, Key.R => 36, Key.T => 37,
            Key.Y => 38, Key.U => 39, Key.I => 40, Key.O => 41, Key.P => 42,
            Key.OemOpenBrackets => 43, Key.Oem6 => 44, Key.Oem5 => 45, Key.PageUp => 62,
            Key.Capital => 48, Key.A => 49, Key.S => 50, Key.D => 51, Key.F => 52, Key.G => 53,
            Key.H => 54, Key.J => 55, Key.K => 56, Key.L => 57, Key.Oem1 => 58, Key.OemQuotes => 59,
            Key.Return => 61, Key.PageDown => 63,
            Key.LeftShift => 64, Key.Z => 66, Key.X => 67, Key.C => 68, Key.V => 69, Key.B => 70,
            Key.N => 71, Key.M => 72, Key.OemComma => 73, Key.OemPeriod => 74, Key.OemQuestion => 75,
            Key.RightShift => 77, Key.Up => 78,
            Key.LeftCtrl => 80, Key.LWin => 81, Key.LeftAlt => 82, Key.Space => 88,
            Key.RightCtrl => 91, Key.Left => 93, Key.Down => 94, Key.Right => 95,
            _ => -1
        };
        return slot >= 0;
    }

    // ==================== STARTUP, CLOSE BEHAVIOR & ECOSYSTEM PREFERENCES ====================

    private void OnAppPrefsChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;

        if (ReferenceEquals(sender, AutoStartBox))
        {
            var enable = AutoStartBox.IsChecked == true;
            ShowToast(StartupManager.SetAutoStart(enable)
                ? (enable ? "已开启开机自动启动。" : "已关闭开机自动启动。")
                : "无法更新开机自启动注册表项。",
                StartupManager.IsAutoStartEnabled() == enable ? ToastKind.Success : ToastKind.Error);
        }

        if (ReferenceEquals(sender, GlobalHotkeysBox))
        {
            var enable = GlobalHotkeysBox.IsChecked == true;
            var registered = _hotkeyManager.SetEnabled(enable);
            ShowToast(enable
                ? (registered > 0 ? $"已启用 {registered} 组全局快捷键。" : "全局快捷键注册失败（可能被其他程序占用）。")
                : "已关闭全局系统快捷键。",
                enable && registered == 0 ? ToastKind.Warning : ToastKind.Success);
        }

        var idleMins = int.TryParse(IdleMinutesBox.Text.Trim(), out var parsed) && parsed is >= 1 and <= 240 ? parsed : 5;
        var closeBehavior = CloseBehaviorBox.SelectedIndex is >= 0 and <= 2
            ? (CloseBehavior)CloseBehaviorBox.SelectedIndex
            : _appPrefs.CloseBehavior;

        _appPrefs = _appPrefs with
        {
            StartMinimized = StartMinimizedBox.IsChecked == true,
            CloseBehavior = closeBehavior,
            LowBatteryAlert = LowBatteryAlertBox.IsChecked == true,
            FullBatteryAlert = FullBatteryAlertBox.IsChecked == true,
            AutoIdleDim = IdleAutoOffBox.IsChecked == true,
            IdleDimMinutes = idleMins,
            NightEyeCare = NightEyeCareBox.IsChecked == true,
            EnableGlobalHotkeys = GlobalHotkeysBox.IsChecked == true,
            EnableSmartScenes = SmartScenesBox.IsChecked == true
        };
        StartupManager.SavePreferences(_appPrefs);
        ApplyPrefsToLightingEngines();
    }

    private void OnCloseBehaviorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi || CloseBehaviorBox.SelectedIndex < 0) return;
        _appPrefs = _appPrefs with { CloseBehavior = (CloseBehavior)CloseBehaviorBox.SelectedIndex };
        StartupManager.SavePreferences(_appPrefs);
        ShowToast($"关闭主窗口行为已设为「{CloseBehaviorNames[CloseBehaviorBox.SelectedIndex]}」。", ToastKind.Success);
    }

    internal void SyncCloseBehaviorPreference(CloseBehavior behavior)
    {
        _syncingStudioUi = true;
        _appPrefs = _appPrefs with { CloseBehavior = behavior };
        CloseBehaviorBox.SelectedIndex = Math.Clamp((int)behavior, 0, CloseBehaviorNames.Length - 1);
        _syncingStudioUi = false;
    }

    private void OnIdleMinutesChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _syncingStudioUi) return;
        if (int.TryParse(IdleMinutesBox.Text.Trim(), out var parsed) && parsed is >= 1 and <= 240)
        {
            _appPrefs = _appPrefs with { IdleDimMinutes = parsed };
            StartupManager.SavePreferences(_appPrefs);
            ApplyPrefsToLightingEngines();
        }
    }

    private static uint ParseHexRgbOr(string hex, uint fallback) =>
        TryParseHexColor(hex, out var c) ? PackRgb(c) : fallback;

    private void ApplyPrefsToLightingEngines()
    {
        _dashboardControls.EnableIdleAutoOff = _appPrefs.AutoIdleDim;
        _dashboardControls.IdleOffMinutes = _appPrefs.IdleDimMinutes;
        _dashboardControls.EnableNightEyeCare = _appPrefs.NightEyeCare;

        _compositeControls.EnableIdleAutoOff = _appPrefs.AutoIdleDim;
        _compositeControls.IdleOffMinutes = _appPrefs.IdleDimMinutes;
        _compositeControls.EnableNightEyeCare = _appPrefs.NightEyeCare;

        var ind = _appPrefs.Indicators;
        var cfg = _dashboardControls.Indicators;
        cfg.ShowLowBatteryAlert = _appPrefs.LowBatteryAlert;
        cfg.LowBatteryThreshold = _appPrefs.LowBatteryThreshold;
        cfg.ImeChineseColor = ParseHexRgbOr(ind.ImeChineseColor, 0x30B2FF);
        cfg.ImeEnglishColor = ParseHexRgbOr(ind.ImeEnglishColor, 0xE0E8F5);
        cfg.ImeEnglishTransparent = ind.ImeEnglishTransparent;
        cfg.ImeBrightness = Math.Clamp(ind.ImeBrightness, 20, 100);
        cfg.ImeKeySlot = ind.ImeKeySlot;
        cfg.CapsActiveColor = ParseHexRgbOr(ind.CapsActiveColor, 0xFFA20C);
        cfg.CapsBreathing = ind.CapsBreathing;
        cfg.CapsBrightness = Math.Clamp(ind.CapsBrightness, 20, 100);
        cfg.LowBatteryColor = ParseHexRgbOr(ind.LowBatteryColor, 0xFF4800);
        cfg.LowBatteryKeySlot = ind.LowBatteryKeySlot;
        cfg.LowBatteryPulseHz = (float)ind.LowBatteryPulseHz;
        cfg.TelemetryWarnThreshold = Math.Clamp(ind.TelemetryWarnThreshold, 50, 98);
        cfg.TelemetryWarnColor = ParseHexRgbOr(ind.TelemetryWarnColor, 0xFF2A2A);
    }
}
