using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Rainy75.App.UI;

internal enum GlobalHotkeyAction
{
    Profile1 = 9001,
    Profile2 = 9002,
    Profile3 = 9003,
    Profile4 = 9004,
    ToggleRealtime = 9005,
    ToggleNightCare = 9006,
    TogglePomodoro = 9007
}

/// <summary>
/// Registers optional system-wide Ctrl+Alt hotkeys via Win32 RegisterHotKey
/// so profiles, realtime lighting, night eye-care, and Pomodoro can be toggled without opening the window.
/// </summary>
internal sealed class GlobalHotkeyManager : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;

    private readonly (GlobalHotkeyAction Action, uint Vk)[] _bindings =
    [
        (GlobalHotkeyAction.Profile1, 0x31),       // Ctrl+Alt+1
        (GlobalHotkeyAction.Profile2, 0x32),       // Ctrl+Alt+2
        (GlobalHotkeyAction.Profile3, 0x33),       // Ctrl+Alt+3
        (GlobalHotkeyAction.Profile4, 0x34),       // Ctrl+Alt+4
        (GlobalHotkeyAction.ToggleRealtime, 0x4C), // Ctrl+Alt+L
        (GlobalHotkeyAction.ToggleNightCare, 0x4E),// Ctrl+Alt+N
        (GlobalHotkeyAction.TogglePomodoro, 0x50)  // Ctrl+Alt+P
    ];

    private HwndSource? _source;
    private IntPtr _hwnd;
    private bool _registered;
    private bool _disposed;

    public event Action<GlobalHotkeyAction>? Triggered;

    public void Attach(Window window)
    {
        if (_source is not null) return;
        _hwnd = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
    }

    public int SetEnabled(bool enabled)
    {
        if (_disposed || _hwnd == IntPtr.Zero) return 0;
        UnregisterAll();
        if (!enabled) return 0;

        var count = 0;
        foreach (var (action, vk) in _bindings)
        {
            if (RegisterHotKey(_hwnd, (int)action, ModControl | ModAlt | ModNoRepeat, vk))
            {
                count++;
            }
        }
        _registered = count > 0;
        return count;
    }

    private void UnregisterAll()
    {
        if (!_registered || _hwnd == IntPtr.Zero) return;
        foreach (var (action, _) in _bindings)
        {
            _ = UnregisterHotKey(_hwnd, (int)action);
        }
        _registered = false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            var id = wParam.ToInt32();
            if (Enum.IsDefined(typeof(GlobalHotkeyAction), id))
            {
                handled = true;
                Triggered?.Invoke((GlobalHotkeyAction)id);
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnregisterAll();
        _source?.RemoveHook(WndProc);
        _source = null;
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
