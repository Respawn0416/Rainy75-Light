using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Rainy75.App;
using Rainy75.App.Hid;
using Rainy75.App.Lighting;
using Rainy75.Core;

internal static class DropdownCheck
{
    public static int Run(string theme)
    {
        if (theme is not ("Light" or "Dark")) throw new ArgumentException(nameof(theme));
        // An isolated, noninteractive desktop lets the popup take mouse capture without touching the user's focus.
        var name = $"Rainy75-Dropdown-{Environment.ProcessId}";
        var desktop = CreateDesktopW(name, 0, 0, 0, 0x01ff, 0);
        if (desktop == 0) throw new Win32Exception();
        try
        {
            var start = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = name };
            var host = Environment.ProcessPath!;
            var runner = Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                ? $" \"{typeof(DropdownCheck).Assembly.Location}\"" : "";
            if (!CreateProcessW(host, $"\"{host}\"{runner} dropdown-child {theme}", 0, 0, true, 0, 0, null,
                    ref start, out var info)) throw new Win32Exception();
            try
            {
                using var child = Process.GetProcessById(info.ProcessId);
                if (!child.WaitForExit(30000))
                {
                    child.Kill();
                    throw new TimeoutException("Dropdown interaction stalled for 30 seconds.");
                }
                if (!GetExitCodeProcess(info.Process, out var exitCode)) throw new Win32Exception();
                return exitCode;
            }
            finally { CloseHandle(info.Thread); CloseHandle(info.Process); }
        }
        finally { CloseDesktop(desktop); }
    }

    public static int CheckWindow(string theme)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (var name in new[] { theme + "Theme", "Controls" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
                { Source = new Uri($"/Rainy75;component/Themes/{name}.xaml", UriKind.Relative) });
        var device = new LegacyDeviceSession();
        var window = new MainWindow(new DeviceSessionController(device), device, new ApplicationLog());
        var result = 0;
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                ((RadioButton)window.FindName("NavLighting")).IsChecked = true;
                ((RadioButton)window.FindName("SubLightRealtime")).IsChecked = true;
                ((Button)window.FindName("OfflineDemoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                // Exercise the same hot-update path as a running audio session without opening the user's HID device.
                var audio = new AudioBoardControls(new(new LegacyLightingSettings(1, 4, 2, false, true, 0, 180, 255),
                    new byte[LegacyKeyboardProtocol.ColorTableLength]), window.CurrentMeterOptions);
                typeof(MainWindow).GetField("_audioBoard", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, audio);
                var lower = (ComboBox)window.FindName("RealtimeLowerModeBox");
                var board = (ComboBox)window.FindName("LightingModeBox");
                board.SelectedValue = (byte)5;
                await Task.Delay(400);
                lower.BringIntoView();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var toggle = (ToggleButton)lower.Template.FindName("ToggleButton", lower);
                var menu = (FrameworkElement)lower.Template.FindName("Options", lower);
                var timings = new List<long>();
                foreach (byte mode in new byte[] { 6, 12, 19, 20, 1, 5 })
                {
                    var previous = lower.SelectedValue;
                    var timer = Stopwatch.StartNew();
                    await Click(window, toggle);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    if (!lower.IsDropDownOpen || !menu.IsVisible || PresentationSource.FromVisual(menu) != PresentationSource.FromVisual(window))
                        throw new IOException("No in-window menu after pressing the dropdown.");
                    var index = Array.IndexOf(new byte[] { 1, 5, 6, 12, 19, 20 }, mode);
                    var item = (ComboBoxItem)lower.ItemContainerGenerator.ContainerFromIndex(index);
                    if (!item.IsVisible || item.ActualHeight < 1) throw new IOException("Menu item missing.");
                    var point = item.TranslatePoint(new Point(item.ActualWidth / 2, item.ActualHeight / 2), window);
                    if (ItemsControl.ContainerFromElement(lower, window.InputHitTest(point) as DependencyObject) != item)
                        throw new IOException("Menu item cannot be hit.");
                    timings.Add(timer.ElapsedMilliseconds);
                    await Task.Delay(300);
                    if (!lower.IsDropDownOpen || !Equals(lower.SelectedValue, previous))
                        throw new IOException("Releasing the header dismissed the list or selected an option.");
                    await Click(window, item);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    if (lower.IsDropDownOpen || !Equals(board.SelectedValue, mode)) throw new IOException("Lower mode failed to switch or close.");
                    if (audio.Board.Lighting.Mode != mode) throw new IOException("Audio renderer did not receive the selected mode.");
                }
                await Click(window, toggle);
                await Click(window, toggle);
                if (lower.IsDropDownOpen || audio.Board.Lighting.Mode != 5) throw new IOException("Clicking the header again did not close the list.");
                await Click(window, toggle);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                lower.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(lower)!, Environment.TickCount, Key.Escape)
                    { RoutedEvent = Keyboard.KeyDownEvent });
                if (lower.IsDropDownOpen || audio.Board.Lighting.Mode != 5) throw new IOException("Escape did not cancel the menu.");
                Console.WriteLine($"{theme} click to idle (ms): {string.Join(", ", timings)}. Release, six choices, header toggle and Escape verified.");
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); result = 1; }
            finally { window.Close(); app.Shutdown(); }
        }, DispatcherPriority.Background);
        app.Run(window);
        return result;
    }

    // Deliver a complete click at a fixed client coordinate, even if layout moves under
    // the pointer between down and up. Only this isolated window receives the messages.
    private static async Task Click(Window window, FrameworkElement target)
    {
        var source = (HwndSource)PresentationSource.FromVisual(window)!;
        var screen = target.PointToScreen(new Point(target.ActualWidth / 2, target.ActualHeight / 2));
        var client = new ClientPoint { X = (int)screen.X, Y = (int)screen.Y };
        if (!ScreenToClient(source.Handle, ref client)) throw new Win32Exception();
        var hit = window.InputHitTest(window.PointFromScreen(screen)) as DependencyObject;
        if (hit is null || (target != hit && !target.IsAncestorOf(hit)))
            throw new IOException("Target is not clickable at its center.");
        byte[] keys = new byte[256];
        if (!GetKeyboardState(keys)) throw new Win32Exception();
        var pressed = (byte[])keys.Clone();
        pressed[1] |= 0x80;
        Report("Activate, AbsoluteMove");
        try
        {
            if (!SetKeyboardState(pressed)) throw new Win32Exception();
            Report("Button1Press");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
        finally
        {
            SetKeyboardState(keys);
            Report("Button1Release");
        }
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        // Noninteractive desktops have no system cursor. Feed the HWND's own WPF input
        // provider the same client coordinates and button transitions as its native hook.
        void Report(string actions)
        {
            const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var assembly = typeof(Mouse).Assembly;
            var reportType = assembly.GetType("System.Windows.Input.RawMouseInputReport", true)!;
            var ctor = reportType.GetConstructors(members).Single();
            var parameters = ctor.GetParameters();
            var report = ctor.Invoke([Enum.ToObject(parameters[0].ParameterType, 0), Environment.TickCount, source,
                Enum.Parse(parameters[3].ParameterType, actions), client.X, client.Y, 0, IntPtr.Zero]);
            var provider = typeof(HwndSource).GetField("_mouse", members)!.GetValue(source)!;
            var site = provider.GetType().GetField("_site", members)!.GetValue(provider)!;
            site.GetType().GetMethod("ReportInput", members)!.Invoke(site, [report]);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientPoint { public int X, Y; }
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ScreenToClient(nint window, ref ClientPoint point);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetKeyboardState([Out] byte[] keys);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetKeyboardState(byte[] keys);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(nint desktop);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(nint process, out int exitCode);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, ReservedSize;
        public nint ReservedBytes, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public nint Process, Thread; public int ProcessId, ThreadId; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string application, string command, nint processAttributes, nint threadAttributes,
        bool inheritHandles, uint flags, nint environment, string? directory, ref StartupInfo startup, out ProcessInfo info);
}
