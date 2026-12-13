using System.Runtime.InteropServices;
using ZunClip.Core.Config;
using ZunClip.Core.Infrastructure;

namespace ZunClip.Core.Hotkeys;

/// <summary>Combinaison analysée : modificateurs + touche (clavier), bouton de souris, ou boutons de manette.</summary>
public sealed record ParsedKeys(uint Modifiers, uint Vk, string Mouse, ushort PadButtons, int RawPadButton, string Display)
{
    public bool IsKeyboard => Vk != 0;
    public bool IsMouse => Mouse.Length > 0;
    public bool IsPad => PadButtons != 0 || RawPadButton >= 0;
}

/// <summary>
/// Raccourcis globaux, actifs même quand un jeu est au premier plan (plein écran compris) :
///  • clavier via RegisterHotKey ; si un autre logiciel a déjà pris la combinaison (NVIDIA, Medal…), on l'écoute
///    quand même en lecture passive (Raw Input) : les deux logiciels réagissent, rien n'est bloqué ;
///  • boutons de souris et touches « push-to-talk » via Raw Input (lecture passive, sans hook ni injection) ;
///  • manettes Xbox (XInput) et autres (Windows.Gaming.Input) par interrogation 60 fois par seconde.
/// </summary>
public sealed unsafe class HotkeyManager : IDisposable
{
    public const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;

    private readonly Thread _thread;
    private IntPtr _hwnd;
    private readonly ManualResetEventSlim _ready = new();
    private readonly object _gate = new();
    private readonly Dictionary<int, HotkeyBinding> _registered = new();
    private List<(HotkeyBinding B, ParsedKeys K)> _mouseBindings = new();
    private List<(HotkeyBinding B, ParsedKeys K)> _padBindings = new();
    private List<(HotkeyBinding B, ParsedKeys K)> _rawKeyBindings = new();
    private readonly HashSet<uint> _rawDown = new();
    private readonly HashSet<uint> _watchedKeys = new();
    private readonly HashSet<string> _keysDown = new();
    private WndProc? _wndProc;
    private int _nextId = 1;
    private volatile bool _stop;
    private Thread? _padThread;
    private TaskCompletionSource<string>? _capture;

    /// <summary>Un raccourci a été déclenché.</summary>
    public event Action<HotkeyBinding>? Pressed;
    /// <summary>État d'une touche surveillée (push-to-talk) : nom normalisé, enfoncée ou non.</summary>
    public event Action<string, bool>? KeyState;

    public HotkeyManager()
    {
        _thread = new Thread(MessageLoop) { IsBackground = true, Name = "Raccourcis" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(5000);
        _padThread = new Thread(PadLoop) { IsBackground = true, Name = "Manettes", Priority = ThreadPriority.BelowNormal };
        _padThread.Start();
    }

    // ───────────────────────────── Enregistrement ─────────────────────────────

    /// <summary>
    /// Remplace tous les raccourcis. Renvoie la liste des conflits entre les raccourcis de ZunClip eux-mêmes
    /// (une combinaison déjà prise par un autre logiciel n'est pas un conflit : elle est écoutée en lecture passive).
    /// <paramref name="watchKeys"/> : touches dont on suit l'état (push-to-talk).
    /// </summary>
    public List<string> Apply(IEnumerable<HotkeyBinding> bindings, IEnumerable<string> watchKeys)
    {
        var conflicts = new List<string>();
        var list = bindings.Where(b => b.Enabled && !string.IsNullOrWhiteSpace(b.Keys)).ToList();
        Invoke(() =>
        {
            foreach (var id in _registered.Keys) UnregisterHotKey(_hwnd, id);
            _registered.Clear();
            var mouse = new List<(HotkeyBinding, ParsedKeys)>();
            var pad = new List<(HotkeyBinding, ParsedKeys)>();
            var rawKeys = new List<(HotkeyBinding, ParsedKeys)>();
            var seen = new Dictionary<string, HotkeyBinding>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in list)
            {
                var k = Parse(b.Keys);
                if (k == null) { conflicts.Add($"« {b.Keys} » n'est pas une combinaison valide."); continue; }
                if (seen.TryGetValue(k.Display, out var other))
                {
                    conflicts.Add($"« {k.Display} » est attribué deux fois ({ActionLabel(other.Action)} et {ActionLabel(b.Action)}).");
                    continue;
                }
                seen[k.Display] = b;
                if (k.IsKeyboard)
                {
                    int id = _nextId++;
                    if (RegisterHotKey(_hwnd, id, k.Modifiers | MOD_NOREPEAT, k.Vk)) _registered[id] = b;
                    else
                    {
                        rawKeys.Add((b, k));
                        string known = KnownConflict(k.Display);
                        Log.Info($"Raccourci « {k.Display} » aussi utilisé par un autre logiciel{(known.Length > 0 ? $" ({known})" : "")} : écoute passive.");
                    }
                }
                else if (k.IsMouse) mouse.Add((b, k));
                else if (k.IsPad) pad.Add((b, k));
            }
            _mouseBindings = mouse;
            _padBindings = pad;
            _rawKeyBindings = rawKeys;
            _rawDown.Clear();
            _watchedKeys.Clear();
            foreach (var w in watchKeys)
            {
                var k = Parse(w);
                if (k?.IsKeyboard == true) _watchedKeys.Add(k.Vk);
            }
        });
        foreach (var c in conflicts) Log.Warn("Raccourci : " + c);
        return conflicts;
    }

    public static string KnownConflict(string combo) => combo switch
    {
        "Alt+F10" or "Alt+F9" or "Alt+Z" or "Alt+F1" => "l'instant replay de NVIDIA App / GeForce Experience",
        "Win+Alt+G" or "Win+Alt+R" or "Win+Alt+PrintScreen" => "la Xbox Game Bar",
        "Ctrl+Shift+S" => "certains logiciels de capture",
        _ => "",
    };

    public static string ActionLabel(HotkeyAction a) => a switch
    {
        HotkeyAction.SaveClip => "Sauvegarder un clip",
        HotkeyAction.ToggleRecording => "Démarrer/arrêter l'enregistrement",
        HotkeyAction.Screenshot => "Capture d'écran",
        HotkeyAction.Marker => "Poser un marqueur",
        HotkeyAction.ToggleMic => "Couper/réactiver le micro",
        HotkeyAction.ToggleBuffer => "Activer/désactiver le buffer",
        HotkeyAction.ToggleDesktopCapture => "Mode capture bureau",
        _ => a.ToString(),
    };

    /// <summary>
    /// Attend la prochaine entrée (touche + modificateurs, bouton de souris ou de manette) et renvoie
    /// la combinaison sous forme de texte. Sert à l'écran « Appuyez sur la combinaison voulue ».
    /// </summary>
    public Task<string> CaptureNextAsync(CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _capture = tcs;
        ct.Register(() => { tcs.TrySetCanceled(); _capture = null; });
        return tcs.Task;
    }

    private void CompleteCapture(string combo)
    {
        var c = _capture;
        if (c == null) return;
        _capture = null;
        c.TrySetResult(combo);
    }

    // ───────────────────────────── Analyse des combinaisons ─────────────────────────────

    private static readonly Dictionary<string, uint> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Espace"] = 0x20, ["Space"] = 0x20, ["Entrée"] = 0x0D, ["Enter"] = 0x0D, ["Tab"] = 0x09, ["Échap"] = 0x1B, ["Esc"] = 0x1B,
        ["Retour"] = 0x08, ["Backspace"] = 0x08, ["Insert"] = 0x2D, ["Inser"] = 0x2D, ["Suppr"] = 0x2E, ["Delete"] = 0x2E,
        ["Début"] = 0x24, ["Home"] = 0x24, ["Fin"] = 0x23, ["End"] = 0x23, ["PageUp"] = 0x21, ["PageDown"] = 0x22,
        ["Haut"] = 0x26, ["Up"] = 0x26, ["Bas"] = 0x28, ["Down"] = 0x28, ["Gauche"] = 0x25, ["Left"] = 0x25, ["Droite"] = 0x27, ["Right"] = 0x27,
        ["PrintScreen"] = 0x2C, ["ImprÉcran"] = 0x2C, ["Pause"] = 0x13, ["ScrollLock"] = 0x91, ["CapsLock"] = 0x14, ["VerrMaj"] = 0x14,
        ["NumPad0"] = 0x60, ["NumPad1"] = 0x61, ["NumPad2"] = 0x62, ["NumPad3"] = 0x63, ["NumPad4"] = 0x64, ["NumPad5"] = 0x65,
        ["NumPad6"] = 0x66, ["NumPad7"] = 0x67, ["NumPad8"] = 0x68, ["NumPad9"] = 0x69, ["NumPad*"] = 0x6A, ["NumPad+"] = 0x6B,
        ["NumPad-"] = 0x6D, ["NumPad."] = 0x6E, ["NumPad/"] = 0x6F,
        ["LShift"] = 0xA0, ["RShift"] = 0xA1, ["LCtrl"] = 0xA2, ["RCtrl"] = 0xA3, ["LAlt"] = 0xA4, ["RAlt"] = 0xA5,
        ["Media:PlayPause"] = 0xB3, ["Media:Next"] = 0xB0, ["Media:Prev"] = 0xB1,
    };

    private static readonly string[] PadNames = { "Up", "Down", "Left", "Right", "Start", "Back", "LS", "RS", "LB", "RB", "", "", "A", "B", "X", "Y" };

    public static ParsedKeys? Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        if (text.StartsWith("Pad:", StringComparison.OrdinalIgnoreCase))
        {
            ushort mask = 0; int raw = -1;
            foreach (var part in text[4..].Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int i = Array.FindIndex(PadNames, n => n.Length > 0 && n.Equals(part, StringComparison.OrdinalIgnoreCase));
                if (i >= 0) mask |= (ushort)(1 << i);
                else if (part.StartsWith("Btn", StringComparison.OrdinalIgnoreCase) && int.TryParse(part[3..], out int b)) raw = b;
                else return null;
            }
            return mask == 0 && raw < 0 ? null : new ParsedKeys(0, 0, "", mask, raw, text);
        }
        if (text is "Mouse4" or "Mouse5" or "MouseMiddle" or "Souris4" or "Souris5")
        {
            string m = text.Replace("Souris", "Mouse");
            return new ParsedKeys(0, 0, m, 0, -1, m);
        }
        uint mods = 0, vk = 0;
        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var display = new List<string>();
        foreach (var p in parts)
        {
            switch (p.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= MOD_CONTROL; display.Add("Ctrl"); continue;
                case "alt": mods |= MOD_ALT; display.Add("Alt"); continue;
                case "shift": case "maj": mods |= MOD_SHIFT; display.Add("Shift"); continue;
                case "win": mods |= MOD_WIN; display.Add("Win"); continue;
            }
            if (vk != 0) return null;
            if (p.Length >= 2 && (p[0] == 'F' || p[0] == 'f') && int.TryParse(p[1..], out int fn) && fn is >= 1 and <= 24) vk = (uint)(0x70 + fn - 1);
            else if (p.Length == 1 && p[0] < 128 && char.IsLetterOrDigit(p[0])) vk = char.ToUpperInvariant(p[0]);
            else if (NamedKeys.TryGetValue(p, out var nk)) vk = nk;
            else if (p.Length == 1 && CharToVk(p[0]) is uint ck) vk = ck;   // touches du clavier local : ², ù, $, ^…
            else if (p.Length == 4 && p.StartsWith("VK", StringComparison.OrdinalIgnoreCase)
                     && uint.TryParse(p[2..], System.Globalization.NumberStyles.HexNumber, null, out var hex)) vk = hex;   // ancien format « VKDE »
            else return null;
            display.Add(VkName(vk));
        }
        if (vk == 0) return null;
        return new ParsedKeys(mods, vk, "", 0, -1, string.Join("+", display));
    }

    /// <summary>Nom lisible d'une touche virtuelle (pour la capture de combinaison).</summary>
    public static string VkName(uint vk)
    {
        if (vk is >= 0x70 and <= 0x87) return "F" + (vk - 0x6F);
        if (vk is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        var named = NamedKeys.FirstOrDefault(kv => kv.Value == vk && !kv.Key.Contains('É') && !kv.Key.Contains('é'));
        if (named.Key != null) return named.Key;
        // Touches de ponctuation : le caractère de la disposition du clavier (² ù $ ^ ! ; , = …)
        uint ch = MapVirtualKeyW(vk, 2 /* MAPVK_VK_TO_CHAR */) & 0x7FFF;
        if (ch > 32 && ch != '+' && CharToVk((char)ch) == vk) return ((char)char.ToUpperInvariant((char)ch)).ToString();
        return $"VK{vk:X2}";
    }

    /// <summary>Touche virtuelle qui produit ce caractère sur la disposition du clavier, ou null.</summary>
    private static uint? CharToVk(char c)
    {
        short r = VkKeyScanW(char.ToLowerInvariant(c));
        if (r == -1) r = VkKeyScanW(c);
        return r == -1 ? null : (uint)(r & 0xFF);
    }

    // ───────────────────────────── Boucle de messages Win32 ─────────────────────────────

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize; public uint style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public Native.POINT pt; }
    [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public IntPtr hwndTarget; }
    [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTHEADER { public uint dwType, dwSize; public IntPtr hDevice, wParam; }
    [StructLayout(LayoutKind.Sequential)] private struct RAWKEYBOARD { public ushort MakeCode, Flags, Reserved, VKey; public uint Message, ExtraInformation; }
    [StructLayout(LayoutKind.Sequential)] private struct RAWMOUSE { public ushort usFlags; public ushort pad; public ushort usButtonFlags, usButtonData; public uint ulRawButtons; public int lLastX, lLastY; public uint ulExtraInformation; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern int GetMessageW(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr hRaw, uint cmd, void* data, ref uint size, uint headerSize);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint mapType);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern short VkKeyScanW(char ch);

    private const uint WM_HOTKEY = 0x0312, WM_INPUT = 0x00FF, WM_APP_INVOKE = 0x8001, WM_CLOSE = 0x0010;
    private static readonly IntPtr HWND_MESSAGE = new(-3);
    private readonly Queue<Action> _invokeQueue = new();

    private void Invoke(Action a)
    {
        if (Thread.CurrentThread == _thread) { a(); return; }
        using var done = new ManualResetEventSlim();
        Exception? error = null;
        lock (_invokeQueue) _invokeQueue.Enqueue(() => { try { a(); } catch (Exception ex) { error = ex; } finally { done.Set(); } });
        PostMessageW(_hwnd, WM_APP_INVOKE, IntPtr.Zero, IntPtr.Zero);
        done.Wait(5000);
        if (error != null) throw error;
    }

    private void MessageLoop()
    {
        _wndProc = WindowProc;
        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandleW(null), lpszClassName = "ZunClipHotkeys" + Environment.ProcessId,
        };
        RegisterClassExW(ref wc);
        _hwnd = CreateWindowExW(0, wc.lpszClassName, "ZunClip", 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        // Raw Input en arrière-plan (RIDEV_INPUTSINK) : souris et clavier, lecture seule.
        var devices = new[]
        {
            new RAWINPUTDEVICE { usUsagePage = 1, usUsage = 2, dwFlags = 0x100, hwndTarget = _hwnd },
            new RAWINPUTDEVICE { usUsagePage = 1, usUsage = 6, dwFlags = 0x100, hwndTarget = _hwnd },
        };
        if (!RegisterRawInputDevices(devices, 2, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
            Log.Warn("Raw Input indisponible : boutons de souris et push-to-talk désactivés");
        _ready.Set();
        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            switch (msg)
            {
                case WM_HOTKEY:
                    if (_registered.TryGetValue((int)wParam, out var b)) Fire(b);
                    return IntPtr.Zero;
                case WM_INPUT:
                    HandleRawInput(lParam);
                    break;
                case WM_APP_INVOKE:
                    while (true)
                    {
                        Action? a;
                        lock (_invokeQueue) { if (_invokeQueue.Count == 0) break; a = _invokeQueue.Dequeue(); }
                        a();
                    }
                    return IntPtr.Zero;
                case WM_CLOSE:
                    DestroyWindow(hwnd);
                    PostQuitMessage(0);
                    return IntPtr.Zero;
            }
        }
        catch (Exception ex) { Log.Warn("Raccourcis : erreur de traitement", ex); }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void Fire(HotkeyBinding b)
    {
        Log.Info($"Raccourci : {b.Keys} → {ActionLabel(b.Action)}");
        ThreadPool.QueueUserWorkItem(_ => { try { Pressed?.Invoke(b); } catch (Exception ex) { Log.Warn("Action du raccourci", ex); } });
    }

    private void HandleRawInput(IntPtr hRaw)
    {
        uint size = 0;
        uint hdr = (uint)sizeof(RAWINPUTHEADER);
        GetRawInputData(hRaw, 0x10000003, null, ref size, hdr);
        if (size == 0 || size > 1024) return;
        byte* buf = stackalloc byte[(int)size];
        if (GetRawInputData(hRaw, 0x10000003, buf, ref size, hdr) != size) return;
        var header = (RAWINPUTHEADER*)buf;
        if (header->dwType == 0) // souris
        {
            var m = (RAWMOUSE*)(buf + hdr);
            ushort f = m->usButtonFlags;
            if ((f & 0x0040) != 0) MouseButton("Mouse4", true);
            if ((f & 0x0080) != 0) MouseButton("Mouse4", false);
            if ((f & 0x0100) != 0) MouseButton("Mouse5", true);
            if ((f & 0x0200) != 0) MouseButton("Mouse5", false);
            if ((f & 0x0010) != 0) MouseButton("MouseMiddle", true);
            if ((f & 0x0020) != 0) MouseButton("MouseMiddle", false);
        }
        else if (header->dwType == 1) // clavier
        {
            var k = (RAWKEYBOARD*)(buf + hdr);
            bool down = (k->Flags & 1) == 0;
            uint vk = k->VKey;
            if (vk == 0xFF) return;
            if (_capture != null && down && vk is not (0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5))
            {
                var mods = new List<string>();
                if ((Native.GetAsyncKeyState(0x11) & 0x8000) != 0) mods.Add("Ctrl");
                if ((Native.GetAsyncKeyState(0x12) & 0x8000) != 0) mods.Add("Alt");
                if ((Native.GetAsyncKeyState(0x10) & 0x8000) != 0) mods.Add("Shift");
                if ((Native.GetAsyncKeyState(0x5B) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x5C) & 0x8000) != 0) mods.Add("Win");
                mods.Add(VkName(vk));
                CompleteCapture(string.Join("+", mods));
            }
            if (_watchedKeys.Contains(vk)) SetKeyState(VkName(vk), down);
            if (_rawKeyBindings.Count > 0)
            {
                if (!down) { _rawDown.Remove(vk); return; }
                if (!_rawDown.Add(vk)) return; // répétition automatique de la touche
                uint mods = CurrentModifiers();
                foreach (var (b, kk) in _rawKeyBindings)
                    if (kk.Vk == vk && kk.Modifiers == mods && _capture == null) Fire(b);
            }
        }
    }

    private static uint CurrentModifiers()
    {
        static bool Down(int v) => (Native.GetAsyncKeyState(v) & 0x8000) != 0;
        uint m = 0;
        if (Down(0x11)) m |= MOD_CONTROL;
        if (Down(0x12)) m |= MOD_ALT;
        if (Down(0x10)) m |= MOD_SHIFT;
        if (Down(0x5B) || Down(0x5C)) m |= MOD_WIN;
        return m;
    }

    private void MouseButton(string name, bool down)
    {
        if (down) CompleteCapture(name);
        SetKeyState(name, down);
        if (!down) return;
        foreach (var (b, _) in _mouseBindings.Where(x => x.K.Mouse == name)) Fire(b);
    }

    private void SetKeyState(string name, bool down)
    {
        bool changed;
        lock (_keysDown) changed = down ? _keysDown.Add(name) : _keysDown.Remove(name);
        if (changed) try { KeyState?.Invoke(name, down); } catch { }
    }

    public bool IsKeyDown(string name) { lock (_keysDown) return _keysDown.Contains(name); }

    // ───────────────────────────── Manettes ─────────────────────────────

    [StructLayout(LayoutKind.Sequential)] private struct XINPUT_GAMEPAD { public ushort wButtons; public byte bLeftTrigger, bRightTrigger; public short sThumbLX, sThumbLY, sThumbRX, sThumbRY; }
    [StructLayout(LayoutKind.Sequential)] private struct XINPUT_STATE { public uint dwPacketNumber; public XINPUT_GAMEPAD Gamepad; }
    [DllImport("xinput1_4.dll")] private static extern uint XInputGetState(uint index, out XINPUT_STATE state);

    private void PadLoop()
    {
        var previous = new ushort[4];
        var rawPrev = new Dictionary<string, bool[]>();
        int idle = 0;
        while (!_stop)
        {
            bool any = false;
            try
            {
                for (uint i = 0; i < 4; i++)
                {
                    if (XInputGetState(i, out var st) != 0) { previous[i] = 0; continue; }
                    any = true;
                    ushort now = st.Gamepad.wButtons, pressed = (ushort)(now & ~previous[i]);
                    previous[i] = now;
                    if (pressed == 0) continue;
                    if (_capture != null)
                        CompleteCapture("Pad:" + string.Join("+", Enumerable.Range(0, 16).Where(bit => (now & (1 << bit)) != 0 && PadNames[bit].Length > 0).Select(bit => PadNames[bit])));
                    foreach (var (b, k) in _padBindings)
                        if (k.PadButtons != 0 && (now & k.PadButtons) == k.PadButtons && (pressed & k.PadButtons) != 0) Fire(b);
                }
                // Manettes non-XInput (PlayStation, Switch Pro…) via Windows.Gaming.Input
                foreach (var c in Windows.Gaming.Input.RawGameController.RawGameControllers)
                {
                    if (c.ButtonCount == 0) continue;
                    any = true;
                    var buttons = new bool[c.ButtonCount];
                    c.GetCurrentReading(buttons, new Windows.Gaming.Input.GameControllerSwitchPosition[c.SwitchCount], new double[c.AxisCount]);
                    string key = c.NonRoamableId;
                    if (rawPrev.TryGetValue(key, out var prev) && prev.Length == buttons.Length)
                    {
                        for (int bi = 0; bi < buttons.Length; bi++)
                        {
                            if (!buttons[bi] || prev[bi]) continue;
                            if (_capture != null && !c.HardwareVendorId.Equals((ushort)0x045E)) CompleteCapture($"Pad:Btn{bi}");
                            foreach (var (b, k) in _padBindings) if (k.RawPadButton == bi) Fire(b);
                        }
                    }
                    rawPrev[key] = buttons;
                }
            }
            catch (Exception ex) { if (idle++ % 600 == 0) Log.Debug($"Manettes : {ex.Message}"); }
            // 60 Hz si une manette est branchée, sinon une vérification par seconde.
            Thread.Sleep(any || _capture != null ? 16 : 1000);
        }
    }

    public void Dispose()
    {
        _stop = true;
        if (_hwnd != IntPtr.Zero)
        {
            try { Invoke(() => { foreach (var id in _registered.Keys) UnregisterHotKey(_hwnd, id); }); } catch { }
            PostMessageW(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }
        _thread.Join(2000);
        _padThread?.Join(2000);
    }
}
