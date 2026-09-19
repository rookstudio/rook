namespace Re.Application.Metadata;

/// <summary>A metadata endpoint an ecosystem declares before an operation requests access.</summary>
public sealed record MetadataSourceDeclaration
{
    /// <summary>Creates a bounded source declaration.</summary>
    public MetadataSourceDeclaration(string id, Uri prefix, long maxResponseBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(prefix);
        if (!prefix.IsAbsoluteUri || prefix.Scheme is not ("http" or "https"))
            throw new ArgumentException("Metadata prefixes must be absolute HTTP(S) URIs.", nameof(prefix));
        if (!string.IsNullOrEmpty(prefix.UserInfo)
            || !string.IsNullOrEmpty(prefix.Query)
            || !string.IsNullOrEmpty(prefix.Fragment))
        {
            throw new ArgumentException(
                "Metadata prefixes cannot contain user info, queries, or fragments.",
                nameof(prefix));
        }
        if (MetadataUri.HasAmbiguousPathEncoding(prefix))
            throw new ArgumentException("Metadata prefixes contain an ambiguous encoded path.", nameof(prefix));
        if (maxResponseBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxResponseBytes));

        Id = id;
        Prefix = prefix;
        MaxResponseBytes = maxResponseBytes;
    }

    /// <summary>Stable source identifier.</summary>
    public string Id { get; }

    /// <summary>Authorized URI prefix.</summary>
    public Uri Prefix { get; }

    /// <summary>Maximum accepted response body size.</summary>
    public long MaxResponseBytes { get; }
}

internal static class MetadataUri
{
    public static bool IsWithin(Uri target, Uri prefix)
    {
        if (!target.IsAbsoluteUri || target.Scheme is not ("http" or "https"))
            return false;
        if (!string.IsNullOrEmpty(target.UserInfo)
            || !string.IsNullOrEmpty(target.Fragment)
            || HasAmbiguousPathEncoding(target))
        {
            return false;
        }
        if (!string.Equals(target.Scheme, prefix.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(target.IdnHost, prefix.IdnHost, StringComparison.OrdinalIgnoreCase)
            || target.Port != prefix.Port)
        {
            return false;
        }

        var allowed = prefix.AbsolutePath;
        var actual = target.AbsolutePath;
        if (actual.Equals(allowed, StringComparison.Ordinal))
            return true;
        if (!allowed.EndsWith('/'))
            allowed += "/";
        return actual.StartsWith(allowed, StringComparison.Ordinal);
    }

    public static string Safe(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
            return "[invalid-uri]";
        return uri.GetComponents(
            UriComponents.SchemeAndServer | UriComponents.Path,
            UriFormat.UriEscaped);
    }

    public static bool HasAmbiguousPathEncoding(Uri uri)
    {
        var path = uri.GetComponents(UriComponents.Path, UriFormat.UriEscaped);
        return path.Contains("%2f", StringComparison.OrdinalIgnoreCase)
            || path.Contains("%5c", StringComparison.OrdinalIgnoreCase)
            || path.Contains("%2e", StringComparison.OrdinalIgnoreCase);
    }
}
