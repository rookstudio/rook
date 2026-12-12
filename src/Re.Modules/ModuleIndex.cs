using System.Globalization;
using Re.GameKit;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Re.Modules;

/// <summary>One package in a signed module index. <see cref="Path"/> is relative to the index file;
/// <see cref="Sha256"/> covers the package's <c>module.json</c>, while the manifest's own digest and
/// signature cover the assembly.</summary>
public sealed record ModuleIndexEntry(
    string Id,
    string Version,
    string Path,
    string Sha256,
    IReadOnlyList<ModuleIndexDependency>? Dependencies = null);

/// <summary>A dependency selector in an index entry.</summary>
public sealed record ModuleIndexDependency(string Id, string Range);

/// <summary>The signed index document. Its signature covers the canonical text of every entry,
/// including the package manifest digest and dependency ranges.</summary>
public sealed record ModuleIndexDocument(
    int SchemaVersion = 1,
    string Kind = ModuleIndex.Kind,
    DateTimeOffset IssuedAt = default,
    DateTimeOffset ExpiresAt = default,
    IReadOnlyList<ModuleIndexEntry>? Modules = null,
    string SignatureAlgorithm = ModuleTrustVerifier.SignatureAlgorithm,
    string? Signature = null)
{
    /// <summary>The exact bytes a publisher signs.</summary>
    public string Canonical()
    {
        var builder = new StringBuilder();
        builder.Append(Kind).Append('\n')
            .Append(SchemaVersion.ToString(CultureInfo.InvariantCulture)).Append('\n')
            .Append(IssuedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))
            .Append('\n')
            .Append(ExpiresAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))
            .Append('\n');
        foreach (var entry in (Modules ?? [])
                     .OrderBy(entry => entry.Id ?? string.Empty, StringComparer.Ordinal)
                     .ThenBy(entry => entry.Version ?? string.Empty, StringComparer.Ordinal))
        {
            builder.Append(entry.Id ?? string.Empty).Append('\t')
                .Append(entry.Version ?? string.Empty).Append('\t')
                .Append(entry.Path ?? string.Empty).Append('\t')
                .Append((entry.Sha256 ?? string.Empty).ToLowerInvariant()).Append('\t');
            builder.Append(string.Join(
                ",",
                (entry.Dependencies ?? [])
                    .OrderBy(dependency => dependency.Id ?? string.Empty, StringComparer.Ordinal)
                    .Select(dependency => (dependency.Id ?? string.Empty) + "="
                        + (dependency.Range ?? string.Empty))));
            builder.Append('\n');
        }

        return builder.ToString();
    }

    /// <inheritdoc />
    public byte[] CanonicalBytes() => Encoding.UTF8.GetBytes(Canonical());
}

/// <summary>A resolved package directory, in dependency-first order.</summary>
public sealed record ModuleIndexPackage(
    string Id,
    string Version,
    string Directory,
    string ManifestSha256,
    ModuleIndexEntry Entry);

/// <summary>A resolved install set and the index it came from.</summary>
public sealed record ModuleIndexResolution(
    string IndexPath,
    IReadOnlyList<ModuleIndexPackage> Packages,
    bool Stale);

/// <summary>A signed local package index and its dependency resolver. This is deliberately a
/// signed artifact separate from <c>module.json</c>: adding dependencies to the manifest would
/// change the signed manifest payload and force every package to re-sign.</summary>
public sealed class ModuleIndex
{
    /// <summary>The document kind marker.</summary>
    public const string Kind = "re.module-index";

    /// <summary>The newest index schema this host understands.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>The verified document and its source directory.</summary>
    public ModuleIndexDocument Document { get; }

    /// <summary>The index file path.</summary>
    public string Path { get; }

    /// <summary>The directory package paths are relative to.</summary>
    public string Directory { get; }

    /// <summary>True when the index is past <c>ExpiresAt</c> but inside the offline grace.</summary>
    public bool Stale { get; }

    private ModuleIndex(ModuleIndexDocument document, string path, string directory, bool stale)
    {
        Document = document;
        Path = path;
        Directory = directory;
        Stale = stale;
    }

    /// <summary>Loads and verifies an index with the configured pinned key.</summary>
    public static ModuleIndex? Load(
        string path,
        ModuleTrustPolicy policy,
        DateTimeOffset now,
        out string? error)
    {
        error = null;
        using var keys = ModuleTrustVerifier.LoadPolicyKeys(policy, out var keyError);
        if (keys.Keys.Count == 0)
        {
            error = keyError ?? "a signed module index requires a trust public key.";
            return null;
        }

        return LoadCore(path, keys.Keys, policy.OfflineGraceDays, now, out error);
    }

    /// <summary>Loads and verifies an index against a key (used by tests and publishers).</summary>
    public static ModuleIndex? Load(
        string path,
        ECDsa key,
        int offlineGraceDays,
        DateTimeOffset now,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(key);
        return LoadCore(
            path,
            [new ModuleTrustKeyMaterial("default", key, ModuleTrustVerifier.ComputeSignerHash(key))],
            offlineGraceDays,
            now,
            out error);
    }

    private static ModuleIndex? LoadCore(
        string path,
        IReadOnlyList<ModuleTrustKeyMaterial> keys,
        int offlineGraceDays,
        DateTimeOffset now,
        out string? error)
    {
        error = null;
        ModuleIndexDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<ModuleIndexDocument>(
                RegularFile.ReadAllText(path),
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                });
        }
        catch (Exception exception) when (exception is IOException
            or JsonException
            or UnauthorizedAccessException)
        {
            error = $"Module index '{path}' could not be read: {exception.Message}";
            return null;
        }

        if (document is null)
        {
            error = $"Module index '{path}' is empty.";
            return null;
        }

        if (!string.Equals(document.Kind, Kind, StringComparison.Ordinal)
            || document.SchemaVersion != CurrentSchemaVersion)
        {
            error = $"Module index '{path}' declares kind '{document.Kind}' schema "
                + $"{document.SchemaVersion}; this host speaks '{Kind}' schema "
                + $"{CurrentSchemaVersion}.";
            return null;
        }

        if (document.IssuedAt == default || document.ExpiresAt == default
            || document.ExpiresAt <= document.IssuedAt)
        {
            error = $"Module index '{path}' needs an ordered issuedAt/expiresAt pair.";
            return null;
        }

        if (offlineGraceDays < 0)
        {
            error = $"Module index '{path}' has a negative offline grace period.";
            return null;
        }

        if (!string.Equals(
                document.SignatureAlgorithm,
                ModuleTrustVerifier.SignatureAlgorithm,
                StringComparison.OrdinalIgnoreCase))
        {
            error = $"Module index '{path}' uses signature algorithm "
                + $"'{document.SignatureAlgorithm}'; this host speaks "
                + $"'{ModuleTrustVerifier.SignatureAlgorithm}'.";
            return null;
        }

        string? signatureError = null;
        foreach (var key in keys)
        {
            signatureError = ModuleTrustVerifier.VerifySignature(
                key.Key,
                document.CanonicalBytes(),
                document.Signature);
            if (signatureError is null)
                break;
        }

        if (signatureError is not null)
        {
            error = keys.Count == 1
                ? $"Module index '{path}' signature is invalid: {signatureError}"
                : $"Module index '{path}' signature does not match any of the "
                    + $"{keys.Count} configured trust keys: {signatureError}";
            return null;
        }

        var entries = document.Modules ?? [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!IsSafeModuleId(entry.Id)
                || string.IsNullOrWhiteSpace(entry.Version)
                || string.IsNullOrWhiteSpace(entry.Path)
                || string.IsNullOrWhiteSpace(entry.Sha256)
                || entry.Sha256.Length != 64
                || !entry.Sha256.All(char.IsAsciiHexDigit))
            {
                error = $"Module index '{path}' has an entry without a safe id, path or sha256.";
                return null;
            }

            if (!seen.Add(entry.Id + "\n" + entry.Version))
            {
                error = $"Module index '{path}' contains '{entry.Id}' version "
                    + $"'{entry.Version}' twice.";
                return null;
            }

            if (!ModuleVersion.TryParse(entry.Version, out _, out var versionError))
            {
                error = $"Module index '{path}' entry '{entry.Id}' has an invalid version: "
                    + versionError;
                return null;
            }

            foreach (var dependency in entry.Dependencies ?? [])
            {
                if (!ModuleVersionRange.TryParse(
                        dependency.Range,
                        out _,
                        out var rangeError))
                {
                    error = $"Module index '{path}' entry '{entry.Id}' has an invalid dependency "
                        + $"range for '{dependency.Id}': {rangeError}";
                    return null;
                }
            }
        }

        var directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;
        var stale = document.ExpiresAt + TimeSpan.FromDays(offlineGraceDays) < now;
        if (stale)
        {
            error = $"Module index '{path}' expired more than {offlineGraceDays} days ago; "
                + "refresh the index before installing.";
            return null;
        }

        return new ModuleIndex(document, System.IO.Path.GetFullPath(path), directory, stale);
    }

    /// <summary>Resolves one package id and all of its index dependencies. The highest version in
    /// each range wins; a diamond is accepted only when one selected version satisfies every range.
    /// Every package manifest is checked against the signed id/version/manifest digest before the
    /// resolution is returned.</summary>
    public ModuleIndexResolution? Resolve(
        string id,
        string? versionRange,
        out string? error)
    {
        error = null;
        string? failure = null;
        if (!ModuleVersionRange.TryParse(versionRange, out var rootRange, out var rangeError))
        {
            error = rangeError;
            return null;
        }

        var selected = new Dictionary<string, Selected>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<ModuleIndexPackage>();

        bool Visit(string moduleId, ModuleVersionRange range, string requiredBy)
        {
            var candidates = (Document.Modules ?? [])
                .Where(entry => string.Equals(entry.Id, moduleId, StringComparison.Ordinal))
                .Select(entry => new
                {
                    Entry = entry,
                    Version = Parse(entry.Version),
                })
                .Where(candidate => candidate.Version is not null
                    && range.Contains(candidate.Version.Value))
                .OrderByDescending(candidate => candidate.Version)
                .ToArray();
            if (candidates.Length == 0)
            {
                failure = $"{requiredBy} requires module '{moduleId}' matching '{range}', "
                    + "but the signed index has no such version.";
                return false;
            }

            if (selected.TryGetValue(moduleId, out var already))
            {
                if (visiting.Contains(moduleId))
                {
                    failure = $"Module index dependency cycle reaches '{moduleId}'.";
                    return false;
                }

                if (!range.Contains(already.Version))
                {
                    failure = $"Module '{moduleId}' resolves to {already.Version}, which does not "
                        + $"satisfy '{range}' required by {requiredBy}.";
                    return false;
                }

                return true;
            }

            if (!visiting.Add(moduleId))
            {
                failure = $"Module index dependency cycle reaches '{moduleId}'.";
                return false;
            }

            var entry = candidates[0].Entry;
            var package = ReadPackage(entry, out var packageError);
            if (package is null)
            {
                failure = packageError;
                return false;
            }

            selected[moduleId] = new Selected(candidates[0].Version!.Value, package);
            foreach (var dependency in entry.Dependencies ?? [])
            {
                if (!ModuleVersionRange.TryParse(
                        dependency.Range,
                        out var childRange,
                        out var dependencyError))
                {
                    failure = dependencyError;
                    return false;
                }

                if (!Visit(dependency.Id, childRange!, $"'{moduleId}'"))
                    return false;
            }

            visiting.Remove(moduleId);
            ordered.Add(package);
            return true;
        }

        if (!Visit(id, rootRange!, "the requested install"))
        {
            error = failure;
            return null;
        }

        return new ModuleIndexResolution(Path, ordered, Stale);
    }

    private ModuleIndexPackage? ReadPackage(ModuleIndexEntry entry, out string? error)
    {
        error = null;
        var directory = System.IO.Path.GetFullPath(
            System.IO.Path.Combine(Directory, entry.Path));
        if (!directory.StartsWith(
                System.IO.Path.TrimEndingDirectorySeparator(Directory)
                + System.IO.Path.DirectorySeparatorChar,
                StringComparison.Ordinal))
        {
            error = $"Index entry '{entry.Id}' path '{entry.Path}' escapes the index directory.";
            return null;
        }

        if (!System.IO.Directory.Exists(directory))
        {
            error = $"Index entry '{entry.Id}' package directory '{directory}' is missing.";
            return null;
        }

        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
        {
            error = $"Index entry '{entry.Id}' package directory is a symbolic link.";
            return null;
        }

        var manifestPath = System.IO.Path.Combine(directory, ModuleManifest.FileName);
        if (!File.Exists(manifestPath))
        {
            error = $"Index entry '{entry.Id}' package has no module.json.";
            return null;
        }

        var actual = ModuleTrustVerifier.ComputeSha256(manifestPath);
        if (!string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            error = $"Index entry '{entry.Id}' module.json digest does not match the signed index.";
            return null;
        }

        if (!ModuleManifestReader.TryRead(directory, out var manifest, out var manifestError))
        {
            error = manifestError;
            return null;
        }

        if (!string.Equals(manifest.Id, entry.Id, StringComparison.Ordinal)
            || !string.Equals(manifest.Version, entry.Version, StringComparison.Ordinal))
        {
            error = $"Index entry '{entry.Id}' {entry.Version} does not match its manifest "
                + $"'{manifest.Id}' {manifest.Version}.";
            return null;
        }

        return new ModuleIndexPackage(
            entry.Id,
            entry.Version,
            directory,
            actual,
            entry);
    }

    private static ModuleVersion? Parse(string text) =>
        ModuleVersion.TryParse(text, out var version, out _) ? version : null;

    /// <summary>The id becomes a directory name during install; separators and traversal
    /// spellings are refused before resolution reaches the filesystem.</summary>
    private static bool IsSafeModuleId(string? id) =>
        id is { Length: > 0 and <= 64 }
        && char.IsAsciiLetterOrDigit(id[0])
        && id.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');

    private sealed record Selected(ModuleVersion Version, ModuleIndexPackage Package);
}
