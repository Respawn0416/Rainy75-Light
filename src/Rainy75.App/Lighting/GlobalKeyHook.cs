using System.Runtime.InteropServices;

namespace Rainy75.App.Lighting;

/// <summary>
/// Lightweight non-blocking Win32 WH_KEYBOARD_LL hook that observes global keystrokes
/// (even when Rainy75 is minimized to tray or another app/game has focus) and maps them to Rainy75 physical slots.
/// Never intercepts, modifies, or blocks any keystroke.
/// </summary>
internal sealed class GlobalKeyHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmSysKeyDown = 0x0104;

    private readonly LowLevelKeyboardProc _proc;
    private IntPtr _hookHandle;
    private bool _disposed;

    public event Action<int>? KeyPressed;

    public GlobalKeyHook()
    {
        _proc = HookCallback;
        var module = GetModuleHandleW(null);
        _hookHandle = SetWindowsHookExW(WhKeyboardLl, _proc, module, 0);
    }

    public bool IsActive => _hookHandle != IntPtr.Zero && !_disposed;

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == (IntPtr)WmKeyDown || wParam == (IntPtr)WmSysKeyDown))
        {
            var vk = Marshal.ReadInt32(lParam);
            // Never inspect or interfere when Ctrl+Space is pressed (Windows IME toggle shortcut)
            if (vk == 0x20 && (GetAsyncKeyState(0x11) & 0x8000) != 0)
            {
                return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            }
            if (TryMapVkToPhysicalSlot(vk, out var slot))
            {
                KeyPressed?.Invoke(slot);
            }
        }
        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    public static bool TryMapVkToPhysicalSlot(int vk, out int slot)
    {
        slot = vk switch
        {
            0x1B => 0,  // Esc
            0x70 => 1, 0x71 => 2, 0x72 => 3, 0x73 => 4, 0x74 => 5, 0x75 => 6,
            0x76 => 7, 0x77 => 8, 0x78 => 9, 0x79 => 10, 0x7A => 11, 0x7B => 12,
            0x2E => 13, // Delete
            0x24 => 14, // Home
            0xC0 => 16, // `
            0x31 => 17, 0x32 => 18, 0x33 => 19, 0x34 => 20, 0x35 => 21,
            0x36 => 22, 0x37 => 23, 0x38 => 24, 0x39 => 25, 0x30 => 26,
            0xBD => 27, 0xBB => 28, 0x08 => 29, 0x23 => 30,
            0x09 => 32, // Tab
            0x51 => 33, 0x57 => 34, 0x45 => 35, 0x52 => 36, 0x54 => 37,
            0x59 => 38, 0x55 => 39, 0x49 => 40, 0x4F => 41, 0x50 => 42,
            0xDB => 43, 0xDD => 44, 0xDC => 45, 0x21 => 62, // PgUp
            0x14 => 48, // Caps Lock
            0x41 => 49, 0x53 => 50, 0x44 => 51, 0x46 => 52, 0x47 => 53,
            0x48 => 54, 0x4A => 55, 0x4B => 56, 0x4C => 57,
            0xBA => 58, 0xDE => 59, 0x0D => 61, 0x22 => 63, // PgDn
            0xA0 or 0x10 => 64, // LShift
            0x5A => 66, 0x58 => 67, 0x43 => 68, 0x56 => 69, 0x42 => 70,
            0x4E => 71, 0x4D => 72, 0xBC => 73, 0xBE => 74, 0xBF => 75,
            0xA1 => 77, // RShift
            0x26 => 78, // Up
            0xA2 or 0x11 => 80, // LCtrl
            0x5B => 81, // LWin
            0xA4 or 0x12 => 82, // LAlt
            0x20 => 88, // Space
            0xA5 => 91, // RAlt / RCtrl area
            0xA3 => 91, // RCtrl
            0x25 => 93, // Left
            0x28 => 94, // Down
            0x27 => 95, // Right
            _ => -1
        };
        return slot >= 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hookHandle != IntPtr.Zero)
        {
            _ = UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
