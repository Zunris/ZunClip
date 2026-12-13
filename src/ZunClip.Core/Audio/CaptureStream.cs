using System.Runtime.InteropServices;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;
using FFmpeg.AutoGen;

namespace ZunClip.Core.Audio;

public enum CaptureKind { DeviceLoopback, DeviceInput, ProcessInclude, ProcessExclude }
public enum StreamStatus { Starting, Running, Reconnecting, Ended, Failed }

/// <summary>
/// Un flux de capture WASAPI sur son propre thread (priorité MMCSS « Pro Audio »).
/// Produit toujours du 48 kHz stéréo flottant, horodaté sur l'horloge maîtresse.
/// Se reconnecte tout seul si le périphérique est débranché, change de format ou de rôle « par défaut ».
/// </summary>
public sealed unsafe class CaptureStream : IDisposable
{
    public delegate void Sink(long position, ReadOnlySpan<float> stereo);

    private readonly CaptureKind _kind;
    private readonly string _device;      // id WASAPI, « default » ou « communications »
    private readonly uint _pid;
    private readonly long _t0;
    private readonly Sink _sink;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stop = new();
    private volatile bool _reopenRequested;
    private readonly TimelinePlacer _placer = new();

    public string Label { get; }
    public uint ProcessId => _pid;
    public StreamStatus Status { get; private set; } = StreamStatus.Starting;
    public string StatusMessage { get; private set; } = "";
    public string FormatDescription { get; private set; } = "";
    public string DeviceName { get; private set; } = "";
    public TimelinePlacer Placer => _placer;

    public CaptureStream(CaptureKind kind, string device, uint pid, long t0Hns, Sink sink, string label)
    {
        _kind = kind; _device = device; _pid = pid; _t0 = t0Hns; _sink = sink; Label = label;
        _thread = new Thread(Run) { IsBackground = true, Name = "Audio " + label, Priority = ThreadPriority.Highest };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>Demande une réouverture (changement du périphérique par défaut, rebranchement).</summary>
    public void RequestReopen() => _reopenRequested = true;
    public bool UsesDefaultDevice => _device is "default" or "communications" or "";
    public bool IsInput => _kind == CaptureKind.DeviceInput;
    public bool IsDeviceStream => _kind is CaptureKind.DeviceInput or CaptureKind.DeviceLoopback;
    public string DeviceKey => _device;

    private void Run()
    {
        var mm = Native.EnterMmcss("Pro Audio");
        int attempt = 0;
        try
        {
            while (!_stop.IsSet)
            {
                try
                {
                    CaptureOnce();
                    attempt = 0;
                    if (Status == StreamStatus.Ended) return;
                }
                catch (Exception ex)
                {
                    attempt++;
                    bool deviceGone = ex is COMException ce && (ce.HResult == Wasapi.AUDCLNT_E_DEVICE_INVALIDATED || ce.HResult == unchecked((int)0x80070490));
                    SetStatus(StreamStatus.Reconnecting, deviceGone ? "Périphérique débranché ou désactivé — en attente de reconnexion" : $"Erreur audio ({ex.Message}) — nouvel essai");
                    if (attempt == 1 || attempt % 30 == 0) Log.Warn($"Audio « {Label} » : {StatusMessage}", attempt == 1 ? ex : null);
                }
                _placer.Reset();
                if (_stop.Wait(Math.Min(2000, 250 * attempt))) return;
            }
        }
        finally
        {
            if (mm != IntPtr.Zero) Native.AvRevertMmThreadCharacteristics(mm);
        }
    }

    private void SetStatus(StreamStatus s, string msg)
    {
        Status = s;
        StatusMessage = msg;
    }

    private IAudioClient Open(out IntPtr format, out bool ourFormat)
    {
        ourFormat = true;
        if (_kind is CaptureKind.ProcessInclude or CaptureKind.ProcessExclude)
        {
            var client = ActivateProcessLoopback(_pid, _kind == CaptureKind.ProcessInclude);
            format = Wasapi.AllocFloatStereo48k();
            uint flags = Wasapi.AUDCLNT_STREAMFLAGS_LOOPBACK | Wasapi.AUDCLNT_STREAMFLAGS_EVENTCALLBACK | Wasapi.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM;
            int hr = client.Initialize(Wasapi.AUDCLNT_SHAREMODE_SHARED, flags, 2_000_000, 0, format, IntPtr.Zero);
            if (hr < 0) { Marshal.FreeHGlobal(format); Marshal.ReleaseComObject(client); Marshal.ThrowExceptionForHR(hr); }
            DeviceName = _kind == CaptureKind.ProcessInclude ? $"application (PID {_pid})" : "tout le PC sauf ZunClip";
            FormatDescription = "48 kHz, stéréo";
            return client;
        }

        var en = Wasapi.CreateEnumerator();
        try
        {
            var flow = _kind == CaptureKind.DeviceInput ? EDataFlow.Capture : EDataFlow.Render;
            IMMDevice dev;
            int hr = _device switch
            {
                "default" or "" => en.GetDefaultAudioEndpoint(flow, ERole.Console, out dev),
                "communications" => en.GetDefaultAudioEndpoint(flow, ERole.Communications, out dev),
                _ => en.GetDevice(_device, out dev),
            };
            if (hr < 0) throw new COMException(_kind == CaptureKind.DeviceInput ? "Micro introuvable" : "Sortie audio introuvable", Wasapi.AUDCLNT_E_DEVICE_INVALIDATED);
            try
            {
                dev.GetState(out uint state);
                if (state != Wasapi.DEVICE_STATE_ACTIVE) throw new COMException("Périphérique inactif", Wasapi.AUDCLNT_E_DEVICE_INVALIDATED);
                DeviceName = Wasapi.GetFriendlyName(dev);
                var iid = Wasapi.IID_IAudioClient;
                Marshal.ThrowExceptionForHR(dev.Activate(ref iid, Wasapi.CLSCTX_ALL, IntPtr.Zero, out object o));
                var client = (IAudioClient)o;
                uint baseFlags = Wasapi.AUDCLNT_STREAMFLAGS_EVENTCALLBACK | (_kind == CaptureKind.DeviceLoopback ? Wasapi.AUDCLNT_STREAMFLAGS_LOOPBACK : 0);
                // 1er essai : Windows convertit directement en 48 kHz stéréo flottant (rééchantillonnage + downmix 5.1/7.1).
                format = Wasapi.AllocFloatStereo48k();
                hr = client.Initialize(Wasapi.AUDCLNT_SHAREMODE_SHARED,
                    baseFlags | Wasapi.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | Wasapi.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY, 2_000_000, 0, format, IntPtr.Zero);
                if (client.GetMixFormat(out IntPtr mix) == 0)
                {
                    FormatDescription = Wasapi.ReadFormat(mix).ToString();
                    if (hr < 0)
                    {
                        // 2e essai : format natif du périphérique, conversion faite par nous (FFmpeg swresample).
                        Marshal.FreeHGlobal(format);
                        Marshal.ReleaseComObject(client);
                        Marshal.ThrowExceptionForHR(dev.Activate(ref iid, Wasapi.CLSCTX_ALL, IntPtr.Zero, out o));
                        client = (IAudioClient)o;
                        int size = 18 + Marshal.ReadInt16(mix, 16);
                        format = Marshal.AllocHGlobal(Math.Max(size, 40));
                        System.Buffer.MemoryCopy((void*)mix, (void*)format, size, size);
                        ourFormat = false;
                        hr = client.Initialize(Wasapi.AUDCLNT_SHAREMODE_SHARED, baseFlags, 2_000_000, 0, format, IntPtr.Zero);
                    }
                    Wasapi.CoTaskMemFree(mix);
                }
                if (hr < 0) { Marshal.FreeHGlobal(format); Marshal.ReleaseComObject(client); Marshal.ThrowExceptionForHR(hr); }
                return client;
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        finally { Marshal.ReleaseComObject(en); }
    }

    /// <summary>Active un client audio « process loopback » (Windows 10 2004+) pour un processus et ses enfants.</summary>
    private static IAudioClient ActivateProcessLoopback(uint pid, bool include)
    {
        // AUDIOCLIENT_ACTIVATION_PARAMS { ActivationType = PROCESS_LOOPBACK (1), TargetProcessId, ProcessLoopbackMode }
        IntPtr parms = Marshal.AllocHGlobal(12);
        IntPtr pv = Marshal.AllocHGlobal(Marshal.SizeOf<PROPVARIANT>());
        try
        {
            Marshal.WriteInt32(parms, 0, 1);
            Marshal.WriteInt32(parms, 4, (int)pid);
            Marshal.WriteInt32(parms, 8, include ? 0 : 1);
            var prop = new PROPVARIANT { vt = 65 /* VT_BLOB */, blobSize = 12, blobData = parms };
            Marshal.StructureToPtr(prop, pv, false);
            var handler = new ActivationHandler();
            var iid = Wasapi.IID_IAudioClient;
            int hr = Wasapi.ActivateAudioInterfaceAsync(Wasapi.VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, ref iid, pv, handler, out var op);
            Marshal.ThrowExceptionForHR(hr);
            if (!handler.Task.Wait(5000)) throw new TimeoutException("Activation de la capture par application trop longue");
            GC.KeepAlive(op);
            return handler.Task.Result;
        }
        finally
        {
            Marshal.FreeHGlobal(pv);
            Marshal.FreeHGlobal(parms);
        }
    }

    private void CaptureOnce()
    {
        IAudioClient client = Open(out IntPtr format, out bool ourFormat);
        IAudioCaptureClient? cap = null;
        IntPtr evt = IntPtr.Zero;
        SwrContext* swr = null;
        var wf = Wasapi.ReadFormat(format);
        try
        {
            evt = Wasapi.CreateEventW(IntPtr.Zero, false, false, null);
            Marshal.ThrowExceptionForHR(client.SetEventHandle(evt));
            var iid = Wasapi.IID_IAudioCaptureClient;
            Marshal.ThrowExceptionForHR(client.GetService(ref iid, out object svc));
            cap = (IAudioCaptureClient)svc;
            if (!ourFormat) swr = CreateResampler(wf);
            Marshal.ThrowExceptionForHR(client.Start());
            SetStatus(StreamStatus.Running, "");
            Log.Info($"Audio « {Label} » : capture de {DeviceName} ({FormatDescription}{(ourFormat ? "" : ", conversion logicielle")})");

            var work = new float[48000 * 2 * 2]; // place pour la correction de dérive (jusqu'à +2 %)
            int bytesPerFrame = wf.Channels * wf.Bits / 8;
            long lastData = Environment.TickCount64;
            while (!_stop.IsSet)
            {
                if (_reopenRequested) { _reopenRequested = false; Log.Info($"Audio « {Label} » : réouverture demandée"); return; }
                Native.WaitForSingleObject(evt, 100);
                while (true)
                {
                    int hr = cap.GetNextPacketSize(out uint next);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                    if (next == 0) break;
                    hr = cap.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out ulong qpc);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                    try
                    {
                        if (frames == 0) continue;
                        lastData = Environment.TickCount64;
                        // Horodatage : position QPC fournie par Windows (en 100 ns) ; sinon estimation à l'arrivée.
                        long when = qpc != 0 && (flags & Wasapi.AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR) == 0
                            ? (long)qpc : HnsClock.Now - frames * HnsClock.PerSecond / wf.Rate;
                        bool silent = (flags & Wasapi.AUDCLNT_BUFFERFLAGS_SILENT) != 0;
                        bool disc = (flags & Wasapi.AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY) != 0;
                        int outFrames;
                        if (ourFormat)
                        {
                            outFrames = (int)Math.Min(frames, 48000);
                            if (silent) Array.Clear(work, 0, outFrames * 2);
                            else new ReadOnlySpan<float>((void*)data, outFrames * 2).CopyTo(work);
                        }
                        else outFrames = Convert(swr, data, (int)frames, silent, bytesPerFrame, work);
                        var (pos, adj) = _placer.Place(when - _t0, outFrames, disc);
                        outFrames = TimelinePlacer.ApplyAdjust(work, outFrames, adj);
                        if (pos + outFrames > 0) _sink(pos, work.AsSpan(0, outFrames * 2));
                    }
                    finally { cap.ReleaseBuffer(frames); }
                }
                // Un flux d'application dont le processus est terminé : on s'arrête (le moteur recrée si besoin).
                if (_kind == CaptureKind.ProcessInclude && Environment.TickCount64 - lastData > 3000 && !ProcessAlive(_pid))
                {
                    SetStatus(StreamStatus.Ended, "Application fermée");
                    return;
                }
            }
        }
        finally
        {
            try { client.Stop(); } catch { }
            if (swr != null) { var s = swr; ffmpeg.swr_free(&s); }
            if (cap != null) Marshal.ReleaseComObject(cap);
            Marshal.ReleaseComObject(client);
            if (evt != IntPtr.Zero) Native.CloseHandle(evt);
            Marshal.FreeHGlobal(format);
        }
    }

    private static bool ProcessAlive(uint pid)
    {
        var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return false;
        try { return GetExitCodeProcess(h, out uint code) && code == 259; }
        finally { Native.CloseHandle(h); }
    }

    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr h, out uint code);

    // ── Conversion logicielle (format natif du périphérique → 48 kHz stéréo flottant) ──

    private static SwrContext* CreateResampler(Wasapi.WaveFormat wf)
    {
        FF.EnsureLoaded();
        AVChannelLayout outLayout, inLayout;
        ffmpeg.av_channel_layout_default(&outLayout, 2);
        if (wf.ChannelMask != 0) ffmpeg.av_channel_layout_from_mask(&inLayout, wf.ChannelMask);
        else ffmpeg.av_channel_layout_default(&inLayout, wf.Channels);
        var inFmt = wf.IsFloat ? AVSampleFormat.AV_SAMPLE_FMT_FLT : wf.Bits switch
        {
            16 => AVSampleFormat.AV_SAMPLE_FMT_S16,
            32 => AVSampleFormat.AV_SAMPLE_FMT_S32,
            _ => AVSampleFormat.AV_SAMPLE_FMT_S32,
        };
        SwrContext* swr = null;
        FF.Check(ffmpeg.swr_alloc_set_opts2(&swr, &outLayout, AVSampleFormat.AV_SAMPLE_FMT_FLT, 48000, &inLayout, inFmt, wf.Rate, 0, null), "swr_alloc_set_opts2");
        FF.Check(ffmpeg.swr_init(swr), "swr_init");
        return swr;
    }

    private static int Convert(SwrContext* swr, IntPtr data, int frames, bool silent, int bytesPerFrame, float[] dst)
    {
        byte[]? zero = silent ? new byte[frames * bytesPerFrame] : null;
        fixed (float* o = dst)
        fixed (byte* z = zero)
        {
            byte* inPtr = silent ? z : (byte*)data;
            byte* outPtr = (byte*)o;
            int n = ffmpeg.swr_convert(swr, &outPtr, 48000, &inPtr, frames);
            return Math.Max(0, n);
        }
    }

    public void Dispose()
    {
        _stop.Set();
        _thread.Join(3000);
    }
}
