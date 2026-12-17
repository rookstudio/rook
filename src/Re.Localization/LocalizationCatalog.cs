using System.Collections.ObjectModel;

namespace Re.Localization;

/// <summary>An immutable localization catalog: a normalized locale, the source locale it belongs
/// to, validated plain UI text templates keyed by dotted keys, optional provenance and a
/// deterministic content hash. Create catalogs through <see cref="Create"/> or
/// <see cref="LocalizationCatalogJson"/> so every invariant is enforced.</summary>
public sealed class LocalizationCatalog
{
    /// <summary>The catalog format version implemented by this assembly.</summary>
    public const int FormatVersion = 1;

    private readonly IReadOnlyDictionary<string, MessageTemplate> _templates;

    internal LocalizationCatalog(
        string locale,
        string sourceLocale,
        IReadOnlyDictionary<string, string> messages,
        IReadOnlyDictionary<string, MessageTemplate> templates,
        TranslationProvenance? provenance,
        string contentHash)
    {
        Locale = locale;
        SourceLocale = sourceLocale;
        Messages = messages;
        _templates = templates;
        Provenance = provenance;
        ContentHash = contentHash;
    }

    /// <summary>The normalized locale tag of this catalog's messages.</summary>
    public string Locale { get; }

    /// <summary>The normalized locale tag of the canonical source catalog.</summary>
    public string SourceLocale { get; }

    /// <summary>Raw ICU message templates keyed by validated dotted key, in ordinal order.</summary>
    public IReadOnlyDictionary<string, string> Messages { get; }

    /// <summary>Optional provenance envelope describing how this catalog was produced.</summary>
    public TranslationProvenance? Provenance { get; }

    /// <summary>SHA-256 hash of the canonical catalog content (format, locale, sourceLocale and
    /// messages), independent of provenance. This is the source catalog hash for a source
    /// catalog.</summary>
    public string ContentHash { get; }

    /// <summary>True when <see cref="Locale"/> equals <see cref="SourceLocale"/>.</summary>
    public bool IsSourceCatalog => string.Equals(Locale, SourceLocale, StringComparison.Ordinal);

    /// <summary>The source catalog hash this catalog is linked to: the declared provenance hash
    /// for a translation, or this catalog's own <see cref="ContentHash"/> for a source catalog
    /// without an explicit hash.</summary>
    public string? SourceHash => Provenance?.SourceHash ?? (IsSourceCatalog ? ContentHash : null);

    /// <summary>Validates and creates a catalog programmatically. Every message is checked for
    /// key syntax, plain-text policy and ICU syntax before the catalog is returned.</summary>
    /// <param name="locale">The catalog locale tag.</param>
    /// <param name="messages">Message templates keyed by dotted key.</param>
    /// <param name="sourceLocale">The canonical source locale tag; defaults to <c>en</c>.</param>
    /// <param name="provenance">Optional provenance envelope.</param>
    /// <param name="limits">Optional bounds; defaults to <see cref="LocalizationLimits.Default"/>.</param>
    public static LocalizationCatalogResult Create(
        string locale,
        IReadOnlyDictionary<string, string> messages,
        string sourceLocale = LocalizationLocale.DefaultSourceLocale,
        TranslationProvenance? provenance = null,
        LocalizationLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var effectiveLimits = limits ?? LocalizationLimits.Default;
        var diagnostics = new List<LocalizationDiagnostic>();

        if (!LocalizationLocale.TryNormalize(sourceLocale, out var normalizedSourceLocale))
        {
            return LocalizationCatalogResult.Failure(
            [
                new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.InvalidLocale,
                    $"Source locale '{sourceLocale}' is not a valid locale tag.",
                    Locale: sourceLocale),
            ]);
        }

        if (!LocalizationLocale.TryNormalize(locale, out var normalizedLocale))
        {
            return LocalizationCatalogResult.Failure(
            [
                new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.InvalidLocale,
                    $"Locale '{locale}' is not a valid locale tag.",
                    Locale: locale),
            ]);
        }

        if (messages.Count > effectiveLimits.MaxMessages)
        {
            return LocalizationCatalogResult.Failure(
            [
                new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.TooManyMessages,
                    $"Catalog has {messages.Count} messages; the limit is {effectiveLimits.MaxMessages}.",
                    Locale: normalizedLocale),
            ]);
        }

        var normalizedMessages = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var templates = new Dictionary<string, MessageTemplate>(StringComparer.Ordinal);
        foreach (var pair in messages)
        {
            if (!LocalizationRules.ValidateKey(pair.Key, effectiveLimits, diagnostics))
            {
                continue;
            }

            if (!MessageParser.TryParse(pair.Value, effectiveLimits, pair.Key, diagnostics, out var template))
            {
                continue;
            }

            if (normalizedMessages.ContainsKey(pair.Key))
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.DuplicateJsonKey,
                    $"Message key '{pair.Key}' appears more than once.",
                    Key: pair.Key));
                continue;
            }

            normalizedMessages.Add(pair.Key, pair.Value);
            templates.Add(pair.Key, template);
        }

        if (!LocalizationRules.TryNormalizeProvenance(
                provenance,
                effectiveLimits,
                diagnostics,
                normalizedLocale,
                out var normalizedProvenance))
        {
            normalizedProvenance = null;
        }

        if (diagnostics.Count > 0)
        {
            return LocalizationCatalogResult.Failure(diagnostics);
        }

        var contentHash = LocalizationCatalogJson.ComputeContentHash(
            normalizedLocale,
            normalizedSourceLocale,
            normalizedMessages);

        if (string.Equals(normalizedLocale, normalizedSourceLocale, StringComparison.Ordinal)
            && normalizedProvenance?.SourceHash is { } declaredHash
            && !string.Equals(declaredHash, contentHash, StringComparison.Ordinal))
        {
            return LocalizationCatalogResult.Failure(
            [
                new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.SourceHashMismatch,
                    $"Source catalog declares source hash '{declaredHash}' but its content hash is '{contentHash}'.",
                    Locale: normalizedLocale),
            ]);
        }

        var catalog = new LocalizationCatalog(
            normalizedLocale,
            normalizedSourceLocale,
            new ReadOnlyDictionary<string, string>(normalizedMessages),
            new ReadOnlyDictionary<string, MessageTemplate>(templates),
            normalizedProvenance,
            contentHash);
        return LocalizationCatalogResult.Success(catalog);
    }

    internal bool TryGetTemplate(string key, out MessageTemplate template) =>
        _templates.TryGetValue(key, out template!);
}
