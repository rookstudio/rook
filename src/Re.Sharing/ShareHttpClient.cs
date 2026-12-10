namespace Re.Sharing;

/// <summary>The redirect-safe HTTP client the sharing module uses for feeds. The host owns the
/// client's lifetime and disposal; sharing only reads profile documents through it.</summary>
public sealed class ShareHttpClient(HttpClient client)
{
    /// <summary>The configured client. It must not follow redirects behind the caller's back.</summary>
    public HttpClient Client { get; } =
        client ?? throw new ArgumentNullException(nameof(client));
}
