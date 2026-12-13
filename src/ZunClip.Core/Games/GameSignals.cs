using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using ZunClip.Core.Infrastructure;

namespace ZunClip.Core.Games;

/// <summary>
/// Indices qu'un programme est un jeu, sans rien injecter :
///  • moteur de jeu reconnu d'après les fichiers à côté de l'exécutable (Unity, Unreal, Godot, GameMaker, RPG Maker, Ren'Py,
///    LÖVE, MonoGame/XNA/FNA, CryEngine) ou SDK de boutique (Steamworks, Epic Online Services, GOG Galaxy) ;
///  • comportement : bibliothèque graphique chargée (Direct3D, Vulkan, OpenGL) et charge du moteur 3D du GPU
///    (compteurs de performance de Windows).
/// </summary>
public static class GameSignals
{
    private static readonly ConcurrentDictionary<string, string?> EngineCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Moteur ou SDK de jeu détecté dans le dossier de l'exécutable, ou null.</summary>
    public static string? Engine(string exePath)
    {
        return EngineCache.GetOrAdd(exePath, p =>
        {
            try { return DetectEngine(p); }
            catch { return null; }
        });
    }

    private static string? DetectEngine(string exePath)
    {
        var dir = Path.GetDirectoryName(exePath);
        if (dir == null || !Directory.Exists(dir)) return null;
        var exe = Path.GetFileNameWithoutExtension(exePath);
        bool F(string name) => File.Exists(Path.Combine(dir, name));
        bool D(string name) => Directory.Exists(Path.Combine(dir, name));

        if (F("UnityPlayer.dll") || D(exe + "_Data")) return "Unity";
        if (exe.EndsWith("-Win64-Shipping", StringComparison.OrdinalIgnoreCase) || exe.EndsWith("-WinGDK-Shipping", StringComparison.OrdinalIgnoreCase)) return "Unreal Engine";
        if (dir.Contains(@"\Binaries\Win64", StringComparison.OrdinalIgnoreCase))
        {
            // Jeu Unreal : <Jeu>\Binaries\Win64\jeu.exe, avec un dossier Engine à la racine du jeu
            var root = Directory.GetParent(dir)?.Parent?.Parent?.FullName;
            if (root != null && Directory.Exists(Path.Combine(root, "Engine"))) return "Unreal Engine";
        }
        if (F(exe + ".pck") || F("data.pck")) return "Godot";
        if (F("data.win") || F("game.unx")) return "GameMaker";
        if ((F("nw.dll") && D("www")) || F("Game.rgss3a") || F("Game.rgss2a") || F("Game.rgssad") || Directory.EnumerateFiles(dir, "RGSS*.dll").Any()
            || File.Exists(Path.Combine(dir, "js", "rmmz_core.js")) || File.Exists(Path.Combine(dir, "www", "js", "rpg_core.js"))) return "RPG Maker";
        if (D("renpy") || F(exe + ".py") && D("lib")) return "Ren'Py";
        if (F("love.dll")) return "LÖVE";
        if (F("MonoGame.Framework.dll") || F("Microsoft.Xna.Framework.dll") || F("FNA.dll")) return "MonoGame / XNA";
        if (F("CrySystem.dll")) return "CryEngine";
        if (F("steam_api64.dll") || F("steam_api.dll")) return "Steamworks";
        if (F("EOSSDK-Win64-Shipping.dll") || F("EOSSDK-Win32-Shipping.dll")) return "Epic Online Services";
        if (F("Galaxy64.dll") || F("Galaxy.dll")) return "GOG Galaxy";
        return null;
    }

    // ───────────────────────────── Bibliothèques graphiques ─────────────────────────────

    private static readonly string[] GraphicsModules = { "d3d9.dll", "d3d11.dll", "d3d12.dll", "vulkan-1.dll", "opengl32.dll" };

    /// <summary>
    /// Vrai si le processus a chargé Direct3D, Vulkan ou OpenGL. Simple lecture de la liste des modules
    /// (aucune écriture, aucune injection) ; n'est utilisé que pour des programmes inconnus, jamais pour un jeu
    /// déjà reconnu. Un processus protégé (anti-cheat) refuse simplement : la réponse est alors « non ».
    /// </summary>
    public static bool UsesGraphicsApi(uint pid)
    {
        var snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return false;
        try
        {
            var e = new MODULEENTRY32W { dwSize = (uint)Marshal.SizeOf<MODULEENTRY32W>() };
            if (!Module32FirstW(snap, ref e)) return false;
            do
            {
                if (GraphicsModules.Any(m => m.Equals(e.szModule, StringComparison.OrdinalIgnoreCase))) return true;
            }
            while (Module32NextW(snap, ref e));
            return false;
        }
        finally { Native.CloseHandle(snap); }
    }

    // ───────────────────────────── Charge du GPU (compteurs de performance) ─────────────────────────────

    /// <summary>Utilisation du moteur 3D du GPU par ce processus, en %, mesurée sur <paramref name="sampleMs"/> ms (-1 si indisponible).</summary>
    public static double Gpu3DPercent(uint pid, int sampleMs = 800)
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out var query) != 0) return -1;
        try
        {
            if (PdhAddEnglishCounterW(query, $@"\GPU Engine(pid_{pid}_*engtype_3D)\Utilization Percentage", IntPtr.Zero, out var counter) != 0) return -1;
            PdhCollectQueryData(query);
            Thread.Sleep(sampleMs);
            if (PdhCollectQueryData(query) != 0) return -1;
            uint size = 0, count = 0;
            int r = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref size, ref count, IntPtr.Zero);
            if (r != PDH_MORE_DATA || size == 0) return 0;
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref size, ref count, buf) != 0) return -1;
                double total = 0;
                int item = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM_W>();
                for (int i = 0; i < count; i++)
                {
                    var v = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM_W>(buf + i * item);
                    if (v.CStatus == 0) total += v.Value;
                }
                return Math.Min(100, total);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch (Exception ex) { Log.Debug($"Compteur GPU : {ex.Message}"); return -1; }
        finally { PdhCloseQuery(query); }
    }

    private const uint TH32CS_SNAPMODULE = 0x8, TH32CS_SNAPMODULE32 = 0x10, PDH_FMT_DOUBLE = 0x200;
    private const int PDH_MORE_DATA = unchecked((int)0x800007D2);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MODULEENTRY32W
    {
        public uint dwSize, th32ModuleID, th32ProcessID, GlblcntUsage, ProccntUsage;
        public IntPtr modBaseAddr;
        public uint modBaseSize;
        public IntPtr hModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_ITEM_W { public IntPtr Name; public uint CStatus; public double Value; }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Module32FirstW(IntPtr snap, ref MODULEENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Module32NextW(IntPtr snap, ref MODULEENTRY32W e);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, ref uint count, IntPtr buffer);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);
}
