using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Rainy75.App.UI;

internal static class TrayShellCheck
{
    public static int Run()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var result = 1;
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                using var tray = new TrayIcon("Rainy75 托盘验证", () => false);
                await Task.Delay(700);
                var id = new IconIdentifier { Size = (uint)Marshal.SizeOf<IconIdentifier>(), Window = tray.WindowHandle, Id = 1 };
                var hr = Shell_NotifyIconGetRect(ref id, out var rect);
                Console.WriteLine($"registered={tray.IsRegistered} addError={tray.AddError} GetRect=0x{hr:X8} bounds={rect.Left},{rect.Top},{rect.Right},{rect.Bottom}");
                if (!tray.IsRegistered || hr < 0 || rect.Right <= rect.Left || rect.Bottom <= rect.Top) return;
                var opened = false;
                tray.OpenRequested += () => opened = true;
                SendMessageW(tray.WindowHandle, 0x8041, 1, 0x0202);
                if (!opened) return;
                tray.Dispose();
                if (Shell_NotifyIconGetRect(ref id, out _) < 0) result = 0;
            }
            finally { app.Shutdown(); }
        }, DispatcherPriority.Background);
        app.Run();
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconIdentifier { public uint Size; public nint Window; public uint Id; public Guid Guid; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("shell32.dll")]
    private static extern int Shell_NotifyIconGetRect(ref IconIdentifier icon, out Rect rect);
    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hwnd, uint message, nint wParam, nint lParam);
}
