using ZunClip.Core.Config;

namespace ZunClip.Tests;

/// <summary>Migration des réglages d'une ancienne version : rien ne doit être perdu, les corrections s'appliquent.</summary>
public class ConfigMigrationTests
{
    [Fact]
    public void AncienneConfig_EstMigree()
    {
        var c = new AppConfig { Version = 1 };
        c.Notifications.Sound = true;
        c.Hotkeys = new() { new HotkeyBinding { Action = HotkeyAction.SaveClip, Keys = "²", Enabled = true } };
        c.Library.RootFolder = @"H:\Mes clips";

        ConfigStore.Normalize(c);

        Assert.Equal(4, c.Version);
        Assert.False(c.Notifications.Sound);                 // le son se retrouvait dans les clips
        Assert.True(c.General.CheckForUpdates);
        Assert.Equal(@"H:\Mes clips", c.Library.RootFolder);  // réglage de l'utilisateur conservé
        Assert.Contains(c.Hotkeys, h => h.Action == HotkeyAction.SaveClip && h.Keys == "²" && h.Enabled);
        Assert.Contains(c.Hotkeys, h => h.Action == HotkeyAction.ToggleDesktopCapture && !h.Enabled);
    }

    [Fact]
    public void NouvelleConfig_FilmeLeJeuUniquement()
    {
        var c = new AppConfig();
        ConfigStore.Normalize(c);
        Assert.Equal(CaptureMode.ActiveGame, c.Capture.Mode);
        Assert.False(c.Notifications.Sound);
    }

    [Fact]
    public void ConfigRecente_NeChangePasLeChoixDeLUtilisateur()
    {
        var c = new AppConfig { Version = 4 };
        c.Notifications.Sound = true;               // réactivé volontairement
        c.Capture.Mode = CaptureMode.Monitor;       // capture du bureau choisie
        ConfigStore.Normalize(c);
        Assert.True(c.Notifications.Sound);
        Assert.Equal(CaptureMode.Monitor, c.Capture.Mode);
    }
}
