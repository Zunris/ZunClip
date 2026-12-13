namespace ZunClip.Core.Infrastructure;

/// <summary>
/// Erreur destinée à être affichée telle quelle à l'utilisateur : le message est en français
/// et explique quoi faire. Le détail technique part dans les logs.
/// </summary>
public sealed class UserFacingException : Exception
{
    public string? TechnicalDetail { get; }

    public UserFacingException(string messageFr, string? technicalDetail = null, Exception? inner = null)
        : base(messageFr, inner)
    {
        TechnicalDetail = technicalDetail;
    }
}
