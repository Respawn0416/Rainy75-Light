using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Rainy75.App.Hid;

internal sealed record RainyHidDevice(
    string Path, ushort ProductId, ushort Revision, string Product,
    ushort UsagePage, ushort Usage, ushort InputLength, ushort OutputLength, ushort FeatureLength)
{
    public string Connection => ProductId == 0x5055 ? "USB 有线" : "2.4 GHz 接收器";

    public static IReadOnlyList<RainyHidDevice> Find()
    {
        var hidClass = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
        const uint presentOnly = 0;
        const uint bufferSmall = 0x1a;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (Native.CM_Get_Device_Interface_List_SizeW(out var length, ref hidClass, null, presentOnly) != 0)
            {
                throw new IOException("无法枚举 Windows HID 接口。");
            }

            var buffer = Marshal.AllocHGlobal(checked((int)length * sizeof(char)));
            try
            {
                var result = Native.CM_Get_Device_Interface_ListW(ref hidClass, null, buffer, length, presentOnly);
                if (result == bufferSmall)
                {
                    continue;
                }
                if (result != 0)
                {
                    throw new IOException($"无法读取 Windows HID 接口列表 (0x{result:X})。");
                }

                var paths = Marshal.PtrToStringUni(buffer, checked((int)length));
                return paths.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                    .Where(IsCandidate)
                    .Select(ReadDescriptor)
                    .OfType<RainyHidDevice>()
                    .ToArray();
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        throw new IOException("枚举 HID 接口时设备列表持续改变。");
    }

    private static bool IsCandidate(string path) =>
        path.Contains("VID_320F&PID_5055&", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("VID_320F&PID_5088&", StringComparison.OrdinalIgnoreCase);

    private static RainyHidDevice? ReadDescriptor(string path)
    {
        using var handle = Open(path, 0, overlapped: false);
        var attributes = new Native.HidAttributes { Size = Marshal.SizeOf<Native.HidAttributes>() };
        if (handle.IsInvalid || !Native.HidD_GetAttributes(handle, ref attributes) || attributes.Vendor != 0x320F ||
            attributes.Product is not (0x5055 or 0x5088) || !Native.HidD_GetPreparsedData(handle, out var data))
        {
            return null;
        }

        try
        {
            if (Native.HidP_GetCaps(data, out var caps) != 0x00110000 || caps.UsagePage < 0xff00)
            {
                return null;
            }

            var identity = Native.GetProduct(handle);
            if (attributes.Product == 0x5055 && !string.Equals(identity, "Rainy 75", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return new(path, attributes.Product, attributes.Revision, identity,
                caps.UsagePage, caps.Usage, caps.InputLength, caps.OutputLength, caps.FeatureLength);
        }
        finally
        {
            Native.HidD_FreePreparsedData(data);
        }
    }

    public FileStream OpenReports()
    {
        const uint readWrite = 0xC0000000;
        var handle = Open(Path, readWrite, overlapped: true);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new IOException("无法打开键盘配置接口。", new Win32Exception(error));
        }

        try
        {
            return new FileStream(handle, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public static void FlushInput(FileStream reports)
    {
        if (!Native.HidD_FlushQueue(reports.SafeFileHandle))
        {
            throw new IOException("无法清理上一次设备报告。",
                new Win32Exception(Marshal.GetLastWin32Error()));
        }
    }

    private static SafeFileHandle Open(string path, uint access, bool overlapped) =>
        Native.CreateFileW(path, access, 3, IntPtr.Zero, 3, overlapped ? 0x40000000u : 0u, IntPtr.Zero);

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct HidAttributes
        {
            public int Size;
            public ushort Vendor;
            public ushort Product;
            public ushort Revision;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct HidCaps
        {
            public ushort Usage;
            public ushort UsagePage;
            public ushort InputLength;
            public ushort OutputLength;
            public ushort FeatureLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)]
            public ushort[] Remaining;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern uint CM_Get_Device_Interface_List_SizeW(
            out uint length, ref Guid interfaceClass, string? deviceId, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern uint CM_Get_Device_Interface_ListW(
            ref Guid interfaceClass, string? deviceId, IntPtr buffer, uint length, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        internal static extern SafeFileHandle CreateFileW(
            string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("hid.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        internal static extern bool HidD_GetAttributes(SafeFileHandle handle, ref HidAttributes attributes);

        [DllImport("hid.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        internal static extern bool HidD_FlushQueue(SafeFileHandle handle);

        [DllImport("hid.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        internal static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out IntPtr data);

        [DllImport("hid.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        internal static extern bool HidD_FreePreparsedData(IntPtr data);

        [DllImport("hid.dll")]
        internal static extern int HidP_GetCaps(IntPtr data, out HidCaps caps);

        [DllImport("hid.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetProductString(SafeFileHandle handle, StringBuilder text, int bytes);

        internal static string GetProduct(SafeFileHandle handle)
        {
            var product = new StringBuilder(128);
            return HidD_GetProductString(handle, product, product.Capacity * sizeof(char)) ? product.ToString() : "";
        }
    }
}
