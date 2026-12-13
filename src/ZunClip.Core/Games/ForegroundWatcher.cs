using System.Runtime.InteropServices;
using ZunClip.Core.Infrastructure;

namespace ZunClip.Core.Games;

/// <summary>Programme qui était au premier plan (pour « Ajouter ce jeu » / « Ignorer ce jeu »).</summary>
public sealed record ForegroundApp(uint Pid, string ExeName, string Path, string Title, IntPtr Window);

/// <summary>
/// Changements de fenêtre au premier plan, signalés par Windows (SetWinEventHook hors processus : rien n'est
/// injecté dans les autres programmes, aucune boucle de scan). Retient aussi le dernier programme « réel »
/// au premier plan, hors ZunClip et hors barre des tâches.
/// </summary>
public sealed class ForegroundWatcher : IDisposable
{
    private readonly Thread _thread;
    private uint _threadId;
    private IntPtr _hook;
    private WinEventProc? _proc;

    public event Action<IntPtr>? Changed;
    public ForegroundApp? LastApp { get; private set; }

    private static readonly HashSet<string> Shell = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "SearchHost.exe", "SearchApp.exe",
        "LockApp.exe", "ApplicationFrameHost.exe", "TextInputHost.exe", "SystemSettings.exe", "Taskmgr.exe",
    };

    public ForegroundWatcher()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "Fenêtre active" };
        _thread.Start();
    }

    private void Loop()
    {
        _threadId = Native.GetCurrentThreadId();
        _proc = OnEvent;
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        if (_hook == IntPtr.Zero) { Log.Warn("Suivi de la fenêtre active indisponible : détection toutes les 2 s seulement"); return; }
        Remember(Native.GetForegroundWindow());
        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0) DispatchMessageW(ref msg);
        UnhookWinEvent(_hook);
    }

    private void OnEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            Remember(hwnd);
            Changed?.Invoke(hwnd);
        }
        catch (Exception ex) { Log.Debug($"Fenêtre active : {ex.Message}"); }
    }

    private void Remember(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        hwnd = Native.GetAncestor(hwnd, Native.GA_ROOTOWNER);
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == Environment.ProcessId) return;
        var path = Native.GetProcessPath(pid);
        if (path == null) return;
        var exe = System.IO.Path.GetFileName(path);
        if (Shell.Contains(exe)) return;
        LastApp = new ForegroundApp(pid, exe, path, Native.GetWindowTitle(hwnd), hwnd);
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessageW(_threadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
    }

    private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    private const uint EVENT_SYSTEM_FOREGROUND = 3, WINEVENT_OUTOFCONTEXT = 0, WINEVENT_SKIPOWNPROCESS = 2;
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr hmod, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern int GetMessageW(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint thread, uint msg, IntPtr w, IntPtr l);
}
