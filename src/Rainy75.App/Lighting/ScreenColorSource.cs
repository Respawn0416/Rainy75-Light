using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rainy75.Core;

namespace Rainy75.App.Lighting;

internal interface IRealtimeColorSource : IDisposable
{
    FrameRange Fill(byte[] frame, double elapsedMs);
}

internal sealed record DisplayMonitorInfo(int Index, string Label, int Left, int Top, int Width, int Height, bool IsPrimary);

internal sealed class ScreenEnhanceControls
{
    public volatile int MonitorIndex = -1; // -1 = Primary
    public volatile int HueBoostPercent = 58; // 0..100
    public volatile int ContrastGammaPercent = 138; // 100..220
}

internal sealed class ScreenColorSource : IRealtimeColorSource
{
    private const int SampleWidth = 32;
    private const int SampleHeight = 18;
    private readonly ScreenLighting _lighting;
    private readonly Func<ScreenOptions> _options;
    private readonly ScreenEnhanceControls _enhance;
    private readonly byte[] _sample = new byte[SampleWidth * SampleHeight * 4];
    private IReadOnlyList<DisplayMonitorInfo> _monitors;
    private double _monitorRefreshMs;
    private nint _desktop;
    private nint _bufferDc;
    private nint _bitmap;
    private nint _oldBitmap;
    private nint _pixels;

    public ScreenColorSource(LedPoint[] points, Func<ScreenOptions> options, ScreenEnhanceControls? enhance = null)
    {
        _lighting = new(points);
        _options = options;
        _enhance = enhance ?? new ScreenEnhanceControls();
        _monitors = EnumerateMonitors();
        _desktop = Native.GetDC(0);
        if (_desktop == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取主屏幕。");
        }

        try
        {
            _bufferDc = Native.CreateCompatibleDC(_desktop);
            var header = new Native.BitmapHeader
            {
                Size = 40, Width = SampleWidth, Height = -SampleHeight, Planes = 1, Bits = 32
            };
            _bitmap = Native.CreateDIBSection(_desktop, ref header, 0, out _pixels, 0, 0);
            if (_bufferDc == 0 || _bitmap == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法建立屏幕取色缓冲。");
            }
            _oldBitmap = Native.SelectObject(_bufferDc, _bitmap);
            if (_oldBitmap == 0 || _oldBitmap == -1)
            {
                _oldBitmap = 0;
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法启用屏幕取色缓冲。");
            }
            Native.SetStretchBltMode(_bufferDc, 4);
            Native.SetBrushOrgEx(_bufferDc, 0, 0, 0);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public static IReadOnlyList<DisplayMonitorInfo> EnumerateMonitors()
    {
        var monitors = new List<DisplayMonitorInfo>();
        try
        {
            var idx = 0;
            Native.MonitorEnumProc callback = (nint hMon, nint _, ref Native.Rect _, nint _) =>
            {
                var info = new Native.MonitorInfo { Size = (uint)Marshal.SizeOf<Native.MonitorInfo>() };
                if (Native.GetMonitorInfoW(hMon, ref info))
                {
                    var w = Math.Max(1, info.Monitor.Right - info.Monitor.Left);
                    var h = Math.Max(1, info.Monitor.Bottom - info.Monitor.Top);
                    var primary = (info.Flags & 1) != 0;
                    var tag = primary ? "主显示器" : $"显示器 {idx + 1}";
                    monitors.Add(new(idx, $"{tag} ({w}×{h})", info.Monitor.Left, info.Monitor.Top, w, h, primary));
                    idx++;
                }
                return true;
            };
            _ = Native.EnumDisplayMonitors(0, 0, callback, 0);
        }
        catch
        {
            // Fall back to primary screen metrics.
        }
        if (monitors.Count == 0)
        {
            var w = Math.Max(1, Native.GetSystemMetrics(0));
            var h = Math.Max(1, Native.GetSystemMetrics(1));
            monitors.Add(new(0, $"主显示器 ({w}×{h})", 0, 0, w, h, true));
        }
        return monitors;
    }

    public static BitmapSource? TryCapturePreviewBitmap(int monitorIndex, int previewWidth = 288, int previewHeight = 162)
    {
        var monitors = EnumerateMonitors();
        var mon = ResolveMonitor(monitors, monitorIndex);
        var desktop = Native.GetDC(0);
        if (desktop == 0) return null;
        nint memDc = 0, bmp = 0, oldBmp = 0;
        try
        {
            memDc = Native.CreateCompatibleDC(desktop);
            var header = new Native.BitmapHeader
            {
                Size = 40, Width = previewWidth, Height = -previewHeight, Planes = 1, Bits = 32
            };
            bmp = Native.CreateDIBSection(desktop, ref header, 0, out var bits, 0, 0);
            if (memDc == 0 || bmp == 0 || bits == 0) return null;
            oldBmp = Native.SelectObject(memDc, bmp);
            Native.SetStretchBltMode(memDc, 4);
            Native.SetBrushOrgEx(memDc, 0, 0, 0);
            if (!Native.StretchBlt(memDc, 0, 0, previewWidth, previewHeight, desktop, mon.Left, mon.Top,
                mon.Width, mon.Height, 0x00CC0020))
            {
                return null;
            }
            Native.GdiFlush();
            var stride = previewWidth * 4;
            var pixels = new byte[stride * previewHeight];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            // Force opaque alpha channel for WPF Bgr32 display
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            var wb = BitmapSource.Create(previewWidth, previewHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            wb.Freeze();
            return wb;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (oldBmp != 0 && oldBmp != -1) Native.SelectObject(memDc, oldBmp);
            if (bmp != 0) Native.DeleteObject(bmp);
            if (memDc != 0) Native.DeleteDC(memDc);
            Native.ReleaseDC(0, desktop);
        }
    }

    private static DisplayMonitorInfo ResolveMonitor(IReadOnlyList<DisplayMonitorInfo> monitors, int index)
    {
        if (index >= 0 && index < monitors.Count) return monitors[index];
        return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }

    public FrameRange Fill(byte[] frame, double elapsedMs)
    {
        _monitorRefreshMs += elapsedMs;
        if (_monitorRefreshMs >= 5000)
        {
            _monitorRefreshMs = 0;
            _monitors = EnumerateMonitors();
        }
        var mon = ResolveMonitor(_monitors, _enhance.MonitorIndex);
        var options = _options();
        var rect = options.CaptureRectangle(mon.Width, mon.Height);
        if (!Native.StretchBlt(_bufferDc, 0, 0, SampleWidth, SampleHeight, _desktop,
            mon.Left + rect.X, mon.Top + rect.Y, rect.Width, rect.Height, 0x00CC0020))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "屏幕暂不可取色。");
        Native.GdiFlush();
        Marshal.Copy(_pixels, _sample, 0, _sample.Length);
        _lighting.Paint(_sample, SampleWidth, SampleHeight, frame, options, elapsedMs);
        EnhanceLedContrastAndHue(frame, _enhance.HueBoostPercent / 100.0, _enhance.ContrastGammaPercent / 100.0);
        return FrameRange.Full;
    }

    /// <summary>
    /// Boosts contrast (LED gamma curve) and dominant hue purity (white-floor reduction)
    /// so physical keyboard LEDs reflect screen colors vividly instead of looking washed-out pastel.
    /// </summary>
    private static void EnhanceLedContrastAndHue(byte[] frame, double hueBoost, double gamma)
    {
        hueBoost = Math.Clamp(hueBoost, 0.0, 1.0);
        gamma = Math.Clamp(gamma, 1.0, 2.2);
        var maxGain = 1.0 + 0.45 * hueBoost;

        for (var i = 0; i + 2 < frame.Length; i += 3)
        {
            double r = frame[i] / 255.0;
            double g = frame[i + 1] / 255.0;
            double b = frame[i + 2] / 255.0;

            var maxC = Math.Max(r, Math.Max(g, b));
            if (maxC <= 0.004) continue;
            var minC = Math.Min(r, Math.Min(g, b));
            var chroma = maxC - minC;

            // 1. Dominant hue push: strip muddy white floor whenever pixel has a perceptible hue
            if (hueBoost > 0.01 && chroma > 0.04)
            {
                var hueStrength = Math.Clamp((chroma - 0.04) / 0.25, 0.0, 1.0);
                var cut = minC * (hueBoost * hueStrength);
                r = Math.Max(0, r - cut);
                g = Math.Max(0, g - cut);
                b = Math.Max(0, b - cut);

                var newMax = Math.Max(r, Math.Max(g, b));
                if (newMax > 0.001)
                {
                    var gain = Math.Min(maxGain, maxC / newMax);
                    r = Math.Clamp(r * gain, 0, 1);
                    g = Math.Clamp(g * gain, 0, 1);
                    b = Math.Clamp(b * gain, 0, 1);
                }
            }

            // 2. Contrast / gamma expansion for physical LEDs (deepens darks, punches highlights)
            if (gamma > 1.01)
            {
                r = Math.Pow(r, gamma);
                g = Math.Pow(g, gamma);
                b = Math.Pow(b, gamma);
            }

            frame[i] = (byte)Math.Clamp(Math.Round(r * 255.0), 0, 255);
            frame[i + 1] = (byte)Math.Clamp(Math.Round(g * 255.0), 0, 255);
            frame[i + 2] = (byte)Math.Clamp(Math.Round(b * 255.0), 0, 255);
        }
    }

    public void Dispose()
    {
        if (_oldBitmap != 0)
        {
            Native.SelectObject(_bufferDc, _oldBitmap);
            _oldBitmap = 0;
        }
        if (_bitmap != 0)
        {
            Native.DeleteObject(_bitmap);
            _bitmap = 0;
        }
        if (_bufferDc != 0)
        {
            Native.DeleteDC(_bufferDc);
            _bufferDc = 0;
        }
        if (_desktop != 0)
        {
            Native.ReleaseDC(0, _desktop);
            _desktop = 0;
        }
    }

    private static class Native
    {
        internal delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, ref Rect lprcMonitor, nint dwData);

        [StructLayout(LayoutKind.Sequential)]
        internal struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MonitorInfo
        {
            public uint Size;
            public Rect Monitor;
            public Rect Work;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct BitmapHeader
        {
            public uint Size;
            public int Width;
            public int Height;
            public ushort Planes;
            public ushort Bits;
            public uint Compression;
            public uint SizeImage;
            public int PixelsPerMeterX;
            public int PixelsPerMeterY;
            public uint ColorsUsed;
            public uint ColorsImportant;
        }

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetMonitorInfoW(nint hMonitor, ref MonitorInfo lpmi);

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        internal static extern nint GetDC(nint window);
        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern int ReleaseDC(nint window, nint device);
        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern int GetSystemMetrics(int index);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        internal static extern bool GdiFlush();
        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        internal static extern nint CreateCompatibleDC(nint device);
        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        internal static extern nint CreateDIBSection(nint device, ref BitmapHeader header, uint colorUse,
            out nint pixels, nint section, uint offset);
        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        internal static extern nint SelectObject(nint device, nint value);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        internal static extern int SetStretchBltMode(nint device, int mode);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetBrushOrgEx(nint device, int x, int y, nint oldOrigin);
        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool StretchBlt(nint dest, int x, int y, int width, int height,
            nint source, int sourceX, int sourceY, int sourceWidth, int sourceHeight, uint operation);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DeleteDC(nint device);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DeleteObject(nint value);
    }
}
