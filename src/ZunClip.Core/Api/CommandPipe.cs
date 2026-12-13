using System.IO.Pipes;
using System.Text;
using ZunClip.Core.Infrastructure;

namespace ZunClip.Core.Api;

/// <summary>
/// Canal local (tube nommé, accessible uniquement à l'utilisateur courant) pour piloter l'application
/// déjà lancée : ligne de commande, macros AutoHotkey, Stream Deck (via « zunclip-cli save »).
/// </summary>
public static class CommandPipe
{
    /// <summary>ZUNCLIP_INSTANCE (tests) : instance séparée, sans parler au ZunClip ouvert.</summary>
    public static string PipeName => $"ZunClip-{Environment.UserName}{Environment.GetEnvironmentVariable("ZUNCLIP_INSTANCE")}";

    /// <summary>Envoie une commande (« save », « save 60 », « record »…) à l'instance en cours.</summary>
    public static async Task<bool> SendAsync(string command, int timeoutMs = 1500)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(timeoutMs);
            var data = Encoding.UTF8.GetBytes(command + "\n");
            await client.WriteAsync(data);
            await client.FlushAsync();
            var buf = new byte[1024];
            int n = await client.ReadAsync(buf);
            var answer = Encoding.UTF8.GetString(buf, 0, n).Trim();
            Console.WriteLine(answer);
            return answer.StartsWith("ok", StringComparison.OrdinalIgnoreCase);
        }
        catch (TimeoutException)
        {
            Console.WriteLine("ZunClip n'est pas lancé.");
            return false;
        }
    }

    /// <summary>Serveur : appelle <paramref name="handler"/> pour chaque commande reçue et renvoie sa réponse.</summary>
    public static void Serve(Func<string, string> handler, CancellationToken ct)
    {
        var t = new Thread(() =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    server.WaitForConnectionAsync(ct).GetAwaiter().GetResult();
                    var buf = new byte[1024];
                    int n = server.Read(buf, 0, buf.Length);
                    var cmd = Encoding.UTF8.GetString(buf, 0, n).Trim();
                    string answer;
                    try { answer = handler(cmd); } catch (Exception ex) { answer = "erreur : " + ex.Message; }
                    server.Write(Encoding.UTF8.GetBytes(answer + "\n"));
                    server.Flush();
                    server.WaitForPipeDrain();
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { Log.Debug($"Tube de commandes : {ex.Message}"); Thread.Sleep(200); }
            }
        }) { IsBackground = true, Name = "Tube de commandes" };
        t.Start();
    }
}
