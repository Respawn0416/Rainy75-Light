using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Rainy75.App.UI;

internal static class ThemeManager
{
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;

    private const int DwmwcpRound = 2;
    private const int DwmsbtNone = 1;
    private const int DwmsbtMainWindow = 2;      // Mica
    private const int DwmsbtTransientWindow = 3; // Desktop Acrylic (frosted glass)

    private static readonly Uri LightUri = new("/Rainy75;component/Themes/LightTheme.xaml", UriKind.Relative);
    private static readonly Uri DarkUri = new("/Rainy75;component/Themes/DarkTheme.xaml", UriKind.Relative);

    public static bool IsDark { get; private set; }

    public static event Action<bool>? ThemeChanged;

    public static void Initialize()
    {
        // Default to Light frosted acrylic theme on first launch
        IsDark = LoadSavedPreference() ?? false;
        ApplyDictionary(IsDark);
    }

    public static void SetTheme(bool dark, Window? window = null)
    {
        IsDark = dark;
        ApplyDictionary(dark);
        SavePreference(dark);
        if (window is not null)
        {
            ApplyWindowChrome(window, dark);
        }
        ThemeChanged?.Invoke(dark);
    }

    public static void ApplyWindowChrome(Window window, bool dark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        // Keep WPF composition target transparent so unified WindowChrome + DWM Acrylic renders edge-to-edge
        if (HwndSource.FromHwnd(handle)?.CompositionTarget is { } target)
        {
            target.BackgroundColor = dark ? Color.FromRgb(0x0C, 0x0F, 0x14) : Colors.Transparent;
        }

        var useDark = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));
        _ = DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkModeBefore20H1, ref useDark, sizeof(int));

        var round = DwmwcpRound;
        _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref round, sizeof(int));

        // Extend DWM glass sheet seamlessly across the entire WindowChrome client frame
        var margins = new Margins(-1, -1, -1, -1);
        _ = DwmExtendFrameIntoClientArea(handle, ref margins);

        if (!dark)
        {
            var backdrop = DwmsbtTransientWindow;
            var hr = DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
            if (hr != 0)
            {
                backdrop = DwmsbtMainWindow;
                _ = DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
            }
        }
        else
        {
            var backdrop = DwmsbtNone;
            _ = DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
        }
    }

    private static void ApplyDictionary(bool dark)
    {
        var merged = Application.Current.Resources.MergedDictionaries;
        var next = new ResourceDictionary { Source = dark ? DarkUri : LightUri };

        for (var i = 0; i < merged.Count; i++)
        {
            var src = merged[i].Source?.OriginalString;
            if (src is not null && (src.Contains("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                                    src.Contains("LightTheme.xaml", StringComparison.OrdinalIgnoreCase)))
            {
                merged[i] = next;
                return;
            }
        }

        merged.Insert(0, next);
    }

    private static string UserPreferencePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Rainy75Rebuild", "ui-theme.txt");

    private static string PortablePreferencePath => Path.Combine(AppContext.BaseDirectory, "data", "ui-theme.txt");

    private static bool? LoadSavedPreference()
    {
        foreach (var path in new[] { UserPreferencePath, PortablePreferencePath })
        {
            try
            {
                if (File.Exists(path))
                {
                    var value = File.ReadAllText(path).Trim();
                    if (value.Equals("light", StringComparison.OrdinalIgnoreCase)) return false;
                    if (value.Equals("dark", StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            catch
            {
                // Try fallback path.
            }
        }
        return null;
    }

    private static void SavePreference(bool dark)
    {
        var text = dark ? "dark" : "light";
        foreach (var path in new[] { UserPreferencePath, PortablePreferencePath })
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, text);
                return;
            }
            catch
            {
                // Try fallback path.
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins(int left, int right, int top, int bottom)
    {
        public int Left = left;
        public int Right = right;
        public int Top = top;
        public int Bottom = bottom;
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
}
