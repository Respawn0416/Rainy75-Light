using System.Runtime.InteropServices;
using Rainy75.Core;

namespace Rainy75.App;

internal static class Program
{
    private const uint FailCriticalErrors = 0x0001;
    private const int ProcessSignaturePolicy = 8;
    private const uint MicrosoftSignedImagesOnly = 1;

    [STAThread]
    public static int Main()
    {
        // Let callers receive native load failures instead of blocking on a system dialog.
        SetErrorMode(GetErrorMode() | FailCriticalErrors);

        using var reopen = OpenWindowSignal(out var firstInstance);
        if (!firstInstance)
        {
            reopen.Set();
            return 0;
        }

        // Resolve the bundled, unsigned managed assembly before restricting native image mapping.
        GC.KeepAlive(typeof(DeviceSessionController));

        // GamePP can load its overlay independently of the legacy Windows hook mechanism.
        // Enable the native image signature policy before WPF creates any window.
        var flags = MicrosoftSignedImagesOnly;
        var applied = SetProcessMitigationPolicy(ProcessSignaturePolicy, ref flags, sizeof(uint));
        var error = applied ? 0 : Marshal.GetLastWin32Error();

        var app = new App();
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception error)
            {
                app.Log.Write("Unhandled application exception.", error);
            }
        };
        if (!applied)
        {
            app.Log.Write($"Windows could not apply the native image signature policy (error {error}).");
        }

        app.InitializeComponent();
        var listener = ThreadPool.RegisterWaitForSingleObject(reopen,
            (_, _) => app.Dispatcher.InvokeAsync(app.ShowMainWindow), null, Timeout.Infinite, false);
        try { return app.Run(); }
        finally { listener.Unregister(null); }
    }

    internal static EventWaitHandle OpenWindowSignal(out bool firstInstance) => new(false,
        EventResetMode.AutoReset, "Rainy75.Driver.ShowWindow",
        new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true }, out firstInstance);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetErrorMode();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint SetErrorMode(uint mode);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessMitigationPolicy(int policy, ref uint flags, nuint size);
}
