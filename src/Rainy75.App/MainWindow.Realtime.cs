using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Rainy75.App.Lighting;
using Rainy75.Core;

namespace Rainy75.App;

public partial class MainWindow
{
    private static readonly string[] LightingGroups = ["第一组", "第二组", "第三组", "第四组"];
    private AudioLightingOptions _audioOptions = AudioLightingOptions.Default;
    private bool _loadingAudioOptions;
    private AudioBoardControls? _audioBoard;
    private volatile ScreenOptions _screenOptions = new();
    private byte _activeRealtimeMode;
    private byte _lastRealtimeMode = 29;
    private long _lastPreviewFrameTick;

    internal MeterOptions CurrentMeterOptions => _audioOptions.EffectiveMeter();
    internal ScreenOptions CurrentScreenOptions => _screenOptions;

    // Frontend entry points run on the UI dispatcher; the output thread reads immutable options.
    internal void SetMeterOptions(MeterOptions options)
    {
        Dispatcher.VerifyAccess();
        if (!options.IsValid()) throw new ArgumentOutOfRangeException(nameof(options));
        var styles = (AudioStyle[])_audioOptions.Styles.Clone();
        styles[_audioOptions.Group] = styles[_audioOptions.Group] with { Tuning = options };
        _audioOptions = _audioOptions with { Styles = styles };
        RenderAudioStyle();
        if (_audioBoard is { } board) board.Meter = options;
        if (_draft is { } draft) _draft = draft with { Audio = _audioOptions };
        SchedulePreferencesSave();
    }

    internal void SetScreenOptions(ScreenOptions options)
    {
        Dispatcher.VerifyAccess();
        if (!options.IsValid()) throw new ArgumentOutOfRangeException(nameof(options));
        _screenOptions = options;
        if (_draft is { } draft) _draft = draft with { Screen = options };
        SchedulePreferencesSave();
    }

    private RealtimeLightingRun? _realtime;

    private void InitializeRealtimeControls()
    {
        RealtimeLowerModeBox.ItemsSource = BoardModes.Where(item => AudioBoardControls.SupportsLowerMode(item.Id)).ToArray();
        SyncLowerMode();
        BoardGroupBox.ItemsSource = LightingGroups;
        AudioGroupBox.ItemsSource = LightingGroups;
        LoadRealtimeOptions(null);
        AudioSensitivity.ValueChanged += AudioSliderChanged;
        AudioRelease.ValueChanged += AudioSliderChanged;
        AudioGain.ValueChanged += AudioSliderChanged;
        IdleBrightnessSlider.ValueChanged += (_, _) => UpdateIdleLight();
    }

    private bool _syncingLowerMode;

    private void SyncLowerMode()
    {
        if (RealtimeLowerModeBox?.ItemsSource is null) return;
        _syncingLowerMode = true;
        RealtimeLowerModeBox.SelectedValue = LightingModeBox.SelectedValue is byte mode && AudioBoardControls.SupportsLowerMode(mode)
            ? mode : (byte)12;
        _syncingLowerMode = false;
    }

    private void RealtimeLowerModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingLowerMode && RealtimeLowerModeBox.SelectedValue is byte mode)
            LightingModeBox.SelectedValue = mode;
    }

    private void BoardModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BoardGroupPanel is null)
        {
            return;
        }
        SyncLowerMode();
        var mode = LightingModeBox.SelectedValue as byte?;
        BoardGroupPanel.Visibility = mode == 17 ? Visibility.Visible : Visibility.Collapsed;
        RightToLeftBox.Content = mode == 18 ? "由外至内" : "从右到左";
        if (!_syncingLightingUi)
        {
            SyncPreviewFromControls();
        }
    }

    private void LoadRealtimeOptions(AudioLightingOptions? options)
    {
        var profile = options ?? (_appPrefs is not null ? BuildAudioOptionsFromPrefs(_appPrefs.AudioTuning) : AudioLightingOptions.Default);
        _audioOptions = profile with { Styles = (AudioStyle[])profile.Styles.Clone() };
        _loadingAudioOptions = true;
        IdleColorPicker.ColorHex = $"#{profile.Idle.Color:X6}";
        IdleBrightnessSlider.Value = profile.Idle.Brightness;
        IdleBrightnessText.Text = $"{profile.Idle.Brightness}%";
        AudioGroupBox.SelectedIndex = _audioOptions.Group;
        RenderAudioStyle();
        _loadingAudioOptions = false;
    }

    private void OnIdlePickerColorChanged(object? sender, System.Windows.Media.Color color) => UpdateIdleLight();

    private void UpdateIdleLight()
    {
        if (_loadingAudioOptions) return;
        var rgb = IdleColorPicker.SelectedRgb;
        var idle = new IdleLight(rgb, (int)Math.Round(IdleBrightnessSlider.Value));
        IdleBrightnessText.Text = $"{idle.Brightness}%";
        _audioOptions = _audioOptions with { Idle = idle };
        if (_audioBoard is { } board) board.Idle = idle;
        if (_draft is { } draft) _draft = draft with { Audio = _audioOptions };
        SchedulePreferencesSave();
    }

    private void AudioGroupChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingAudioOptions || AudioSensitivity is null || AudioGroupBox.SelectedIndex is < 0 or > 3)
        {
            return;
        }
        _audioOptions = _audioOptions with { Group = AudioGroupBox.SelectedIndex };
        _loadingAudioOptions = true;
        RenderAudioStyle();
        _loadingAudioOptions = false;
        if (_audioBoard is { } board) board.Meter = _audioOptions.EffectiveMeter();
        SchedulePreferencesSave();
    }

    private void AudioSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingAudioOptions) return;
        var current = CurrentMeterOptions;
        SetMeterOptions(sender == AudioSensitivity ? current with { GateDb = -e.NewValue } :
            sender == AudioRelease ? current with { ReleaseMs = (int)Math.Round(e.NewValue) } :
            current with { GainDb = e.NewValue });
    }

    private void RenderAudioStyle()
    {
        var meter = CurrentMeterOptions;
        var wasLoading = _loadingAudioOptions;
        _loadingAudioOptions = true;
        AudioSensitivity.Value = -meter.GateDb;
        AudioRelease.Value = meter.ReleaseMs;
        AudioGain.Value = meter.GainDb;
        AudioSensitivityText.Text = $"{meter.GateDb:0.#} dBFS";
        AudioReleaseText.Text = $"{meter.ReleaseMs} ms";
        AudioGainText.Text = $"{meter.GainDb:+0.#;-0.#;0} dB";
        SyncAudioAdvancedSliders(meter);
        SyncCompAudioControlsFromMeter(meter);
        _loadingAudioOptions = wasLoading;
    }

    private AudioLightingOptions GetAudioOptions() =>
        _audioOptions with { Styles = (AudioStyle[])_audioOptions.Styles.Clone() };

    private async void StartAudio(object sender, RoutedEventArgs e)
    {
        if (GetAudioOptions() is { } options && _draft is { } draft && TryGetLighting(out var light))
        {
            var settings = draft.GetSettings();
            light.Write(settings);
            _draft = draft with { Audio = options, RealtimeMode = 29, SettingsHex = Convert.ToHexString(settings) };
            await StartAudioAsync(_draft);
        }
    }

    private Task StartAudioAsync(LocalKeyboardProfile profile)
    {
        if (_snapshot is not { } snapshot || _writing) return Task.CompletedTask;
        var palette = profile.CustomColors is { } colors && profile.LedIndices is { } map &&
            map.AsSpan().SequenceEqual(snapshot.LedIndices) ? colors : snapshot.CustomColors;
        var controls = new AudioBoardControls(new(LegacyLightingSettings.Read(profile.GetSettings()), (byte[])palette.Clone()),
            (profile.Audio ?? AudioLightingOptions.Default).EffectiveMeter())
        {
            Idle = (profile.Audio ?? AudioLightingOptions.Default).Idle,
            Palette = _selectedAudioPalette,
            CustomGradient = _customGradient,
            AudioDeviceId = _selectedAudioDeviceId
        };
        return StartRealtimeAsync("声音律动", 29, points => new AudioColorSource(points, controls), controls);
    }

    private async void StartScreen(object sender, RoutedEventArgs e)
    {
        if (_draft is not null)
            _draft = _draft with { RealtimeMode = 30, Screen = _screenOptions };
        await StartScreenAsync();
    }

    private Task StartScreenAsync() =>
        StartRealtimeAsync("如影随行", 30, points => new ScreenColorSource(points, () => _screenOptions, _screenEnhance));

    private bool UpdateAudioBoard(LegacyLightingSettings lighting, bool refreshPalette = false)
    {
        if (_audioBoard is not { } controls || _draft is not { } draft) return false;
        var current = controls.Board;
        var palette = current.Colors;
        if (refreshPalette && draft.CustomColors is { } colors && _snapshot is { } snapshot &&
            draft.LedIndices is { } map && map.AsSpan().SequenceEqual(snapshot.LedIndices))
            palette = (byte[])colors.Clone();
        if (lighting != current.Lighting || !ReferenceEquals(palette, current.Colors))
        {
            controls.Board = new(lighting, palette);
            var settings = draft.GetSettings();
            lighting.Write(settings);
            _draft = draft with { SettingsHex = Convert.ToHexString(settings), RealtimeMode = 29 };
            RealtimeStateLabel.Text = AudioStateLabel(lighting.Mode);
        }
        return true;
    }

    private void StopRealtime(object sender, RoutedEventArgs e)
    {
        SaveActiveRealtimeMode(0);
        _realtime?.RequestStop();
        if (_draft is not null)
        {
            _draft = _draft with { RealtimeMode = 0 };
        }
    }

    internal async Task StopRealtimeAsync()
    {
        if (_realtime is not { } run)
        {
            return;
        }
        run.RequestStop();
        try
        {
            await run.Completion;
        }
        catch (Exception)
        {
            // The start handler observes and displays the same completion.
        }
        if (ReferenceEquals(_realtime, run)) ClearRealtime();
    }

    private async Task StartRealtimeAsync(string name, byte modeCode,
        Func<LedPoint[], IRealtimeColorSource> source, AudioBoardControls? audio = null)
    {
        if (_writing || _snapshot is not { } snapshot)
        {
            return;
        }

        var points = MakeLedPoints(snapshot.LedIndices);
        if (points.Length == 0)
        {
            ShowToast("设备没有可用的 LED 映射。", ToastKind.Warning);
            return;
        }

        // Seamless Hot-Swap: if realtime engine is already active, swap color source in place without exiting 0xFE!
        if (_realtime is { } activeRun)
        {
            _audioBoard = audio;
            _activeRealtimeMode = modeCode;
            _lastRealtimeMode = modeCode;
            SaveActiveRealtimeMode(modeCode);
            activeRun.SwapSource(() => source(points), audio);
            RealtimeIndicatorDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SuccessBrush");
            RealtimeStateLabel.Text = audio is null ? $"{name}运行中" : AudioStateLabel(audio.Board.Lighting.Mode);
            UpdateRunningLeafDots();
            ShowToast($"已无缝切换至「{name}」。", ToastKind.Success);
            return;
        }

        var prior = _draft is { } draft ? draft.GetSettings()[1] : (byte)6;
        var fallback = prior is >= 1 and <= 20 ? prior : (byte)6;
        var brightness = BrightnessBox.SelectedItem is int set ? (byte)set : (byte)Math.Min(4, (int)snapshot.Settings[2]);
        var ledIndices = (byte[])snapshot.LedIndices.Clone();

        void OnLiveFrame(byte[] liveFrame)
        {
            var nowTick = Stopwatch.GetTimestamp();
            if ((nowTick - Interlocked.Read(ref _lastPreviewFrameTick)) * 1000.0 / Stopwatch.Frequency < 36.0)
            {
                return;
            }
            Interlocked.Exchange(ref _lastPreviewFrameTick, nowTick);
            var copy = (byte[])liveFrame.Clone();
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (_realtime is not null)
                {
                    ApplyRealtimeFrameToPreview(copy, ledIndices);
                }
            });
        }

        using var run = new RealtimeLightingRun(_device, snapshot, brightness, fallback, () => source(points), audio, OnLiveFrame);
        _realtime = run;
        _audioBoard = audio;
        _activeRealtimeMode = modeCode;
        _lastRealtimeMode = modeCode;
        UpdateLightingPreviewLoopState();
        UpdateRunningLeafDots();
        RefreshRealtimeButtons();
        RealtimeIndicatorDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
        RealtimeStateLabel.Text = $"正在启动{name}...";
        ShowToast($"正在启动{name}...", ToastKind.Info);
        try
        {
            try
            {
                await run.Ready;
                if (!_closed && ReferenceEquals(_realtime, run))
                {
                    RealtimeIndicatorDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SuccessBrush");
                    RealtimeStateLabel.Text = audio is null ? $"{name}运行中" : AudioStateLabel(audio.Board.Lighting.Mode);
                    SaveActiveRealtimeMode(modeCode);
                    UpdateRunningLeafDots();
                    ShowToast($"{name}运行中。", ToastKind.Success);
                }
            }
            finally
            {
                await run.Completion;
            }
            if (!_closed)
            {
                ShowToast("实时灯光已停止，板载模式已恢复。", ToastKind.Info);
            }
        }
        catch (OperationCanceledException)
        {
            if (!_closed)
            {
                ShowToast("实时灯光已取消。", ToastKind.Info);
            }
        }
        catch (Exception error)
        {
            _log.Write("Realtime lighting failed.", error);
            if (!_closed)
            {
                ShowToast($"{name}已停止。{error.Message}", ToastKind.Error);
            }
        }
        finally
        {
            if (ReferenceEquals(_realtime, run)) ClearRealtime();
            if (!_closed && _realtime is null)
            {
                RealtimeIndicatorDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextTertiaryBrush");
                RealtimeStateLabel.Text = "实时引擎待机中";
                UpdateRunningLeafDots();
                RefreshRealtimeButtons();
                UpdateLightingPreviewLoopState();
                SyncPreviewFromControls();
            }
        }
    }

    private void UpdateRunningLeafDots()
    {
        if (RunDotAudioMeter is null) return;
        var active = _realtime is not null ? _activeRealtimeMode : (byte)0;
        RunDotAudioMeter.Visibility = active == 29 ? Visibility.Visible : Visibility.Collapsed;
        RunDotScreenSync.Visibility = active == 30 ? Visibility.Visible : Visibility.Collapsed;
        RunDotAudioFft.Visibility = active == 31 ? Visibility.Visible : Visibility.Collapsed;
        RunDotDashboard.Visibility = active == 32 ? Visibility.Visible : Visibility.Collapsed;
        RunDotInteractive.Visibility = active == 33 ? Visibility.Visible : Visibility.Collapsed;
        RunDotComposite.Visibility = active == 34 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string AudioStateLabel(byte mode) => AudioBoardControls.SupportsLowerMode(mode)
        ? "声音律动运行中" : "声音律动运行中 · 此模式下方暂用滚动";

    private void ClearRealtime()
    {
        _realtime = null;
        _audioBoard = null;
        _activeRealtimeMode = 0;
    }

    internal static LedPoint[] MakeLedPoints(byte[] map)
    {
        var rows = LegacyKeyboardLayout.Rows;
        var width = rows.Max(row => row.Sum(key => key.Width));
        var points = new List<LedPoint>();
        for (var row = 0; row < rows.Count; row++)
        {
            double x = 0;
            foreach (var key in rows[row])
            {
                if (map[key.Slot] < LegacyKeyboardProtocol.KeyCount)
                {
                    points.Add(new(key.Slot, map[key.Slot], (x + key.Width / 2) / width, (double)row / (rows.Count - 1)));
                }
                x += key.Width;
            }
        }
        return points.DistinctBy(point => point.Index).ToArray();
    }

    private void RefreshRealtimeButtons()
    {
        var canRun = !_writing && _snapshot is not null;
        StartAudioButton.IsEnabled = canRun;
        StartScreenButton.IsEnabled = canRun;
        StartFftButton.IsEnabled = canRun;
        StartDashboardButton.IsEnabled = canRun;
        StartInteractiveButton.IsEnabled = canRun;
        StartCompositeButton.IsEnabled = canRun;
        StopRealtimeButton.IsEnabled = _realtime is not null;

        // Also keep live CustomColors buffer synced for Compositor CustomPerKey / Board Mode 19
        if (_draft?.CustomColors is { } cc && cc.Length == _boardConfig.CustomColors.Length)
        {
            Array.Copy(cc, _boardConfig.CustomColors, cc.Length);
        }
    }
}
