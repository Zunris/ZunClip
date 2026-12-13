using System.Runtime.InteropServices;
using ZunClip.Core.Config;
using ZunClip.Core.Encoders;
using ZunClip.Core.Games;
using ZunClip.Core.Infrastructure;
using ZunClip.Core.Media;
using ZunClip.Core.Recording;

namespace ZunClip.Core.Audio;

/// <summary>Niveau instantané d'une source, pour les VU-mètres (en dBFS, −90 = silence).</summary>
public readonly record struct AudioLevel(string Id, string Name, float PeakDb, float RmsDb, bool Muted, bool Active, string Status);

/// <summary>
/// Moteur audio multipiste.
///
/// Chaque source configurée (jeu actif, application, périphérique de sortie, micro, « reste du PC ») a :
///  • un ou plusieurs flux de capture WASAPI (un par processus pour une application à plusieurs processus) ;
///  • un tampon circulaire sur la ligne de temps commune (horloge QPC) ;
///  • sa propre piste encodée dans le fichier.
/// Un mixeur cadencé toutes les 10 ms lit toutes les sources avec ~150 ms de retard (pour absorber les
/// paquets en retard), applique gain / muet / push-to-talk, met à jour les VU-mètres, et produit en plus
/// une piste « Mix » (la somme des sources marquées « dans le mix ») en tête de fichier.
///
/// Aucun hook, aucune injection : la capture par application utilise l'API officielle « process loopback »
/// de Windows (10 2004+). Sur un Windows plus ancien, on retombe sur la capture de la sortie par défaut.
/// </summary>
public sealed class AudioEngine : IAudioCapture
{
    private const int Rate = 48000;
    private const int Block = 480;                      // 10 ms
    private const int LatencyFrames = Rate * 150 / 1000; // retard du mixeur

    /// <summary>Instance active (pour les VU-mètres et le raccourci « couper le micro »).</summary>
    public static AudioEngine? Current { get; private set; }

    /// <summary>Fournisseur d'état des touches (push-to-talk), branché par l'application sur le gestionnaire de raccourcis.</summary>
    public static Func<string, bool>? KeyDown { get; set; }

    /// <summary>État global « micro coupé » (raccourci), conservé d'une session à l'autre.</summary>
    public static bool MicMutedByHotkey { get; set; }

    private readonly List<Source> _sources = new();
    private readonly AudioTrackEncoder? _mixEncoder;
    private readonly List<StreamInfo> _streams = new();
    private readonly List<string> _warnings = new();
    private readonly AppConfig _cfg;
    private readonly GameInfo? _game;
    private long _t0;
    private PacketHandler? _sink;
    private Thread? _mixThread;
    private Thread? _watchThread;
    private readonly ManualResetEventSlim _stop = new();
    private IMMDeviceEnumerator? _enumerator;
    private DeviceNotifier? _notifier;
    private readonly object _encodeGate = new();

    public IReadOnlyList<StreamInfo> Streams => _streams;
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>Crée le moteur à partir de la configuration (null si aucune source audio n'est active).</summary>
    public static IAudioCapture? Create(AppConfig cfg, GameInfo? game)
    {
        var enabled = cfg.Audio.Sources.Where(s => s.Enabled).ToList();
        if (enabled.Count == 0) return null;
        try { return new AudioEngine(cfg, game, enabled); }
        catch (Exception ex)
        {
            Log.Error("Impossible de démarrer l'audio : la vidéo sera enregistrée sans son.", ex);
            return null;
        }
    }

    private AudioEngine(AppConfig cfg, GameInfo? game, List<AudioSourceConfig> enabled)
    {
        _cfg = cfg;
        _game = game;
        FF.EnsureLoaded();
        bool perApp = AudioDevices.ProcessLoopbackSupported;
        if (!perApp && enabled.Any(s => s.Kind is AudioSourceKind.Application or AudioSourceKind.ActiveGame or AudioSourceKind.SystemExceptSelf && !s.UsesOutputDevice))
        {
            _warnings.Add("Votre version de Windows ne permet pas de capturer le son application par application : le son du PC entier est enregistré sur une seule piste.");
            enabled = enabled.Where(s => s.Kind is AudioSourceKind.InputDevice or AudioSourceKind.OutputDevice || s.UsesOutputDevice).ToList();
            enabled.Insert(0, new AudioSourceConfig { Id = "pc", Name = "Son du PC", Kind = AudioSourceKind.OutputDevice, DeviceId = "default" });
        }

        bool multi = enabled.Count > 1;
        if (cfg.Audio.MixTrack && multi)
            _mixEncoder = new AudioTrackEncoder(cfg.Audio.Codec, cfg.Audio.BitrateKbps, "Mix", true);
        foreach (var s in enabled)
        {
            string title = s.Name;
            var enc = new AudioTrackEncoder(cfg.Audio.Codec, cfg.Audio.BitrateKbps, title, _mixEncoder == null && _sources.Count == 0);
            _sources.Add(new Source(s, enc));
        }
        if (_mixEncoder != null) _streams.Add(_mixEncoder.StreamInfo);
        _streams.AddRange(_sources.Select(s => s.Encoder.StreamInfo));
    }

    public void Start(long t0Hns, int firstStreamIndex, PacketHandler sink)
    {
        _t0 = t0Hns;
        _sink = sink;
        int idx = firstStreamIndex;
        if (_mixEncoder != null) _mixEncoder.StreamIndex = idx++;
        foreach (var s in _sources) s.Encoder.StreamIndex = idx++;

        long startPos = PositionNow() - LatencyFrames;
        foreach (var s in _sources) s.Ring.Seek(startPos);
        _mixPos = startPos;

        foreach (var s in _sources) StartStreams(s);
        RegisterNotifications();

        _mixThread = new Thread(MixLoop) { IsBackground = true, Name = "Mixeur audio", Priority = ThreadPriority.AboveNormal };
        _mixThread.Start();
        _watchThread = new Thread(WatchLoop) { IsBackground = true, Name = "Surveillance audio" };
        _watchThread.Start();
        Current = this;
        Log.Info($"Audio : {_sources.Count} source(s){(_mixEncoder != null ? " + piste Mix" : "")}, {_cfg.Audio.Codec} {_cfg.Audio.BitrateKbps} kb/s");
    }

    private long PositionNow() => (HnsClock.Now - _t0) * Rate / HnsClock.PerSecond;

    // ───────────────────────────── Sources et flux ─────────────────────────────

    private sealed class Source
    {
        public readonly AudioSourceConfig Cfg;
        public readonly AudioTrackEncoder Encoder;
        public readonly AudioRing Ring = new();
        public readonly List<CaptureStream> Streams = new();
        public MicFilter? Filter;
        public readonly object FilterGate = new();
        public volatile float Gain;
        public volatile bool Muted;
        public float Peak, Rms;          // niveaux du dernier bloc (linéaire)
        public float PeakHold;
        public long PttReleaseAt;        // fin de la temporisation du push-to-talk
        public bool PttOpen;
        public Source(AudioSourceConfig c, AudioTrackEncoder e)
        {
            Cfg = c; Encoder = e;
            Gain = (float)Math.Pow(10, Math.Clamp(c.GainDb, -60, 36) / 20);
            Muted = c.Muted;
        }
        public bool IsMic => Cfg.Kind == AudioSourceKind.InputDevice;
    }

    private void StartStreams(Source s)
    {
        if (s.Cfg.UsesOutputDevice)
        {
            AddStream(s, CaptureKind.DeviceLoopback, s.Cfg.OutputDeviceId, 0, s.Cfg.Name);
            return;
        }
        switch (s.Cfg.Kind)
        {
            case AudioSourceKind.InputDevice:
                s.Filter = MicFilter.Create(s.Cfg);
                AddStream(s, CaptureKind.DeviceInput, s.Cfg.DeviceId, 0, s.Cfg.Name);
                break;
            case AudioSourceKind.OutputDevice:
                AddStream(s, CaptureKind.DeviceLoopback, s.Cfg.DeviceId, 0, s.Cfg.Name);
                break;
            case AudioSourceKind.SystemExceptSelf:
                AddStream(s, CaptureKind.ProcessExclude, "", (uint)Environment.ProcessId, s.Cfg.Name);
                break;
            case AudioSourceKind.ActiveGame:
            case AudioSourceKind.Application:
                RefreshProcesses(s, Native.SnapshotProcesses());
                break;
        }
    }

    private void AddStream(Source s, CaptureKind kind, string device, uint pid, string label)
    {
        CaptureStream.Sink sink = s.IsMic && s.Filter != null
            ? (pos, data) => { lock (s.FilterGate) s.Filter?.Process(pos, data, s.Ring.Write); }
            : s.Ring.Write;
        lock (s.Streams) s.Streams.Add(new CaptureStream(kind, device, pid, _t0, sink, label));
    }

    /// <summary>
    /// Pour une source « application » ou « jeu actif » : un flux par processus racine correspondant
    /// (le mode « arborescence » de Windows inclut déjà les processus enfants, comme ceux de Discord).
    /// </summary>
    private void RefreshProcesses(Source s, List<Native.ProcessEntry> procs)
    {
        HashSet<uint> wanted;
        if (s.Cfg.Kind == AudioSourceKind.ActiveGame)
            wanted = _game != null ? new HashSet<uint> { (uint)_game.ProcessId } : new();
        else
        {
            var names = s.Cfg.ProcessNames.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n : n + ".exe")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var matching = procs.Where(p => names.Contains(p.ExeName)).ToList();
            var ids = matching.Select(p => p.Pid).ToHashSet();
            wanted = matching.Where(p => !ids.Contains(p.ParentPid)).Select(p => p.Pid).ToHashSet();
        }
        lock (s.Streams)
        {
            // Retire les flux terminés ou dont le processus n'est plus voulu
            foreach (var st in s.Streams.ToList())
                if (st.Status == StreamStatus.Ended || !wanted.Contains(st.ProcessId))
                {
                    st.Dispose();
                    s.Streams.Remove(st);
                }
            foreach (var pid in wanted)
                if (!s.Streams.Any(st => st.ProcessId == pid))
                {
                    var name = procs.Where(p => p.Pid == pid).Select(p => p.ExeName).FirstOrDefault() ?? pid.ToString();
                    s.Streams.Add(new CaptureStream(CaptureKind.ProcessInclude, "", pid, _t0, s.Ring.Write, $"{s.Cfg.Name} — {name}"));
                }
        }
    }

    private static bool IsPerProcess(Source s) => s.Cfg.Kind is AudioSourceKind.Application or AudioSourceKind.ActiveGame && !s.Cfg.UsesOutputDevice;

    /// <summary>Toutes les 2 s : applications qui démarrent ou se ferment.</summary>
    private void WatchLoop()
    {
        while (!_stop.Wait(2000))
        {
            try
            {
                if (!_sources.Any(IsPerProcess)) continue;
                var procs = Native.SnapshotProcesses();
                foreach (var s in _sources)
                    if (IsPerProcess(s)) RefreshProcesses(s, procs);
            }
            catch (Exception ex) { Log.Debug($"Surveillance audio : {ex.Message}"); }
        }
    }

    // ───────────────────────────── Branchement / débranchement ─────────────────────────────

    private void RegisterNotifications()
    {
        try
        {
            _enumerator = Wasapi.CreateEnumerator();
            _notifier = new DeviceNotifier();
            _notifier.DefaultChanged += (flow, role) =>
            {
                Log.Info($"Périphérique audio par défaut modifié ({flow}, {role})");
                foreach (var st in AllStreams())
                    if (st.IsDeviceStream && st.UsesDefaultDevice && (st.IsInput == (flow == EDataFlow.Capture)))
                        st.RequestReopen();
            };
            _notifier.DeviceArrived += id =>
            {
                foreach (var st in AllStreams())
                    if (st.IsDeviceStream && (st.DeviceKey == id || st.Status == StreamStatus.Reconnecting)) st.RequestReopen();
            };
            _notifier.DeviceLost += id => Log.Info("Périphérique audio retiré");
            _enumerator.RegisterEndpointNotificationCallback(_notifier);
        }
        catch (Exception ex) { Log.Warn("Notifications audio indisponibles", ex); }
    }

    private List<CaptureStream> AllStreams()
    {
        var all = new List<CaptureStream>();
        foreach (var s in _sources) lock (s.Streams) all.AddRange(s.Streams);
        return all;
    }

    // ───────────────────────────── Mixeur ─────────────────────────────

    private long _mixPos;

    private void MixLoop()
    {
        var mm = Native.EnterMmcss("Audio");
        using var timer = new Native.PreciseTimer();
        var block = new float[Block * 2];
        var mix = new float[Block * 2];
        try
        {
            while (!_stop.IsSet)
            {
                timer.Wait(10 * HnsClock.PerMillisecond);
                long target = PositionNow() - LatencyFrames;
                // Après une longue pause (veille), on saute plutôt que de rattraper des minutes de silence.
                if (target - _mixPos > Rate * 2)
                {
                    Log.Warn($"Mixeur audio en retard de {(target - _mixPos) / (double)Rate:0.0} s : recalage");
                    _mixPos = target - Block;
                    foreach (var s in _sources) s.Ring.Seek(_mixPos);
                }
                while (_mixPos + Block <= target && !_stop.IsSet)
                {
                    MixBlock(block, mix);
                    _mixPos += Block;
                }
            }
        }
        catch (Exception ex) { Log.Error("Le mixeur audio s'est arrêté", ex); }
        finally { if (mm != IntPtr.Zero) Native.AvRevertMmThreadCharacteristics(mm); }
    }

    private void MixBlock(float[] block, float[] mix)
    {
        Array.Clear(mix);
        bool anyInMix = false;
        long now = Environment.TickCount64;
        lock (_encodeGate)
        {
            foreach (var s in _sources)
            {
                s.Ring.ReadAndClear(block, Block);
                float gain = s.Muted ? 0f : s.Gain;
                if (s.IsMic)
                {
                    if (MicMutedByHotkey) gain = 0;
                    if (s.Cfg.PushToTalk)
                    {
                        bool down = KeyDown?.Invoke(s.Cfg.PushToTalkKey) ?? false;
                        if (down) { s.PttOpen = true; s.PttReleaseAt = now + s.Cfg.PushToTalkReleaseMs; }
                        else if (now >= s.PttReleaseAt) s.PttOpen = false;
                        if (!s.PttOpen) gain = 0;
                    }
                }
                float peak = 0, sum = 0;
                for (int i = 0; i < block.Length; i++)
                {
                    float v = block[i] * gain;
                    block[i] = v;
                    float a = Math.Abs(v);
                    if (a > peak) peak = a;
                    sum += v * v;
                }
                s.Peak = peak;
                s.Rms = MathF.Sqrt(sum / block.Length);
                s.PeakHold = Math.Max(peak, s.PeakHold * 0.93f);
                if (s.Cfg.InMix)
                {
                    anyInMix = true;
                    for (int i = 0; i < block.Length; i++) mix[i] += block[i];
                }
                SoftClip(block);
                s.Encoder.Push(_mixPos, block, _sink!);
            }
            if (_mixEncoder != null)
            {
                if (anyInMix) SoftClip(mix);
                _mixEncoder.Push(_mixPos, mix, _sink!);
            }
        }
    }

    /// <summary>Limiteur doux : évite la saturation numérique quand plusieurs sources fortes s'additionnent.</summary>
    private static void SoftClip(float[] b)
    {
        for (int i = 0; i < b.Length; i++)
        {
            float x = b[i];
            if (x > 0.9f) b[i] = 0.9f + 0.1f * MathF.Tanh((x - 0.9f) * 10f);
            else if (x < -0.9f) b[i] = -0.9f - 0.1f * MathF.Tanh((-x - 0.9f) * 10f);
        }
    }

    // ───────────────────────────── Contrôles en direct ─────────────────────────────

    public IReadOnlyList<AudioLevel> GetLevels()
    {
        var list = new List<AudioLevel>(_sources.Count);
        foreach (var s in _sources)
        {
            CaptureStream[] streams;
            lock (s.Streams) streams = s.Streams.ToArray();
            string status = streams.Length == 0
                ? (s.Cfg.Kind == AudioSourceKind.ActiveGame ? "Aucun jeu détecté" : "Application non lancée")
                : streams.FirstOrDefault(x => x.Status == StreamStatus.Reconnecting)?.StatusMessage ?? "";
            bool muted = s.Muted || (s.IsMic && (MicMutedByHotkey || (s.Cfg.PushToTalk && !s.PttOpen)));
            list.Add(new AudioLevel(s.Cfg.Id, s.Cfg.Name, ToDb(s.PeakHold), ToDb(s.Rms), muted,
                streams.Any(x => x.Status == StreamStatus.Running), status));
        }
        return list;
    }

    private static float ToDb(float v) => v <= 0.0000316f ? -90f : 20f * MathF.Log10(v);

    public void SetGain(string id, double db)
    {
        var s = _sources.FirstOrDefault(x => x.Cfg.Id == id);
        if (s != null) s.Gain = (float)Math.Pow(10, Math.Clamp(db, -60, 36) / 20);
    }

    public void SetMuted(string id, bool muted)
    {
        var s = _sources.FirstOrDefault(x => x.Cfg.Id == id);
        if (s != null) s.Muted = muted;
    }

    /// <summary>Bascule « micro coupé » (raccourci clavier). Renvoie le nouvel état.</summary>
    public static bool ToggleMic()
    {
        MicMutedByHotkey = !MicMutedByHotkey;
        Log.Info(MicMutedByHotkey ? "Micro coupé" : "Micro réactivé");
        return MicMutedByHotkey;
    }

    /// <summary>Force la réouverture de tous les périphériques (test de robustesse, changement de périphérique par défaut).</summary>
    public void ReopenAll()
    {
        foreach (var st in AllStreams()) if (st.IsDeviceStream) st.RequestReopen();
    }

    /// <summary>Statistiques de synchronisation (corrections de dérive, recalages) pour le diagnostic.</summary>
    public string Diagnostics()
    {
        var parts = new List<string>();
        foreach (var s in _sources)
        {
            CaptureStream[] streams;
            lock (s.Streams) streams = s.Streams.ToArray();
            foreach (var st in streams)
                parts.Add($"{st.Label}: {st.Status} ({st.DeviceName}, {st.FormatDescription}) corr={st.Placer.Corrections} resync={st.Placer.Resyncs} err={st.Placer.CurrentErrorSamples:0.0}");
            parts.Add($"  tampon « {s.Cfg.Name} » : en retard {s.Ring.DroppedLate}, en avance {s.Ring.DroppedEarly}");
        }
        return string.Join(Environment.NewLine, parts);
    }

    public void Dispose()
    {
        if (_stop.IsSet) return;
        _stop.Set();
        if (Current == this) Current = null;
        try
        {
            if (_enumerator != null && _notifier != null) _enumerator.UnregisterEndpointNotificationCallback(_notifier);
            if (_enumerator != null) Marshal.ReleaseComObject(_enumerator);
        }
        catch { }
        foreach (var st in AllStreams()) st.Dispose();
        _mixThread?.Join(2000);
        _watchThread?.Join(2000);
        lock (_encodeGate)
        {
            try
            {
                if (_sink != null)
                {
                    _mixEncoder?.Flush(_sink);
                    foreach (var s in _sources) s.Encoder.Flush(_sink);
                }
            }
            catch (Exception ex) { Log.Debug($"Vidage des encodeurs audio : {ex.Message}"); }
            _mixEncoder?.Dispose();
            foreach (var s in _sources) { s.Encoder.Dispose(); lock (s.FilterGate) { s.Filter?.Dispose(); s.Filter = null; } }
        }
    }
}
