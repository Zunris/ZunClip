using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZunClip.Core.Infrastructure;

namespace ZunClip.Core.Api;

/// <summary>
/// API locale optionnelle (désactivée par défaut) pour Stream Deck, AutoHotkey, Touch Portal…
/// Écoute UNIQUEMENT sur 127.0.0.1 : rien n'est accessible depuis le réseau. Chaque requête doit porter le jeton
/// (en-tête « Authorization: Bearer … » ou paramètre « ?jeton=… »).
///
///   POST /api/clip?secondes=30      sauvegarder un clip
///   POST /api/enregistrement        démarrer / arrêter l'enregistrement
///   POST /api/capture               capture d'écran
///   POST /api/marqueur              poser un marqueur
///   POST /api/micro                 couper / réactiver le micro
///   POST /api/buffer                activer / désactiver le buffer
///   GET  /api/etat                  état en JSON
///   GET  /api/evenements            WebSocket : événements en direct (JSON)
/// </summary>
public sealed class LocalApi : IDisposable
{
    private readonly TcpListener _listener;
    private readonly string _token;
    private readonly Func<string, IReadOnlyDictionary<string, string>, object?> _handler;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<WebSocketClient> _sockets = new();

    public int Port { get; }

    /// <param name="handler">Reçoit (commande, paramètres) et renvoie un objet sérialisé en JSON.</param>
    public LocalApi(int port, string token, Func<string, IReadOnlyDictionary<string, string>, object?> handler)
    {
        Port = port;
        _token = token;
        _handler = handler;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        _ = AcceptLoop();
        Log.Info($"API locale active sur http://127.0.0.1:{port}");
    }

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    private async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { return; }
            _ = Task.Run(() => Handle(client));
        }
    }

    private async Task Handle(TcpClient client)
    {
        bool keep = false;
        try
        {
            client.ReceiveTimeout = 5000;
            var stream = client.GetStream();
            var header = await ReadHeader(stream);
            if (header == null) return;
            var lines = header.Split("\r\n");
            var first = lines[0].Split(' ');
            if (first.Length < 2) return;
            string method = first[0], target = first[1];
            var headers = lines.Skip(1).Where(l => l.Contains(':'))
                .Select(l => (l[..l.IndexOf(':')].Trim().ToLowerInvariant(), l[(l.IndexOf(':') + 1)..].Trim()))
                .GroupBy(h => h.Item1).ToDictionary(g => g.Key, g => g.First().Item2);
            var (path, query) = SplitTarget(target);

            // Protection contre les pages web malveillantes (DNS rebinding / CSRF) : hôte local et origine absente ou locale.
            if (headers.TryGetValue("host", out var host) && !(host.StartsWith("127.0.0.1") || host.StartsWith("localhost")))
            { await Respond(stream, 403, new { erreur = "Hôte refusé" }); return; }
            if (headers.TryGetValue("origin", out var origin) && origin != "null" && !origin.StartsWith("http://127.0.0.1") && !origin.StartsWith("http://localhost"))
            { await Respond(stream, 403, new { erreur = "Origine refusée" }); return; }

            string? token = headers.TryGetValue("authorization", out var auth) && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth[7..].Trim()
                : query.TryGetValue("jeton", out var q) ? q : query.TryGetValue("token", out var q2) ? q2 : null;
            if (token == null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(_token)))
            { await Respond(stream, 401, new { erreur = "Jeton manquant ou invalide (voir Paramètres → Intégrations)" }); return; }

            if (path == "/api/evenements" && headers.TryGetValue("upgrade", out var up) && up.Equals("websocket", StringComparison.OrdinalIgnoreCase))
            {
                var key = headers.GetValueOrDefault("sec-websocket-key") ?? "";
                var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                var resp = $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(resp));
                var ws = new WebSocketClient(client, stream);
                lock (_sockets) _sockets.Add(ws);
                keep = true;
                _ = ws.ReadUntilClosed(() => { lock (_sockets) _sockets.Remove(ws); });
                return;
            }

            if (!path.StartsWith("/api/")) { await Respond(stream, 404, new { erreur = "Inconnu" }); return; }
            string cmd = path[5..].Trim('/');
            if (method == "OPTIONS") { await Respond(stream, 204, null); return; }
            object? result;
            try { result = _handler(cmd, query); }
            catch (UserFacingException ex) { await Respond(stream, 409, new { erreur = ex.Message }); return; }
            if (result == null) { await Respond(stream, 404, new { erreur = $"Commande inconnue : {cmd}" }); return; }
            await Respond(stream, 200, result);
        }
        catch (Exception ex) { Log.Debug($"API locale : {ex.Message}"); }
        finally { if (!keep) client.Dispose(); }
    }

    private static async Task<string?> ReadHeader(NetworkStream s)
    {
        var buf = new byte[8192];
        int n = 0;
        while (n < buf.Length)
        {
            int r = await s.ReadAsync(buf.AsMemory(n));
            if (r == 0) return null;
            n += r;
            var text = Encoding.ASCII.GetString(buf, 0, n);
            int end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end >= 0) return text[..end];
        }
        return null;
    }

    private static (string, Dictionary<string, string>) SplitTarget(string target)
    {
        var q = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int i = target.IndexOf('?');
        if (i < 0) return (target, q);
        foreach (var part in target[(i + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            q[Uri.UnescapeDataString(kv[0])] = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : "";
        }
        return (target[..i], q);
    }

    private static async Task Respond(NetworkStream s, int code, object? body)
    {
        var json = body == null ? "" : JsonSerializer.Serialize(body);
        var bytes = Encoding.UTF8.GetBytes(json);
        string status = code switch { 200 => "OK", 204 => "No Content", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", _ => "Conflict" };
        var head = $"HTTP/1.1 {code} {status}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n";
        await s.WriteAsync(Encoding.ASCII.GetBytes(head));
        await s.WriteAsync(bytes);
    }

    /// <summary>Diffuse un événement à tous les clients WebSocket connectés.</summary>
    public void Broadcast(object evt)
    {
        var data = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(evt));
        WebSocketClient[] list;
        lock (_sockets) list = _sockets.ToArray();
        foreach (var ws in list) ws.Send(data);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        lock (_sockets) foreach (var s in _sockets) s.Close();
    }

    private sealed class WebSocketClient
    {
        private readonly TcpClient _c;
        private readonly NetworkStream _s;
        private readonly object _w = new();
        public WebSocketClient(TcpClient c, NetworkStream s) { _c = c; _s = s; _c.ReceiveTimeout = 0; }

        public void Send(byte[] payload)
        {
            try
            {
                lock (_w)
                {
                    var head = new List<byte> { 0x81 };
                    if (payload.Length < 126) head.Add((byte)payload.Length);
                    else if (payload.Length < 65536) { head.Add(126); head.Add((byte)(payload.Length >> 8)); head.Add((byte)payload.Length); }
                    else { head.Add(127); for (int i = 7; i >= 0; i--) head.Add((byte)((long)payload.Length >> (8 * i))); }
                    _s.Write(head.ToArray());
                    _s.Write(payload);
                }
            }
            catch { Close(); }
        }

        public async Task ReadUntilClosed(Action onClose)
        {
            var buf = new byte[1024];
            try { while (await _s.ReadAsync(buf) > 0) { if ((buf[0] & 0x0F) == 0x8) break; } }
            catch { }
            onClose();
            Close();
        }

        public void Close() { try { _c.Dispose(); } catch { } }
    }
}
