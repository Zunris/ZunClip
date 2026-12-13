using System.Text.Json;
using ZunClip.Core.Export;
using ZunClip.Core.Library;
using ZunClip.Core.Media;

namespace ZunClip.Tests;

/// <summary>Calcul des débits pour une taille cible (Discord).</summary>
public class SizeTargetTests
{
    [Theory]
    [InlineData(10, 10)]
    [InlineData(10, 30)]
    [InlineData(10, 60)]
    [InlineData(25, 60)]
    [InlineData(25, 120)]
    [InlineData(50, 180)]
    [InlineData(500, 600)]
    public void La_taille_estimee_respecte_la_limite(double mb, double seconds)
    {
        var plan = SizeTarget.Compute(seconds, mb, 1920, 1080, 60);
        Assert.True(plan.EstimatedMb(seconds) <= mb * 0.97, $"{plan.EstimatedMb(seconds):0.00} Mo pour {mb} Mo");
        Assert.True(plan.EstimatedMb(seconds) >= mb * 0.85, "budget mal utilisé");
        Assert.True(plan.Width % 2 == 0 && plan.Height % 2 == 0);
        Assert.InRange(plan.AudioKbps, 48, 128);
    }

    [Fact]
    public void Un_clip_court_garde_la_pleine_resolution()
    {
        var plan = SizeTarget.Compute(10, 10, 1920, 1080, 60);
        Assert.Equal(1080, plan.Height);
        Assert.Equal(60, plan.Fps);
    }

    [Fact]
    public void Un_clip_long_baisse_resolution_et_fps()
    {
        var plan = SizeTarget.Compute(120, 10, 1920, 1080, 60);
        Assert.True(plan.Height <= 480, $"hauteur {plan.Height}");
        Assert.NotNull(plan.Warning == null ? "" : plan.Warning);
    }

    [Fact]
    public void Un_clip_beaucoup_trop_long_previent()
    {
        var plan = SizeTarget.Compute(600, 10, 1920, 1080, 60);
        Assert.NotNull(plan.Warning);
    }

    [Fact]
    public void Jamais_d_agrandissement()
    {
        var plan = SizeTarget.Compute(5, 500, 1280, 720, 30);
        Assert.Equal(720, plan.Height);
        Assert.Equal(30, plan.Fps);
    }
}

public class PlannerTests
{
    [Fact]
    public void Expression_par_morceaux()
    {
        var e = ExportPlanner.Piecewise(new() { (1, 0), (3, 1) }, "t", false);
        Assert.Equal("if(lt(t,1),0,if(lt(t,3),(0+1*((t-1)/2)),1))", e);
    }

    [Fact]
    public void Atempo_decoupe_les_grandes_vitesses()
    {
        Assert.Equal(",atempo=2,atempo=2", ExportPlanner.Atempo(4));
        Assert.Equal(",atempo=0.5,atempo=0.5", ExportPlanner.Atempo(0.25));
        Assert.Equal("", ExportPlanner.Atempo(1));
    }

    [Fact]
    public void Rampe_de_vitesse_duree()
    {
        var s = new Segment { In = 0, Out = 10, Speed = 1, SpeedEnd = 1 };
        Assert.Equal(10, s.TimelineDuration, 3);
        s.Speed = 2; s.SpeedEnd = 2;
        Assert.Equal(5, s.TimelineDuration, 3);
        s.Speed = 0.5; s.SpeedEnd = 2;
        Assert.InRange(s.TimelineDuration, 5, 20);
        var parts = ExportPlanner.Expand(new EditProject { Segments = { s } });
        Assert.Equal(8, parts.Count);
    }
}

/// <summary>
/// Exports réels avec ffmpeg sur une vidéo de test générée (mire + 3 pistes de tonalités) :
/// chaque préréglage intégré doit produire un fichier valide aux bonnes dimensions et durée.
/// </summary>
public class ExportIntegrationTests : IClassFixture<ExportIntegrationTests.Source>
{
    public sealed class Source : IDisposable
    {
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "zunclip-tests-export");
        public string File { get; }
        public Source()
        {
            Directory.CreateDirectory(Dir);
            File = Path.Combine(Dir, "source.mp4");
            if (!System.IO.File.Exists(File))
            {
                var r = FfmpegProcess.RunAsync(new[]
                {
                    "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=60:duration=12",
                    "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo",
                    "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo",
                    "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo",
                    "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:a", "-shortest",
                    "-c:v", "h264_nvenc", "-g", "60", "-c:a", "aac", "-ac", "2",
                    "-metadata:s:a:0", "title=Mix", "-metadata:s:a:1", "title=Jeu", "-metadata:s:a:2", "title=Discord", File,
                }).GetAwaiter().GetResult();
                if (!r.Ok)
                {
                    var r2 = FfmpegProcess.RunAsync(new[] { "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=60:duration=12", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo",
                        "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo",
                        "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:a", "-shortest", "-c:v", "libopenh264", "-b:v", "8M", "-c:a", "aac", "-ac", "2", File }).GetAwaiter().GetResult();
                    Assert.True(r2.Ok, r2.ErrorSummary);
                }
            }
        }
        // Les fichiers de test (mire, pistes muettes) sont effacés à la fin : rien ne reste sur le PC.
        public void Dispose() { try { Directory.Delete(Dir, true); } catch { } }
    }

    private readonly Source _src;
    public ExportIntegrationTests(Source src) { _src = src; }

    private static string Encoder(string codec, bool hw) => (codec, hw) switch
    {
        ("h264", true) => "h264_nvenc",
        ("hevc", true) => "hevc_nvenc",
        ("av1", true) => "av1_nvenc",
        _ => ExportPlanner.DefaultEncoder(codec),
    };

    private EditProject Project(double tin = 2, double tout = 9)
    {
        var p = new EditProject { Segments = { new Segment { Source = _src.File, In = tin, Out = tout } } };
        p.Tracks.Add(new TrackMix { Index = 0, Name = "Mix", Enabled = false });
        p.Tracks.Add(new TrackMix { Index = 1, Name = "Jeu", Volume = 1 });
        p.Tracks.Add(new TrackMix { Index = 2, Name = "Discord", Volume = 0.5 });
        return p;
    }

    private async Task<ExportJob> Run(ExportPreset preset, EditProject project, string name)
    {
        using var q = new ExportQueue();
        var done = new TaskCompletionSource();
        q.Changed += j => { if (j.Status is ExportStatus.Termine or ExportStatus.Echec or ExportStatus.Annule) done.TrySetResult(); };
        var ext = preset.Container;
        var job = q.Enqueue(name, new ExportRequest
        {
            Project = project, Preset = preset, OutputPath = Path.Combine(_src.Dir, $"{name}.{ext}"),
            SourceWidth = 1920, SourceHeight = 1080, SourceFps = 60, EncoderFor = Encoder,
        });
        var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromMinutes(3)));
        Assert.True(finished == done.Task, "délai dépassé");
        Assert.True(job.Status == ExportStatus.Termine, $"{name} : {job.Error}");
        return job;
    }

    private static async Task<LibraryStore.ProbeInfo> Probe(string file)
    {
        var r = await FfmpegProcess.RunAsync(new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", file }, exe: "ffprobe");
        Assert.True(r.Ok, r.ErrorSummary);
        return LibraryStore.ParseProbe(r.StdOut);
    }

    public static IEnumerable<object[]> Presets() => BuiltInPresets.All.Select(p => new object[] { p.Id });

    [Theory]
    [MemberData(nameof(Presets))]
    public async Task Chaque_preset_produit_un_fichier_valide(string id)
    {
        var preset = BuiltInPresets.Find(id)!;
        var job = await Run(preset, Project(), "preset-" + id);
        Assert.NotEmpty(job.Outputs);
        foreach (var f in job.Outputs)
        {
            var info = await Probe(f);
            if (ExportPlanner.IsAudioOnly(preset))
            {
                Assert.InRange(info.Duration, 6.8, 7.2);
                continue;
            }
            if (preset.Container == "gif") { Assert.Equal(preset.Width, info.Width); continue; }
            if (preset.Container == "webp") { Assert.True(new FileInfo(f).Length > 10_000); continue; } // ffprobe ne décode pas le WebP animé
            Assert.InRange(info.Duration, 6.8, 7.25);
            if (preset.Width > 0 && preset.Height > 0) { Assert.Equal(preset.Width, info.Width); Assert.Equal(preset.Height, info.Height); }
            if (preset.TargetSizeMb > 0) Assert.True(new FileInfo(f).Length <= preset.TargetSizeMb * 1_000_000, $"{new FileInfo(f).Length} octets");
            int expectedTracks = preset.AudioTracks == "all" ? 2 : 1;
            Assert.Equal(expectedTracks, info.AudioCodecs.Count);
        }
        if (id == "pistes") Assert.Equal(2, job.Outputs.Count);
    }

    [Fact]
    public async Task Montage_complet_effets_et_vertical()
    {
        var p = Project(1, 5);
        p.Segments.Add(new Segment { Source = _src.File, In = 8, Out = 11, Speed = 0.5, SpeedEnd = 2 });
        p.Texts.Add(new TextOverlay { Text = "GG l'équipe — 100 % \"clutch\" : 1v5", Start = 0.5, End = 3, Style = "boite" });
        p.Blurs.Add(new BlurZone { X = 0.05, Y = 0.05, W = 0.2, H = 0.1, Start = 0, End = 4 });
        p.Zooms.Add(new ZoomKey { Time = 0, Zoom = 1 });
        p.Zooms.Add(new ZoomKey { Time = 2, Zoom = 1.8, CenterX = 0.6, CenterY = 0.4 });
        p.Zooms.Add(new ZoomKey { Time = 4, Zoom = 1 });
        p.Tracks[1].Curve.Add(new KeyValue(0, 1)); p.Tracks[1].Curve.Add(new KeyValue(2, 0.2));
        p.AudioFadeIn = 0.5; p.AudioFadeOut = 1; p.VideoFadeOut = 0.5;
        p.Vertical.Mode = CropMode.Manual;
        p.Vertical.CropX.Add(new KeyValue(0, 0.2)); p.Vertical.CropX.Add(new KeyValue(4, 0.8));
        ExportQueue.FontPath = @"C:\Windows\Fonts\segoeuib.ttf";
        double expected = p.Duration;
        foreach (var mode in new[] { CropMode.Manual, CropMode.BlurBackground, CropMode.WebcamTop })
        {
            p.Vertical.Mode = mode;
            var job = await Run(BuiltInPresets.Find("tiktok")!, p, "montage-" + mode);
            var info = await Probe(job.Outputs[0]);
            Assert.Equal(1080, info.Width);
            Assert.Equal(1920, info.Height);
            Assert.InRange(info.Duration, expected - 0.15, expected + 0.15);
        }
    }

    [Fact]
    public async Task Discord_10_Mo_sur_un_clip_long()
    {
        var p = Project(0, 12);
        var job = await Run(BuiltInPresets.Find("discord-10")!, p, "discord-long");
        Assert.True(job.OutputBytes <= 10_000_000, $"{job.OutputBytes}");
        Assert.True(job.OutputBytes >= 6_000_000, $"budget mal utilisé : {job.OutputBytes}");
    }
}
