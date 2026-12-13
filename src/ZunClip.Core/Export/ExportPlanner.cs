using System.Globalization;
using System.Text;

namespace ZunClip.Core.Export;

/// <summary>Ce qu'il faut exporter, et comment.</summary>
public sealed class ExportRequest
{
    public required EditProject Project { get; init; }
    public required ExportPreset Preset { get; init; }
    public required string OutputPath { get; init; }
    /// <summary>Taille et cadence de la source principale (les autres sources sont mises à cette taille).</summary>
    public int SourceWidth { get; init; } = 1920;
    public int SourceHeight { get; init; } = 1080;
    public double SourceFps { get; init; } = 60;
    /// <summary>Nombre de pistes audio de chaque source (par défaut : le nombre de pistes du projet).</summary>
    public Func<string, int>? TrackCountOf { get; init; }
    /// <summary>Encodeur à utiliser pour un codec (« h264 » → « h264_nvenc »), selon le matériel détecté.</summary>
    public Func<string, bool, string>? EncoderFor { get; init; }
    /// <summary>Dossier de travail (fichiers texte, police, sous-titres) : ffmpeg y est lancé, ce qui évite d'échapper les chemins.</summary>
    public string WorkDir { get; init; } = Path.GetTempPath();
    /// <summary>Nom (relatif à WorkDir) de la police TTF pour les textes.</summary>
    public string FontFile { get; init; } = "police.ttf";
    /// <summary>Nom (relatif à WorkDir) du fichier de sous-titres ASS, s'il y en a.</summary>
    public string? AssFile { get; init; }
    /// <summary>Contenu ASS des sous-titres (écrit dans WorkDir par la file d'export).</summary>
    public string? AssContent { get; init; }
    /// <summary>Facteur appliqué au débit lors d'un nouvel essai (taille cible dépassée).</summary>
    public double BitrateFactor { get; init; } = 1.0;
}

/// <summary>Commande ffmpeg prête à lancer.</summary>
public sealed class ExportPlan
{
    public List<string> Args { get; } = new();
    public double Duration { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int Fps { get; set; }
    public int VideoKbps { get; set; }
    public int AudioKbps { get; set; }
    public string? Warning { get; set; }
    public string Encoder { get; set; } = "";
    /// <summary>Fichiers produits (plusieurs pour « pistes séparées »).</summary>
    public List<string> Outputs { get; } = new();
    /// <summary>Fichiers texte à écrire dans WorkDir avant de lancer ffmpeg (nom → contenu).</summary>
    public Dictionary<string, string> TextFiles { get; } = new();
    public double EstimatedBytes { get; set; }
}

/// <summary>
/// Transforme un projet de montage + un préréglage en une seule commande ffmpeg (graphe de filtres).
/// Chaque segment est une entrée séparée avec recherche précise (« -ss » avant « -i ») : pas de mise en mémoire
/// de la vidéo, découpe à l'image près. Toutes les étapes sont des filtres standard de FFmpeg (LGPL).
/// </summary>
public static class ExportPlanner
{
    private static string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    public static bool IsAudioOnly(ExportPreset p) => p.Container is "mp3" or "wav" or "m4a" or "flac" or "ogg" or "opus" || p.Codec is "mp3" or "wav" or "flac" or "aac" or "opus";
    public static bool IsAnimatedImage(ExportPreset p) => p.Container is "gif" or "webp";

    /// <summary>Découpe les rampes de vitesse en petits segments à vitesse constante (8 paliers).</summary>
    public static List<(Segment Seg, double Speed)> Expand(EditProject project)
    {
        var list = new List<(Segment, double)>();
        foreach (var s in project.Segments)
        {
            if (s.SourceDuration <= 0.001) continue;
            if (s.SpeedEnd == null || Math.Abs(s.SpeedEnd.Value - s.Speed) < 0.01) { list.Add((s, Segment.Clamp(s.Speed))); continue; }
            const int steps = 8;
            for (int i = 0; i < steps; i++)
            {
                double a = s.In + s.SourceDuration * i / steps, b = s.In + s.SourceDuration * (i + 1) / steps;
                double v = Segment.Clamp(s.Speed + (s.SpeedEnd.Value - s.Speed) * (i + 0.5) / steps);
                list.Add((new Segment { Source = s.Source, MediaId = s.MediaId, In = a, Out = b, Speed = v }, v));
            }
        }
        return list;
    }

    public static ExportPlan Build(ExportRequest req)
    {
        var p = req.Preset;
        var proj = req.Project;
        var plan = new ExportPlan();
        var parts = Expand(proj);
        if (parts.Count == 0) throw new InvalidOperationException("Le montage est vide.");
        double duration = parts.Sum(x => x.Seg.SourceDuration / x.Speed);
        plan.Duration = duration;
        bool audioOnly = IsAudioOnly(p);
        bool anim = IsAnimatedImage(p);

        int srcW = Even(req.SourceWidth), srcH = Even(req.SourceHeight);
        int fpsSrc = (int)Math.Round(req.SourceFps <= 0 ? 60 : req.SourceFps);
        int fps = p.Fps > 0 ? Math.Min(p.Fps, Math.Max(fpsSrc, 1)) : fpsSrc;
        if (anim) fps = p.Fps > 0 ? p.Fps : 15;

        // Pistes audio réellement utilisées
        var tracks = proj.Tracks.Where(t => t.Enabled && t.Volume > 0.0001).ToList();
        if (p.AudioTracks == "none" || anim) tracks.Clear();

        // ── Dimensions de sortie et débits ──
        int outW, outH;
        (outW, outH) = OutputSize(p, srcW, srcH);
        int videoKbps = p.BitrateKbps, audioKbps = p.AudioBitrateKbps;
        if (p.TargetSizeMb > 0 && !audioOnly && !anim)
        {
            int nTracks = tracks.Count == 0 ? 0 : (p.AudioTracks == "all" ? tracks.Count : 1);
            var sp = SizeTarget.Compute(duration, p.TargetSizeMb, outW, outH, fps, p.Codec, Math.Min(p.AudioBitrateKbps, 128), nTracks);
            (outW, outH, fps, videoKbps, audioKbps) = (sp.Width, sp.Height, sp.Fps, sp.VideoKbps, sp.AudioKbps);
            // Taille généreuse pour un clip court : inutile de dépasser ~60 Mb/s en 1080p60 (le fichier sera
            // simplement plus petit que la limite, à qualité quasi identique à l'original).
            int cap = (int)(60000 * (outW * (double)outH * fps) / (1920.0 * 1080 * 60));
            videoKbps = Math.Min(videoKbps, Math.Max(4000, cap));
            plan.Warning = sp.Warning;
            // pour un format vertical/carré, SizeTarget a gardé le ratio : on recalcule la largeur
        }
        videoKbps = (int)(videoKbps * req.BitrateFactor);
        plan.Width = outW; plan.Height = outH; plan.Fps = fps; plan.VideoKbps = videoKbps; plan.AudioKbps = audioKbps;

        var a = plan.Args;
        a.AddRange(new[] { "-loglevel", "error" });

        // ── Entrées : une par segment ──
        for (int i = 0; i < parts.Count; i++)
        {
            var s = parts[i].Seg;
            a.AddRange(new[] { "-ss", F(s.In), "-t", F(s.SourceDuration), "-i", s.Source });
        }
        int musicInput = -1;
        if (proj.Music != null && File.Exists(proj.Music.Path) && tracks.Count + 1 > 0 && p.AudioTracks != "none" && !anim)
        {
            musicInput = parts.Count;
            a.AddRange(new[] { "-ss", F(Math.Max(0, proj.Music.Offset)), "-i", proj.Music.Path });
        }

        var g = new StringBuilder();
        void Line(string s) { if (g.Length > 0) g.Append(';'); g.Append(s); }

        // ── Segments : vidéo normalisée + pistes audio ──
        int K = proj.Tracks.Count;
        var concatInputs = new StringBuilder();
        for (int i = 0; i < parts.Count; i++)
        {
            var (s, speed) = parts[i];
            double segDur = s.SourceDuration / speed;
            if (!audioOnly)
            {
                string spd = Math.Abs(speed - 1) > 0.001 ? $",setpts=(PTS-STARTPTS)/{F(speed)}" : ",setpts=PTS-STARTPTS";
                Line($"[{i}:v:0]scale={srcW}:{srcH}:force_original_aspect_ratio=decrease:flags=bicubic,pad={srcW}:{srcH}:(ow-iw)/2:(oh-ih)/2,setsar=1{spd},fps={fps}[v{i}]");
                concatInputs.Append($"[v{i}]");
            }
            int have = req.TrackCountOf?.Invoke(s.Source) ?? K;
            foreach (var t in tracks)
            {
                string label = $"a{i}_{t.Index}";
                if (t.Index < have)
                    Line($"[{i}:a:{t.Index}]asetpts=PTS-STARTPTS,aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo{Atempo(speed)},apad,atrim=0:{F(segDur)}[{label}]");
                else
                    Line($"aevalsrc=0|0:s=48000:d={F(segDur)},aformat=sample_fmts=fltp:channel_layouts=stereo[{label}]");
                concatInputs.Append($"[{label}]");
            }
        }
        string vcur = "vcat";
        var trackLabels = tracks.Select(t => $"t{t.Index}").ToList();
        {
            int nv = audioOnly ? 0 : 1;
            string outs = (audioOnly ? "" : "[vcat]") + string.Concat(trackLabels.Select(l => $"[{l}]"));
            if (nv + tracks.Count > 0)
                Line($"{concatInputs}concat=n={parts.Count}:v={nv}:a={tracks.Count}{outs}");
        }

        // ── Effets vidéo sur la ligne de temps ──
        if (!audioOnly)
        {
            int n = 0;
            string Next() => $"fx{n++}";

            if (proj.Zooms.Count > 0)
            {
                var keys = proj.Zooms.OrderBy(z => z.Time).ToList();
                string z = Piecewise(keys.Select(k => (k.Time, Math.Clamp(k.Zoom, 1, 6))).ToList(), "it", true);
                string cx = Piecewise(keys.Select(k => (k.Time, k.CenterX)).ToList(), "it", true);
                string cy = Piecewise(keys.Select(k => (k.Time, k.CenterY)).ToList(), "it", true);
                string o = Next();
                // Agrandissement ×2 avant zoompan : positions au demi-pixel, zoom fluide sans tremblement.
                Line($"[{vcur}]scale={srcW * 2}:{srcH * 2}:flags=bicubic,zoompan=z='{z}':x='max(0,min(iw-iw/zoom,({cx})*iw-iw/zoom/2))':y='max(0,min(ih-ih/zoom,({cy})*ih-ih/zoom/2))':d=1:s={srcW}x{srcH}:fps={fps}[{o}]");
                vcur = o;
            }
            foreach (var b in proj.Blurs)
            {
                int bx = Even(b.X * srcW), by = Even(b.Y * srcH), bw = Math.Max(8, Even(b.W * srcW)), bh = Math.Max(8, Even(b.H * srcH));
                bw = Math.Min(bw, srcW - bx); bh = Math.Min(bh, srcH - by);
                if (bw < 4 || bh < 4) continue;
                string m = Next(), c = Next(), o = Next();
                int radius = Math.Max(4, Math.Min(bw, bh) / 6);
                Line($"[{vcur}]split[{m}][{c}]");
                // gblur (LGPL) : boxblur est sous licence GPL, absent de notre FFmpeg.
                Line($"[{c}]crop={bw}:{bh}:{bx}:{by},gblur=sigma={radius}:steps=3[{c}b]");
                Line($"[{m}][{c}b]overlay={bx}:{by}:enable='between(t,{F(b.Start)},{F(b.End)})'[{o}]");
                vcur = o;
            }
            if (proj.Webcam != null && proj.Webcam.StreamIndex < 0)
            {
                var w = proj.Webcam;
                int sx = Even(w.Source.X * srcW), sy = Even(w.Source.Y * srcH), sw = Even(w.Source.W * srcW), sh = Even(w.Source.H * srcH);
                int dx = Even(w.Dest.X * srcW), dy = Even(w.Dest.Y * srcH), dw = Even(w.Dest.W * srcW), dh = Even(w.Dest.H * srcH);
                if (sw >= 8 && sh >= 8 && dw >= 8 && dh >= 8)
                {
                    string m = Next(), c = Next(), o = Next();
                    Line($"[{vcur}]split[{m}][{c}]");
                    Line($"[{c}]crop={sw}:{sh}:{sx}:{sy},scale={dw}:{dh}[{c}s]");
                    Line($"[{m}][{c}s]overlay={dx}:{dy}[{o}]");
                    vcur = o;
                }
            }
            if (proj.VideoFadeIn > 0 || proj.VideoFadeOut > 0)
            {
                string o = Next();
                var fades = new List<string>();
                if (proj.VideoFadeIn > 0) fades.Add($"fade=t=in:st=0:d={F(proj.VideoFadeIn)}");
                if (proj.VideoFadeOut > 0) fades.Add($"fade=t=out:st={F(Math.Max(0, duration - proj.VideoFadeOut))}:d={F(proj.VideoFadeOut)}");
                Line($"[{vcur}]{string.Join(",", fades)}[{o}]");
                vcur = o;
            }

            // ── Mise au format de sortie (recadrage vertical, carré…) ──
            string fin = FormatChain(g, proj, p, vcur, srcW, srcH, outW, outH, ref n);
            vcur = fin;
            // Textes et sous-titres APRÈS la mise au format : positionnés dans l'image finale (pas coupés par le recadrage).
            int ti = 0;
            foreach (var t in proj.Texts.Where(t => !string.IsNullOrWhiteSpace(t.Text)))
            {
                string file = $"texte{ti++}.txt";
                string o = Next();
                int size = Math.Max(8, (int)(t.Size * Math.Min(outW, outH))); // relatif au petit côté : même rendu en vertical et en paysage
                (string wrapped, size) = WrapText(t.Text, size, outW);
                plan.TextFiles[file] = wrapped;
                string color = ColorHex(t.Color);
                string style = t.Style switch
                {
                    "boite" => $":box=1:boxcolor=black@0.62:boxborderw={size / 3}",
                    "simple" => ":shadowcolor=black@0.5:shadowx=2:shadowy=2",
                    _ => $":borderw={Math.Max(2, size / 12)}:bordercolor=black",
                };
                Line($"[{vcur}]drawtext=fontfile={req.FontFile}:textfile={file}:expansion=none:fontsize={size}:fontcolor={color}{style}:line_spacing={size / 5}:text_align=C:x=w*{F(t.X)}-text_w/2:y=h*{F(t.Y)}-text_h/2:enable='between(t,{F(t.Start)},{F(t.End)})'[{o}]");
                vcur = o;
            }
            if (req.AssFile != null && proj.Captions.Count > 0)
            {
                string o = Next();
                Line($"[{vcur}]subtitles=filename={req.AssFile}:fontsdir=.[{o}]");
                vcur = o;
            }
            if (anim)
            {
                if (p.Container == "gif")
                {
                    Line($"[{vcur}]split[gp1][gp2]");
                    Line("[gp1]palettegen=stats_mode=diff:max_colors=192[pal]");
                    Line("[gp2][pal]paletteuse=dither=bayer:bayer_scale=4:diff_mode=rectangle[vout]");
                }
                else Line($"[{vcur}]null[vout]");
            }
            else Line($"[{vcur}]format=yuv420p[vout]");
        }

        // ── Audio : volumes, courbes, musique, fondus ──
        var audioOuts = new List<string>();
        if (tracks.Count > 0 || musicInput >= 0)
        {
            var processed = new List<string>();
            foreach (var t in tracks)
            {
                string vol = t.Curve.Count > 0
                    ? $"volume='{F(t.Volume)}*({Piecewise(t.Curve.OrderBy(k => k.Time).Select(k => (k.Time, Math.Clamp(k.Value, 0, 4))).ToList(), "t", false)})':eval=frame"
                    : $"volume={F(t.Volume)}";
                Line($"[t{t.Index}]{vol}[tv{t.Index}]");
                processed.Add($"tv{t.Index}");
            }
            if (musicInput >= 0)
            {
                var m = proj.Music!;
                var chain = new StringBuilder($"[{musicInput}:a:0]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,volume={F(m.Volume)}");
                double mlen = Math.Max(0.1, duration - m.Start);
                chain.Append($",atrim=0:{F(mlen)}");
                if (m.FadeIn > 0) chain.Append($",afade=t=in:st=0:d={F(m.FadeIn)}");
                if (m.FadeOut > 0) chain.Append($",afade=t=out:st={F(Math.Max(0, mlen - m.FadeOut))}:d={F(m.FadeOut)}");
                if (m.Start > 0) chain.Append($",adelay={(int)(m.Start * 1000)}:all=1");
                chain.Append($",apad,atrim=0:{F(duration)}[mus]");
                Line(chain.ToString());
                processed.Add("mus");
            }
            string Fades(string input, string output)
            {
                var f = new List<string>();
                if (proj.AudioFadeIn > 0) f.Add($"afade=t=in:st=0:d={F(proj.AudioFadeIn)}");
                if (proj.AudioFadeOut > 0) f.Add($"afade=t=out:st={F(Math.Max(0, duration - proj.AudioFadeOut))}:d={F(proj.AudioFadeOut)}");
                f.Add("alimiter=limit=0.97:level=disabled");
                return $"[{input}]{string.Join(",", f)}[{output}]";
            }
            if (p.AudioTracks == "all" && !audioOnly)
            {
                for (int i = 0; i < processed.Count; i++) { Line(Fades(processed[i], $"aout{i}")); audioOuts.Add($"aout{i}"); }
            }
            else if (p.AudioTracks == "all" && audioOnly && p.Container is "wav" or "flac")
            {
                // « Pistes séparées » : un fichier par piste
                for (int i = 0; i < processed.Count; i++) { Line(Fades(processed[i], $"aout{i}")); audioOuts.Add($"aout{i}"); }
            }
            else
            {
                if (processed.Count == 1) Line(Fades(processed[0], "aout0"));
                else
                {
                    Line($"{string.Concat(processed.Select(x => $"[{x}]"))}amix=inputs={processed.Count}:normalize=0:dropout_transition=0[amx]");
                    Line(Fades("amx", "aout0"));
                }
                audioOuts.Add("aout0");
            }
        }

        if (g.Length > 0) a.AddRange(new[] { "-filter_complex", g.ToString() });

        // ── Sorties et encodeurs ──
        bool separateFiles = audioOnly && p.AudioTracks == "all" && audioOuts.Count > 1;
        if (separateFiles)
        {
            var baseName = Path.Combine(Path.GetDirectoryName(req.OutputPath)!, Path.GetFileNameWithoutExtension(req.OutputPath));
            for (int i = 0; i < audioOuts.Count; i++)
            {
                string name = i < tracks.Count ? Sanitize(tracks[i].Name) : "musique";
                string outPath = $"{baseName}_{i + 1}-{name}{Path.GetExtension(req.OutputPath)}";
                a.AddRange(new[] { "-map", $"[{audioOuts[i]}]" });
                a.AddRange(AudioCodecArgs(p, audioKbps, 0));
                a.Add(outPath);
                plan.Outputs.Add(outPath);
            }
            plan.EstimatedBytes = 48000 * 2 * 2 * duration * audioOuts.Count;
            return plan;
        }

        if (!audioOnly) a.AddRange(new[] { "-map", "[vout]" });
        for (int i = 0; i < audioOuts.Count; i++)
        {
            a.AddRange(new[] { "-map", $"[{audioOuts[i]}]" });
            if (p.AudioTracks == "all" && i < tracks.Count)
                a.AddRange(new[] { $"-metadata:s:a:{i}", $"title={tracks[i].Name}", $"-metadata:s:a:{i}", $"handler_name={tracks[i].Name}" });
        }
        if (!audioOnly)
        {
            if (anim) a.AddRange(AnimArgs(p));
            else
            {
                string enc = req.EncoderFor?.Invoke(p.Codec, p.UseHardware) ?? DefaultEncoder(p.Codec);
                plan.Encoder = enc;
                a.AddRange(VideoCodecArgs(enc, p, videoKbps, fps, outW, outH));
            }
        }
        if (audioOuts.Count > 0) a.AddRange(AudioCodecArgs(p, audioKbps, audioOuts.Count));
        if (p.Container is "mp4" or "mov" or "m4a") a.AddRange(new[] { "-movflags", "+faststart" });
        a.AddRange(new[] { "-metadata", "comment=Exporté avec ZunClip" });
        a.Add(req.OutputPath);
        plan.Outputs.Add(req.OutputPath);

        double vbits = videoKbps > 0 ? videoKbps : QualityKbpsEstimate(p, outW, outH, fps);
        if (anim) vbits = outW * outH * fps * (p.Container == "gif" ? 0.6 : 0.25) / 1000;
        plan.EstimatedBytes = (vbits * (audioOnly ? 0 : 1) + (audioOuts.Count > 0 ? AudioKbpsEstimate(p, audioKbps) * audioOuts.Count : 0)) * 1000 / 8 * duration;
        return plan;
    }

    // ───────────────────────────── Format de sortie ─────────────────────────────

    public static (int W, int H) OutputSize(ExportPreset p, int srcW, int srcH)
    {
        if (p.Width > 0 && p.Height > 0) return (Even(p.Width), Even(p.Height));
        if (p.Height > 0) return (Even(p.Height * srcW / (double)srcH), Even(p.Height));
        if (p.Width > 0) return (Even(p.Width), Even(p.Width * srcH / (double)srcW));
        return (srcW, srcH);
    }

    private static string FormatChain(StringBuilder g, EditProject proj, ExportPreset p, string vin, int srcW, int srcH, int outW, int outH, ref int n)
    {
        void Line(string s) { if (g.Length > 0) g.Append(';'); g.Append(s); }
        string o = $"fmt{n++}";
        double outAspect = outW / (double)outH, srcAspect = srcW / (double)srcH;
        bool sameAspect = Math.Abs(outAspect - srcAspect) < 0.01;
        var mode = p.Crop;
        if (!sameAspect && mode == CropMode.None) mode = CropMode.BlurBackground;
        if (sameAspect || mode == CropMode.None)
        {
            Line($"[{vin}]scale={outW}:{outH}:flags=lanczos,setsar=1[{o}]");
            return o;
        }
        // Mode du projet (choisi dans l'éditeur) prioritaire pour les formats verticaux
        if (outAspect < 1 && proj.Vertical.Mode != CropMode.None && p.Crop is CropMode.Center or CropMode.Manual or CropMode.BlurBackground or CropMode.WebcamTop)
            mode = proj.Vertical.Mode;

        switch (mode)
        {
            case CropMode.Center:
            case CropMode.Manual:
            {
                int cw = Math.Min(srcW, Even(srcH * outAspect)), ch = Math.Min(srcH, Even(srcW / outAspect));
                string x;
                if (mode == CropMode.Manual && proj.Vertical.CropX.Count > 0)
                    x = $"'(in_w-out_w)*({Piecewise(proj.Vertical.CropX.OrderBy(k => k.Time).Select(k => (k.Time, Math.Clamp(k.Value, 0, 1))).ToList(), "t", true)})'";
                else x = $"(in_w-out_w)*{Math.Clamp(proj.Vertical.Position, 0, 1).ToString("0.####", CultureInfo.InvariantCulture)}";
                Line($"[{vin}]crop={cw}:{ch}:{x}:(in_h-out_h)/2,scale={outW}:{outH}:flags=lanczos,setsar=1[{o}]");
                return o;
            }
            case CropMode.WebcamTop:
            {
                var r = proj.Vertical.WebcamRect;
                int topH = Even(outH * Math.Clamp(proj.Vertical.WebcamShare, 0.2, 0.6)), botH = outH - topH;
                int wx = Even(r.X * srcW), wy = Even(r.Y * srcH), ww = Math.Max(16, Even(r.W * srcW)), wh = Math.Max(16, Even(r.H * srcH));
                ww = Math.Min(ww, srcW - wx); wh = Math.Min(wh, srcH - wy);
                double botAspect = outW / (double)botH;
                int gw = Math.Min(srcW, Even(srcH * botAspect)), gh = Math.Min(srcH, Even(srcW / botAspect));
                Line($"[{vin}]split[wc{n}][gm{n}]");
                Line($"[wc{n}]crop={ww}:{wh}:{wx}:{wy},scale={outW}:{topH}:force_original_aspect_ratio=increase,crop={outW}:{topH}[wct{n}]");
                string gx = Math.Clamp(proj.Vertical.Position, 0, 1).ToString("0.####", CultureInfo.InvariantCulture);
                Line($"[gm{n}]crop={gw}:{gh}:(in_w-out_w)*{gx}:(in_h-out_h)/2,scale={outW}:{botH}:flags=lanczos[gmb{n}]");
                Line($"[wct{n}][gmb{n}]vstack=inputs=2,setsar=1[{o}]");
                return o;
            }
            default: // flou en arrière-plan
            {
                Line($"[{vin}]split[bg{n}][fg{n}]");
                // Fond : réduit avant le flou (16× moins de pixels), puis agrandi — rapide et très doux.
                Line($"[bg{n}]scale={outW / 4}:{outH / 4}:force_original_aspect_ratio=increase,crop={outW / 4}:{outH / 4},gblur=sigma=14:steps=2,scale={outW}:{outH},lutyuv=y=val*0.86[bgb{n}]");
                Line($"[fg{n}]scale={outW}:{outH}:force_original_aspect_ratio=decrease:flags=lanczos[fgs{n}]");
                Line($"[bgb{n}][fgs{n}]overlay=(W-w)/2:(H-h)/2,setsar=1[{o}]");
                return o;
            }
        }
    }

    // ───────────────────────────── Encodeurs ─────────────────────────────

    public static string DefaultEncoder(string codec) => codec switch
    {
        "hevc" => "libkvazaar",
        "av1" => "libsvtav1",
        "vp9" => "libvpx-vp9",
        _ => "libopenh264",
    };

    private static IEnumerable<string> VideoCodecArgs(string enc, ExportPreset p, int kbps, int fps, int w, int h)
    {
        var a = new List<string> { "-c:v", enc };
        int gop = Math.Max(1, fps * 2);
        bool target = p.TargetSizeMb > 0;
        int q = Math.Clamp(p.Quality, 0, 51);
        if (enc.EndsWith("_nvenc"))
        {
            a.AddRange(new[] { "-preset", "p6", "-tune", "hq", "-spatial-aq", "1", "-temporal-aq", "1", "-bf", enc.StartsWith("h264") ? "2" : "3", "-g", gop.ToString() });
            if (kbps > 0) a.AddRange(new[] { "-rc", "vbr", "-multipass", "fullres", "-b:v", $"{kbps}k", "-maxrate", $"{(int)(kbps * (target ? 1.0 : 1.5))}k", "-bufsize", $"{kbps * 2}k" });
            else a.AddRange(new[] { "-rc", "vbr", "-cq", q.ToString(), "-b:v", "0" });
            if (enc.StartsWith("h264")) a.AddRange(new[] { "-profile:v", "high" });
        }
        else if (enc.EndsWith("_amf"))
        {
            a.AddRange(new[] { "-quality", "quality", "-g", gop.ToString() });
            if (kbps > 0) a.AddRange(new[] { "-rc", target ? "cbr" : "vbr_peak", "-b:v", $"{kbps}k", "-maxrate", $"{(int)(kbps * (target ? 1.0 : 1.5))}k" });
            else a.AddRange(new[] { "-rc", "cqp", "-qp_i", q.ToString(), "-qp_p", (q + 2).ToString() });
        }
        else if (enc.EndsWith("_qsv"))
        {
            a.AddRange(new[] { "-preset", "slower", "-g", gop.ToString() });
            if (kbps > 0) a.AddRange(new[] { "-b:v", $"{kbps}k", "-maxrate", $"{(int)(kbps * (target ? 1.0 : 1.5))}k" });
            else a.AddRange(new[] { "-global_quality", q.ToString() });
        }
        else if (enc == "libsvtav1")
        {
            a.AddRange(new[] { "-preset", "8", "-g", gop.ToString() });
            if (kbps > 0) a.AddRange(new[] { "-b:v", $"{kbps}k", "-svtav1-params", "rc=1" });
            else a.AddRange(new[] { "-crf", Math.Clamp(q + 10, 10, 63).ToString() });
        }
        else if (enc == "libvpx-vp9")
        {
            a.AddRange(new[] { "-row-mt", "1", "-deadline", "good", "-cpu-used", "3", "-g", gop.ToString() });
            if (kbps > 0) a.AddRange(new[] { "-b:v", $"{kbps}k" });
            else a.AddRange(new[] { "-crf", Math.Clamp(q + 10, 0, 63).ToString(), "-b:v", "0" });
        }
        else // libopenh264, libkvazaar, *_mf : débit explicite
        {
            int k = kbps > 0 ? kbps : QualityKbpsEstimate(p, w, h, fps);
            a.AddRange(new[] { "-b:v", $"{k}k", "-g", gop.ToString() });
            if (enc == "libopenh264") a.AddRange(new[] { "-profile:v", "high", "-rc_mode", "bitrate" });
        }
        a.AddRange(new[] { "-r", fps.ToString() });
        return a;
    }

    /// <summary>Débit « équivalent » d'un export à qualité constante, pour l'estimation de taille.</summary>
    public static int QualityKbpsEstimate(ExportPreset p, int w, int h, int fps)
    {
        double bpp = p.Codec switch { "av1" => 0.06, "hevc" => 0.07, "vp9" => 0.07, _ => 0.1 };
        bpp *= Math.Pow(1.12, 20 - Math.Clamp(p.Quality, 10, 40)); // ~ +12 % par cran de qualité
        return (int)(w * (double)h * fps * bpp / 1000);
    }

    private static double AudioKbpsEstimate(ExportPreset p, int kbps) => p.Codec == "wav" || p.Container == "wav" ? 1536 : p.Codec == "flac" || p.Container == "flac" ? 800 : kbps;

    private static IEnumerable<string> AudioCodecArgs(ExportPreset p, int kbps, int count)
    {
        string c = p.Container switch
        {
            "webm" => "libopus",
            "mp3" => "libmp3lame",
            "wav" => "pcm_s16le",
            "flac" => "flac",
            "m4a" => "aac",
            "ogg" => "libopus",
            _ => p.Codec is "flac" ? "flac" : "aac",
        };
        var a = new List<string> { "-c:a", c };
        if (c is "aac" or "libopus" or "libmp3lame") a.AddRange(new[] { "-b:a", $"{Math.Clamp(kbps, 48, 320)}k" });
        a.AddRange(new[] { "-ar", "48000", "-ac", "2" });
        if (count > 0 && p.AudioTracks != "all") a.AddRange(new[] { "-disposition:a:0", "default" });
        return a;
    }

    private static IEnumerable<string> AnimArgs(ExportPreset p) => p.Container == "gif"
        ? new[] { "-c:v", "gif", "-loop", "0" }
        : new[] { "-c:v", "libwebp_anim", "-lossless", "0", "-q:v", Math.Clamp(p.Quality > 0 ? p.Quality * 3 : 70, 30, 95).ToString(), "-compression_level", "5", "-loop", "0" };

    // ───────────────────────────── Aides ─────────────────────────────

    /// <summary>Chaîne de filtres « atempo » (chaque étage limité à 0,5–2 pour la qualité).</summary>
    public static string Atempo(double speed)
    {
        if (Math.Abs(speed - 1) < 0.001) return "";
        var sb = new StringBuilder();
        double s = speed;
        while (s > 2.0) { sb.Append(",atempo=2"); s /= 2; }
        while (s < 0.5) { sb.Append(",atempo=0.5"); s /= 0.5; }
        sb.Append($",atempo={F(s)}");
        return sb.ToString();
    }

    /// <summary>
    /// Expression ffmpeg d'une courbe définie par des clés (temps, valeur) : linéaire ou adoucie (smoothstep) entre les clés,
    /// constante avant la première et après la dernière.
    /// </summary>
    public static string Piecewise(List<(double T, double V)> keys, string var, bool smooth)
    {
        if (keys.Count == 0) return "1";
        if (keys.Count == 1) return F(keys[0].V);
        var expr = F(keys[^1].V);
        for (int i = keys.Count - 2; i >= 0; i--)
        {
            var (t0, v0) = keys[i];
            var (t1, v1) = keys[i + 1];
            double span = Math.Max(1e-3, t1 - t0);
            string u = $"(({var}-{F(t0)})/{F(span)})";
            string shape = smooth ? $"({u}*{u}*(3-2*{u}))" : u;
            string seg = Math.Abs(v1 - v0) < 1e-9 ? F(v0) : $"({F(v0)}+{F(v1 - v0)}*{shape})";
            expr = $"if(lt({var},{F(t1)}),{seg},{expr})";
        }
        return $"if(lt({var},{F(keys[0].T)}),{F(keys[0].V)},{expr})";
    }

    /// <summary>
    /// Coupe un texte en lignes pour qu'il tienne dans 90 % de la largeur (largeur moyenne d'un caractère gras ≈ 0,56 × taille).
    /// Réduit la taille si un mot seul est trop long.
    /// </summary>
    public static (string Text, int Size) WrapText(string text, int size, int width)
    {
        const double charW = 0.56;
        double maxW = width * 0.9;
        text = text.Replace("\r", "");
        var words = text.Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        int longest = words.Length == 0 ? 1 : words.Max(w => w.Length);
        while (size > 12 && longest * size * charW > maxW) size = (int)(size * 0.9);
        int maxChars = Math.Max(1, (int)(maxW / (size * charW)));
        var lines = new List<string>();
        foreach (var para in text.Split('\n'))
        {
            var line = "";
            foreach (var w in para.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length == 0) line = w;
                else if (line.Length + 1 + w.Length <= maxChars) line += " " + w;
                else { lines.Add(line); line = w; }
            }
            lines.Add(line);
        }
        return (string.Join("\n", lines), size);
    }

    private static string ColorHex(string c)
    {
        c = c.Trim().TrimStart('#');
        return c.Length is 6 or 8 && c.All(Uri.IsHexDigit) ? "0x" + c : "white";
    }

    private static string Sanitize(string s) => string.Concat(s.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) || ch == ' ' ? '_' : ch));
    private static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);
}
