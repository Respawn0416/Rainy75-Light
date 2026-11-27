using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Rainy75.App.Lighting;
using Rainy75.Core;

namespace Rainy75.App;

public partial class MainWindow
{
    private static readonly int[] ProfileKeySlots = LegacyKeyboardLayout.Rows.SelectMany(row => row)
        .Where(key => key.Slot != 90).Select(key => key.Slot).ToArray();
    private readonly ProfileLibrary _profiles = ProfileLibrary.ForCurrentUser();
    private ProfileCatalog _catalog = ProfileCatalog.Empty;
    private DispatcherTimer? _appSwitchTimer;
    private Guid? _switchedProfile;
    private long _switchedConnection;
    private bool _profileIo;
    private bool _appSwitching;
    private bool _renderingProfiles;
    private ManagedProfile? SelectedProfile => ProfileListBox.SelectedItem as ManagedProfile;

    private async void OnProfilesLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnProfilesLoaded;
        var asm = Assembly.GetExecutingAssembly();
        var ver = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? asm.GetName().Version?.ToString(3) ?? "2.0.0 开发版";
        VersionText.Text = $"Rainy75 {ver}";
        HeaderVersionBadge.Text = ver;
        _profileIo = true;
        try
        {
            _catalog = await _profiles.LoadAsync();
            if (_closed)
            {
                return;
            }
            RenderProfiles();
            if (SelectedProfile is { } selected)
            {
                UseProfile(selected.Settings);
            }
        }
        catch (Exception error) when (IsProfileError(error))
        {
            _log.Write("Local profiles could not be loaded.", error);
            ShowToast($"无法读取本地配置档。{error.Message}");
        }
        finally
        {
            _profileIo = false;
        }
        if (!_closed)
        {
            _appSwitchTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _appSwitchTimer.Tick += OnAppSwitchTick;
            _appSwitchTimer.Start();
        }
    }

    private async void OnAppSwitchTick(object? sender, EventArgs e)
    {
        if (!_catalog.AutoSwitch || _writing || _appSwitching || _profileIo || _closed ||
            _snapshot is not { } device)
        {
            return;
        }
        var path = ForegroundApplication.GetExecutable();
        var match = path is null || !_catalog.Profiles.Any(candidate => candidate.ApplicationPath is not null)
            ? null
            : _catalog.Profiles.FirstOrDefault(candidate =>
                candidate.Settings.UsbRevision == device.UsbRevision &&
                string.Equals(candidate.ApplicationPath, path, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            _switchedProfile = null;
            EvaluateSmartSceneTick();
            return;
        }
        if (_switchedProfile == match.Id && _switchedConnection == device.ConnectionId)
        {
            return;
        }

        _appSwitching = true;
        _switchedProfile = match.Id;
        _switchedConnection = device.ConnectionId;
        try
        {
            if (await ApplyProfileAsync(match.Settings.Copy(), $"已切换到 {match.Name}。") && !_closed)
            {
                UseProfile(match.Settings);
                ProfileListBox.SelectedItem = match;
                StartProfileRealtime(match.Settings);
            }
        }
        catch (Exception error) when (IsProfileError(error))
        {
            _log.Write("Foreground profile switch failed.", error);
            if (!_closed)
            {
                ShowToast($"应用配置未切换。{error.Message}");
            }
        }
        finally
        {
            _appSwitching = false;
        }
    }

    private void RenderProfiles()
    {
        _renderingProfiles = true;
        ProfileListBox.ItemsSource = _catalog.Profiles;
        ProfileListBox.SelectedItem = _catalog.Profiles.FirstOrDefault(profile => profile.Id == _catalog.Selected);
        AutoSwitchBox.IsChecked = _catalog.AutoSwitch;
        _renderingProfiles = false;
        RenderProfileInfo();
    }

    private void ProfileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!_renderingProfiles && ProfileNameBox is not null)
        {
            RenderProfileInfo();
        }
    }

    private void RenderProfileInfo()
    {
        ProfileNameBox.Text = SelectedProfile?.Name ?? "";
        ProfileLinkText.Text = SelectedProfile?.ApplicationPath is { } path ? $"已关联 {path}" : "未关联应用";
    }

    private void LoadManagedProfile(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is { } profile)
        {
            UseProfile(profile.Settings);
            ShowToast($"已载入草稿 {profile.Name}。");
        }
    }

    private void UseProfile(LocalKeyboardProfile profile)
    {
        StopMacroRecording();
        _draft = profile.Copy();
        LoadMacros();
        RenderDraft();
    }

    private async void AddManagedProfile(object sender, RoutedEventArgs e)
    {
        if (GetCurrentProfile() is not { } draft)
        {
            return;
        }
        var name = ProfileNameBox.Text.Trim();
        if (name.Length == 0)
        {
            name = $"配置 {_catalog.Profiles.Length + 1}";
        }
        var profile = new ManagedProfile(Guid.NewGuid(), name, null, draft.Copy());
        await SaveProfilesAsync(_catalog with { Selected = profile.Id, Profiles = [.. _catalog.Profiles, profile] }, "已保存新配置。");
    }

    private async void UpdateManagedProfile(object sender, RoutedEventArgs e)
    {
        var name = ProfileNameBox.Text.Trim();
        if (SelectedProfile is { } selected && GetCurrentProfile() is { } draft && name.Length > 0)
        {
            await ReplaceProfileAsync(selected with { Name = name, Settings = draft.Copy() }, "已更新所选配置。");
        }
    }

    private async void DuplicateManagedProfile(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is { } selected)
        {
            var copy = new ManagedProfile(Guid.NewGuid(), $"{selected.Name} 副本", null, selected.Settings.Copy());
            await SaveProfilesAsync(_catalog with { Selected = copy.Id, Profiles = [.. _catalog.Profiles, copy] }, "已复制配置。");
        }
    }

    private async void DeleteManagedProfile(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is { } selected && MessageBox.Show(this, $"删除本地配置「{selected.Name}」？", "Rainy75",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
        {
            await SaveProfilesAsync(_catalog with
            {
                Selected = null, Profiles = _catalog.Profiles.Where(profile => profile.Id != selected.Id).ToArray()
            }, "已删除本地配置。");
        }
    }

    private async void LinkManagedProfile(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } selected)
        {
            return;
        }
        var dialog = new OpenFileDialog { Filter = "Windows 应用程序|*.exe", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        if (_catalog.Profiles.Any(profile => profile.Id != selected.Id &&
            string.Equals(profile.ApplicationPath, dialog.FileName, StringComparison.OrdinalIgnoreCase)))
        {
            ShowToast("这个应用已关联其他配置。");
            return;
        }
        await ReplaceProfileAsync(selected with { ApplicationPath = dialog.FileName }, "已关联应用。");
    }

    private async void UnlinkManagedProfile(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is { } selected)
        {
            await ReplaceProfileAsync(selected with { ApplicationPath = null }, "已解除应用关联。");
        }
    }

    private async void AutoSwitchChanged(object sender, RoutedEventArgs e)
    {
        if (!_renderingProfiles && !_profileIo && IsLoaded)
        {
            await SaveProfilesAsync(_catalog with { AutoSwitch = AutoSwitchBox.IsChecked == true }, "已更新自动切换设置。");
        }
    }

    private Task ReplaceProfileAsync(ManagedProfile profile, string success) =>
        SaveProfilesAsync(_catalog with
        {
            Selected = profile.Id,
            Profiles = _catalog.Profiles.Select(item => item.Id == profile.Id ? profile : item).ToArray()
        }, success);

    private async Task SaveProfilesAsync(ProfileCatalog catalog, string success)
    {
        if (_profileIo)
        {
            return;
        }
        _profileIo = true;
        try
        {
            await _profiles.SaveAsync(catalog);
            _catalog = catalog;
            _switchedProfile = null;
            if (!_closed)
            {
                RenderProfiles();
                ShowToast(success);
            }
        }
        catch (Exception error) when (IsProfileError(error))
        {
            if (!_closed)
            {
                RenderProfiles();
                ShowToast($"更新本地配置档失败。{error.Message}");
            }
        }
        finally
        {
            _profileIo = false;
        }
    }

    private LocalKeyboardProfile? GetCurrentProfile()
    {
        StopMacroRecording();
        if (_draft is not { } draft)
        {
            ShowToast("请先读取键盘或打开配置文件。");
            return null;
        }
        var audio = GetAudioOptions();
        return audio is null ? null : draft.Copy() with { Schema = 3, Audio = audio, Screen = _screenOptions };
    }

    private async void ExportOriginalProfile(object sender, RoutedEventArgs e)
    {
        if (GetCurrentProfile() is not { } draft)
        {
            return;
        }
        var dialog = new SaveFileDialog { Filter = "原版 Rainy75 配置|*.json", FileName = "Rainy75-original.json" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            var name = string.IsNullOrWhiteSpace(ProfileNameBox.Text) ? "Rainy75" : ProfileNameBox.Text.Trim();
            await OriginalProfileFormat.SaveAsync(dialog.FileName, name, SelectedProfile?.ApplicationPath, draft, _snapshot);
            ShowToast("已导出原版 JSON。");
        }
        catch (Exception error) when (IsProfileError(error))
        {
            ShowToast($"导出失败。{error.Message}");
        }
    }

    private void CreateFactoryDraft(object sender, RoutedEventArgs e)
    {
        if (_snapshot is not { } device)
        {
            return;
        }
        var draft = LocalKeyboardProfile.FromSnapshot(device);
        var settings = draft.GetSettings();
        new LegacyLightingSettings(1, 4, 2, false, true, 0, 180, 255).Write(settings);
        new LegacySystemSettings(false, false, true, 0).Write(settings);
        UseProfile(draft with
        {
            KeyAssignments = (uint[])device.FactoryAssignments.Clone(),
            SettingsHex = Convert.ToHexString(settings),
            FnAssignments = new uint[LegacyKeyboardProtocol.KeyCount],
            CustomColors = new byte[LegacyKeyboardProtocol.ColorTableLength],
            Macros = [],
            Audio = AudioLightingOptions.Default
        });
        ShowToast("已建立原厂默认草稿。");
    }

    private async void ApplyProfile(object sender, RoutedEventArgs e)
    {
        if (GetCurrentProfile() is { } draft && await ApplyProfileAsync(draft, "已写入整个配置，读回一致。"))
        {
            StartProfileRealtime(draft);
        }
    }

    private async Task<bool> ApplyProfileAsync(LocalKeyboardProfile profile, string success)
    {
        await StopRealtimeAsync();
        var settings = profile.GetSettings();
        var desired = new LegacyProfileConfiguration(LegacyLightingSettings.Read(settings), LegacySystemSettings.Read(settings),
            profile.KeyAssignments, profile.FnAssignments, ProfileKeySlots, profile.CustomColors,
            profile.Macros?.Select(macro => macro.Steps).ToArray());
        return await ApplyDeviceAsync(profile.UsbRevision, (protocol, snapshot, token) =>
        {
            if (profile.CustomColors is not null &&
                (profile.LedIndices is null || !profile.LedIndices.AsSpan().SequenceEqual(snapshot.LedIndices)))
            {
                throw new InvalidOperationException("配置的 LED 映射与当前设备不同。");
            }
            return protocol.ApplyProfileAsync(snapshot, desired, token);
        }, success, _ => { });
    }

    private void StartProfileRealtime(LocalKeyboardProfile profile)
    {
        if (_closed) return;
        StartRealtimeByModeCode(profile.RealtimeMode, profile);
    }

    internal void StartRealtimeByModeCode(byte modeCode, LocalKeyboardProfile? profile = null)
    {
        if (_closed) return;
        switch (modeCode)
        {
            case 29:
                if ((profile ?? _draft) is { } p) _ = StartAudioAsync(p);
                break;
            case 30:
                if (profile is not null) _screenOptions = profile.EffectiveScreen();
                _ = StartScreenAsync();
                break;
            case 31:
                StartFftSpectrum(this, new RoutedEventArgs());
                break;
            case 32:
                StartDashboardLighting(this, new RoutedEventArgs());
                break;
            case 33:
                StartInteractiveLighting(this, new RoutedEventArgs());
                break;
            case 34:
                StartCompositeLighting(this, new RoutedEventArgs());
                break;
        }
    }

    private static void ValidateMacroKey(uint assignment, LegacyKeyboardSnapshot snapshot)
    {
        if (LegacyMacros.IsBinding(assignment) &&
            LegacyMacros.BindingIndex(assignment) >= LegacyMacros.Decode(snapshot.MacroData, snapshot.MacroCapacity).Length)
        {
            throw new InvalidOperationException("键位引用了未写入板载的宏，请先在宏页写入宏库。");
        }
    }

    private static bool IsProfileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or FormatException;
}
