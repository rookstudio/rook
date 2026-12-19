using System.Globalization;
using Re.GameKit;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Module.Sdk;

namespace Re.Modules;

/// <summary>One independently published registry in the signed root index. The registry document
/// itself lists the modules that publisher offers; the index only routes discovery to it.</summary>
public sealed record ModuleRegistryIndexEntry(
    string Id,
    string DisplayName,
    string Url,
    string Publisher,
    string Tier = ModuleRegistryIndex.OfficialTier,
    string? Sha256 = null,
    IReadOnlyList<string>? Tags = null,
    string? Homepage = null)
{
    /// <summary>The registry URL the loader actually fetched, relative roots resolved.</summary>
    [JsonIgnore]
    public string? Origin { get; init; }
}

/// <summary>The signed root document. It is intentionally small and stable: adding a game means
/// publishing its own registry and adding one line here, not rebuilding the launcher.</summary>
public sealed record ModuleRegistryIndexDocument(
    int SchemaVersion = ModuleRegistryIndex.CurrentSchemaVersion,
    string Kind = ModuleRegistryIndex.Kind,
    string Name = "",
    DateTimeOffset IssuedAt = default,
    DateTimeOffset ExpiresAt = default,
    IReadOnlyList<ModuleRegistryIndexEntry>? Registries = null,
    string SignatureAlgorithm = ModuleTrustVerifier.SignatureAlgorithm,
    string? Signature = null)
{
    /// <summary>The canonical UTF-8 text a publisher signs. Entries are sorted by id and their tags
    /// are sorted before joining; all text fields reject tabs and newlines.</summary>
    public string Canonical()
    {
        var builder = new StringBuilder();
        builder.Append(Kind).Append('\n')
            .Append(SchemaVersion.ToString(CultureInfo.InvariantCulture)).Append('\n')
            .Append(Name).Append('\n')
            .Append(IssuedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))
            .Append('\n')
            .Append(ExpiresAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))
            .Append('\n');

        foreach (var registry in (Registries ?? [])
                     .OrderBy(registry => registry.Id ?? string.Empty, StringComparer.Ordinal))
        {
            var tags = string.Join(",", (registry.Tags ?? []).Order(StringComparer.Ordinal));
            builder.Append(registry.Id ?? string.Empty).Append('\t')
                .Append(registry.DisplayName ?? string.Empty).Append('\t')
                .Append(registry.Url ?? string.Empty).Append('\t')
                .Append(registry.Publisher ?? string.Empty).Append('\t')
                .Append(registry.Tier ?? string.Empty).Append('\t')
                .Append((registry.Sha256 ?? string.Empty).ToLowerInvariant()).Append('\t')
                .Append(tags).Append('\t')
                .Append(registry.Homepage ?? string.Empty).Append('\n');
        }

        return builder.ToString();
    }

    public byte[] CanonicalBytes() => Encoding.UTF8.GetBytes(Canonical());
}

/// <summary>A verified registry index. The index carries routing and publisher identity; module
/// metadata stays in each publisher's registry document.</summary>
public sealed class ModuleRegistryIndex
{
    public const string Kind = "re.module-registry-index";
    public const int CurrentSchemaVersion = 2;
    public const string OfficialTier = "official";
    public const string CommunityTier = "community";

    private ModuleRegistryIndex(
        ModuleRegistryIndexDocument document,
        string source,
        bool stale)
    {
        Document = document;
        Source = source;
        Stale = stale;
    }

    public ModuleRegistryIndexDocument Document { get; }

    /// <summary>The path or URL the index came from; relative registry URLs resolve against it.</summary>
    public string Source { get; }

    public bool Stale { get; }

    public static ModuleRegistryIndex? LoadFile(
        string path,
        IReadOnlyList<ModuleTrustKeyMaterial>? keys,
        bool allowUnsigned,
        int offlineGraceDays,
        DateTimeOffset now,
        out string? error)
    {
        try
        {
            return Load(
                RegularFile.ReadAllText(path),
                Path.GetFullPath(path),
                keys,
                allowUnsigned,
                offlineGraceDays,
                now,
                out error);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            error = $"Module registry index '{path}' could not be read: {exception.Message}";
            return null;
        }
    }

    /// <summary>Loads a registry index from a file and verifies it against a single key.</summary>
    public static ModuleRegistryIndex? LoadFile(
        string path,
        ECDsa? key,
        bool allowUnsigned,
        int offlineGraceDays,
        DateTimeOffset now,
        out string? error) =>
        LoadFile(
            path,
            SingleKey(key),
            allowUnsigned,
            offlineGraceDays,
            now,
            out error);

    public static ModuleRegistryIndex? Load(
        string json,
        string source,
        IReadOnlyList<ModuleTrustKeyMaterial>? keys,
        bool allowUnsigned,
        int offlineGraceDays,
        DateTimeOffset now,
        out string? error)
    {
        error = null;
        if (!StrictJson.TryParseObject(
                json,
                $"Module registry index '{source}'",
                out var shape,
                out var shapeError))
        {
            error = shapeError;
            return null;
        }
        using (shape)
        {
            var schemaProperties = StrictJson.CountProperty(shape!.RootElement, "schemaVersion");
            if (schemaProperties != 1)
            {
                error = schemaProperties == 0
                    ? $"Module registry index '{source}' is missing schemaVersion."
                    : $"Module registry index '{source}' contains duplicate schemaVersion properties.";
                return null;
            }
        }
        ModuleRegistryIndexDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<ModuleRegistryIndexDocument>(
                json,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                });
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            error = $"Module registry index '{source}' could not be read: {exception.Message}";
            return null;
        }

        if (document is null)
        {
            error = $"Module registry index '{source}' is empty.";
            return null;
        }

        if (!string.Equals(document.Kind, Kind, StringComparison.Ordinal)
            || document.SchemaVersion != CurrentSchemaVersion)
        {
            error = $"Module registry index '{source}' declares kind '{document.Kind}' schema "
                + $"{document.SchemaVersion}; this host speaks '{Kind}' schema "
                + $"{CurrentSchemaVersion}.";
            return null;
        }

        if (string.IsNullOrWhiteSpace(document.Name)
            || !SafeText(document.Name, 120)
            || document.IssuedAt == default
            || document.ExpiresAt == default
            || document.ExpiresAt <= document.IssuedAt)
        {
            error = $"Module registry index '{source}' needs a name and an ordered "
                + "issuedAt/expiresAt pair.";
            return null;
        }

        if (offlineGraceDays < 0)
        {
            error = $"Module registry index '{source}' has a negative offline grace period.";
            return null;
        }

        if (!string.Equals(
                document.SignatureAlgorithm,
                ModuleTrustVerifier.SignatureAlgorithm,
                StringComparison.OrdinalIgnoreCase))
        {
            error = $"Module registry index '{source}' uses signature algorithm "
                + $"'{document.SignatureAlgorithm}'; this host speaks "
                + $"'{ModuleTrustVerifier.SignatureAlgorithm}'.";
            return null;
        }

        if (string.IsNullOrWhiteSpace(document.Signature))
        {
            if (!allowUnsigned)
            {
                error = $"Module registry index '{source}' is unsigned and pinned trust requires "
                    + "a signature.";
                return null;
            }
        }
        else if (keys is not { Count: > 0 })
        {
            error = $"Module registry index '{source}' is signed, but no registry trust key is "
                + "configured.";
            return null;
        }
        else
        {
            var signatureError = VerifySignature(
                keys!,
                document.CanonicalBytes(),
                document.Signature);
            if (signatureError is not null)
            {
                error = $"Module registry index '{source}' signature is invalid: {signatureError}";
                return null;
            }
        }

        var registries = document.Registries ?? [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var registry in registries)
        {
            var entryError = ValidateEntry(registry);
            if (entryError is not null)
            {
                error = $"Module registry index '{source}': {entryError}";
                return null;
            }

            if (!seen.Add(registry.Id))
            {
                error = $"Module registry index '{source}' contains registry '{registry.Id}' twice.";
                return null;
            }
        }

        if (registries.Count == 0)
        {
            error = $"Module registry index '{source}' lists no registries.";
            return null;
        }

        var stale = document.ExpiresAt + TimeSpan.FromDays(offlineGraceDays) < now;
        if (stale)
        {
            error = $"Module registry index '{source}' expired more than {offlineGraceDays} days "
                + "ago; refresh it before installing.";
            return null;
        }

        return new ModuleRegistryIndex(document, source, stale);
    }

    /// <summary>Parses and verifies a registry index document against a single key.</summary>
    public static ModuleRegistryIndex? Load(
        string json,
        string source,
        ECDsa? key,
        bool allowUnsigned,
        int offlineGraceDays,
        DateTimeOffset now,
        out string? error) =>
        Load(
            json,
            source,
            SingleKey(key),
            allowUnsigned,
            offlineGraceDays,
            now,
            out error);

    private static IReadOnlyList<ModuleTrustKeyMaterial>? SingleKey(ECDsa? key)
    {
        if (key is null)
            return null;
        return
        [
            new ModuleTrustKeyMaterial(
                "default",
                key,
                ModuleTrustVerifier.ComputeSignerHash(key)),
        ];
    }

    /// <summary>Verifies a document signature against every key in order; the first match wins.</summary>
    private static string? VerifySignature(
        IReadOnlyList<ModuleTrustKeyMaterial> keys,
        byte[] data,
        string? signature)
    {
        string? lastError = null;
        foreach (var key in keys)
        {
            lastError = ModuleTrustVerifier.VerifySignature(key.Key, data, signature);
            if (lastError is null)
                return null;
        }

        return keys.Count == 1
            ? lastError
            : $"does not match any of the {keys.Count} configured trust keys: {lastError}";
    }

    /// <summary>Resolves one registry URL against the index source.</summary>
    public string ResolveRegistryUrl(ModuleRegistryIndexEntry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var url = registry.Url;
        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute)
            && (absolute.Scheme is "https" or "http" or "file"))
        {
            return absolute.ToString();
        }

        if (Uri.TryCreate(Source, UriKind.Absolute, out var sourceUri)
            && sourceUri.Scheme is "https" or "http" or "file")
        {
            return new Uri(sourceUri, url).ToString();
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(Source))
            ?? Directory.GetCurrentDirectory();
        return Path.GetFullPath(
            Path.Combine(directory, url.Replace('/', Path.DirectorySeparatorChar)));
    }

    private static string? ValidateEntry(ModuleRegistryIndexEntry registry)
    {
        if (!IsSafeId(registry.Id))
            return $"registry id '{registry.Id}' is not a safe id.";
        if (!SafeText(registry.DisplayName, 120) || string.IsNullOrWhiteSpace(registry.DisplayName))
            return $"registry '{registry.Id}' needs a display name.";
        if (!SafeText(registry.Publisher, 120) || string.IsNullOrWhiteSpace(registry.Publisher))
            return $"registry '{registry.Id}' needs a publisher.";
        if (registry.Tier is not (OfficialTier or CommunityTier))
            return $"registry '{registry.Id}' has unknown tier '{registry.Tier}'.";
        if (string.IsNullOrWhiteSpace(registry.Url)
            || registry.Url.Length > 2048
            || !SafeText(registry.Url, 2048)
            || !IsRegistryUrl(registry.Url))
            return $"registry '{registry.Id}' needs a usable http(s), file or relative URL.";
        if (!IsSha256(registry.Sha256))
            return $"registry '{registry.Id}' requires a 64-character sha256 digest in schema 2.";
        if (registry.Tags is { Count: > 16 })
            return $"registry '{registry.Id}' declares more than 16 tags.";
        foreach (var tag in registry.Tags ?? [])
        {
            if (!IsTag(tag))
                return $"registry '{registry.Id}' has an invalid tag '{tag}'.";
        }

        if (registry.Homepage is { Length: > 2048 } || !SafeText(registry.Homepage))
            return $"registry '{registry.Id}' has an invalid homepage.";
        return null;
    }

    private static bool IsRegistryUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var absolute)
            ? absolute.Scheme is "https" or "http" or "file"
            : Uri.TryCreate(url, UriKind.Relative, out _);

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static bool IsSafeId(string? id) =>
        id is { Length: > 0 and <= 64 }
        && char.IsAsciiLetterOrDigit(id[0])
        && id.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');

    private static bool SafeText(string? text, int maximumLength = int.MaxValue) =>
        text is null
        || (text.Length <= maximumLength
            && !text.Any(character => character is '\t' or '\r' or '\n' || char.IsControl(character)));

    private static bool IsTag(string? tag) =>
        tag is { Length: > 0 and <= 32 }
        && char.IsAsciiLetterLower(tag[0])
        && tag.All(character => char.IsAsciiLetterLower(character)
            || char.IsAsciiDigit(character)
            || character is '-' or '.');
}
