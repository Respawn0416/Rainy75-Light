using System.Runtime.InteropServices;

namespace Rainy75.App.UI;

/// <summary>
/// Zero-dependency, Microsoft-signed Win32 telemetry for CPU, RAM, user idle time,
/// Caps Lock, and foreground IME Chinese/English conversion state.
/// </summary>
internal sealed class SystemTelemetry
{
    private const uint WmImeControl = 0x0283;
    private const nint ImcGetConversionMode = 0x0001;
    private const nint ImcGetOpenStatus = 0x0005;
    private const uint SmtoAbortIfHung = 0x0002;
    private const int VkCapital = 0x14;

    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasCpuSample;

    public double ReadCpuPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return 0;
        }
        var idleVal = ToUInt64(idle);
        var kernelVal = ToUInt64(kernel);
        var userVal = ToUInt64(user);

        if (!_hasCpuSample)
        {
            _prevIdle = idleVal;
            _prevKernel = kernelVal;
            _prevUser = userVal;
            _hasCpuSample = true;
            return 0;
        }

        var idleDiff = idleVal - _prevIdle;
        var totalDiff = (kernelVal - _prevKernel) + (userVal - _prevUser);
        _prevIdle = idleVal;
        _prevKernel = kernelVal;
        _prevUser = userVal;

        if (totalDiff == 0) return 0;
        return Math.Clamp((1.0 - (double)idleDiff / totalDiff) * 100.0, 0.0, 100.0);
    }

    public static double ReadMemoryPercent()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? status.MemoryLoad : 0;
    }

    public static double ReadIdleSeconds()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info)) return 0;
        var elapsedMs = unchecked((uint)Environment.TickCount - info.Time);
        return elapsedMs / 1000.0;
    }

    public static bool IsCapsLockOn() => (GetKeyState(VkCapital) & 1) != 0;

    /// <summary>
    /// Returns true when the foreground window's IME is in native (Chinese/CJK) input mode.
    /// Uses SendMessageTimeout so hung apps never stall the lighting thread.
    /// </summary>
    public static bool IsChineseImeActive()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;

        var imeWnd = ImmGetDefaultIMEWnd(fg);
        if (imeWnd == IntPtr.Zero) return false;

        // First verify the IME itself is open (Ctrl+Space typically toggles OpenStatus 1 <-> 0)
        if (SendMessageTimeoutW(imeWnd, WmImeControl, ImcGetOpenStatus, IntPtr.Zero,
            SmtoAbortIfHung, 40, out var openStatus) != IntPtr.Zero && openStatus == IntPtr.Zero)
        {
            return false;
        }

        if (SendMessageTimeoutW(imeWnd, WmImeControl, ImcGetConversionMode, IntPtr.Zero,
            SmtoAbortIfHung, 60, out var result) == IntPtr.Zero)
        {
            return false;
        }

        // IME_CMODE_NATIVE (0x0001) indicates Chinese/Japanese/Korean native mode
        return (result.ToInt64() & 0x0001) != 0;
    }

    /// <summary>
    /// Returns true if the current foreground window covers its entire monitor (e.g., fullscreen game or video).
    /// Excludes desktop/shell windows.
    /// </summary>
    public static bool IsForegroundFullscreen()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == GetDesktopWindow() || fg == GetShellWindow()) return false;
        if (!GetWindowRect(fg, out var wr)) return false;
        var mon = MonitorFromWindow(fg, 2); // MONITOR_DEFAULTTONEAREST
        if (mon == IntPtr.Zero) return false;
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(mon, ref info)) return false;
        return wr.Left <= info.Monitor.Left && wr.Top <= info.Monitor.Top &&
               wr.Right >= info.Monitor.Right && wr.Bottom >= info.Monitor.Bottom;
    }

    private static ulong ToUInt64(FileTime ft) => ((ulong)ft.High << 32) | ft.Low;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public uint Size; public Rect Monitor; public Rect Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime { public uint Low, High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { public uint Size; public uint Time; }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo plii);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("imm32.dll", ExactSpelling = true)]
    private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, nint wParam, nint lParam,
        uint fuFlags, uint uTimeout, out nint lpdwResult);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MonitorInfo lpmi);
}
