using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rainy75.Core;

namespace Rainy75.App;

public partial class MainWindow
{
    private readonly Dictionary<int, Button> _ledButtons = [];
    private PhysicalKey? _selectedLedKey;

    private void SelectLed(PhysicalKey key)
    {
        if (_draft?.CustomColors is not { } colors || _draft.LedIndices is not { } mapping)
        {
            return;
        }
        _selectedLedKey = key;
        if (BrushPaintCheckBox.IsChecked == true)
        {
            PaintSingleLedSlot(key.Slot, erase: false);
            return;
        }
        var offset = mapping[key.Slot] * 3;
        CustomColorBox.Text = $"#{colors[offset]:X2}{colors[offset + 1]:X2}{colors[offset + 2]:X2}";
        RenderCustomLighting();
    }

    private void RenderCustomLighting()
    {
        var colors = _draft?.CustomColors;
        var mapping = _draft?.LedIndices;
        foreach (var (slot, button) in _ledButtons)
        {
            var led = mapping?[slot] ?? byte.MaxValue;
            var highlighted = slot == _selectedLedKey?.Slot;
            button.IsEnabled = colors is not null && led < LegacyKeyboardProtocol.KeyCount;
            button.BorderThickness = new Thickness(highlighted ? 2.2 : 1);
            if (highlighted)
            {
                button.SetResourceReference(BorderBrushProperty, "AccentBrush");
            }
            else
            {
                button.SetResourceReference(BorderBrushProperty, "KeycapBorderBrush");
            }
            button.ToolTip = null;
            button.ClearValue(BackgroundProperty);
            button.ClearValue(ForegroundProperty);
            if (colors is null || led >= LegacyKeyboardProtocol.KeyCount)
            {
                continue;
            }
            var color = Color.FromRgb(colors[led * 3], colors[led * 3 + 1], colors[led * 3 + 2]);
            button.Background = new SolidColorBrush(color);
            button.Foreground = color.R * 3 + color.G * 6 + color.B > 1280 ? Brushes.Black : Brushes.White;
            button.ToolTip = $"LED {led} · #{color.R:X2}{color.G:X2}{color.B:X2}";
        }

        var hasTable = colors is not null && mapping is not null;
        var hasSelection = hasTable && _selectedLedKey is { } key && mapping![key.Slot] < LegacyKeyboardProtocol.KeyCount;
        CustomSelectionText.Text = hasSelection
            ? $"已选 {_selectedLedKey!.Label} · LED {mapping![_selectedLedKey.Slot]}"
            : "点击上方键盘中的任意按键为其单独着色";
        StageLedButton.IsEnabled = hasSelection;
        ClearLedButton.IsEnabled = hasSelection;
        StageAllLedButton.IsEnabled = hasTable;
        ClearAllLedButton.IsEnabled = hasTable;
    }

    private bool TryGetCustomColor(out uint rgb)
    {
        var input = CustomColorBox.Text.Trim().TrimStart('#');
        if (uint.TryParse(input, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb) && input.Length == 6)
        {
            return true;
        }
        ShowToast("请输入六位 RGB 颜色，例如 #134F97。", ToastKind.Warning);
        return false;
    }

    private void StageLed(object sender, RoutedEventArgs e)
    {
        if (TryGetCustomColor(out var rgb))
        {
            StageColors(rgb, all: false);
        }
    }

    private void ClearLed(object sender, RoutedEventArgs e) => StageColors(0, all: false);

    private void StageAllLeds(object sender, RoutedEventArgs e)
    {
        if (TryGetCustomColor(out var rgb))
        {
            StageColors(rgb, all: true);
        }
    }

    private void ClearAllLeds(object sender, RoutedEventArgs e) => StageColors(0, all: true);

    private void StageColors(uint rgb, bool all)
    {
        if (_draft?.CustomColors is not { } colors || _draft.LedIndices is not { } mapping)
        {
            return;
        }
        int[] slots = all ? _ledButtons.Keys.ToArray() :
            _selectedLedKey is { } key ? [key.Slot] : [];
        foreach (var slot in slots)
        {
            var led = mapping[slot];
            if (led < LegacyKeyboardProtocol.KeyCount)
            {
                colors[led * 3] = (byte)(rgb >> 16);
                colors[led * 3 + 1] = (byte)(rgb >> 8);
                colors[led * 3 + 2] = (byte)rgb;
            }
        }
        var settings = _draft.GetSettings();
        settings[1] = 19;
        _draft = _draft with { SettingsHex = Convert.ToHexString(settings), RealtimeMode = 0 };
        LightingModeBox.SelectedValue = (byte)19;
        if (_audioBoard is not null && TryGetLighting(out var lighting)) UpdateAudioBoard(lighting, refreshPalette: true);
        ShowToast("单键颜色已暂存。", ToastKind.Success);
        RenderCustomLighting();
    }

    private async void ApplyCustom(object sender, RoutedEventArgs e)
    {
        if (_draft is not { } draft)
        {
            return;
        }
        LightingModeBox.SelectedValue = (byte)19;
        if (TryGetLighting(out var lighting))
        {
            if (UpdateAudioBoard(lighting, refreshPalette: true)) return;
            SaveActiveRealtimeMode(0);
            await StopRealtimeAsync();
            await ApplyCustomLightingAsync(draft, lighting);
        }
    }

    private async Task ApplyCustomLightingAsync(LocalKeyboardProfile draft, LegacyLightingSettings lighting)
    {
        if (draft.CustomColors is not { } colors || draft.LedIndices is not { } mapping)
        {
            ShowToast("请先读取键盘的 LED 映射。", ToastKind.Warning);
            return;
        }
        var requested = (byte[])colors.Clone();
        await ApplyDeviceAsync(draft.UsbRevision, async (protocol, snapshot, token) =>
        {
            if (!mapping.SequenceEqual(snapshot.LedIndices))
            {
                throw new InvalidOperationException("草稿与当前设备的 LED 布局不同。");
            }
            var applied = await protocol.UpdateCustomLightingAsync(requested, lighting, token);
            return snapshot with { CustomColors = applied.Colors, Settings = applied.Settings };
        }, "已写入单键颜色并启用自定义模式，读回一致。", snapshot =>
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
}
