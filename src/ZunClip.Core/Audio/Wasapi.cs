using System.Runtime.InteropServices;
using ZunClip.Core.Infrastructure;

namespace ZunClip.Core.Audio;

// Déclarations COM de WASAPI (Windows Audio Session API) et de MMDevice.
// Les méthodes renvoient des HRESULT ([PreserveSig]) pour gérer proprement les périphériques débranchés.

public enum EDataFlow { Render = 0, Capture = 1, All = 2 }
public enum ERole { Console = 0, Multimedia = 1, Communications = 2 }

[StructLayout(LayoutKind.Sequential)]
public struct PROPERTYKEY { public Guid fmtid; public uint pid; }

[StructLayout(LayoutKind.Explicit, Size = 24)]
public struct PROPVARIANT
{
    [FieldOffset(0)] public ushort vt;
    [FieldOffset(8)] public IntPtr pointer;
    [FieldOffset(8)] public uint blobSize;
    [FieldOffset(16)] public IntPtr blobData;
}

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(EDataFlow flow, uint stateMask, out IMMDeviceCollection devices);
    [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow flow, ERole role, out IMMDevice device);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
    [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int Item(uint index, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetState(out uint state);
}

[ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPropertyStore
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
    [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
}

[ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMMNotificationClient
{
    void OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, uint newState);
    void OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
    void OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
    void OnDefaultDeviceChanged(EDataFlow flow, ERole role, [MarshalAs(UnmanagedType.LPWStr)] string? defaultDeviceId);
    void OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, PROPERTYKEY key);
}

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioClient
{
    [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
    [PreserveSig] int GetBufferSize(out uint frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint padding);
    [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
    [PreserveSig] int GetMixFormat(out IntPtr format);
    [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minPeriod);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(IntPtr handle);
    [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
}

[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioCaptureClient
{
    [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
    [PreserveSig] int ReleaseBuffer(uint frames);
    [PreserveSig] int GetNextPacketSize(out uint frames);
}

[ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IActivateAudioInterfaceAsyncOperation
{
    [PreserveSig] int GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
}

[ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IActivateAudioInterfaceCompletionHandler
{
    void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
}

[ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAgileObject { }

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioEndpointVolume
{
    [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
    [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
    [PreserveSig] int GetChannelCount(out uint count);
    [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid ctx);
    [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
    [PreserveSig] int GetMasterVolumeLevel(out float db);
    [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
}

/// <summary>Constantes et petites aides WASAPI.</summary>
public static class Wasapi
{
    public static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    public static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    public static readonly Guid IID_IAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    public static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00aa00389b71");
    public static readonly Guid KSDATAFORMAT_SUBTYPE_PCM = new("00000001-0000-0010-8000-00aa00389b71");
    public static PROPERTYKEY PKEY_Device_FriendlyName = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
    public static PROPERTYKEY PKEY_Device_DeviceDesc = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 2 };

    public const uint DEVICE_STATE_ACTIVE = 1;
    public const uint CLSCTX_ALL = 23;
    public const int AUDCLNT_SHAREMODE_SHARED = 0;
    public const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    public const uint AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;
    public const uint AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM = 0x80000000;
    public const uint AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY = 0x08000000;
    public const uint AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY = 1;
    public const uint AUDCLNT_BUFFERFLAGS_SILENT = 2;
    public const uint AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR = 4;
    public const int AUDCLNT_E_DEVICE_INVALIDATED = unchecked((int)0x88890004);
    public const int AUDCLNT_E_SERVICE_NOT_RUNNING = unchecked((int)0x88890010);
    public const int AUDCLNT_E_RESOURCES_INVALIDATED = unchecked((int)0x88890026);

    public const string VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK = "VAD\\Process_Loopback";

    [DllImport("ole32.dll")] public static extern int PropVariantClear(ref PROPVARIANT pv);
    [DllImport("ole32.dll")] public static extern void CoTaskMemFree(IntPtr p);

    [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = true)]
    public static extern int ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath, ref Guid riid, IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler, out IActivateAudioInterfaceAsyncOperation operation);

    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr CreateEventW(IntPtr attrs, bool manualReset, bool initial, string? name);

    public static IMMDeviceEnumerator CreateEnumerator()
    {
        var type = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator, true)!;
        return (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
    }

    public static string GetFriendlyName(IMMDevice dev)
    {
        if (dev.OpenPropertyStore(0, out var store) != 0) return "?";
        try
        {
            var key = PKEY_Device_FriendlyName;
            if (store.GetValue(ref key, out var pv) != 0) return "?";
            try { return pv.vt == 31 ? Marshal.PtrToStringUni(pv.pointer) ?? "?" : "?"; }
            finally { PropVariantClear(ref pv); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    /// <summary>Format « 48 kHz, stéréo, flottant 32 bits » : le format interne de tout le moteur audio.</summary>
    public static IntPtr AllocFloatStereo48k()
    {
        IntPtr p = Marshal.AllocHGlobal(40);
        WriteFormat(p, 48000, 2, 32, true, 3);
        return p;
    }

    public static void WriteFormat(IntPtr p, int rate, int channels, int bits, bool isFloat, uint channelMask)
    {
        Marshal.WriteInt16(p, 0, unchecked((short)0xFFFE));            // WAVE_FORMAT_EXTENSIBLE
        Marshal.WriteInt16(p, 2, (short)channels);
        Marshal.WriteInt32(p, 4, rate);
        Marshal.WriteInt32(p, 8, rate * channels * bits / 8);
        Marshal.WriteInt16(p, 12, (short)(channels * bits / 8));
        Marshal.WriteInt16(p, 14, (short)bits);
        Marshal.WriteInt16(p, 16, 22);
        Marshal.WriteInt16(p, 18, (short)bits);
        Marshal.WriteInt32(p, 20, (int)channelMask);
        var g = (isFloat ? KSDATAFORMAT_SUBTYPE_IEEE_FLOAT : KSDATAFORMAT_SUBTYPE_PCM).ToByteArray();
        Marshal.Copy(g, 0, p + 24, 16);
    }

    /// <summary>Description lisible d'un format WAVEFORMATEX(TENSIBLE).</summary>
    public readonly record struct WaveFormat(int Rate, int Channels, int Bits, bool IsFloat, uint ChannelMask)
    {
        public override string ToString() => $"{Rate / 1000.0:0.#} kHz, {Channels} canaux, {Bits} bits{(IsFloat ? " float" : "")}";
    }

    public static WaveFormat ReadFormat(IntPtr p)
    {
        ushort tag = (ushort)Marshal.ReadInt16(p, 0);
        int ch = Marshal.ReadInt16(p, 2);
        int rate = Marshal.ReadInt32(p, 4);
        int bits = Marshal.ReadInt16(p, 14);
        bool isFloat = tag == 3;
        uint mask = 0;
        if (tag == 0xFFFE)
        {
            mask = (uint)Marshal.ReadInt32(p, 20);
            var g = new byte[16];
            Marshal.Copy(p + 24, g, 0, 16);
            isFloat = new Guid(g) == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
        }
        return new WaveFormat(rate, ch, bits, isFloat, mask);
    }
}

/// <summary>Gestionnaire de fin d'activation asynchrone (process loopback). Doit être « agile » pour COM.</summary>
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class ActivationHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
{
    private readonly TaskCompletionSource<IAudioClient> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<IAudioClient> Task => _tcs.Task;

    public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
    {
        try
        {
            int hr = operation.GetActivateResult(out int activateHr, out object iface);
            if (hr < 0) { _tcs.TrySetException(Marshal.GetExceptionForHR(hr)!); return; }
            if (activateHr < 0) { _tcs.TrySetException(Marshal.GetExceptionForHR(activateHr)!); return; }
            _tcs.TrySetResult((IAudioClient)iface);
        }
        catch (Exception ex) { _tcs.TrySetException(ex); }
    }
}

/// <summary>Reçoit les notifications de branchement/débranchement et de changement de périphérique par défaut.</summary>
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class DeviceNotifier : IMMNotificationClient
{
    public event Action<string>? DeviceLost;
    public event Action<string>? DeviceArrived;
    public event Action<EDataFlow, ERole>? DefaultChanged;

    public void OnDeviceStateChanged(string deviceId, uint newState)
    {
        if (newState == Wasapi.DEVICE_STATE_ACTIVE) DeviceArrived?.Invoke(deviceId); else DeviceLost?.Invoke(deviceId);
    }
    public void OnDeviceAdded(string deviceId) => DeviceArrived?.Invoke(deviceId);
    public void OnDeviceRemoved(string deviceId) => DeviceLost?.Invoke(deviceId);
    public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? id) => DefaultChanged?.Invoke(flow, role);
    public void OnPropertyValueChanged(string deviceId, PROPERTYKEY key) { }
}

/// <summary>Périphérique audio listé dans l'interface.</summary>
public sealed record AudioDeviceInfo(string Id, string Name, bool IsInput, bool IsDefault, bool IsDefaultCommunications, string Format, float VolumeDb = 0);

public static class AudioDevices
{
    /// <summary>Liste les périphériques actifs (sorties ou entrées).</summary>
    public static List<AudioDeviceInfo> List(bool inputs)
    {
        var result = new List<AudioDeviceInfo>();
        IMMDeviceEnumerator? en = null;
        try
        {
            en = Wasapi.CreateEnumerator();
            var flow = inputs ? EDataFlow.Capture : EDataFlow.Render;
            string? defId = null, commId = null;
            if (en.GetDefaultAudioEndpoint(flow, ERole.Console, out var def) == 0) { def.GetId(out defId); Marshal.ReleaseComObject(def); }
            if (en.GetDefaultAudioEndpoint(flow, ERole.Communications, out var com) == 0) { com.GetId(out commId); Marshal.ReleaseComObject(com); }
            if (en.EnumAudioEndpoints(flow, Wasapi.DEVICE_STATE_ACTIVE, out var col) != 0) return result;
            col.GetCount(out uint n);
            for (uint i = 0; i < n; i++)
            {
                if (col.Item(i, out var dev) != 0) continue;
                try
                {
                    dev.GetId(out string id);
                    string fmt = "";
                    var iid = Wasapi.IID_IAudioClient;
                    if (dev.Activate(ref iid, Wasapi.CLSCTX_ALL, IntPtr.Zero, out object o) == 0)
                    {
                        var client = (IAudioClient)o;
                        if (client.GetMixFormat(out IntPtr mf) == 0) { fmt = Wasapi.ReadFormat(mf).ToString(); Wasapi.CoTaskMemFree(mf); }
                        Marshal.ReleaseComObject(client);
                    }
                    float volDb = 0;
                    var evIid = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
                    if (dev.Activate(ref evIid, Wasapi.CLSCTX_ALL, IntPtr.Zero, out object ev) == 0)
                    {
                        if (((IAudioEndpointVolume)ev).GetMasterVolumeLevel(out float d) == 0) volDb = d;
                        Marshal.ReleaseComObject(ev);
                    }
                    result.Add(new AudioDeviceInfo(id, Wasapi.GetFriendlyName(dev), inputs, id == defId, id == commId, fmt, volDb));
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
            Marshal.ReleaseComObject(col);
        }
        catch (Exception ex) { Log.Warn("Liste des périphériques audio", ex); }
        finally { if (en != null) Marshal.ReleaseComObject(en); }
        return result;
    }

    /// <summary>Le « process loopback » (capture par application) existe depuis Windows 10 2004 (build 19041).</summary>
    public static bool ProcessLoopbackSupported => Environment.OSVersion.Version.Build >= 19041;
}
