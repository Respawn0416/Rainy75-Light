using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Rainy75.App;
using Rainy75.App.Hid;
using Rainy75.App.Lighting;
using Rainy75.Core;

internal static class TrayCheck
{
    public static int CheckDuplicate(string executable)
    {
        using var signal = Rainy75.App.Program.OpenWindowSignal(out var first);
        if (!first) throw new IOException("Driver already running.");
        using var child = Process.Start(new ProcessStartInfo(Path.GetFullPath(executable))
            { UseShellExecute = false, CreateNoWindow = true })!;
        if (!signal.WaitOne(5000) || !child.WaitForExit(5000) || child.ExitCode != 0)
            throw new IOException("Packaged EXE did not wake the existing instance and exit.");
        Console.WriteLine("Packaged EXE signaled the existing instance and exited.");
        return 0;
    }

    public static int Run()
    {
        // Keep the test window out of the user's way while exercising the normal Show/Close path.
        Window.ShowActivatedProperty.OverrideMetadata(typeof(MainWindow), new FrameworkPropertyMetadata(false));
        Window.ShowInTaskbarProperty.OverrideMetadata(typeof(MainWindow), new FrameworkPropertyMetadata(false));
        Window.OpacityProperty.OverrideMetadata(typeof(MainWindow), new FrameworkPropertyMetadata(0d));
        var device = new LegacyDeviceSession();
        var app = new App(device);
        app.InitializeComponent();
        var connected = new TaskCompletionSource<LegacyKeyboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        LegacyKeyboardSnapshot? latest = null;
        device.SnapshotChanged += snapshot =>
        {
            if (snapshot is null) return;
            Volatile.Write(ref latest, snapshot);
            connected.TrySetResult(snapshot);
        };
        LegacyKeyboardSnapshot? baseline = null;
        var failure = false;
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                var window = (MainWindow)app.MainWindow;
                window.Close();
                if (window.IsVisible) throw new IOException("Close did not hide window.");
                app.ShowMainWindow();
                if (!window.IsVisible) throw new IOException("Tray did not reopen window.");
                window.Close();
                await Measure("idle");
                if (!connected.Task.IsCompletedSuccessfully || Process.GetProcessesByName("Rainy75").Length != 0)
                {
                    Console.WriteLine($"Capture-only tests. Wired snapshot available: {connected.Task.IsCompletedSuccessfully}.");
                    await MeasureCaptureOnly();
                    return;
                }
                var original = await connected.Task;
                if (original.LightingMode is < 1 or > 20) throw new IOException("Realtime session already active.");
                baseline = original;
                void Click(string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Click("UseDeviceButton");
                foreach (var (button, label) in new[] { ("StartAudioButton", "声音律动运行中"), ("StartScreenButton", "如影随行运行中") })
                {
                    app.ShowMainWindow();
                    Click(button);
                    var status = (TextBlock)window.FindName("RealtimeStateLabel");
                    var watch = Stopwatch.StartNew();
                    while (!status.Text.StartsWith(label) && watch.Elapsed.TotalSeconds < 6) await Task.Delay(100);
                    if (!status.Text.StartsWith(label)) throw new IOException("Cannot start: " + label);
                    window.Close();
                    await Measure(label);
                    if (window.IsVisible || !status.Text.StartsWith(label)) throw new IOException("Lighting stopped while hidden.");
                    if (button == "StartAudioButton") await window.StopRealtimeAsync();
                }
            }
            catch (Exception error) { Console.Error.WriteLine(error); failure = true; }
            finally { app.ExitFromTray(); }
        }, DispatcherPriority.Background);
        var exitCode = app.Run();
        if (baseline is not null && (latest is null || !baseline.Settings.SequenceEqual(latest.Settings)))
            throw new IOException("Onboard settings differ after tray exit.");
        Console.WriteLine("Tray show, hide and exit completed.");
        return failure ? 1 : exitCode;
    }

    private static async Task MeasureCaptureOnly()
    {
        var indices = Enumerable.Repeat(byte.MaxValue, LegacyKeyboardProtocol.KeyCount).ToArray();
        byte led = 0;
        foreach (var key in LegacyKeyboardLayout.Rows.SelectMany(row => row)) indices[key.Slot] = led++;
        var points = MainWindow.MakeLedPoints(indices);
        var options = AudioLightingOptions.Default;
        var controls = new AudioBoardControls(new(new(1, 4, 2, false, true, 0, 180, 255),
            new byte[LegacyKeyboardProtocol.ColorTableLength]), options.EffectiveMeter());
        await Sample("audio + ripple (no HID)", () => new AudioColorSource(points, controls));
        var screen = new ScreenOptions();
        await Sample("screen (no HID)", () => new ScreenColorSource(points, () => screen));
    }

    private static async Task Sample(string mode, Func<IRealtimeColorSource> createSource)
    {
        using var stop = new CancellationTokenSource();
        var worker = Task.Factory.StartNew(() =>
        {
            using var source = createSource();
            var frame = new byte[LegacyKeyboardProtocol.ColorTableLength];
            var timer = Stopwatch.StartNew();
            while (!stop.IsCancellationRequested)
            {
                var elapsed = timer.Elapsed.TotalMilliseconds;
                timer.Restart();
                source.Fill(frame, elapsed);
                stop.Token.WaitHandle.WaitOne(Math.Max(0, 55 - (int)timer.ElapsedMilliseconds));
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var measurement = Measure(mode);
        try { await await Task.WhenAny(worker, measurement); }
        finally { stop.Cancel(); await worker; }
    }

    private static async Task Measure(string mode)
    {
        await Task.Delay(3000);
        using var process = Process.GetCurrentProcess();
        var start = process.TotalProcessorTime;
        var elapsed = Stopwatch.StartNew();
        double workingSet = 0;
        for (var i = 0; i < 10; i++)
        {
            await Task.Delay(1000);
            process.Refresh();
            workingSet += process.WorkingSet64;
        }
        var cpu = 100 * (process.TotalProcessorTime - start).TotalSeconds / elapsed.Elapsed.TotalSeconds / Environment.ProcessorCount;
        Console.WriteLine($"{mode}: {cpu:F3}% total CPU ({Environment.ProcessorCount} logical CPUs), mean working set {workingSet / 10 / 1048576:F1} MiB ({elapsed.Elapsed.TotalSeconds:F1}s)");
    }
}
