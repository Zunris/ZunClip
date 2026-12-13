using ZunClip.Core.Games;

namespace ZunClip.Tests;

/// <summary>Détection des jeux : base Discord, noms de launchers, moteurs.</summary>
public class GameDetectionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "zunclip-tests-jeux-" + Guid.NewGuid().ToString("N")[..8]);

    public GameDetectionTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private DiscordGameDb Db(string json)
    {
        var file = Path.Combine(_dir, "discord.json");
        File.WriteAllText(file, json);
        var db = new DiscordGameDb(file);
        db.LoadCache();
        return db;
    }

    [Fact]
    public void Discord_TrouveUnJeuParSonExecutable()
    {
        var db = Db("""[{"name":"Lethal Company","executables":[{"os":"win32","name":"lethal company.exe","is_launcher":false}]}]""");
        Assert.Equal(1, db.Count);
        Assert.Equal("Lethal Company", db.Find(@"D:\SteamLibrary\steamapps\common\Lethal Company\Lethal Company.exe"));
    }

    [Fact]
    public void Discord_NomGeneriqueExigeLeCheminComplet()
    {
        var db = Db("""
            [{"name":"Jeu A","executables":[{"os":"win32","name":"jeua/binaries/win64/game.exe"}]},
             {"name":"Jeu B","executables":[{"os":"win32","name":"jeub/game.exe"}]}]
            """);
        Assert.Equal("Jeu A", db.Find(@"C:\Jeux\JeuA\Binaries\Win64\Game.exe"));
        Assert.Equal("Jeu B", db.Find(@"C:\Jeux\JeuB\game.exe"));
        Assert.Null(db.Find(@"C:\Autre\game.exe"));
    }

    [Fact]
    public void Discord_IgnoreLanceursEtAutresSystemes()
    {
        var db = Db("""
            [{"name":"Lanceur","executables":[{"os":"win32","name":"monlanceur.exe","is_launcher":true}]},
             {"name":"Mac","executables":[{"os":"darwin","name":"jeumac.exe"}]},
             {"format":"inattendu"}]
            """);
        Assert.Null(db.Find(@"C:\X\monlanceur.exe"));
        Assert.Null(db.Find(@"C:\X\jeumac.exe"));
    }

    [Fact]
    public void Discord_FichierIllisibleNeCassePas()
    {
        var db = Db("<html>pas du json</html>");
        Assert.Equal(0, db.Count);
        Assert.Null(db.Find(@"C:\X\jeu.exe"));
    }

    [Theory]
    [InlineData("SPOREÔäó Collection", "SPORE Collection")]
    [InlineData("Battlefield™ 6", "Battlefield 6")]
    [InlineData("Minecraft Launcher", "Minecraft")]
    [InlineData("Lethal Company", "Lethal Company")]
    public void NomsDeLauncherNettoyes(string brut, string attendu) => Assert.Equal(attendu, GameLibraries.CleanName(brut));

    [Fact]
    public void MoteurUnityReconnuParSesFichiers()
    {
        var game = Path.Combine(_dir, "MonJeu");
        Directory.CreateDirectory(Path.Combine(game, "MonJeu_Data"));
        File.WriteAllText(Path.Combine(game, "MonJeu.exe"), "");
        Assert.Equal("Unity", GameSignals.Engine(Path.Combine(game, "MonJeu.exe")));
    }

    [Fact]
    public void MoteurGodotEtGameMakerReconnus()
    {
        var godot = Path.Combine(_dir, "Godot");
        Directory.CreateDirectory(godot);
        File.WriteAllText(Path.Combine(godot, "jeu.pck"), "");
        Assert.Equal("Godot", GameSignals.Engine(Path.Combine(godot, "jeu.exe")));

        var gm = Path.Combine(_dir, "GM");
        Directory.CreateDirectory(gm);
        File.WriteAllText(Path.Combine(gm, "data.win"), "");
        Assert.Equal("GameMaker", GameSignals.Engine(Path.Combine(gm, "runner.exe")));
    }

    [Theory]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Hollow Knight\hollow_knight.exe", "Hollow Knight")]
    [InlineData(@"C:\XboxGames\Sea of Thieves\Content\SoTGame.exe", "Sea of Thieves")]
    [InlineData(@"C:\Program Files (x86)\Steam\steamapps\common\Jeu\UnityCrashHandler64.exe", null)]
    [InlineData(@"C:\Program Files\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe", null)]
    public void DossiersDeBoutique(string path, string? attendu) =>
        Assert.Equal(attendu, GameDetector.GameFromLibraryFolder(Path.GetFileName(path), path));
}
