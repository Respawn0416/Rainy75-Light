using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using Rainy75.Core;

namespace Rainy75.App;

public partial class MainWindow
{
    private sealed record MacroAction(int Id, string Label, byte Type, bool Down);
    private sealed record MacroButtonChoice(string Label, byte Value);
    private sealed record MacroStepRow(string Action, string Button, ushort Delay);

    private static readonly MacroAction[] MacroActions =
    [
        new(0, "键盘按下", 0, true), new(1, "键盘松开", 0, false),
        new(2, "鼠标按下", 1, true), new(3, "鼠标松开", 1, false),
        new(4, "向左移动", 4, true), new(5, "向右移动", 4, false),
        new(6, "向上移动", 5, true), new(7, "向下移动", 5, false)
    ];

    private static readonly MacroButtonChoice[] MacroKeyboardButtons =
    [
        .. KeyAssignmentCatalog.Standard.Where(key => (key.Code & 0x00ff00) == 0 && (byte)key.Code != 0)
            .Select(key => new MacroButtonChoice(key.Label, (byte)key.Code)),
        new("左 Ctrl", 0xe0), new("左 Shift", 0xe1), new("左 Alt", 0xe2), new("左 Win", 0xe3),
        new("右 Ctrl", 0xe4), new("右 Shift", 0xe5), new("右 Alt", 0xe6), new("右 Win", 0xe7)
    ];

    private static readonly MacroButtonChoice[] MacroMouseButtons =
        [new("左键", 1), new("右键", 2), new("中键", 4), new("后退", 8), new("前进", 16)];

    private readonly List<MacroDefinition> _macros = [];
    private readonly HashSet<(byte Type, byte Button)> _recordedPresses = [];
    private Stopwatch? _recordClock;
    private List<LegacyMacroStep>? _recordSteps;
    private ushort? _fixedRecordDelay;
    private int _recordMacroIndex;
    private int _recordStepIndex;
    private MacroInputRecorder? _rawInput;

    private void InitializeMacroControls()
    {
        MacroActionBox.ItemsSource = MacroActions;
        MacroActionBox.SelectedIndex = 0;
        MacroTargetBox.ItemsSource = LegacyKeyboardLayout.Rows.SelectMany(row => row).Where(key => key.Slot != 90).ToArray();
        MacroLayerBox.ItemsSource = new[] { "主键层", "Fn 层" };
        MacroLayerBox.SelectedIndex = 0;
        MacroPlaybackBox.ItemsSource = new[] { "正常", "释放停止", "按下停止", "释放立即停止", "指定次数" };
        MacroPlaybackBox.SelectedIndex = 0;
    }

    private void LoadMacros()
    {
        _macros.Clear();
        _macros.AddRange(_draft?.Macros ?? []);
        RenderMacros(_macros.Count == 0 ? -1 : 0);
    }

    private void RenderMacros(int index)
    {
        MacroListBox.ItemsSource = _macros.ToArray();
        MacroListBox.SelectedIndex = index;
        RenderMacroSteps();
        RefreshMacroButtons();
    }

    private void RenderMacroSteps(int selectedStep = -1)
    {
        var index = MacroListBox.SelectedIndex;
        MacroNameBox.Text = index < 0 ? "" : _macros[index].Name;
        MacroStepsView.ItemsSource = index < 0 ? [] : _macros[index].Steps.Select(step =>
        {
            var action = MacroActions.FirstOrDefault(candidate => candidate.Type == step.Type && candidate.Down == step.Down);
            var buttons = step.Type == 0 ? MacroKeyboardButtons : MacroMouseButtons;
            var value = step.Type is 0 or 1
                ? buttons.FirstOrDefault(button => button.Value == step.Button)?.Label ?? $"0x{step.Button:X2}"
                : step.Button.ToString(CultureInfo.InvariantCulture);
            return new MacroStepRow(action?.Label ?? $"类型 {step.Type:X2}", value, step.Delay);
        }).ToArray();
        MacroStepsView.SelectedIndex = selectedStep;
    }

    private void MacroSelected(object sender, SelectionChangedEventArgs e)
    {
        if (MacroStepsView is not null)
        {
            StopMacroRecording();
            RenderMacroSteps();
        }
    }

    private void MacroActionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MacroButtonBox is null || MacroActionBox.SelectedItem is not MacroAction action)
        {
            return;
        }
        var buttons = action.Type is 0 or 1;
        MacroButtonBox.Visibility = buttons ? Visibility.Visible : Visibility.Collapsed;
        MacroAmountBox.Visibility = buttons ? Visibility.Collapsed : Visibility.Visible;
        MacroButtonBox.ItemsSource = action.Type == 0 ? MacroKeyboardButtons : MacroMouseButtons;
    }

    private void MacroStepSelected(object sender, SelectionChangedEventArgs e)
    {
        var index = MacroListBox.SelectedIndex;
        var stepIndex = MacroStepsView.SelectedIndex;
        if (index < 0 || stepIndex < 0 || stepIndex >= _macros[index].Steps.Length)
        {
            return;
        }
        var step = _macros[index].Steps[stepIndex];
        var action = MacroActions.FirstOrDefault(candidate => candidate.Type == step.Type && candidate.Down == step.Down);
        MacroActionBox.SelectedItem = action;
        MacroDelayBox.Text = step.Delay.ToString(CultureInfo.InvariantCulture);
        if (action is not null)
        {
            MacroAmountBox.Text = step.Button.ToString(CultureInfo.InvariantCulture);
            var items = action.Type == 0 ? MacroKeyboardButtons : MacroMouseButtons;
            MacroButtonBox.SelectedItem = items.FirstOrDefault(button => button.Value == step.Button);
        }
    }

    private void RefreshMacroButtons()
    {
        var capacity = _snapshot?.MacroCapacity ?? 0;
        var canWrite = !_writing && capacity > 0 && _snapshot?.MacroReadError is null &&
            _draft is not null && _draft.UsbRevision == _snapshot?.UsbRevision;
        ApplyMacrosButton.IsEnabled = canWrite;
        BindMacroButton.IsEnabled = canWrite;
        var used = LegacyMacros.HeaderLength + _macros.Sum(item => 6L + item.Steps.Length * 4L);
        MacroUsageText.Text = _snapshot?.MacroReadError ??
            (capacity > 0 ? $"板载宏占用 {used} / {capacity} 字节" : "连接键盘后读取板载宏容量");

        if (capacity > 0 && MacroUsageFill.Parent is FrameworkElement track)
        {
            var ratio = Math.Clamp((double)used / capacity, 0.0, 1.0);
            var targetWidth = Math.Max(0, (track.ActualWidth > 10 ? track.ActualWidth : 230) * ratio);
            MacroUsageFill.Width = targetWidth;
            var fillKey = ratio >= 0.95 ? "DangerBrush" : ratio >= 0.75 ? "WarningBrush" : "AccentBrush";
            MacroUsageFill.SetResourceReference(Border.BackgroundProperty, fillKey);
        }
        else
        {
            MacroUsageFill.Width = 0;
        }
    }

    private void NewMacro(object sender, RoutedEventArgs e)
    {
        StopMacroRecording();
        if (_macros.Count == byte.MaxValue)
        {
            ShowToast("已达到宏索引上限。");
            return;
        }
        var number = 1;
        while (_macros.Any(item => item.Name == $"新宏 {number}"))
        {
            number++;
        }
        _macros.Add(new($"新宏 {number}", []));
        StoreMacroDraft();
        RenderMacros(_macros.Count - 1);
    }

    private void RenameMacro(object sender, RoutedEventArgs e)
    {
        var index = MacroListBox.SelectedIndex;
        var name = MacroNameBox.Text.Trim();
        if (index < 0 || name.Length == 0)
        {
            return;
        }
        _macros[index] = _macros[index] with { Name = name };
        StoreMacroDraft();
        RenderMacros(index);
    }

    private void RemoveMacro(object sender, RoutedEventArgs e)
    {
        StopMacroRecording();
        var index = MacroListBox.SelectedIndex;
        if (index < 0)
        {
            return;
        }
        _macros.RemoveAt(index);
        if (_draft is { } draft)
        {
            UpdateBindings(draft.KeyAssignments, _snapshot?.FactoryAssignments);
            if (draft.FnAssignments is { } fn)
            {
                UpdateBindings(fn, null);
            }
            RenderKeymap();
        }
        StoreMacroDraft();
        RenderMacros(Math.Min(index, _macros.Count - 1));
        ShowToast("已从草稿移除宏及其绑定。");

        void UpdateBindings(uint[] map, uint[]? defaults)
        {
            foreach (var slot in _keyButtons.Keys)
            {
                var code = map[slot];
                if (!LegacyMacros.IsBinding(code))
                {
                    continue;
                }
                var position = LegacyMacros.BindingIndex(code);
                if (position == index)
                {
                    map[slot] = defaults?[slot] ?? 0u;
                }
                else if (position > index)
                {
                    map[slot] = (code & 0xff00ff) | (uint)(position - 1) << 8;
                }
            }
        }
    }

    private async void ImportMacro(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "原版宏文件|*.mac" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            if (_macros.Count >= byte.MaxValue)
            {
                ShowToast("已达到宏索引上限。");
                return;
            }
            var macro = await MacroFile.OpenAsync(dialog.FileName);
            _macros.Add(macro);
            StoreMacroDraft();
            RenderMacros(_macros.Count - 1);
            ShowToast($"已导入 {macro.Name}。");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            ShowToast($"无法导入宏。{error.Message}");
        }
    }

    private async void ExportMacro(object sender, RoutedEventArgs e)
    {
        var index = MacroListBox.SelectedIndex;
        if (index < 0)
        {
            return;
        }
        var macro = _macros[index];
        var dialog = new SaveFileDialog { Filter = "原版宏文件|*.mac", FileName = "Rainy75.mac" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            await MacroFile.SaveAsync(macro, dialog.FileName);
            ShowToast($"已导出 {macro.Name}。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowToast($"无法导出宏。{error.Message}");
        }
    }

    private void StoreMacroDraft()
    {
        if (_draft is { } draft)
        {
            _draft = draft with { Macros = _macros.ToArray() };
        }
    }

    private bool TryReadMacroEditor(out LegacyMacroStep step)
    {
        step = null!;
        if (MacroActionBox.SelectedItem is not MacroAction action ||
            !ushort.TryParse(MacroDelayBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var delay))
        {
            ShowToast("请选择宏动作并填写 0 至 65535 毫秒的延时。");
            return false;
        }
        byte button;
        if (action.Type is 0 or 1 && MacroButtonBox.SelectedItem is MacroButtonChoice key)
        {
            button = key.Value;
        }
        else if (action.Type is 4 or 5 && byte.TryParse(MacroAmountBox.Text, out button) && button > 0)
        {
        }
        else
        {
            ShowToast("请选择按键，或输入 1 至 255 的移动量。");
            return false;
        }
        step = new(delay, action.Type, button, action.Down);
        return true;
    }

    private void InsertMacroStep(object sender, RoutedEventArgs e)
    {
        if (MacroListBox.SelectedIndex >= 0 && TryReadMacroEditor(out var step))
        {
            var at = MacroStepsView.SelectedIndex < 0 ? _macros[MacroListBox.SelectedIndex].Steps.Length : MacroStepsView.SelectedIndex + 1;
            UpdateMacroSteps(steps => steps.Insert(at, step), at);
        }
    }

    private void ReplaceMacroStep(object sender, RoutedEventArgs e)
    {
        if (MacroStepsView.SelectedIndex is >= 0 and var index && TryReadMacroEditor(out var step))
        {
            UpdateMacroSteps(steps => steps[index] = step, index);
        }
    }

    private void RemoveMacroStep(object sender, RoutedEventArgs e)
    {
        if (MacroStepsView.SelectedIndex is >= 0 and var index)
        {
            UpdateMacroSteps(steps => steps.RemoveAt(index), index);
        }
    }

    private void MoveMacroStep(object sender, RoutedEventArgs e)
    {
        if (MacroListBox.SelectedIndex < 0 || MacroStepsView.SelectedIndex < 0 ||
            sender is not Button { Tag: string direction })
        {
            return;
        }
        var index = MacroStepsView.SelectedIndex;
        var to = index + (direction == "-1" ? -1 : 1);
        if (to >= 0 && to < _macros[MacroListBox.SelectedIndex].Steps.Length)
        {
            UpdateMacroSteps(steps => (steps[to], steps[index]) = (steps[index], steps[to]), to);
        }
    }

    private void UpdateMacroSteps(Action<List<LegacyMacroStep>> change, int selected)
    {
        StopMacroRecording();
        var index = MacroListBox.SelectedIndex;
        if (index < 0)
        {
            return;
        }
        var values = _macros[index].Steps.ToList();
        change(values);
        _macros[index] = _macros[index] with { Steps = values.ToArray() };
        StoreMacroDraft();
        RenderMacroSteps(Math.Min(selected, values.Count - 1));
        RefreshMacroButtons();
    }

    private void ToggleMacroRecord(object sender, RoutedEventArgs e)
    {
        if (_recordClock is not null)
        {
            StopMacroRecording();
            return;
        }
        if (MacroListBox.SelectedIndex < 0)
        {
            NewMacro(sender, e);
        }
        if (MacroListBox.SelectedIndex < 0)
        {
            return;
        }
        if (MacroFixedDelay.IsChecked == true)
        {
            if (!ushort.TryParse(MacroRecordDelayBox.Text, out var delay))
            {
                ShowToast("固定延时须为 0 至 65535 毫秒。");
                return;
            }
            _fixedRecordDelay = delay;
        }
        else
        {
            _fixedRecordDelay = null;
        }
        _recordMacroIndex = MacroListBox.SelectedIndex;
        _recordSteps = _macros[_recordMacroIndex].Steps.ToList();
        _recordStepIndex = MacroStepsView.SelectedIndex < 0
            ? _recordSteps.Count : MacroStepsView.SelectedIndex + 1;
        _recordClock = Stopwatch.StartNew();
        MacroRecordButton.Content = "停止录制";
        MacroRecordButton.Style = (Style)FindResource("DangerButtonStyle");
        MacroCaptureBox.Text = "录制中，Esc 停止";
        MacroCaptureBox.Focus();
        if (MacroGlobalRecord.IsChecked == true)
        {
            try
            {
                _rawInput = new(new WindowInteropHelper(this).Handle, OnRawMacroInput);
                MacroCaptureBox.Text = "全局录制中，Esc 停止";
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException)
            {
                _log.Write("Global macro recording registration failed.", error);
                ShowToast("已改用宏页输入区域录制。", ToastKind.Info);
            }
        }
    }

    private void OnMacroKeyDown(object sender, KeyEventArgs e) => RecordKey(e, down: true);
    private void OnMacroKeyUp(object sender, KeyEventArgs e) => RecordKey(e, down: false);
    private void OnMacroMouseDown(object sender, MouseButtonEventArgs e) => RecordMouse(e, down: true);
    private void OnMacroMouseUp(object sender, MouseButtonEventArgs e) => RecordMouse(e, down: false);

    private void OnRawMacroInput(byte type, byte button, bool down)
    {
        if (_recordClock is null)
        {
            return;
        }
        if (type == 0 && button == 0x29)
        {
            if (down)
            {
                StopMacroRecording();
            }
            return;
        }
        RecordMacroAction(type, button, down);
    }

    private void RecordKey(KeyEventArgs e, bool down)
    {
        if (_recordClock is null)
        {
            return;
        }
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape && down)
        {
            StopMacroRecording();
        }
        else if (_rawInput is null && !e.IsRepeat && MacroKeyUsage.FromKey(key) is byte usage)
        {
            RecordMacroAction(0, usage, down);
        }
    }

    private void RecordMouse(MouseButtonEventArgs e, bool down)
    {
        if (_recordClock is not null)
        {
            e.Handled = true;
            byte usage = e.ChangedButton switch
            {
                MouseButton.Left => 1, MouseButton.Right => 2, MouseButton.Middle => 4,
                MouseButton.XButton1 => 8, MouseButton.XButton2 => 16, _ => 0
            };
            if (usage != 0)
            {
                RecordMacroAction(1, usage, down);
            }
        }
    }

    private void RecordMacroAction(byte type, byte button, bool down)
    {
        var pressed = (type, button);
        if (!(down ? _recordedPresses.Add(pressed) : _recordedPresses.Remove(pressed)))
        {
            return;
        }
        var delay = _fixedRecordDelay ?? (ushort)Math.Min(ushort.MaxValue, _recordClock!.ElapsedMilliseconds);
        _recordClock!.Restart();
        _recordSteps!.Insert(_recordStepIndex++, new(delay, type, button, down));
    }

    private void StopMacroRecording()
    {
        if (_recordClock is null)
        {
            return;
        }
        _rawInput?.Dispose();
        _rawInput = null;
        foreach (var (type, button) in _recordedPresses.ToArray())
        {
            RecordMacroAction(type, button, down: false);
        }
        _macros[_recordMacroIndex] = _macros[_recordMacroIndex] with { Steps = _recordSteps!.ToArray() };
        _recordClock = null;
        _recordSteps = null;
        MacroRecordButton.Content = "开始录制";
        MacroRecordButton.Style = (Style)FindResource("PrimaryButtonStyle");
        MacroCaptureBox.Text = "在此区域输入，Esc 停止";
        StoreMacroDraft();
        RenderMacroSteps(_recordStepIndex - 1);
        RefreshMacroButtons();
    }

    private async void BindMacro(object sender, RoutedEventArgs e)
    {
        if (MacroListBox.SelectedIndex < 0 || MacroTargetBox.SelectedItem is not PhysicalKey target)
        {
            ShowToast("请选择要绑定的宏和物理键。");
            return;
        }
        if (_macros[MacroListBox.SelectedIndex].Steps.Length == 0)
        {
            ShowToast("请先添加或录制宏动作。");
            return;
        }
        var mode = MacroPlaybackBox.SelectedIndex;
        if (mode is < 0 or > 4)
        {
            ShowToast("请选择一项宏播放方式。");
            return;
        }
        byte repeats = 0;
        if (mode == 4 && (!byte.TryParse(MacroRepeatBox.Text, out repeats) || repeats == 0))
        {
            ShowToast("播放次数须为 1 至 255。");
            return;
        }
        await ApplyMacroLibraryAsync(target.Slot, MacroLayerBox.SelectedIndex == 1,
            LegacyMacros.Bind((byte)MacroListBox.SelectedIndex, (byte)mode, repeats));
    }

    private async void ApplyMacroLibrary(object sender, RoutedEventArgs e) =>
        await ApplyMacroLibraryAsync(null, false, 0);

    private async Task ApplyMacroLibraryAsync(int? slot, bool useFn, uint binding)
    {
        StopMacroRecording();
        if (_draft is not { } draft || _snapshot is not { } device)
        {
            return;
        }
        var desired = _macros.Select(macro => macro.Steps).ToArray();
        var main = (uint[])draft.KeyAssignments.Clone();
        var fn = (uint[])(draft.FnAssignments ?? device.FnAssignments).Clone();
        if (slot is int selected)
        {
            (useFn ? fn : main)[selected] = binding;
        }
        await ApplyDeviceAsync(draft.UsbRevision, async (protocol, snapshot, token) =>
        {
            var values = await protocol.UpdateMacrosAsync(desired, snapshot.MacroCapacity, (liveMain, liveFn) =>
            {
                foreach (var key in _keyButtons.Keys.Where(key => key != 90))
                {
                    ApplyBinding(main[key], liveMain, key);
                    ApplyBinding(fn[key], liveFn, key);
                }
            }, token);
            return snapshot with { KeyAssignments = values.Main, FnAssignments = values.Fn, MacroData = values.Data };
        }, slot is null ? "已写入宏库并校验。": "已写入宏及绑定，读回一致。", snapshot =>
        {
            if (ReferenceEquals(_draft, draft) && slot is int selected)
            {
                var layer = useFn ? draft.FnAssignments : draft.KeyAssignments;
                if (layer is not null)
                {
                    layer[selected] = binding;
                    RenderKeymap();
                }
            }
        });

        void ApplyBinding(uint value, uint[] live, int key)
        {
            if (LegacyMacros.IsBinding(value) && LegacyMacros.BindingIndex(value) >= desired.Length)
            {
                throw new ArgumentException("配置中有按键引用了不存在的宏。");
            }
            if (LegacyMacros.IsBinding(live[key]) || LegacyMacros.IsBinding(value))
            {
                live[key] = value;
            }
        }
    }

    // ==================== 1.9.0 TEXT-TO-MACRO & BATCH MACRO TOOLS ====================

    private void GenerateMacroFromText(object sender, RoutedEventArgs e)
    {
        var text = MacroTextInputBox.Text;
        if (string.IsNullOrEmpty(text))
        {
            ShowToast("请先在「文本转宏」输入框中输入英文/数字/符号文本。", ToastKind.Warning);
            return;
        }
        if (MacroListBox.SelectedIndex < 0)
        {
            NewMacro(sender, e);
        }
        if (MacroListBox.SelectedIndex < 0) return;

        var stepDelay = ushort.TryParse(MacroDelayBox.Text, out var parsed) ? Math.Clamp(parsed, (ushort)5, (ushort)2000) : (ushort)20;
        var generated = new List<LegacyMacroStep>(text.Length * 4);
        foreach (var ch in text)
        {
            if (!TryMapAsciiToHid(ch, out var usage, out var shift)) continue;
            if (shift) generated.Add(new(stepDelay, 0, 0xE1, true));  // Left Shift Down
            generated.Add(new(stepDelay, 0, usage, true));
            generated.Add(new(stepDelay, 0, usage, false));
            if (shift) generated.Add(new(stepDelay, 0, 0xE1, false)); // Left Shift Up
        }

        if (generated.Count == 0)
        {
            ShowToast("未找到可转换的 ASCII 字符，请输入英文字母、数字或常用符号。", ToastKind.Warning);
            return;
        }

        UpdateMacroSteps(steps => steps.AddRange(generated), _macros[MacroListBox.SelectedIndex].Steps.Length + generated.Count - 1);
        MacroTextInputBox.Clear();
        ShowToast($"已自动生成 {generated.Count} 条按键步骤。", ToastKind.Success);
    }

    private void ScaleMacroDelays(object sender, RoutedEventArgs e)
    {
        if (MacroListBox.SelectedIndex < 0 || sender is not Button { Tag: string factorStr } ||
            !double.TryParse(factorStr, CultureInfo.InvariantCulture, out var factor))
        {
            return;
        }
        UpdateMacroSteps(steps =>
        {
            for (var i = 0; i < steps.Count; i++)
            {
                var next = (ushort)Math.Clamp(Math.Round(steps[i].Delay * factor), 1, ushort.MaxValue);
                steps[i] = steps[i] with { Delay = next };
            }
        }, Math.Max(0, MacroStepsView.SelectedIndex));
        ShowToast($"已将当前宏全部延时缩放 ×{factor:0.##}。", ToastKind.Success);
    }

    private void UniformMacroDelays(object sender, RoutedEventArgs e)
    {
        if (MacroListBox.SelectedIndex < 0) return;
        if (!ushort.TryParse(MacroDelayBox.Text, out var delay))
        {
            ShowToast("请在延时框填入 0 至 65535 毫秒的目标延时。", ToastKind.Warning);
            return;
        }
        UpdateMacroSteps(steps =>
        {
            for (var i = 0; i < steps.Count; i++)
            {
                steps[i] = steps[i] with { Delay = delay };
            }
        }, Math.Max(0, MacroStepsView.SelectedIndex));
        ShowToast($"已将所有步骤延时统一设为 {delay} ms。", ToastKind.Success);
    }

    private void CleanMacroMouseJitter(object sender, RoutedEventArgs e)
    {
        if (MacroListBox.SelectedIndex < 0) return;
        var removed = 0;
        UpdateMacroSteps(steps =>
        {
            for (var i = steps.Count - 1; i >= 0; i--)
            {
                if (steps[i].Type is 4 or 5 && steps[i].Button <= 2)
                {
                    steps.RemoveAt(i);
                    removed++;
                }
            }
        }, 0);
        ShowToast(removed > 0 ? $"已清理 {removed} 条微小鼠标抖动步骤。" : "当前宏中无冗余鼠标微移动。", ToastKind.Info);
    }

    private static bool TryMapAsciiToHid(char c, out byte usage, out bool shift)
    {
        shift = false;
        usage = 0;
        if (c is >= 'a' and <= 'z') { usage = (byte)(0x04 + (c - 'a')); return true; }
        if (c is >= 'A' and <= 'Z') { usage = (byte)(0x04 + (c - 'A')); shift = true; return true; }
        if (c is >= '1' and <= '9') { usage = (byte)(0x1E + (c - '1')); return true; }
        if (c == '0') { usage = 0x27; return true; }

        (usage, shift) = c switch
        {
            '\n' or '\r' => ((byte)0x28, false),
            '\t' => ((byte)0x2B, false),
            ' ' => ((byte)0x2C, false),
            '-' => ((byte)0x2D, false), '_' => ((byte)0x2D, true),
            '=' => ((byte)0x2E, false), '+' => ((byte)0x2E, true),
            '[' => ((byte)0x2F, false), '{' => ((byte)0x2F, true),
            ']' => ((byte)0x30, false), '}' => ((byte)0x30, true),
            '\\' => ((byte)0x31, false), '|' => ((byte)0x31, true),
            ';' => ((byte)0x33, false), ':' => ((byte)0x33, true),
            '\'' => ((byte)0x34, false), '"' => ((byte)0x34, true),
            '`' => ((byte)0x35, false), '~' => ((byte)0x35, true),
            ',' => ((byte)0x36, false), '<' => ((byte)0x36, true),
            '.' => ((byte)0x37, false), '>' => ((byte)0x37, true),
            '/' => ((byte)0x38, false), '?' => ((byte)0x38, true),
            '!' => ((byte)0x1E, true), '@' => ((byte)0x1F, true), '#' => ((byte)0x20, true),
            '$' => ((byte)0x21, true), '%' => ((byte)0x22, true), '^' => ((byte)0x23, true),
            '&' => ((byte)0x24, true), '*' => ((byte)0x25, true), '(' => ((byte)0x26, true),
            ')' => ((byte)0x27, true),
            _ => ((byte)0, false)
        };
        return usage != 0;
    }
}
