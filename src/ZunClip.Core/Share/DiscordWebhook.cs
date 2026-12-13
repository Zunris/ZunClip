using System.Net;
using System.Net.Http.Headers;
using ZunClip.Core.Infrastructure;

namespace ZunClip.Core.Share;

/// <summary>
/// Envoi d'un clip vers un salon Discord via un webhook que l'utilisateur a lui-même configuré.
/// Désactivé tant qu'aucune adresse n'est saisie ; rien n'est jamais envoyé sans un clic explicite sur « Partager ».
/// </summary>
public static class DiscordWebhook
{
    public static bool IsValidUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https"
        && (u.Host is "discord.com" or "discordapp.com" or "canary.discord.com" or "ptb.discord.com")
        && u.AbsolutePath.StartsWith("/api/webhooks/", StringComparison.Ordinal);

    public static async Task SendAsync(string webhookUrl, string file, string message, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!IsValidUrl(webhookUrl)) throw new UserFacingException("L'adresse du webhook Discord n'est pas valide (elle doit commencer par https://discord.com/api/webhooks/).");
        var fi = new FileInfo(file);
        if (!fi.Exists) throw new UserFacingException("Le fichier n'existe plus.");
        if (fi.Length > 10 * 1024 * 1024)
            throw new UserFacingException($"Le fichier fait {fi.Length / 1e6:0.0} Mo : Discord limite les webhooks à 10 Mo. Exportez-le d'abord avec la taille « 10 Mo (Discord) ».");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ZunClip/1.0");
        using var content = new MultipartFormDataContent();
        if (!string.IsNullOrWhiteSpace(message)) content.Add(new StringContent(message.Length > 1900 ? message[..1900] : message), "content");
        await using var fs = fi.OpenRead();
        var fileContent = new StreamContent(fs);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(fi.Extension.ToLowerInvariant() switch
        {
            ".mp4" => "video/mp4", ".webm" => "video/webm", ".gif" => "image/gif", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", _ => "application/octet-stream",
        });
        content.Add(fileContent, "files[0]", fi.Name);
        HttpResponseMessage resp;
        try { resp = await http.PostAsync(webhookUrl, content, ct); }
        catch (HttpRequestException ex) { throw new UserFacingException("Impossible de joindre Discord : vérifiez votre connexion Internet.", ex.Message, ex); }
        if (resp.StatusCode == HttpStatusCode.RequestEntityTooLarge) throw new UserFacingException("Discord refuse ce fichier : trop volumineux pour ce serveur.");
        if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized) throw new UserFacingException("Ce webhook n'existe plus. Recréez-le dans Discord puis collez la nouvelle adresse.");
        if (!resp.IsSuccessStatusCode) throw new UserFacingException($"Discord a refusé l'envoi (code {(int)resp.StatusCode}).");
        progress?.Report(1);
        Log.Info($"Clip partagé sur Discord : {fi.Name}");
    }
}
