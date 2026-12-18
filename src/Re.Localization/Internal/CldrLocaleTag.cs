namespace Re.Localization;

/// <summary>Maps a locale tag to CLDR data keys using deterministic parent-tag fallback.
/// Matching is case-insensitive and treats <c>_</c> as <c>-</c>; candidates are tried from the
/// full tag down to its language subtag (for example <c>pt-PT</c>, then <c>pt</c>).</summary>
internal static class CldrLocaleTag
{
    internal static IEnumerable<string> GetCandidates(string? localeTag)
    {
        if (string.IsNullOrEmpty(localeTag))
        {
            yield break;
        }

        var current = localeTag.Replace('_', '-').ToLowerInvariant();
        while (current.Length > 0)
        {
            yield return current;
            var separator = current.LastIndexOf('-');
            if (separator <= 0)
            {
                yield break;
            }

            current = current[..separator];
        }
    }
}
