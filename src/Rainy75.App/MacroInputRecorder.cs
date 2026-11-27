using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace Rainy75.App;

internal sealed class MacroInputRecorder : IDisposable
{
    private const int InputMessage = 0x00ff;
    private const uint InputData = 0x10000003;
    private const uint InputSink = 0x00000100;
    private const uint Remove = 1;
    private const uint BufferLength = 64;
    private static readonly uint HeaderLength = IntPtr.Size == 8 ? 24u : 16u;
    private static readonly uint DeviceLength = (uint)Marshal.SizeOf<RawInputDevice>();
    private static readonly byte[] MouseButtons = [1, 2, 4, 8, 16];
    private readonly HwndSource _window;
    private readonly Action<byte, byte, bool> _action;
    private readonly nint _target;
    private nint _buffer;

    public MacroInputRecorder(nint target, Action<byte, byte, bool> action)
    {
        _target = target;
        _window = HwndSource.FromHwnd(target) ?? throw new InvalidOperationException("无法定位录制窗口。");
        _action = action;
        _buffer = Marshal.AllocHGlobal((int)BufferLength);
        _window.AddHook(OnInputMessage);
        if (!RegisterRawInputDevices(Devices(InputSink, _target), 2, DeviceLength))
        {
            var error = Marshal.GetLastWin32Error();
            _window.RemoveHook(OnInputMessage);
            Marshal.FreeHGlobal(_buffer);
            _buffer = 0;
            throw new Win32Exception(error, "Windows 未能启用全局宏录制。");
        }
    }

    private nint OnInputMessage(nint window, int message, nint parameter, nint data, ref bool handled)
    {
        if (message != InputMessage || _buffer == 0)
        {
            return 0;
        }
        var size = BufferLength;
        var read = GetRawInputData(data, InputData, _buffer, ref size, HeaderLength);
        if (read == uint.MaxValue || read < HeaderLength + 8)
        {
            return 0;
        }
        var payload = _buffer + (int)HeaderLength;
        var type = Marshal.ReadInt32(_buffer);
        if (type == 1 && read >= HeaderLength + 16)
        {
            var scan = (ushort)Marshal.ReadInt16(payload);
            var flags = (ushort)Marshal.ReadInt16(payload, 2);
            var virtualKey = (ushort)Marshal.ReadInt16(payload, 6);
            if (GetUsage(scan, flags, virtualKey) is byte usage)
            {
                _action(0, usage, (flags & 1) == 0);
            }
        }
        else if (type == 0 && GetCursorPos(out var point) && GetAncestor(WindowFromPoint(point), 2) != _target)
        {
            var flags = (ushort)Marshal.ReadInt16(payload, 4);
            for (var i = 0; i < MouseButtons.Length; i++)
            {
                if ((flags & (1 << (2 * i))) != 0)
                {
                    _action(1, MouseButtons[i], true);
                }
                if ((flags & (2 << (2 * i))) != 0)
                {
                    _action(1, MouseButtons[i], false);
                }
            }
        }
        return 0;
    }

    internal static byte? GetUsage(ushort scan, ushort flags, ushort virtualKey)
    {
        if (scan == 0xff || virtualKey >= 0xff)
        {
            return null;
        }
        var extended = (flags & 2) != 0;
        return virtualKey switch
        {
            0x0d when extended => 0x58,
            0x10 => scan == 0x36 ? (byte)0xe5 : (byte)0xe1,
            0x11 => extended ? (byte)0xe4 : (byte)0xe0,
            0x12 => extended ? (byte)0xe6 : (byte)0xe2,
            _ => MacroKeyUsage.FromKey(KeyInterop.KeyFromVirtualKey(virtualKey))
        };
    }

    public void Dispose()
    {
        if (_buffer == 0)
        {
            return;
        }
        RegisterRawInputDevices(Devices(Remove, 0), 2, DeviceLength);
        if (!_window.IsDisposed)
        {
            _window.RemoveHook(OnInputMessage);
        }
        Marshal.FreeHGlobal(_buffer);
        _buffer = 0;
    }

    private static RawInputDevice[] Devices(uint flags, nint target) =>
        [new() { Page = 1, Usage = 6, Flags = flags, Target = target },
         new() { Page = 1, Usage = 2, Flags = flags, Target = target }];

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        internal ushort Page;
        internal ushort Usage;
        internal uint Flags;
        internal nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        internal int X;
        internal int Y;
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices([In] RawInputDevice[] devices, uint count, uint structSize);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetRawInputData(nint input, uint command, nint buffer, ref uint size, uint headerSize);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint WindowFromPoint(Point point);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetAncestor(nint window, uint flags);
}
