using System.Diagnostics;
using System.Text.Json;
using Rainy75.App;
using Rainy75.App.Hid;
using Rainy75.Core;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args) => args is ["tray-shell"] ? TrayShellCheck.Run() :
        args is ["dropdown", var theme] ? DropdownCheck.Run(theme) :
        args is ["dropdown-child", var childTheme] ? DropdownCheck.CheckWindow(childTheme) :
        args is ["duplicate", var executable] ? TrayCheck.CheckDuplicate(executable) :
        args is ["tray"] ? TrayCheck.Run() : args is ["product" or "verify" or "selectors"]
        ? ProductLightingCheck.Run(interactive: args[0] == "product", selectorsOnly: args[0] == "selectors") : RunProtocol(args).GetAwaiter().GetResult();

    private static async Task<int> RunProtocol(string[] args)
    {
        if (args.Length != 1 || args[0] is not ("snapshot" or "calibrate" or "wave" or "contrast" or "live" or "mask" or "matrix" or "observe" or "steady"))
        {
            Console.Error.WriteLine("LightingProbe snapshot|calibrate|wave|contrast|live|mask|matrix|observe|steady|product");
            return 2;
        }
        try
        {
            var lab = Path.GetFullPath(".tools/lighting-lab");
            Directory.CreateDirectory(lab);
            using var sessionLock = new FileStream(Path.Combine(lab, "probe.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            var target = RainyHidDevice.Find().SingleOrDefault(d => d is
                { ProductId: 0x5055, Revision: 0x0111, UsagePage: 0xff1c, Usage: 0x92, InputLength: 64, OutputLength: 64 })
                ?? throw new IOException("Wired Rainy75 0111 configuration endpoint unavailable.");
            using var stream = target.OpenReports();
            var protocol = new LegacyKeyboardProtocol(stream, () => RainyHidDevice.FlushInput(stream));
            async Task<LegacyKeyboardSnapshot> Read() => await protocol.ReadSnapshotAsync(target.Connection, target.Revision, CancellationToken.None);
            var baseline = await Read();
            var dir = Path.Combine(lab, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{args[0]}-{Environment.ProcessId}");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "before.json"), JsonSerializer.Serialize(baseline));
            var rig = new Probe(protocol, baseline, dir);
            rig.Log("backup", new { dir, mode = baseline.LightingMode, color = baseline.LightingColor, top = rig.Top });
            if (args[0] == "snapshot") return 0;
            if (baseline.LightingMode is < 1 or > 20)
                throw new InvalidOperationException("A realtime producer may own the keyboard. Stop its lighting session first.");
            using var stop = new CancellationTokenSource();
            if (args[0] is not ("observe" or "steady")) stop.CancelAfter(TimeSpan.FromMinutes(3));
            ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
            Console.CancelKeyPress += cancel;
            try
            {
                await rig.Run(args[0], stop.Token);
            }
            finally
            {
                try
                {
                    await rig.Restore();
                    var after = await Read();
                    File.WriteAllText(Path.Combine(dir, "after.json"), JsonSerializer.Serialize(after));
                    bool restored = baseline.Settings.SequenceEqual(after.Settings) && baseline.CustomColors.SequenceEqual(after.CustomColors)
                        && baseline.LedIndices.SequenceEqual(after.LedIndices) && baseline.KeyAssignments.SequenceEqual(after.KeyAssignments)
                        && baseline.FnAssignments.SequenceEqual(after.FnAssignments) && baseline.MacroData.SequenceEqual(after.MacroData);
                    rig.Log("final", new { restored, mode = after.LightingMode, color = after.LightingColor });
                    if (!restored) throw new InvalidDataException("Final readback differs. Inspect before.json and after.json.");
                }
                finally { Console.CancelKeyPress -= cancel; }
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}

internal sealed class Probe(LegacyKeyboardProtocol protocol, LegacyKeyboardSnapshot baseline, string directory)
{
    public byte[] Top { get; } = LegacyKeyboardLayout.Rows[0].Select(key => baseline.LedIndices[key.Slot]).ToArray();
    private bool _colorsTouched;
    private bool _modeTouched;

    public void Log(string stage, object data)
    {
        var line = JsonSerializer.Serialize(new { time = DateTimeOffset.Now, stage, data });
        File.AppendAllText(Path.Combine(directory, "events.jsonl"), line + Environment.NewLine);
        Console.WriteLine(line);
    }

    private async Task Mode(byte mode, CancellationToken token)
    {
        _modeTouched = true;
        var settings = await protocol.UpdateSettingsAsync(bytes =>
        {
            bytes[1] = mode;
            bytes[2] = 3;
            bytes[3] = 2;
            bytes[4] = 0;
            bytes[5] = mode == 1 ? (byte)1 : (byte)0;
            bytes[6] = 0;
            bytes[7] = 0x40;
            bytes[8] = 0xfe;
        }, token);
        Log("mode", new { mode = settings[1], settings = Convert.ToHexString(settings) });
    }

    private byte[] TopPattern() => Enumerable.Range(0, Top.Length).SelectMany(i =>
        i < 5 ? new byte[] { 0, 200, 0 } : i < 10 ? new byte[] { 200, 120, 0 } : new byte[] { 200, 0, 0 }).ToArray();

    private async Task SendRow(byte[] pattern, CancellationToken token)
    {
        // Preserve the observed physical order; never infer LED indices from key labels.
        if (Top.SequenceEqual(Enumerable.Range(Top[0], Top.Length).Select(n => (byte)n)))
            await protocol.SendTestSlice(Top[0] * 3, pattern, token);
        else
            for (int i = 0; i < Top.Length; i++)
                await protocol.SendTestSlice(Top[i] * 3, pattern.AsSpan(i * 3, 3).ToArray(), token);
    }

    private async Task Burst(int seconds, int hz, Func<Task> send, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        var count = 0;
        var maxWriteMs = 0.0;
        var interval = TimeSpan.FromSeconds(1.0 / hz);
        while (timer.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            token.ThrowIfCancellationRequested();
            var before = timer.Elapsed;
            await send();
            maxWriteMs = Math.Max(maxWriteMs, (timer.Elapsed - before).TotalMilliseconds);
            count++;
            var delay = interval - (timer.Elapsed - before);
            if (delay > TimeSpan.Zero) await Task.Delay(delay, token);
        }
        Log("burst", new { targetHz = hz, frames = count, hostHz = count / timer.Elapsed.TotalSeconds, maxWriteMs });
    }

    private async Task Check(byte mode, byte[] expectedColors, CancellationToken token)
    {
        var snap = await protocol.ReadSnapshotAsync(baseline.Connection, baseline.UsbRevision, token);
        var actual = snap.LightingMode;
        var colorsMatch = expectedColors.SequenceEqual(snap.CustomColors);
        Log("readback", new { expectedMode = mode, actualMode = actual, colorsMatch });
        if (actual != mode || !colorsMatch) throw new InvalidDataException("Unexpected mode or custom palette after transfer.");
    }

    private static byte[] BlueBase()
    {
        var table = new byte[LegacyKeyboardProtocol.ColorTableLength];
        for (var i = 2; i < table.Length; i += 3) table[i] = 150;
        return table;
    }

    private async Task<byte[]> Palette(bool calibration, CancellationToken token)
    {
        _colorsTouched = true;
        return await protocol.UpdateCustomColorsAsync(bytes =>
        {
            if (calibration)
            {
                bytes[Top[0] * 3] ^= 0x78;
                return;
            }
            BlueBase().CopyTo(bytes, 0);
            foreach (var led in Top) Array.Clear(bytes, led * 3, 3);
        }, token);
    }

    public async Task Run(string action, CancellationToken token)
    {
        if (Top.Length != 15 || Top.Distinct().Count() != Top.Length || Top.Any(index => index >= LegacyKeyboardProtocol.KeyCount))
            throw new InvalidDataException("Unexpected top-row LED mapping.");
        var row = TopPattern();
        Task Row() => SendRow(row, token);
        async Task Pause(string stage, int seconds)
        {
            Log(stage, new { seconds });
            await Task.Delay(TimeSpan.FromSeconds(seconds), token);
        }
        if (action == "steady") await Steady(token);
        else if (action == "observe") await Observe(token);
        else if (action == "calibrate")
        {
            var colors = await Palette(true, token);
            await Mode(19, token);
            await Check(19, colors, token);
        }
        else if (action == "wave")
        {
            await Mode(1, token);
            await Pause("A-wave-alone", 4);
            await protocol.SendTestSlice(Top[0] * 3, [230, 230, 230], token);
            await Pause("B-white-Esc-once", 4);
            await Row();
            await Pause("C-striped-row-once", 5);
            Log("D-striped-row-continuous", new { seconds = 18 });
            await Burst(18, 20, Row, token);
            await Pause("E-stop-sending-wave-remains", 5);
            await Check(1, baseline.CustomColors, token);
        }
        else if (action == "contrast" || action == "matrix")
        {
            var colors = baseline.CustomColors;
            byte[] modes = action == "contrast" ? [6, 5, 19] : Enumerable.Range(1, 20).Select(m => (byte)m).ToArray();
            foreach (var mode in modes)
            {
                if (mode == 19 && action == "contrast") colors = await Palette(false, token);
                await Mode(mode, token);
                await Row();
                await Burst(action == "matrix" ? 1 : 6, 20, Row, token);
                await Check(mode, colors, token);
            }
        }
        else if (action == "live")
        {
            await Mode(1, token);
            await Pause("F-wave-baseline", 4);
            await Mode(0xfe, token);
            await Row();
            await Pause("G-FE-partial-on-wave", 5);
            var frame = BlueBase();
            await protocol.WriteRealtimeColorsAsync(frame, token);
            await Pause("H-all-blue-control", 4);
            await protocol.SendTestSlice(Top[0] * 3, [220, 0, 0], token);
            await protocol.SendTestSlice(Top[^1] * 3, [0, 200, 0], token);
            await Pause("I-Esc-red-Home-green", 5);
            await Row();
            await Pause("J-one-row-on-blue-no-more-frames", 8);
            var fullPattern = (byte[])frame.Clone();
            for (var i = 0; i < Top.Length; i++) Array.Copy(row, 3 * i, fullPattern, Top[i] * 3, 3);
            await protocol.WriteRealtimeColorsAsync(fullPattern, token);
            await Pause("K-full-frame-same-striped-row-control", 5);
            await Burst(2, 30, () => protocol.WriteRealtimeColorsAsync(fullPattern, token), token);
            await Check(0xfe, baseline.CustomColors, token);
        }
        else if (action == "mask")
        {
            var colors = await Palette(false, token);
            await Mode(19, token);
            await Pause("L-black-row-blue-base", 6);
            await Mode(1, token);
            await Pause("M-wave-with-same-palette", 8);
            await Burst(6, 20, Row, token);
            await Check(1, colors, token);
        }
    }

    private async Task Steady(CancellationToken token)
    {
        var blue = BlueBase();
        var row = TopPattern();
        for (int i = 0; i < Top.Length; i++) Array.Copy(row, i * 3, blue, Top[i] * 3, 3);
        await Mode(0xfe, token);
        await Burst(2, 30, () => protocol.WriteRealtimeColorsAsync(blue, token), token);
        await Hold("A-full", () => protocol.WriteRealtimeColorsAsync(blue, token), token);
        await Hold("B-top", () => SendRow(row, token), token);

        var green = Enumerable.Range(0, Top.Length).SelectMany(_ => new byte[] { 0, 210, 0 }).ToArray();
        await Mode(5, token);
        await Task.Delay(1200, token);
        await Hold("C-breathe", () => SendRow(green, token), token);
        var colors = await Palette(false, token);
        await Mode(19, token);
        await Task.Delay(700, token);
        await Hold("D-static", () => SendRow(green, token), token);
        await Check(19, colors, token);

        // Independent synthetic regions in one complete frame, with a fixed moderate light floor.
        await Mode(0xfe, token);
        var keys = LegacyKeyboardLayout.Rows.Skip(1).SelectMany(r => r.Select((key, x) =>
            (Index: baseline.LedIndices[key.Slot], X: (double)x / Math.Max(1, r.Length - 1))))
            .Where(key => key.Index < LegacyKeyboardProtocol.KeyCount).ToArray();
        var clock = Stopwatch.StartNew();
        await Hold("E-host-composite", () =>
        {
            var seconds = clock.Elapsed.TotalSeconds;
            foreach (var key in keys)
                blue[key.Index * 3 + 2] = (byte)(32 + 155 * (0.5 + 0.5 * Math.Cos(2 * Math.PI * (key.X - seconds / 2.5))));
            return protocol.WriteRealtimeColorsAsync(blue, token);
        }, token);
        await Check(0xfe, colors, token);
    }

    private async Task Observe(CancellationToken token)
    {
        var green = Enumerable.Range(0, Top.Length).SelectMany(_ => new byte[] { 0, 210, 0 }).ToArray();
        var colors = await Palette(false, token);
        await Mode(19, token);
        await Task.Delay(1700, token);
        await Mode(1, token);
        await Hold("01-mask-wave", null, token);
        await Hold("02-green-top-on-wave", () => SendRow(green, token), token);
        await Mode(0xfe, token);
        await SendRow(green, token);
        await Hold("03-FE-on-wave-no-full-frame", null, token);
        var full = BlueBase();
        await protocol.WriteRealtimeColorsAsync(full, token);
        await Task.Delay(400, token);
        await protocol.SendTestSlice(Top[0] * 3, [220, 0, 0], token);
        await protocol.SendTestSlice(Top[^1] * 3, [0, 200, 0], token);
        await Hold("04-blue-except-endpoints", null, token);
        var row = TopPattern();
        await SendRow(row, token);
        await Hold("05-partial-row-on-blue", null, token);
        for (var i = 0; i < Top.Length; i++) Array.Copy(row, i * 3, full, Top[i] * 3, 3);
        await protocol.WriteRealtimeColorsAsync(full, token);
        await Burst(2, 30, () => protocol.WriteRealtimeColorsAsync(full, token), token);
        await Hold("06-full-frame-control", null, token);
        await Check(0xfe, colors, token);
        await Mode(5, token);
        await Hold("07-green-top-blue-breathing", () => SendRow(green, token), token);
        await Check(5, colors, token);
    }

    private async Task Hold(string stage, Func<Task>? send, CancellationToken token)
    {
        if (send is not null) await send();
        Log("observe", new { stage, advance = "observer" });
        var next = Path.Combine(directory, stage + ".next");
        var stopPath = Path.Combine(directory, "stop");
        var elapsed = Stopwatch.StartNew();
        var writes = send is null ? 0 : 1;
        while (!File.Exists(next))
        {
            if (File.Exists(stopPath))
                throw new OperationCanceledException("Observer stopped the test. Restoring the original lighting.");
            await Task.Delay(send is null ? 150 : 50, token);
            if (send is not null) { await send(); writes++; }
        }
        Log("observed", new { stage, seconds = elapsed.Elapsed.TotalSeconds, writes });
    }

    public async Task Restore()
    {
        try
        {
            if (_colorsTouched) await protocol.UpdateCustomColorsAsync(bytes => baseline.CustomColors.CopyTo(bytes, 0), CancellationToken.None);
        }
        finally
        {
            if (_modeTouched)
                await protocol.UpdateSettingsAsync(bytes => Array.Copy(baseline.Settings, 1, bytes, 1, 8), CancellationToken.None);
        }
    }
}
