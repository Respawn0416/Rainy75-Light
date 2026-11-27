using System.Runtime.InteropServices;

namespace Rainy75.App.Lighting;

internal sealed record AudioEndpointInfo(string Id, string Name);

internal sealed class WaveLoopback : IDisposable
{
    private const uint Loopback = 0x00020000;
    private const uint Silent = 0x00000002;
    private const uint DeviceStateActive = 0x00000001;
    private static readonly Guid EnumeratorId = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid FloatSubformat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid PcmSubformat = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly PropertyKey PkeyDeviceFriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    private byte[] _bytes = [];
    private AudioClient? _client;
    private AudioCaptureClient? _capture;
    private int _channels;
    private int _bytesPerSample;
    private int _blockAlign;
    private bool _float;

    public int Rate { get; private set; }

    public WaveLoopback(string? deviceId = null)
    {
        var type = Type.GetTypeFromCLSID(EnumeratorId, throwOnError: true)!;
        var enumerator = (DeviceEnumerator)Activator.CreateInstance(type)!;
        try
        {
            AudioDevice? device = null;
            if (!string.IsNullOrWhiteSpace(deviceId))
            {
                try
                {
                    enumerator.GetDevice(deviceId, out device);
                }
                catch
                {
                    device = null;
                }
            }
            if (device is null)
            {
                enumerator.GetDefaultAudioEndpoint(0, 0, out device);
            }
            try
            {
                var clientId = typeof(AudioClient).GUID;
                device.Activate(ref clientId, 23, 0, out var instance);
                _client = (AudioClient)instance;
                _client.GetMixFormat(out var format);
                try
                {
                    ReadFormat(format);
                    _client.Initialize(0, Loopback, 1_000_000, 0, format, 0);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(format);
                }
                var captureId = typeof(AudioCaptureClient).GUID;
                _client.GetService(ref captureId, out var service);
                _capture = (AudioCaptureClient)service;
                _client.Start();
            }
            finally
            {
                Marshal.FinalReleaseComObject(device);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            Marshal.FinalReleaseComObject(enumerator);
        }
    }

    public static IReadOnlyList<AudioEndpointInfo> EnumerateOutputDevices()
    {
        var list = new List<AudioEndpointInfo> { new("", "系统默认输出设备") };
        try
        {
            var type = Type.GetTypeFromCLSID(EnumeratorId, throwOnError: false);
            if (type is null) return list;
            var enumerator = (DeviceEnumerator)Activator.CreateInstance(type)!;
            try
            {
                enumerator.EnumAudioEndpoints(0, DeviceStateActive, out var collection);
                if (collection is null) return list;
                try
                {
                    collection.GetCount(out var count);
                    for (uint i = 0; i < count; i++)
                    {
                        collection.Item(i, out var dev);
                        if (dev is null) continue;
                        try
                        {
                            dev.GetId(out var idPtr);
                            var id = idPtr != 0 ? Marshal.PtrToStringUni(idPtr) ?? "" : "";
                            if (idPtr != 0) Marshal.FreeCoTaskMem(idPtr);

                            var name = ReadFriendlyName(dev);
                            if (!string.IsNullOrWhiteSpace(id))
                            {
                                list.Add(new AudioEndpointInfo(id, string.IsNullOrWhiteSpace(name) ? $"音频输出 #{i + 1}" : name));
                            }
                        }
                        finally
                        {
                            Marshal.FinalReleaseComObject(dev);
                        }
                    }
                }
                finally
                {
                    Marshal.FinalReleaseComObject(collection);
                }
            }
            finally
            {
                Marshal.FinalReleaseComObject(enumerator);
            }
        }
        catch
        {
            // Keep default endpoint entry if COM enumeration fails.
        }
        return list;
    }

    private static string ReadFriendlyName(AudioDevice device)
    {
        try
        {
            device.OpenPropertyStore(0, out var store);
            if (store is null) return "";
            try
            {
                var key = PkeyDeviceFriendlyName;
                store.GetValue(ref key, out var prop);
                try
                {
                    // VT_LPWSTR = 31
                    return prop.vt == 31 && prop.pwszVal != 0
                        ? Marshal.PtrToStringUni(prop.pwszVal) ?? ""
                        : "";
                }
                finally
                {
                    _ = PropVariantClear(ref prop);
                }
            }
            finally
            {
                Marshal.FinalReleaseComObject(store);
            }
        }
        catch
        {
            return "";
        }
    }

    private void ReadFormat(nint format)
    {
        var tag = (ushort)Marshal.ReadInt16(format, 0);
        _channels = (ushort)Marshal.ReadInt16(format, 2);
        Rate = Marshal.ReadInt32(format, 4);
        _blockAlign = (ushort)Marshal.ReadInt16(format, 12);
        var bits = (ushort)Marshal.ReadInt16(format, 14);
        _bytesPerSample = bits / 8;
        var compatible = tag is 1 or 3;
        _float = tag == 3;
        if (tag == 0xfffe && Marshal.ReadInt16(format, 16) >= 22)
        {
            var subformat = Marshal.PtrToStructure<Guid>(format + 24);
            _float = subformat == FloatSubformat;
            compatible = _float || subformat == PcmSubformat;
        }

        if (!compatible || _channels is < 1 or > 32 || Rate is < 8_000 or > 384_000 ||
            bits is not (16 or 24 or 32) || _float && bits != 32 || _channels * _bytesPerSample > _blockAlign)
        {
            throw new InvalidOperationException("Windows 音频端点返回了不支持的采样格式。");
        }
    }

    public (double Rms, double Peak, bool HasSamples) ReadPower()
    {
        var capture = _capture!;
        double squares = 0, peak = 0;
        long sampleCount = 0;
        for (var packets = 0; packets < 32; packets++)
        {
            capture.GetNextPacketSize(out var size);
            if (size == 0) break;
            capture.GetBuffer(out var pointer, out var frames, out var flags, out _, out _);
            try
            {
                sampleCount += (long)frames * _channels;
                if ((flags & Silent) != 0) continue;
                var length = checked((int)frames * _blockAlign);
                if (_bytes.Length < length) _bytes = new byte[length];
                Marshal.Copy(pointer, _bytes, 0, length);
                for (var offset = 0; offset < length; offset += _blockAlign)
                    for (var channel = 0; channel < _channels; channel++)
                    {
                        var value = ReadSample(offset + channel * _bytesPerSample);
                        squares += (double)value * value;
                        peak = Math.Max(peak, Math.Abs(value));
                    }
            }
            finally
            {
                capture.ReleaseBuffer(frames);
            }
        }
        return (Math.Sqrt(squares / Math.Max(1, sampleCount)), peak, sampleCount > 0);
    }

    public int ReadMonoSamples(Span<float> destination)
    {
        var capture = _capture!;
        var written = 0;
        for (var packets = 0; packets < 32 && written < destination.Length; packets++)
        {
            capture.GetNextPacketSize(out var size);
            if (size == 0) break;
            capture.GetBuffer(out var pointer, out var frames, out var flags, out _, out _);
            try
            {
                if ((flags & Silent) != 0)
                {
                    var silence = Math.Min((int)frames, destination.Length - written);
                    destination.Slice(written, silence).Clear();
                    written += silence;
                    continue;
                }
                var length = checked((int)frames * _blockAlign);
                if (_bytes.Length < length) _bytes = new byte[length];
                Marshal.Copy(pointer, _bytes, 0, length);
                for (var offset = 0; offset < length && written < destination.Length; offset += _blockAlign)
                {
                    float mono = 0;
                    for (var ch = 0; ch < _channels; ch++)
                    {
                        mono += ReadSample(offset + ch * _bytesPerSample);
                    }
                    destination[written++] = mono / Math.Max(1, _channels);
                }
            }
            finally
            {
                capture.ReleaseBuffer(frames);
            }
        }
        return written;
    }

    private float ReadSample(int index)
    {
        if (_float)
        {
            var value = BitConverter.ToSingle(_bytes, index);
            return float.IsFinite(value) ? value : 0;
        }
        return _bytesPerSample switch
        {
            2 => BitConverter.ToInt16(_bytes, index) / 32768f,
            3 => ((_bytes[index] | _bytes[index + 1] << 8 | _bytes[index + 2] << 16) << 8) / 2147483648f,
            _ => BitConverter.ToInt32(_bytes, index) / 2147483648f
        };
    }

    public void Dispose()
    {
        if (_capture is not null)
        {
            Marshal.FinalReleaseComObject(_capture);
            _capture = null;
        }
        if (_client is not null)
        {
            _client.Stop();
            Marshal.FinalReleaseComObject(_client);
            _client = null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public nint pwszVal;
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface DeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, uint mask, out DeviceCollection devices);
        void GetDefaultAudioEndpoint(int flow, int role, out AudioDevice device);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out AudioDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface DeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out AudioDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface AudioDevice
    {
        void Activate(ref Guid interfaceId, uint context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        void OpenPropertyStore(uint access, out PropertyStore properties);
        void GetId(out nint id);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface PropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint prop, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface AudioClient
    {
        void Initialize(int shareMode, uint flags, long duration, long period, nint format, nint session);
        void GetBufferSize(out uint bufferFrames);
        void GetStreamLatency(out long latency);
        void GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, nint format, out nint match);
        void GetMixFormat(out nint format);
        void GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        void Start();
        [PreserveSig] int Stop();
        void Reset();
        void SetEventHandle(nint newHandle);
        void GetService(ref Guid interfaceId, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface AudioCaptureClient
    {
        void GetBuffer(out nint data, out uint frames, out uint flags, out ulong position, out ulong timestamp);
        void ReleaseBuffer(uint frames);
        void GetNextPacketSize(out uint packetFrames);
    }
}
