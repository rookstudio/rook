using System.Buffers;
using System.Collections.ObjectModel;
using System.Text.Json;
using Re.Localization.Toolchain.Internal;

namespace Re.Localization.Toolchain;

/// <summary>One cached machine-translation batch for a target locale. The entry is only valid
/// for the declared source locale and source catalog content hash.</summary>
/// <param name="Locale">The normalized target locale.</param>
/// <param name="SourceLocale">The normalized source locale.</param>
/// <param name="SourceHash">The canonical source catalog content hash.</param>
/// <param name="Provider">The offline provider identifier.</param>
/// <param name="Model">The provider model identifier.</param>
/// <param name="Version">The provider model or pipeline version.</param>
/// <param name="Messages">Translated ICU templates keyed by source message key.</param>
public sealed record TranslationCacheEntry(
    string Locale,
    string SourceLocale,
    string SourceHash,
    string Provider,
    string Model,
    string Version,
    IReadOnlyDictionary<string, string> Messages);

/// <summary>Deterministic source-hash-keyed offline translation cache. Entries are unique per
/// target locale and carry the source catalog content hash; a lookup only returns an entry when
/// the target locale, source locale and source hash all match, so stale cache entries never
/// apply. Serialization uses fixed field order, sorted entries and sorted message keys.</summary>
public sealed class OfflineTranslationCache
{
    /// <summary>The cache document format version.</summary>
    public const int FormatVersion = 1;

    private static readonly HashSet<string> AllowedRootFields = new(StringComparer.Ordinal)
    {
        "format",
        "entries",
    };

    private static readonly HashSet<string> AllowedEntryFields = new(StringComparer.Ordinal)
    {
        "locale",
        "sourceLocale",
        "sourceHash",
        "provider",
        "model",
        "version",
        "messages",
    };

    private readonly IReadOnlyList<TranslationCacheEntry> _entries;

    /// <summary>The empty cache.</summary>
    public static OfflineTranslationCache Empty { get; } = new([]);

    private OfflineTranslationCache(IReadOnlyList<TranslationCacheEntry> entries)
    {
        _entries = entries;
    }

    /// <summary>Entries sorted by target locale.</summary>
    public IReadOnlyList<TranslationCacheEntry> Entries => _entries;

    /// <summary>Parses a UTF-8 cache document. Unknown fields, duplicate locales or keys,
    /// malformed values, invalid metadata and bound violations fail closed.</summary>
    public static ToolchainResult<OfflineTranslationCache> ParseUtf8(
        ReadOnlyMemory<byte> utf8Json,
        ToolchainLimits? limits = null)
    {
        var effective = limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);
        using var document = OfflineJson.ParseDocument(
            utf8Json,
            effective,
            "Translation cache",
            diagnostics,
            ToolchainDiagnosticCode.InvalidCache);
        if (document is null)
        {
            return ToolchainResult<OfflineTranslationCache>.Failure(diagnostics.ToList());
        }

        OfflineTranslationCache? cache;
        try
        {
            cache = ParseRoot(document.RootElement, effective, diagnostics);
        }
        catch (Exception exception) when (OfflineJson.IsDecodeFailure(exception))
        {
            OfflineJson.AddDecodeFailure(
                "Translation cache",
                diagnostics,
                ToolchainDiagnosticCode.InvalidCache);
            cache = null;
        }

        if (cache is null || diagnostics.HasDiagnostics)
        {
            return ToolchainResult<OfflineTranslationCache>.Failure(diagnostics.ToList());
        }

        return ToolchainResult<OfflineTranslationCache>.Success(cache);
    }

    /// <summary>Serializes the cache as deterministic canonical UTF-8 JSON.</summary>
    public byte[] SerializeUtf8()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, OfflineJson.CreateWriterOptions(indented: false)))
        {
            writer.WriteStartObject();
            writer.WriteNumber("format", FormatVersion);
            writer.WriteStartArray("entries");
            foreach (var entry in _entries.OrderBy(entry => entry.Locale, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("locale", entry.Locale);
                writer.WriteString("sourceLocale", entry.SourceLocale);
                writer.WriteString("sourceHash", entry.SourceHash);
                writer.WriteString("provider", entry.Provider);
                writer.WriteString("model", entry.Model);
                writer.WriteString("version", entry.Version);
                writer.WriteStartObject("messages");
                if (entry.Messages is not null)
                {
                    foreach (var key in entry.Messages.Keys.Order(StringComparer.Ordinal))
                    {
                        writer.WriteString(key, entry.Messages[key]);
                    }
                }

                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Finds the cache entry matching the target locale, source locale and source
    /// content hash. Returns null for stale or absent entries.</summary>
    public TranslationCacheEntry? FindFresh(
        string locale,
        string sourceLocale,
        string sourceHash)
    {
        foreach (var entry in _entries)
        {
            if (string.Equals(entry.Locale, locale, StringComparison.Ordinal)
                && string.Equals(entry.SourceLocale, sourceLocale, StringComparison.Ordinal)
                && string.Equals(entry.SourceHash, sourceHash, StringComparison.Ordinal))
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>Returns a new cache with <paramref name="entry"/> replacing any entry for the
    /// same target locale. Entries remain sorted by locale and message keys are copied in sorted
    /// order.</summary>
    public OfflineTranslationCache WithEntry(TranslationCacheEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var sortedMessages = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (entry.Messages is not null)
        {
            foreach (var pair in entry.Messages)
            {
                sortedMessages[pair.Key] = pair.Value;
            }
        }

        var normalized = new TranslationCacheEntry(
            entry.Locale,
            entry.SourceLocale,
            entry.SourceHash,
            entry.Provider,
            entry.Model,
            entry.Version,
            new ReadOnlyDictionary<string, string>(sortedMessages));
        var entries = new List<TranslationCacheEntry>(_entries.Count + 1);
        foreach (var existing in _entries)
        {
            if (!string.Equals(existing.Locale, normalized.Locale, StringComparison.Ordinal))
            {
                entries.Add(existing);
            }
        }

        entries.Add(normalized);
        entries.Sort((left, right) => StringComparer.Ordinal.Compare(left.Locale, right.Locale));
        return new OfflineTranslationCache(new ReadOnlyCollection<TranslationCacheEntry>(entries.ToArray()));
    }

    private static OfflineTranslationCache? ParseRoot(
        JsonElement root,
        ToolchainLimits limits,
        DiagnosticBag diagnostics)
    {
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (!TryReadObject(root, AllowedRootFields, "Translation cache", diagnostics, out fields))
        {
            return null;
        }

        if (!OfflineJson.TryReadFormat(
                fields,
                "Translation cache",
                diagnostics,
                ToolchainDiagnosticCode.InvalidCache))
        {
            return null;
        }

        if (!fields.TryGetValue("entries", out var entriesElement))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidCache,
                "Translation cache requires an 'entries' field.");
            return null;
        }

        if (entriesElement.ValueKind != JsonValueKind.Array)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidCache,
                "Translation cache field 'entries' must be a JSON array.");
            return null;
        }

        var maxLocales = limits.EffectiveMaxLocales;
        var entries = new List<TranslationCacheEntry>();
        var seenLocales = new HashSet<string>(StringComparer.Ordinal);
        var count = 0;
        foreach (var element in entriesElement.EnumerateArray())
        {
            count++;
            if (count > maxLocales)
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.LimitExceeded,
                    $"Translation cache contains more than {maxLocales} locale entries.");
                return null;
            }

            var entry = ParseEntry(element, limits, diagnostics);
            if (entry is null)
            {
                return null;
            }

            if (!seenLocales.Add(entry.Locale))
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidCache,
                    $"Translation cache contains locale '{entry.Locale}' more than once.",
                    locale: entry.Locale);
                return null;
            }

            entries.Add(entry);
        }

        entries.Sort((left, right) => StringComparer.Ordinal.Compare(left.Locale, right.Locale));
        return new OfflineTranslationCache(new ReadOnlyCollection<TranslationCacheEntry>(entries.ToArray()));
    }

    private static TranslationCacheEntry? ParseEntry(
        JsonElement element,
        ToolchainLimits limits,
        DiagnosticBag diagnostics)
    {
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (!TryReadObject(element, AllowedEntryFields, "Translation cache entry", diagnostics, out fields))
        {
            return null;
        }

        if (!OfflineJson.TryReadRequiredString(fields, "locale", "Translation cache entry", diagnostics, ToolchainDiagnosticCode.InvalidCache, out var localeRaw)
            || !OfflineJson.TryReadRequiredString(fields, "sourceLocale", "Translation cache entry", diagnostics, ToolchainDiagnosticCode.InvalidCache, out var sourceLocaleRaw)
            || !OfflineJson.TryReadRequiredString(fields, "sourceHash", "Translation cache entry", diagnostics, ToolchainDiagnosticCode.InvalidCache, out var sourceHashRaw)
            || !OfflineJson.TryReadRequiredString(fields, "provider", "Translation cache entry", diagnostics, ToolchainDiagnosticCode.InvalidCache, out var providerRaw)
            || !OfflineJson.TryReadRequiredString(fields, "model", "Translation cache entry", diagnostics, ToolchainDiagnosticCode.InvalidCache, out var modelRaw)
            || !OfflineJson.TryReadRequiredString(fields, "version", "Translation cache entry", diagnostics, ToolchainDiagnosticCode.InvalidCache, out var versionRaw))
        {
            return null;
        }

        if (!fields.TryGetValue("messages", out var messagesElement))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidCache,
                "Translation cache entry requires a 'messages' field.");
            return null;
        }

        var valid = true;
        valid &= OfflineJson.TryNormalizeLocale(localeRaw, "locale", "Translation cache entry", diagnostics, out var locale);
        valid &= OfflineJson.TryNormalizeLocale(sourceLocaleRaw, "sourceLocale", "Translation cache entry", diagnostics, out var sourceLocale);
        valid &= OfflineJson.TryValidateSourceHash(sourceHashRaw, "Translation cache entry", diagnostics, out var sourceHash);
        valid &= OfflineJson.ValidateProviderMetadata(providerRaw, modelRaw, versionRaw, limits, diagnostics);
        valid &= OfflineJson.TryReadMessages(
            messagesElement,
            limits,
            "Translation cache entry",
            diagnostics,
            ToolchainDiagnosticCode.InvalidCache,
            out var messages);
        if (!valid)
        {
            return null;
        }

        return new TranslationCacheEntry(
            locale!,
            sourceLocale!,
            sourceHash!,
            providerRaw!,
            modelRaw!,
            versionRaw!,
            messages);
    }

    private static bool TryReadObject(
        JsonElement element,
        HashSet<string> allowedFields,
        string label,
        DiagnosticBag diagnostics,
        out Dictionary<string, JsonElement> fields)
    {
        fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(ToolchainDiagnosticCode.InvalidCache, $"{label} must be a JSON object.");
            return false;
        }

        foreach (var property in element.EnumerateObject())
        {
            var name = property.Name;
            if (OfflineJson.ContainsUnpairedSurrogate(name))
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidCache,
                    $"{label} contains an invalid Unicode property name.");
                return false;
            }

            if (!fields.TryAdd(name, property.Value))
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidCache,
                    $"{label} contains field '{name}' more than once.");
                return false;
            }

            if (!allowedFields.Contains(name))
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidCache,
                    $"{label} contains unknown field '{name}'.");
                return false;
            }
        }

        return true;
    }
}
