using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Rainy75.App;
using Rainy75.App.Hid;
using Rainy75.Core;

internal static class ProductLightingCheck
{
    public static int Run(bool interactive, bool selectorsOnly)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (var resource in new[] { "DarkTheme", "Controls" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"/Rainy75;component/Themes/{resource}.xaml", UriKind.Relative)
            });
        var dispatcher = Dispatcher.CurrentDispatcher;
        int result = 0;
        dispatcher.InvokeAsync(async () =>
        {
            try { await Check(interactive, selectorsOnly); }
            catch (Exception e) { Console.Error.WriteLine(e); result = 1; }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
        });
        Dispatcher.Run();
        return result;
    }

    private static async Task Check(bool interactive, bool selectorsOnly)
    {
        var dir = Path.GetFullPath(Path.Combine(".tools/lighting-lab", $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-product-{Environment.ProcessId}"));
        Directory.CreateDirectory(dir);
        using var owner = new FileStream(Path.Combine(Path.GetDirectoryName(dir)!, "probe.lock"),
            FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var device = new LegacyDeviceSession();
        var controller = new DeviceSessionController(device);
        var window = new MainWindow(controller, device, new ApplicationLog());
        if (selectorsOnly)
        {
            var board = (ComboBox)window.FindName("LightingModeBox");
            var lower = (ComboBox)window.FindName("RealtimeLowerModeBox");
            if (lower.Items.Count != 6) throw new IOException("Unexpected lower mode count.");
            foreach (byte mode in new byte[] { 5, 6, 12, 19, 20, 1 })
            {
                lower.SelectedValue = mode;
                if (!Equals(board.SelectedValue, mode)) throw new IOException("Selector synchronization failed.");
            }
            board.SelectedValue = (byte)7;
            if (!Equals(lower.SelectedValue, (byte)12) || !Equals(board.SelectedValue, (byte)7))
                throw new IOException("Unsupported mode fallback failed.");
            var group = (ComboBox)window.FindName("AudioGroupBox");
            var sensitivity = (Slider)window.FindName("AudioSensitivity");
            var release = (Slider)window.FindName("AudioRelease");
            var gain = (Slider)window.FindName("AudioGain");
            if (sensitivity.Value != 60 || release.Value != 135 || gain.Value != 6)
                throw new IOException("Legacy group values did not map to the sliders.");
            sensitivity.Value = 90;
            release.Value = 2000;
            gain.Value = -24;
            group.SelectedIndex = 1;
            gain.Value = 36;
            group.SelectedIndex = 0;
            if (window.CurrentMeterOptions is not { GateDb: -90, ReleaseMs: 2000, GainDb: -24 })
                throw new IOException("Group-specific slider settings did not survive switching.");
            window.Close();
            await controller.StopAsync();
            Console.WriteLine("Six supported lower modes and reverse synchronization verified.");
            return;
        }
        new WindowInteropHelper(window).EnsureHandle();
        var connected = new TaskCompletionSource<LegacyKeyboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        device.SnapshotChanged += s => { if (s is not null) connected.TrySetResult(s); };
        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler interrupt = (_, e) => { e.Cancel = true; cancel.Cancel(); };
        Console.CancelKeyPress += interrupt;
        controller.Start();
        try
        {
            var original = await connected.Task.WaitAsync(TimeSpan.FromSeconds(12));
            if (original.Connection != "USB 有线" || original.UsbRevision != 0x0111 || original.LightingMode is < 1 or > 20)
                throw new InvalidOperationException("Expected wired 0111 in an onboard mode.");
            await File.WriteAllTextAsync(Path.Combine(dir, "before.json"), JsonSerializer.Serialize(original));
            Console.WriteLine(dir);
            var modes = (ComboBox)window.FindName("LightingModeBox");
            var status = (TextBlock)window.FindName("RealtimeStateLabel");
            void Click(string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            async Task Ready(string name)
            {
                var timer = Stopwatch.StartNew();
                while (status.Text != name + "运行中" && timer.Elapsed < TimeSpan.FromSeconds(8)) await Task.Delay(80);
                if (status.Text != name + "运行中") throw new InvalidOperationException("Could not start " + name);
            }
            async Task Hold(string stage)
            {
                Console.WriteLine(stage);
                await File.WriteAllTextAsync(Path.Combine(dir, stage + ".ready"), DateTimeOffset.Now.ToString("O"));
                while (!File.Exists(Path.Combine(dir, stage + ".next")))
                {
                    if (cancel.IsCancellationRequested || File.Exists(Path.Combine(dir, "stop"))) throw new OperationCanceledException();
                    if (status.Text != "声音律动运行中") throw new IOException("Realtime session ended during " + stage);
                    await Task.Delay(150);
                }
            }
            Task<LegacyKeyboardSnapshot> Read() => device.ApplyAsync(original.UsbRevision, async (p, s, ct) =>
                (await p.ReadSnapshotAsync(s.Connection, s.UsbRevision, ct)) with { ConnectionId = s.ConnectionId });
            try
            {
                Click("StartScreenButton");
                await Ready("如影随行");
                await Task.Delay(600);
                await window.StopRealtimeAsync();
                var screenExit = await Read();
                if (!screenExit.Settings.SequenceEqual(original.Settings)) throw new IOException("Screen stop changed onboard settings.");
                Console.WriteLine("screen-start-stop verified");
                modes.SelectedValue = (byte)1;
                ((CheckBox)window.FindName("MulticolorBox")).IsChecked = true;
                ((Slider)window.FindName("BrightnessSlider")).Value = 4;
                Click("StartAudioButton");
                await Ready("声音律动");
                if (interactive) await Hold("music-wave");
                else await Task.Delay(800);
                // Exercise hot mode transitions on the same audio capture session.
                var lower = (ComboBox)window.FindName("RealtimeLowerModeBox");
                if (lower.Items.Count != 6 || !Equals(lower.SelectedValue, (byte)1)) throw new IOException("Lower selector mismatch.");
                foreach (byte basic in new byte[] { 6, 5, 19, 20, 12 })
                {
                    lower.SelectedValue = basic;
                    if (!Equals(modes.SelectedValue, basic)) throw new IOException("Board selector did not follow.");
                    await Task.Delay(250);
                    if (status.Text != "声音律动运行中") throw new IOException("Audio session stopped during mode change.");
                }
                await window.StopRealtimeAsync();
                var stopped = await Read();
                if (stopped.LightingMode != 12) throw new IOException("Stopping audio did not restore selected native scroll.");
                Console.WriteLine("5 live transitions and native mode 12 verified");
            }
            finally
            {
                await window.StopRealtimeAsync();
                await device.ApplyAsync(original.UsbRevision, async (p, s, ct) =>
                {
                    if (s.ConnectionId != original.ConnectionId) throw new IOException("Connection changed before restore.");
                    var settings = await p.UpdateSettingsAsync(bytes =>
                    {
                        Array.Copy(original.Settings, 1, bytes, 1, 8);
                        bytes[18] = original.Settings[18];
                    }, ct);
                    return s with { Settings = settings };
                });
                var end = await Read();
                await File.WriteAllTextAsync(Path.Combine(dir, "after.json"), JsonSerializer.Serialize(end));
                if (!end.Settings.SequenceEqual(original.Settings) || !end.CustomColors.SequenceEqual(original.CustomColors) ||
                    !end.KeyAssignments.SequenceEqual(original.KeyAssignments) || !end.FnAssignments.SequenceEqual(original.FnAssignments) ||
                    !end.FactoryAssignments.SequenceEqual(original.FactoryAssignments) || !end.LedIndices.SequenceEqual(original.LedIndices) ||
                    !end.MacroData.SequenceEqual(original.MacroData)) throw new IOException("Final device snapshot differs.");
                Console.WriteLine("restored " + end.LightingColor);
            }
        }
        finally
        {
            Console.CancelKeyPress -= interrupt;
            window.Close();
            await controller.StopAsync();
        }
    }
}
