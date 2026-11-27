using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Rainy75.App.UI;

/// <summary>
/// Reliable native Win32 system tray icon hosted directly on WPF's Dispatcher message pump.
/// Avoids WinForms NotifyIcon / ContextMenuStrip focus, high-DPI, and overflow-tray bugs on Windows 11.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const uint WmNull = 0x0000;
    private const uint WmApp = 0x8000;
    private const uint WmTrayCallback = WmApp + 0x41;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmLButtonDblClk = 0x0203;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmContextMenu = 0x007B;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NiifInfo = 0x00000001;
    private const uint NiifNosound = 0x00000010;

    private const uint MfString = 0x00000000;
    private const uint MfSeparator = 0x00000800;
    private const uint TpmRightButton = 0x0002;
    private const uint TpmNonotify = 0x0080;
    private const uint TpmReturnCmd = 0x0100;

    private const uint CmdOpen = 1;
    private const uint CmdToggleTheme = 2;
    private const uint CmdStopRealtime = 3;
    private const uint CmdExit = 4;
    private const uint CmdProfileBase = 100;
    private const uint IconId = 1;

    private string _tooltip;
    private readonly Func<bool> _isDarkTheme;
    private readonly Func<(bool RealtimeRunning, IReadOnlyList<(Guid Id, string Name)> Profiles)>? _menuStateProvider;
    private readonly HwndSource _messageWindow;
    private readonly uint _taskbarCreatedMessage;
    private readonly IntPtr _hIcon;
    private readonly DispatcherTimer _retryTimer;
    private bool _disposed;

    public bool IsRegistered { get; private set; }
    internal int AddError { get; private set; }
    internal IntPtr WindowHandle => _messageWindow.Handle;

    public event Action? OpenRequested;
    public event Action? ToggleThemeRequested;
    public event Action? StopRealtimeRequested;
    public event Action<Guid>? ProfileSelectedRequested;
    public event Action? ExitRequested;

    public TrayIcon(string tooltip, Func<bool> isDarkTheme,
        Func<(bool RealtimeRunning, IReadOnlyList<(Guid Id, string Name)> Profiles)>? menuStateProvider = null)
    {
        _tooltip = tooltip;
        _isDarkTheme = isDarkTheme;
        _menuStateProvider = menuStateProvider;
        _hIcon = CreateTrayHIcon();
        _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");

        // Top-level hidden WS_POPUP + WS_EX_TOOLWINDOW (NOT HWND_MESSAGE) so we receive WM_TASKBARCREATED
        var parameters = new HwndSourceParameters("Rainy75TrayHost")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = 0x00000080,
            ParentWindow = IntPtr.Zero
        };
        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(WndProc);

        _retryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _retryTimer.Tick += (_, _) => TryAddIcon();

        if (!TryAddIcon())
        {
            _retryTimer.Start();
        }
    }

    public bool EnsureRegistered() => !_disposed && (IsRegistered || TryAddIcon());

    public void UpdateTooltip(string tooltip)
    {
        _tooltip = tooltip;
        if (_disposed || !IsRegistered) return;
        var data = CreateBaseData(NifTip);
        data.szTip = Truncate(tooltip, 127);
        _ = Shell_NotifyIconW(NimModify, ref data);
    }

    public void ShowBalloon(string title, string message)
    {
        if (_disposed || !IsRegistered) return;

        var data = CreateBaseData(NifInfo);
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(message, 255);
        data.dwInfoFlags = NiifInfo | NiifNosound;
        _ = Shell_NotifyIconW(NimModify, ref data);
    }

    private bool TryAddIcon()
    {
        if (_disposed || _messageWindow.Handle == IntPtr.Zero) return false;

        var data = CreateBaseData(NifMessage | NifIcon | NifTip);
        data.uCallbackMessage = WmTrayCallback;
        data.hIcon = _hIcon != IntPtr.Zero ? _hIcon : LoadIconW(IntPtr.Zero, (IntPtr)32512);
        data.szTip = Truncate(_tooltip, 127);

        if (Shell_NotifyIconW(NimAdd, ref data))
        {
            IsRegistered = true;
            _retryTimer.Stop();
            return true;
        }
        AddError = Marshal.GetLastPInvokeError();

        // If Explorer already has a stale entry for this handle/id, modify it in place
        if (Shell_NotifyIconW(NimModify, ref data))
        {
            IsRegistered = true;
            _retryTimer.Stop();
            return true;
        }

        return false;
    }

    private void RemoveIcon()
    {
        if (!IsRegistered || _messageWindow.Handle == IntPtr.Zero) return;
        var data = CreateBaseData(0);
        _ = Shell_NotifyIconW(NimDelete, ref data);
        IsRegistered = false;
    }

    private NotifyIconData CreateBaseData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = _messageWindow.Handle,
        uID = IconId,
        uFlags = flags,
        szTip = "",
        szInfo = "",
        szInfoTitle = ""
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_disposed) return IntPtr.Zero;

        if (_taskbarCreatedMessage != 0 && (uint)msg == _taskbarCreatedMessage)
        {
            IsRegistered = false;
            if (!TryAddIcon()) _retryTimer.Start();
            handled = true;
            return IntPtr.Zero;
        }

        if ((uint)msg == WmTrayCallback)
        {
            var mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
            switch (mouseMsg)
            {
                case WmLButtonUp:
                case WmLButtonDblClk:
                    handled = true;
                    OpenRequested?.Invoke();
                    break;

                case WmRButtonUp:
                case WmContextMenu:
                    handled = true;
                    ShowContextMenu();
                    break;
            }
        }

        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        if (_disposed || _messageWindow.Handle == IntPtr.Zero) return;

        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;

        try
        {
            var state = _menuStateProvider?.Invoke() ?? (false, Array.Empty<(Guid, string)>());
            _ = AppendMenuW(menu, MfString, CmdOpen, "打开 Rainy75");
            _ = SetMenuDefaultItem(menu, CmdOpen, false);

            if (state.RealtimeRunning)
            {
                _ = AppendMenuW(menu, MfString, CmdStopRealtime, "停止实时灯光");
            }

            if (state.Profiles.Count > 0)
            {
                _ = AppendMenuW(menu, MfSeparator, 0, null);
                var limit = Math.Min(state.Profiles.Count, 8);
                for (var i = 0; i < limit; i++)
                {
                    _ = AppendMenuW(menu, MfString, CmdProfileBase + (uint)i, $"切换配置：{state.Profiles[i].Name}");
                }
            }

            _ = AppendMenuW(menu, MfSeparator, 0, null);
            _ = AppendMenuW(menu, MfString, CmdToggleTheme, _isDarkTheme() ? "切换为亮色主题" : "切换为深色主题");
            _ = AppendMenuW(menu, MfSeparator, 0, null);
            _ = AppendMenuW(menu, MfString, CmdExit, "退出驱动");

            _ = GetCursorPos(out var pt);
            // Required by Windows (KB135788) so clicking outside cleanly dismisses the tray popup menu
            _ = SetForegroundWindow(_messageWindow.Handle);
            var cmd = TrackPopupMenuEx(menu, TpmRightButton | TpmReturnCmd | TpmNonotify,
                pt.X, pt.Y, _messageWindow.Handle, IntPtr.Zero);
            _ = PostMessageW(_messageWindow.Handle, WmNull, IntPtr.Zero, IntPtr.Zero);

            if (cmd == CmdOpen)
            {
                OpenRequested?.Invoke();
            }
            else if (cmd == CmdStopRealtime)
            {
                StopRealtimeRequested?.Invoke();
            }
            else if (cmd == CmdToggleTheme)
            {
                ToggleThemeRequested?.Invoke();
            }
            else if (cmd == CmdExit)
            {
                ExitRequested?.Invoke();
            }
            else if (cmd >= CmdProfileBase && cmd < CmdProfileBase + (uint)state.Profiles.Count)
            {
                ProfileSelectedRequested?.Invoke(state.Profiles[(int)(cmd - CmdProfileBase)].Id);
            }
        }
        finally
        {
            _ = DestroyMenu(menu);
        }
    }

    public static ImageSource CreateWindowIcon()
    {
        var bmp = RenderBrandBitmap(64);
        bmp.Freeze();
        return bmp;
    }

    private static IntPtr CreateTrayHIcon()
    {
        var size = Math.Clamp(GetSystemMetrics(49), 32, 64); // SM_CXSMICON, floor at 32px for crispness
        var bmp = RenderBrandBitmap(size);
        var pixels = new byte[size * size * 4];
        bmp.CopyPixels(pixels, size * 4, 0);

        var header = new BitmapInfoHeader
        {
            biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
            biWidth = size,
            biHeight = -size, // Top-down DIB matching WPF CopyPixels row order
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0 // BI_RGB
        };

        var colorBitmap = CreateDIBSection(IntPtr.Zero, ref header, 0, out var bits, IntPtr.Zero, 0);
        if (colorBitmap == IntPtr.Zero || bits == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        Marshal.Copy(pixels, 0, bits, pixels.Length);
        // Zero-initialized 1bpp mask (required so CreateIconIndirect uses hbmColor's 32-bit alpha cleanly)
        var maskStride = ((size + 15) / 16) * 2;
        var zeroMask = new byte[maskStride * size];
        var maskBitmap = CreateBitmap(size, size, 1, 1, zeroMask);
        try
        {
            var info = new IconInfo
            {
                fIcon = true,
                xHotspot = 0,
                yHotspot = 0,
                hbmMask = maskBitmap,
                hbmColor = colorBitmap
            };
            return CreateIconIndirect(ref info);
        }
        finally
        {
            if (maskBitmap != IntPtr.Zero) _ = DeleteObject(maskBitmap);
            _ = DeleteObject(colorBitmap);
        }
    }

    private static RenderTargetBitmap RenderBrandBitmap(int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var s = size / 32.0;
            var bgBrush = new LinearGradientBrush(
                Color.FromRgb(0x20, 0x8C, 0xFF),
                Color.FromRgb(0x00, 0x62, 0xD6),
                new Point(0, 0), new Point(1, 1));
            var rimPen = new Pen(new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)), 1.0 * s);
            dc.DrawRoundedRectangle(bgBrush, rimPen, new Rect(1.5 * s, 1.5 * s, 29 * s, 29 * s), 8 * s, 8 * s);

            // Minimal Rainy75 keycap cluster mark (matches top-left app brand badge)
            var key1 = new SolidColorBrush(Colors.White);
            var key2 = new SolidColorBrush(Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF));
            var key3 = new SolidColorBrush(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF));
            var space = new SolidColorBrush(Color.FromArgb(0xEE, 0xFF, 0xFF, 0xFF));

            dc.DrawRoundedRectangle(key1, null, new Rect(6.5 * s, 9.5 * s, 5.2 * s, 5.2 * s), 1.4 * s, 1.4 * s);
            dc.DrawRoundedRectangle(key2, null, new Rect(13.4 * s, 9.5 * s, 5.2 * s, 5.2 * s), 1.4 * s, 1.4 * s);
            dc.DrawRoundedRectangle(key3, null, new Rect(20.3 * s, 9.5 * s, 5.2 * s, 5.2 * s), 1.4 * s, 1.4 * s);
            dc.DrawRoundedRectangle(space, null, new Rect(6.5 * s, 16.8 * s, 12.1 * s, 5.2 * s), 1.4 * s, 1.4 * s);
            dc.DrawRoundedRectangle(key2, null, new Rect(20.3 * s, 16.8 * s, 5.2 * s, 5.2 * s), 1.4 * s, 1.4 * s);
        }

        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        return rtb;
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max];

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _retryTimer.Stop();
        RemoveIcon();
        _messageWindow.RemoveHook(WndProc);
        _messageWindow.Dispose();
        if (_hIcon != IntPtr.Zero)
        {
            _ = DestroyIcon(_hIcon);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)] public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMenuDefaultItem(IntPtr hMenu, uint uItem, [MarshalAs(UnmanagedType.Bool)] bool fByPos);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out PointNative lpPoint);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr CreateIconIndirect(ref IconInfo piconinfo);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfoHeader pbmi, uint usage,
        out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, byte[] lpBits);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr ho);
}
