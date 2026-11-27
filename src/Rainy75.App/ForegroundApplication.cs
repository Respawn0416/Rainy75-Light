using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Rainy75.App;

internal static class ForegroundApplication
{
    public static string? GetExecutable()
    {
        var window = GetForegroundWindow();
        if (window == 0 || GetWindowThreadProcessId(window, out var process) == 0 || process == Environment.ProcessId)
        {
            return null;
        }
        using var handle = OpenProcess(0x1000, false, process);
        if (handle.IsInvalid)
        {
            return null;
        }
        var path = new StringBuilder(32768);
        var size = (uint)path.Capacity;
        return QueryFullProcessImageNameW(handle, 0, path, ref size) ? path.ToString() : null;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle handle, uint flags, StringBuilder path, ref uint size);
}
