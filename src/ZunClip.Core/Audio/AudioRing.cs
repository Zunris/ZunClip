namespace ZunClip.Core.Audio;

/// <summary>
/// Tampon circulaire indexé par position ABSOLUE (en échantillons à 48 kHz depuis le début de la session).
/// Chaque source écrit ses échantillons à la position correspondant à leur horodatage réel ; le mixeur lit
/// une fenêtre de 10 ms puis l'efface. Conséquences :
///  • un trou (application silencieuse, périphérique débranché) devient automatiquement du silence ;
///  • les données arrivées en retard sont placées au bon endroit (dans la limite de la latence du mixeur) ;
///  • plusieurs flux peuvent s'additionner dans la même piste (ex. plusieurs processus Discord).
/// </summary>
public sealed class AudioRing
{
    public const int Channels = 2;
    private readonly float[] _data;
    private readonly int _frames;
    private readonly object _gate = new();
    private long _readPos;          // première position pas encore lue par le mixeur

    public AudioRing(int capacityFrames = 48000 * 4)
    {
        _frames = capacityFrames;
        _data = new float[capacityFrames * Channels];
    }

    /// <summary>Indice dans le tableau (modulo toujours positif : les positions peuvent être négatives au démarrage).</summary>
    private int Slot(long pos) { long m = pos % _frames; if (m < 0) m += _frames; return (int)m * Channels; }

    public long ReadPosition { get { lock (_gate) return _readPos; } }

    /// <summary>Statistiques : échantillons arrivés trop tard (déjà lus) et trop en avance (hors tampon).</summary>
    public long DroppedLate { get; private set; }
    public long DroppedEarly { get; private set; }

    /// <summary>Ajoute (additionne) <paramref name="interleaved"/> (stéréo entrelacé) à partir de la position <paramref name="pos"/>.</summary>
    public void Write(long pos, ReadOnlySpan<float> interleaved)
    {
        int frames = interleaved.Length / Channels;
        lock (_gate)
        {
            int start = 0;
            if (pos < _readPos)
            {
                int late = (int)Math.Min(frames, _readPos - pos);
                DroppedLate += late;
                start = late;
            }
            long maxPos = _readPos + _frames;
            for (int i = start; i < frames; i++)
            {
                long p = pos + i;
                if (p >= maxPos) { DroppedEarly += frames - i; break; }
                int idx = Slot(p);
                _data[idx] += interleaved[i * Channels];
                _data[idx + 1] += interleaved[i * Channels + 1];
            }
        }
    }

    /// <summary>Lit (et efface) la fenêtre [ReadPosition, ReadPosition + frames) dans <paramref name="dst"/>.</summary>
    public void ReadAndClear(Span<float> dst, int frames)
    {
        lock (_gate)
        {
            for (int i = 0; i < frames; i++)
            {
                int idx = Slot(_readPos + i);
                dst[i * Channels] = _data[idx];
                dst[i * Channels + 1] = _data[idx + 1];
                _data[idx] = 0;
                _data[idx + 1] = 0;
            }
            _readPos += frames;
        }
    }

    /// <summary>Saute directement à une position (démarrage du mixeur).</summary>
    public void Seek(long pos)
    {
        lock (_gate) { Array.Clear(_data); _readPos = pos; }
    }
}

/// <summary>
/// Place les paquets d'une source audio sur la ligne de temps commune.
/// Les paquets consécutifs sont collés bout à bout (pas de micro-trous), et l'écart entre
/// l'horloge de la carte son et l'horloge maîtresse (QPC) est corrigé en douceur en ajoutant ou
/// retirant un échantillon de temps en temps (imperceptible) : la synchronisation tient sur des heures.
/// </summary>
public sealed class TimelinePlacer
{
    private readonly int _rate;
    private long _next = long.MinValue;
    private double _errEma;
    private readonly int _resyncThreshold;
    private readonly double _correctThreshold;

    /// <summary>Nombre total de corrections appliquées (+ ajout, − retrait) : utile au diagnostic.</summary>
    public long Corrections { get; private set; }
    public long Resyncs { get; private set; }
    public double CurrentErrorSamples => _errEma;

    public TimelinePlacer(int rate = 48000, double resyncMs = 40, double correctMs = 0.5)
    {
        _rate = rate;
        _resyncThreshold = (int)(rate * resyncMs / 1000);
        _correctThreshold = rate * correctMs / 1000;
    }

    public void Reset() { _next = long.MinValue; _errEma = 0; }

    /// <summary>
    /// Calcule la position d'un paquet de <paramref name="frames"/> échantillons horodaté à <paramref name="timeHns"/>
    /// (relatif au début de session). Renvoie la position et la correction à appliquer (+1 : dupliquer un
    /// échantillon, −1 : en retirer un, 0 : rien). <paramref name="discontinuity"/> force un recalage.
    /// </summary>
    public (long Pos, int Adjust) Place(long timeHns, int frames, bool discontinuity)
    {
        long tsPos = (long)Math.Round(timeHns * (double)_rate / 10_000_000);
        if (_next == long.MinValue || discontinuity || Math.Abs(tsPos - _next) > _resyncThreshold)
        {
            if (_next != long.MinValue) Resyncs++;
            _errEma = 0;
            _next = tsPos + frames;
            return (tsPos, 0);
        }
        long pos = _next;
        double err = tsPos - pos;              // > 0 : notre position est en retard sur le temps réel
        _errEma = _errEma * 0.9 + err * 0.1;
        int adjust = 0;
        if (Math.Abs(_errEma) > _correctThreshold)
        {
            // Correction proportionnelle à l'écart, limitée à 2 % du paquet : inaudible (≈ 0,3 demi-ton au pire,
            // et seulement le temps de rattraper), mais assez rapide pour les sources qui perdent des échantillons.
            int max = Math.Max(1, frames / 50);
            adjust = (int)Math.Clamp(Math.Round(_errEma / 4), -max, max);
            if (adjust == 0) adjust = Math.Sign(_errEma);
            if (frames + adjust < 1) adjust = 0;
            _errEma -= adjust;
            Corrections += adjust;
        }
        _next = pos + frames + adjust;
        return (pos, adjust);
    }

    /// <summary>
    /// Étire ou compresse un bloc stéréo entrelacé de <paramref name="adjust"/> échantillons par interpolation
    /// linéaire. <paramref name="buffer"/> doit avoir la place de frames + adjust échantillons.
    /// Renvoie le nouveau nombre d'échantillons.
    /// </summary>
    public static int ApplyAdjust(Span<float> buffer, int frames, int adjust)
    {
        const int C = AudioRing.Channels;
        if (adjust == 0 || frames < 2) return frames;
        int outFrames = frames + adjust;
        if (outFrames < 1) return frames;
        float[] src = System.Buffers.ArrayPool<float>.Shared.Rent(frames * C);
        try
        {
            buffer[..(frames * C)].CopyTo(src);
            double step = outFrames > 1 ? (frames - 1) / (double)(outFrames - 1) : 0;
            for (int i = 0; i < outFrames; i++)
            {
                double x = i * step;
                int i0 = (int)x;
                int i1 = Math.Min(i0 + 1, frames - 1);
                float f = (float)(x - i0);
                for (int c = 0; c < C; c++)
                    buffer[i * C + c] = src[i0 * C + c] * (1 - f) + src[i1 * C + c] * f;
            }
        }
        finally { System.Buffers.ArrayPool<float>.Shared.Return(src); }
        return outFrames;
    }
}
