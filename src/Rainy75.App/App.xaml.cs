using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Rainy75.App.Hid;
using Rainy75.App.UI;
using Rainy75.Core;

namespace Rainy75.App;

public partial class App : Application
{
    private const int SwRestore = 9;

    private readonly ApplicationLog _log = new();
    private readonly LegacyDeviceSession _device;
    private readonly DeviceSessionController _controller;
    private TrayIcon? _tray;
    private bool _exiting;
    private bool _closeHandling;
    private bool _notifiedTrayHint;

    internal ApplicationLog Log => _log;

    public App() : this(new LegacyDeviceSession()) { }

    internal App(LegacyDeviceSession device)
    {
        _device = device;
        _controller = new DeviceSessionController(device);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _log.Write("Application started.");
        ThemeManager.Initialize();

        // Prevent WPF ButtonBase (Button/CheckBox/RadioButton) from swallowing Ctrl+Space (Windows IME toggle)
        EventManager.RegisterClassHandler(typeof(ButtonBase), UIElement.PreviewKeyDownEvent,
            new KeyEventHandler((_, args) =>
            {
                var key = args.Key == Key.System ? args.SystemKey : args.Key;
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) &&
                    (key == Key.Space || args.ImeProcessedKey == Key.Space))
                {
                    Keyboard.ClearFocus();
                    args.Handled = false;
                }
            }), handledEventsToo: false);

        var window = new MainWindow(_controller, _device, _log);
        window.Icon = TrayIcon.CreateWindowIcon();
        MainWindow = window;

        window.Closing += OnMainWindowClosing;
        window.Closed += OnMainWindowClosed;

        var prefs = StartupManager.LoadPreferences();
        var autoStartArg = e.Args.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));
        var startHidden = prefs.StartMinimized && autoStartArg;

        // Register native Win32 tray icon
        _tray = new TrayIcon("Rainy75 键盘驱动", () => ThemeManager.IsDark,
            () => window.GetTrayMenuState());
        _tray.OpenRequested += ShowMainWindow;
        _tray.ToggleThemeRequested += window.ToggleThemeFromTray;
        _tray.StopRealtimeRequested += window.StopRealtimeFromTray;
        _tray.ProfileSelectedRequested += window.ApplyManagedProfileFromTray;
        _tray.ExitRequested += ExitFromTray;
        if (!_tray.IsRegistered)
        {
            _log.Write($"System tray registration failed (NIM_ADD error {_tray.AddError}); retrying.");
        }

        if (!startHidden || !_tray.IsRegistered)
        {
            window.Show();
        }
        else
        {
            window.ShowInTaskbar = false;
            window.WindowState = WindowState.Minimized;
            window.Show();
            window.Hide();
            window.WindowState = WindowState.Normal;
            window.ShowInTaskbar = true;
        }

        _controller.Start();
    }

    internal void UpdateTrayTooltip(string tooltip) => _tray?.UpdateTooltip(tooltip);

    internal void ShowTrayBalloon(string title, string message) => _tray?.ShowBalloon(title, message);

    private void OnMainWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;

        // WPF throws InvalidOperationException if Hide() is called synchronously while Window._isClosing is true.
        // Cancel the synchronous close and process the close choice / Hide() / Exit on the next dispatcher tick.
        e.Cancel = true;
        if (_closeHandling) return;
        _closeHandling = true;

        Dispatcher.BeginInvoke(DispatcherPriority.Normal, HandleMainWindowCloseRequest);
    }

    private void HandleMainWindowCloseRequest()
    {
        try
        {
            if (_exiting || MainWindow is not { } owner) return;

            var prefs = StartupManager.LoadPreferences();
            var action = prefs.CloseBehavior;

            if (action == CloseBehavior.Ask)
            {
                var dialog = new CloseChoiceDialog(owner);
                if (dialog.ShowDialog() != true)
                {
                    return;
                }

                action = dialog.SelectedBehavior;
                if (dialog.RememberChoice)
                {
                    var updated = prefs with { CloseBehavior = action };
                    StartupManager.SavePreferences(updated);
                    if (owner is MainWindow mw)
                    {
                        mw.SyncCloseBehaviorPreference(action);
                    }
                }
            }

            if (action == CloseBehavior.Exit)
            {
                _exiting = true;
                owner.Close();
                return;
            }

            // Minimize to system tray; ensure the tray icon is registered before hiding the window
            if (_tray is { } tray && tray.EnsureRegistered())
            {
                owner.Hide();
                if (!_notifiedTrayHint)
                {
                    _notifiedTrayHint = true;
                    tray.ShowBalloon("Rainy75 已最小化至系统托盘", "单击托盘图标可随时打开窗口，右键可退出驱动。");
                }
            }
            else
            {
                var err = _tray?.AddError ?? 0;
                _log.Write($"Tray icon unavailable when hiding window (error {err}); minimizing to taskbar instead.");
                owner.WindowState = WindowState.Minimized;
                if (owner is Rainy75.App.MainWindow mw)
                {
                    mw.ShowToast($"系统托盘注册失败（错误码 {err}），已改为最小化到任务栏以保持后台运行。", Rainy75.App.MainWindow.ToastKind.Warning);
                }
            }
        }
        finally
        {
            _closeHandling = false;
        }
    }

    internal void ShowMainWindow()
    {
        if (_exiting || MainWindow is not { } window) return;

        if (!window.IsVisible)
        {
            window.Show();
        }
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            _ = ShowWindow(hwnd, SwRestore);
            _ = SetForegroundWindow(hwnd);
        }

        // Brief topmost pulse guarantees foreground activation even when called from tray or second instance
        if (!window.Topmost)
        {
            window.Topmost = true;
            window.Topmost = false;
        }
        window.Activate();
        window.Focus();
    }

    internal void ExitFromTray()
    {
        if (_exiting) return;
        _exiting = true;
        _tray?.Dispose();
        _tray = null;
        MainWindow?.Close();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (!e.Cancel) _exiting = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _tray = null;
        base.OnExit(e);
    }

    private async void OnMainWindowClosed(object? sender, EventArgs e)
    {
        var exitCode = 0;
        try
        {
            _tray?.Dispose();
            _tray = null;
            if (sender is MainWindow window)
            {
                await window.StopRealtimeAsync();
            }
            await _controller.StopAsync();
        }
        catch (Exception exception)
        {
            _log.Write("Device session shutdown failed.", exception);
            exitCode = 1;
        }
        finally
        {
            _log.Write("Application exited.");
            Shutdown(exitCode);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
