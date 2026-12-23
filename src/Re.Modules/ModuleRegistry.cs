using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Platform.Local;

namespace Re.Modules;

/// <summary>The artifact a registry offers and the whole-archive digest the launcher verifies before
/// extracting it. The URL is absolute, or relative to the registry document for a self-hosted
/// static registry.</summary>
public sealed record ModuleRegistryPackage(string Url, string Sha256);

/// <summary>One dependency range in the registry. The range grammar is the same as the signed
/// module index, so one resolver semantic covers both distribution paths.</summary>
public sealed record ModuleRegistryDependency(string Id, string Range);

/// <summary>One selectable module offer. Registry metadata is intentionally richer than
/// <c>module.json</c>: it is what a discover surface shows before any package is downloaded, and it
/// can describe optional providers or tools without making them part of a game.</summary>
public sealed record ModuleRegistryEntry(
    string Id,
    string Version,
    string Kind,
    string DisplayName,
    string Summary,
    ModuleRegistryPackage Package,
    IReadOnlyList<ModuleRegistryDependency>? Dependencies = null,
    bool Optional = false,
    bool Default = false,
    IReadOnlyList<string>? Tags = null,
    string? Group = null,
    string? License = null,
    string? Homepage = null,
    string? Source = null,
    int MinHostApi = 1,
    IReadOnlyList<string>? Platforms = null,
    IReadOnlyList<string>? Triggers = null)
{
    /// <summary>The registry document the entry came from; relative package URLs resolve against
    /// it. This is transport metadata, not signed registry content.</summary>
    [JsonIgnore]
    public string? Origin { get; init; }
}

/// <summary>The signed registry document. Its canonical text covers every offer, package digest,
/// dependency range, platform/trigger declaration and optional/default flag.</summary>
public sealed record ModuleRegistryDocument(
    int SchemaVersion = ModuleRegistry.CurrentSchemaVersion,
    string Kind = ModuleRegistry.Kind,
    string Name = "",
    DateTimeOffset IssuedAt = default,
    DateTimeOffset ExpiresAt = default,
    IReadOnlyList<ModuleRegistryEntry>? Modules = null,
    string SignatureAlgorithm = ModuleTrustVerifier.SignatureAlgorithm,
    string? Signature = null)
{
    /// <summary>The exact UTF-8 text a publisher signs. Modules are ordered by id/version, tags and
    /// dependencies are ordered before joining, and nullable metadata is written as an empty
    /// field. Text fields are validated to contain no tabs or newlines, so the line grammar is
    /// unambiguous.</summary>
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

        foreach (var entry in (Modules ?? [])
                     .OrderBy(entry => entry.Id ?? string.Empty, StringComparer.Ordinal)
                     .ThenBy(entry => entry.Version ?? string.Empty, StringComparer.Ordinal))
        {
            var dependencies = string.Join(
                ",",
                (entry.Dependencies ?? [])
                    .OrderBy(dependency => dependency.Id ?? string.Empty, StringComparer.Ordinal)
                    .ThenBy(dependency => dependency.Range ?? string.Empty, StringComparer.Ordinal)
                    .Select(dependency =>
                        (dependency.Id ?? string.Empty) + "=" + (dependency.Range ?? string.Empty)));
            var tags = string.Join(
                ",",
                (entry.Tags ?? []).Order(StringComparer.Ordinal));
            builder.Append(entry.Id ?? string.Empty).Append('\t')
                .Append(entry.Version ?? string.Empty).Append('\t')
                .Append(entry.Kind ?? string.Empty).Append('\t')
                .Append(entry.DisplayName ?? string.Empty).Append('\t')
                .Append(entry.Summary ?? string.Empty).Append('\t')
                .Append(entry.Package?.Url ?? string.Empty).Append('\t')
                .Append((entry.Package?.Sha256 ?? string.Empty).ToLowerInvariant()).Append('\t')
                .Append(entry.Optional ? "true" : "false").Append('\t')
                .Append(entry.Default ? "true" : "false").Append('\t')
                .Append(entry.Group ?? string.Empty).Append('\t')
                .Append(entry.MinHostApi.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(dependencies).Append('\t')
                .Append(tags).Append('\t')
                .Append(entry.Homepage ?? string.Empty).Append('\t')
                .Append(entry.Source ?? string.Empty).Append('\t')
                .Append(entry.License ?? string.Empty);
            if (SchemaVersion >= 2)
            {
                builder.Append('\t')
                    .Append(string.Join(
                        ",",
                        (entry.Platforms ?? []).Order(StringComparer.Ordinal)));
            }
            if (SchemaVersion >= 3)
            {
                builder.Append('\t')
                    .Append(string.Join(
                        ",",
                        (entry.Triggers ?? []).Order(StringComparer.Ordinal)));
            }
            builder.Append('\n');
        }

        return builder.ToString();
    }

    /// <inheritdoc />
    public byte[] CanonicalBytes() => Encoding.UTF8.GetBytes(Canonical());
}

/// <summary>One registry document included in a catalog, and why it may be stale or unusable.</summary>
public sealed record ModuleRegistrySource(
    string Name,
    string Source,
    bool Stale,
    string? Warning);

/// <summary>One resolved registry offer, in dependency-first order.</summary>
public sealed record ModuleRegistrySelection(string Id, string Version, ModuleRegistryEntry Entry);

/// <summary>Every package an install request selected, from a specific registry source.</summary>
public sealed record ModuleRegistryResolution(
    string Source,
    IReadOnlyList<ModuleRegistrySelection> Packages,
    bool Stale);

/// <summary>A verified signed module registry and its dependency resolver. The registry is a
/// discovery document, not a package index: each offer carries its own URL and whole-archive
/// digest, which lets official games live in independent repositories and static hosts.</summary>
public sealed class ModuleRegistry
{
    /// <summary>The document kind marker.</summary>
    public const string Kind = "re.module-registry";

    /// <summary>The registry schema this host understands. The Stage 3 cut requires exact
    /// schema 3; older schemas are refused without a migration shim.</summary>
    public const int CurrentSchemaVersion = 3;

    /// <summary>The oldest registry schema this host still understands: exact schema 3.</summary>
    public const int MinimumSchemaVersion = 3;

    /// <summary>The largest signed <c>minHostApi</c> declaration a registry entry may carry.
    /// Offers above <see cref="ModuleContract.Version"/> are structurally valid but hidden from
    /// resolution on this host instead of invalidating the whole registry.</summary>
    private const int MaximumDeclaredHostApi = 10_000;

    /// <summary>Bound on candidate trials so a pathological dependency graph fails
    /// deterministically instead of searching exponentially.</summary>
    private const int ResolutionSearchBound = 10_000;

    /// <summary>The verified document.</summary>
    public ModuleRegistryDocument Document { get; }

    /// <summary>The path or URL the document came from; relative package URLs resolve against it.</summary>
    public string Source { get; }

    /// <summary>True when the document is past its expiry but still inside the configured grace.</summary>
    public bool Stale { get; }

    /// <summary>The individual registries this catalog was assembled from. A single direct
    /// registry has one source; a federated index has one per child registry.</summary>
    public IReadOnlyList<ModuleRegistrySource> Sources { get; }

    /// <summary>True when this registry document itself carried a verified signature, or for a
    /// combined catalog when every child registry did. A combined catalog's own document has no
    /// signature field, so surfaces must read this verified provenance instead of re-deriving
    /// signedness from <see cref="Document"/>.</summary>
    public bool Signed { get; }

    private readonly IReadOnlyDictionary<string, bool> _sourceSigned;

    private ModuleRegistry(
        ModuleRegistryDocument document,
        string source,
        bool stale,
        bool signed,
        IReadOnlyList<ModuleRegistrySource>? sources = null,
        IReadOnlyDictionary<string, bool>? sourceSigned = null)
    {
        Document = document;
        Source = source;
        Stale = stale;
        Signed = signed;
        Sources = sources
            ?? [new ModuleRegistrySource(document.Name, source, stale, FutureHostApiWarning(document))];
        _sourceSigned = sourceSigned
            ?? new Dictionary<string, bool>(StringComparer.Ordinal) { [source] = signed };
    }

    /// <summary>True when <paramref name="entry"/> came from a registry document whose signature
    /// was verified. A federated catalog keeps signedness per child source.</summary>
    public bool IsSigned(ModuleRegistryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var origin = entry.Origin ?? Source;
        return _sourceSigned.TryGetValue(origin, out var signed) ? signed : Signed;
    }

    /// <summary>Builds a transport-only registry from a local lockfile. The lock is not a trust
    /// anchor: every archive is still digest-checked and every module signature is verified by the
    /// normal staging loader before it is installed.</summary>
    internal static ModuleRegistry FromLock(string source, ModuleLockDocument document)
    {
        var entries = document.Modules
            .Select(entry => new ModuleRegistryEntry(
                entry.Id,
                entry.Version,
                "extension",
                entry.Id,
                "Locked module",
                new ModuleRegistryPackage(
                    entry.Archive
                        ?? throw new InvalidOperationException(
                            $"Lockfile entry '{entry.Id}' has no portable archive."),
                    entry.ArchiveSha256
                        ?? throw new InvalidOperationException(
                            $"Lockfile entry '{entry.Id}' has no archive digest.")),
                (entry.Dependencies ?? [])
                    .Select(dependency => new ModuleRegistryDependency(
                        dependency.Id,
                        dependency.Range))
                    .ToArray())
            {
                Origin = source,
            })
            .ToArray();
        var locked = new ModuleRegistryDocument(
            SchemaVersion: CurrentSchemaVersion,
            Name: "Lockfile",
            IssuedAt: DateTimeOffset.UnixEpoch,
            ExpiresAt: DateTimeOffset.MaxValue,
            Modules: entries);
        return new ModuleRegistry(locked, source, stale: false, signed: false);
    }

    /// <summary>Merges verified registries into one catalog. The index is the trust boundary:
    /// enabled sources are ordered by the caller, duplicate id/version offers must agree on the
    /// archive digest, and every relative package URL keeps its own registry origin.</summary>
    public static ModuleRegistry? Combine(
        IReadOnlyList<ModuleRegistry> registries,
        string source,
        out string? error)
    {
        error = null;
        if (registries.Count == 0)
        {
            error = $"Registry catalog '{source}' has no readable registries.";
            return null;
        }

        var entries = new List<ModuleRegistryEntry>();
        var seen = new Dictionary<string, ModuleRegistryEntry>(StringComparer.Ordinal);
        var sources = new List<ModuleRegistrySource>();
        var sourceSigned = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var registry in registries)
        {
            sourceSigned[registry.Source] = sourceSigned.TryGetValue(registry.Source, out var prior)
                ? prior && registry.Signed
                : registry.Signed;
            sources.Add(new ModuleRegistrySource(
                registry.Document.Name,
                registry.Source,
                registry.Stale,
                FutureHostApiWarning(registry.Document)));
            foreach (var entry in registry.Document.Modules ?? [])
            {
                var key = entry.Id + "\n" + entry.Version;
                if (seen.TryGetValue(key, out var existing))
                {
                    if (!string.Equals(
                            existing.Package.Sha256,
                            entry.Package.Sha256,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        error = $"Registry catalog '{source}' offers '{entry.Id}' "
                            + $"{entry.Version} from both '{existing.Origin}' and "
                            + $"'{registry.Source}' with different package digests.";
                        return null;
                    }

                    continue;
                }

                var attributed = entry with { Origin = registry.Source };
                seen.Add(key, attributed);
                entries.Add(attributed);
            }
        }

        var issued = registries.Min(registry => registry.Document.IssuedAt);
        var expires = registries.Min(registry => registry.Document.ExpiresAt);
        var stale = registries.Any(registry => registry.Stale);
        var name = registries.Count == 1
            ? registries[0].Document.Name
            : "Federated module registry";
        var document = new ModuleRegistryDocument(
            SchemaVersion: CurrentSchemaVersion,
            Name: name,
            IssuedAt: issued,
            ExpiresAt: expires,
            Modules: entries);
        var signed = registries.Count > 0 && registries.All(registry => registry.Signed);
        return new ModuleRegistry(document, source, stale, signed, sources, sourceSigned);
    }

    /// <summary>Loads a registry from a file. The source path is retained for relative package URLs.</summary>
    public static ModuleRegistry? LoadFile(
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
                System.IO.Path.GetFullPath(path),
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
            error = $"Module registry '{path}' could not be read: {exception.Message}";
            return null;
        }
    }

    /// <summary>Loads a registry from a file and verifies it against a single key.</summary>
    public static ModuleRegistry? LoadFile(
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

    /// <summary>Parses and verifies a registry document against an ordered key set. A missing
    /// signature is accepted only when <paramref name="allowUnsigned"/> is true (permissive
    /// development); a present signature must match any configured key.</summary>
    public static ModuleRegistry? Load(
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
                $"Module registry '{source}'",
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
                    ? $"Module registry '{source}' is missing schemaVersion."
                    : $"Module registry '{source}' contains duplicate schemaVersion properties.";
                return null;
            }
        }
        ModuleRegistryDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<ModuleRegistryDocument>(
                json,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                });
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            error = $"Module registry '{source}' could not be read: {exception.Message}";
            return null;
        }

        if (document is null)
        {
            error = $"Module registry '{source}' is empty.";
            return null;
        }

        if (!string.Equals(document.Kind, Kind, StringComparison.Ordinal)
            || document.SchemaVersion != CurrentSchemaVersion)
        {
            error = $"Module registry '{source}' declares kind '{document.Kind}' schema "
                + $"{document.SchemaVersion}; this host requires '{Kind}' schema "
                + $"{CurrentSchemaVersion} exactly.";
            return null;
        }

        if (string.IsNullOrWhiteSpace(document.Name)
            || !SafeText(document.Name, 120)
            || document.IssuedAt == default
            || document.ExpiresAt == default
            || document.ExpiresAt <= document.IssuedAt)
        {
            error = $"Module registry '{source}' needs a name and an ordered issuedAt/expiresAt pair.";
            return null;
        }

        if (offlineGraceDays < 0)
        {
            error = $"Module registry '{source}' has a negative offline grace period.";
            return null;
        }

        if (!string.Equals(
                document.SignatureAlgorithm,
                ModuleTrustVerifier.SignatureAlgorithm,
                StringComparison.OrdinalIgnoreCase))
        {
            error = $"Module registry '{source}' uses signature algorithm "
                + $"'{document.SignatureAlgorithm}'; this host speaks "
                + $"'{ModuleTrustVerifier.SignatureAlgorithm}'.";
            return null;
        }

        if (string.IsNullOrWhiteSpace(document.Signature))
        {
            if (!allowUnsigned)
            {
                error = $"Module registry '{source}' is unsigned and pinned trust requires a signature.";
                return null;
            }
        }
        else if (keys is not { Count: > 0 })
        {
            error = $"Module registry '{source}' is signed, but no registry trust key is configured.";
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
                error = $"Module registry '{source}' signature is invalid: {signatureError}";
                return null;
            }
        }

        var entries = document.Modules ?? [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var entryError = ValidateEntry(entry, document.SchemaVersion);
            if (entryError is not null)
            {
                error = $"Module registry '{source}': {entryError}";
                return null;
            }

            if (!seen.Add(entry.Id + "\n" + entry.Version))
            {
                error = $"Module registry '{source}' contains '{entry.Id}' version "
                    + $"'{entry.Version}' twice.";
                return null;
            }
        }

        var stale = document.ExpiresAt + TimeSpan.FromDays(offlineGraceDays) < now;
        if (stale)
        {
            error = $"Module registry '{source}' expired more than {offlineGraceDays} days ago; "
                + "refresh the registry before installing.";
            return null;
        }

        var signed = !string.IsNullOrWhiteSpace(document.Signature);
        return new ModuleRegistry(document, source, stale, signed);
    }

    /// <summary>Parses and verifies a registry document against a single key.</summary>
    public static ModuleRegistry? Load(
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

    private sealed record RootRequest(string Id, ModuleVersionRange Range, string RequiredBy);

    /// <summary>Resolves one requested module plus its required dependencies. Optional ids are
    /// selected explicitly by the caller; they are never pulled in implicitly.</summary>
    public ModuleRegistryResolution? Resolve(
        string id,
        string? versionRange,
        IEnumerable<string>? optionalIds,
        out string? error) =>
        Resolve(id, versionRange, optionalIds, provided: null, out error);

    /// <summary>Resolves with already installed or bundled module versions treated as present; a
    /// dependency is satisfied by the provided version and is not downloaded again.</summary>
    public ModuleRegistryResolution? Resolve(
        string id,
        string? versionRange,
        IEnumerable<string>? optionalIds,
        IReadOnlyDictionary<string, string>? provided,
        out string? error)
    {
        error = null;
        if (!ModuleVersionRange.TryParse(versionRange, out var rootRange, out var rangeError))
        {
            error = rangeError;
            return null;
        }

        if (!ModuleVersionRange.TryParse("*", out var anyRange, out var anyRangeError))
        {
            error = anyRangeError;
            return null;
        }

        var roots = new List<RootRequest>
        {
            new(id, rootRange!, "the requested install"),
        };
        roots.AddRange((optionalIds ?? []).Select(
            optionalId => new RootRequest(
                optionalId,
                anyRange!,
                "the requested optional module")));
        return ResolveRoots(roots, provided, out error);
    }

    /// <summary>Resolves several installed roots against one shared version selection. Used by
    /// <c>registry update --all</c> so two roots cannot independently select incompatible versions
    /// of the same dependency.</summary>
    public ModuleRegistryResolution? ResolveAll(
        IReadOnlyList<ModuleRegistryDependency> roots,
        IReadOnlyDictionary<string, string>? provided,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(roots);
        error = null;
        var requests = new List<RootRequest>(roots.Count);
        foreach (var root in roots)
        {
            if (!ModuleVersionRange.TryParse(root.Range, out var range, out var rangeError))
            {
                error = $"Root '{root.Id}' has an invalid range: {rangeError}";
                return null;
            }

            requests.Add(new RootRequest(root.Id, range!, "the requested update"));
        }

        return ResolveRoots(requests, provided, out error);
    }

    /// <summary>Resolves root requests with explicit provenance so callers can include
    /// constraints owned by installed modules and keep their names in conflict diagnostics.</summary>
    internal ModuleRegistryResolution? ResolveRequests(
        IReadOnlyList<(string Id, string Range, string RequiredBy)> requests,
        IReadOnlyDictionary<string, string>? provided,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(requests);
        error = null;
        var roots = new List<RootRequest>(requests.Count);
        foreach (var request in requests)
        {
            if (!ModuleVersionRange.TryParse(request.Range, out var range, out var rangeError))
            {
                error = $"{request.RequiredBy} requires '{request.Id}' with an invalid range: "
                    + rangeError;
                return null;
            }

            roots.Add(new RootRequest(request.Id, range!, request.RequiredBy));
        }

        return ResolveRoots(roots, provided, out error);
    }

    private ModuleRegistryResolution? ResolveRoots(
        IReadOnlyList<RootRequest> roots,
        IReadOnlyDictionary<string, string>? provided,
        out string? error)
    {
        error = null;
        provided ??= new Dictionary<string, string>(StringComparer.Ordinal);

        var constraints = new Dictionary<string, List<Constraint>>(StringComparer.Ordinal);
        var constraintOrder = new List<string>();
        var selected = new Dictionary<string, Candidate>(StringComparer.Ordinal);
        var offerCache = new Dictionary<string, IReadOnlyList<Candidate>>(StringComparer.Ordinal);
        var candidateSetCache = new Dictionary<string, CandidateSet>(StringComparer.Ordinal);
        var remainingSteps = ResolutionSearchBound;
        var exhausted = false;
        string? failure = null;

        IReadOnlyList<Candidate> OffersFor(string moduleId)
        {
            if (offerCache.TryGetValue(moduleId, out var cached))
                return cached;
            var offers = (Document.Modules ?? [])
                .Where(entry => string.Equals(entry.Id, moduleId, StringComparison.Ordinal))
                .Select(entry => ModuleVersion.TryParse(
                    entry.Version,
                    out var version,
                    out _)
                    ? new Candidate(moduleId, version, entry.Version, entry)
                    : null)
                .Where(candidate => candidate is not null)
                .Select(candidate => candidate!)
                .OrderByDescending(candidate => candidate.Version)
                .ToArray();
            offerCache[moduleId] = offers;
            return offers;
        }

        CandidateSet SetFor(string moduleId)
        {
            if (candidateSetCache.TryGetValue(moduleId, out var cached))
                return cached;
            var rawOffers = OffersFor(moduleId);
            var eligibleOffers = rawOffers
                .Where(candidate => candidate.Entry is not null
                    && ModulePlatforms.Supports(candidate.Entry.Platforms)
                    && candidate.Entry.MinHostApi <= ModuleContract.Version)
                .ToArray();
            Candidate? providedCandidate = null;
            string? providedText = null;
            string? providedError = null;
            if (provided.TryGetValue(moduleId, out var text))
            {
                providedText = text;
                if (!ModuleVersion.TryParse(text, out var version, out var versionError))
                    providedError = versionError;
                else
                    providedCandidate = new Candidate(moduleId, version, text, Entry: null);
            }

            var set = new CandidateSet(
                rawOffers,
                eligibleOffers,
                providedCandidate,
                providedText,
                providedError);
            candidateSetCache[moduleId] = set;
            return set;
        }

        static bool SatisfiesAll(ModuleVersion version, List<Constraint> list)
        {
            foreach (var constraint in list)
            {
                if (!constraint.Range.Contains(version))
                    return false;
            }

            return true;
        }

        static string DescribeEmptyDomain(
            string moduleId,
            CandidateSet set,
            List<Constraint> rejectionConstraints)
        {
            var first = rejectionConstraints[0];
            if (set.ProvidedError is not null)
            {
                return $"{first.RequiredBy} needs '{moduleId}', but the provided version "
                    + $"'{set.ProvidedText ?? string.Empty}' is invalid: {set.ProvidedError}";
            }

            var rawMatching = set.RawOffers
                .Where(candidate => SatisfiesAll(candidate.Version, rejectionConstraints))
                .ToArray();
            if (rawMatching.Length > 0)
            {
                var platformBlocked = rawMatching
                    .Where(candidate => candidate.Entry is not null
                        && !ModulePlatforms.Supports(candidate.Entry.Platforms))
                    .ToArray();
                var hostBlocked = rawMatching
                    .Where(candidate => candidate.Entry is not null
                        && ModulePlatforms.Supports(candidate.Entry.Platforms)
                        && candidate.Entry.MinHostApi > ModuleContract.Version)
                    .ToArray();
                var parts = new List<string>();
                if (platformBlocked.Length > 0)
                {
                    var platforms = string.Join(
                        "; ",
                        platformBlocked
                            .Select(candidate => ModulePlatforms.Display(candidate.Entry!.Platforms))
                            .Distinct(StringComparer.Ordinal));
                    parts.Add(
                        $"{first.RequiredBy} requires module '{moduleId}' matching "
                        + $"'{first.Range}', but its signed offers target {platforms}; this host "
                        + $"is {ModulePlatforms.Current}.");
                }

                if (hostBlocked.Length > 0)
                {
                    var hostApis = string.Join(
                        ", ",
                        hostBlocked
                            .Select(candidate => candidate.Entry!.MinHostApi)
                            .Distinct()
                            .OrderBy(value => value));
                    parts.Add(
                        $"{first.RequiredBy} requires module '{moduleId}' matching "
                        + $"'{first.Range}', but its signed offers require a newer host API "
                        + $"({hostApis}); this host provides host API {ModuleContract.Version}.");
                }

                if (parts.Count > 0)
                    return string.Join(" ", parts);
            }

            if (rejectionConstraints.Count > 1)
            {
                var candidates = new List<Candidate>();
                if (set.Provided is not null)
                    candidates.Add(set.Provided);
                foreach (var offer in set.EligibleOffers)
                {
                    if (set.Provided is not null && offer.Version.Equals(set.Provided.Version))
                        continue;
                    candidates.Add(offer);
                }

                var conflict = candidates.FirstOrDefault(
                    candidate => rejectionConstraints.Any(
                        constraint => !constraint.Range.Contains(candidate.Version)));
                if (conflict is not null)
                {
                    var violated = rejectionConstraints.First(
                        constraint => !constraint.Range.Contains(conflict.Version));
                    return $"Module '{moduleId}' resolves to {conflict.VersionText}, which does "
                        + $"not satisfy '{violated.Range}' required by {violated.RequiredBy}.";
                }
            }

            var message = $"{first.RequiredBy} requires module '{moduleId}' matching "
                + $"'{first.Range}', but the signed registry has no such version";
            if (set.Provided is not null
                && !SatisfiesAll(set.Provided.Version, rejectionConstraints))
            {
                message += $" (installed {set.ProvidedText} does not satisfy it).";
            }
            else
            {
                message += ".";
            }

            return message;
        }

        void AddConstraint(string moduleId, Constraint constraint)
        {
            if (!constraints.TryGetValue(moduleId, out var list))
            {
                list = [];
                constraints[moduleId] = list;
                constraintOrder.Add(moduleId);
            }

            list.Add(constraint);
        }

        void UndoConstraint(string moduleId)
        {
            var list = constraints[moduleId];
            list.RemoveAt(list.Count - 1);
            if (list.Count == 0)
            {
                constraints.Remove(moduleId);
                constraintOrder.Remove(moduleId);
            }
        }

        bool HasCandidate(string moduleId, List<Constraint> moduleConstraints)
        {
            var set = SetFor(moduleId);
            if (set.ProvidedError is not null)
                return false;
            if (set.Provided is not null
                && SatisfiesAll(set.Provided.Version, moduleConstraints))
                return true;
            foreach (var offer in set.EligibleOffers)
            {
                if (set.Provided is not null && offer.Version.Equals(set.Provided.Version))
                    continue;
                if (SatisfiesAll(offer.Version, moduleConstraints))
                    return true;
            }

            return false;
        }

        string? FindCycle()
        {
            var state = new Dictionary<string, int>(StringComparer.Ordinal);
            string? cycle = null;

            bool Visit(string moduleId)
            {
                if (!selected.TryGetValue(moduleId, out var candidate)
                    || candidate.Entry is null)
                {
                    return true;
                }

                if (state.TryGetValue(moduleId, out var existing))
                {
                    if (existing == 1)
                    {
                        cycle = $"Module registry dependency cycle reaches '{moduleId}'.";
                        return false;
                    }

                    return existing == 2;
                }

                state[moduleId] = 1;
                foreach (var dependency in candidate.Entry.Dependencies ?? [])
                {
                    if (!Visit(dependency.Id))
                        return false;
                }

                state[moduleId] = 2;
                return true;
            }

            foreach (var moduleId in selected.Keys.Order(StringComparer.Ordinal))
            {
                if (!Visit(moduleId))
                    return cycle;
            }

            return null;
        }

        bool Search()
        {
            if (exhausted)
                return false;
            string? next = null;
            foreach (var moduleId in constraintOrder)
            {
                if (!selected.ContainsKey(moduleId))
                {
                    next = moduleId;
                    break;
                }
            }

            if (next is null)
            {
                var cycle = FindCycle();
                if (cycle is not null)
                {
                    failure = cycle;
                    return false;
                }

                return true;
            }

            var moduleConstraints = constraints[next];
            var set = SetFor(next);
            if (set.ProvidedError is not null)
            {
                failure = $"{moduleConstraints[0].RequiredBy} needs '{next}', but the provided "
                    + $"version '{set.ProvidedText ?? string.Empty}' is invalid: "
                    + set.ProvidedError;
                return false;
            }

            var domain = new List<Candidate>();
            if (set.Provided is not null
                && SatisfiesAll(set.Provided.Version, moduleConstraints))
            {
                domain.Add(set.Provided);
            }

            foreach (var offer in set.EligibleOffers)
            {
                if (set.Provided is not null && offer.Version.Equals(set.Provided.Version))
                    continue;
                if (SatisfiesAll(offer.Version, moduleConstraints))
                    domain.Add(offer);
            }

            if (domain.Count == 0)
            {
                failure = DescribeEmptyDomain(next, set, moduleConstraints);
                return false;
            }

            foreach (var candidate in domain)
            {
                if (exhausted)
                    return false;
                if (remainingSteps-- <= 0)
                {
                    exhausted = true;
                    failure = $"Module registry dependency resolution exceeded its bound of "
                        + $"{ResolutionSearchBound} candidate steps.";
                    return false;
                }

                selected[next] = candidate;
                var added = new List<string>();
                var accepted = true;
                if (candidate.Entry is not null)
                {
                    foreach (var dependency in candidate.Entry.Dependencies ?? [])
                    {
                        if (!ModuleVersionRange.TryParse(
                                dependency.Range,
                                out var childRange,
                                out var dependencyError))
                        {
                            failure = dependencyError ?? "Invalid module dependency range.";
                            accepted = false;
                            break;
                        }

                        AddConstraint(
                            dependency.Id,
                            new Constraint(childRange!, $"'{next}'"));
                        added.Add(dependency.Id);
                        if (selected.TryGetValue(dependency.Id, out var selectedDependency)
                            && !childRange!.Contains(selectedDependency.Version))
                        {
                            failure = $"Module '{dependency.Id}' resolves to "
                                + $"{selectedDependency.VersionText}, which does not satisfy "
                                + $"'{childRange}' required by '{next}'.";
                            accepted = false;
                            break;
                        }
                    }
                }

                if (accepted)
                {
                    foreach (var dependencyId in added)
                    {
                        if (selected.ContainsKey(dependencyId))
                            continue;
                        var dependencyConstraints = constraints[dependencyId];
                        if (HasCandidate(dependencyId, dependencyConstraints))
                            continue;
                        var dependencySet = SetFor(dependencyId);
                        failure = dependencySet.ProvidedError is not null
                            ? $"{dependencyConstraints[0].RequiredBy} needs '{dependencyId}', "
                              + "but the provided version "
                              + $"'{dependencySet.ProvidedText ?? string.Empty}' is invalid: "
                              + dependencySet.ProvidedError
                            : DescribeEmptyDomain(
                                dependencyId,
                                dependencySet,
                                dependencyConstraints);
                        accepted = false;
                        break;
                    }
                }

                if (accepted && Search())
                    return true;

                for (var index = added.Count - 1; index >= 0; index--)
                    UndoConstraint(added[index]);
                selected.Remove(next);
                if (exhausted)
                    return false;
            }

            return false;
        }

        foreach (var root in roots)
            AddConstraint(root.Id, new Constraint(root.Range, root.RequiredBy));

        if (!Search())
        {
            error = failure ?? "Module registry dependency resolution failed.";
            return null;
        }

        var ordered = new List<ModuleRegistrySelection>();
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        void Emit(string moduleId)
        {
            if (!emitted.Add(moduleId))
                return;
            if (!selected.TryGetValue(moduleId, out var candidate)
                || candidate.Entry is null)
            {
                return;
            }

            foreach (var dependency in candidate.Entry.Dependencies ?? [])
                Emit(dependency.Id);
            ordered.Add(new ModuleRegistrySelection(
                candidate.Entry.Id,
                candidate.Entry.Version,
                candidate.Entry));
        }

        foreach (var root in roots)
            Emit(root.Id);

        return new ModuleRegistryResolution(Source, ordered, Stale);
    }

    /// <summary>Resolves a package URL against the registry source. An absolute URL stays absolute;
    /// a relative path resolves beside a local registry or against an HTTP base.</summary>
    public string ResolvePackageUrl(ModuleRegistryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var url = entry.Package.Url;
        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute)
            && (absolute.Scheme is "https" or "http" or "file"))
        {
            return absolute.ToString();
        }

        var origin = entry.Origin ?? Source;
        if (Uri.TryCreate(origin, UriKind.Absolute, out var sourceUri)
            && sourceUri.Scheme is "https" or "http" or "file")
        {
            return new Uri(sourceUri, url).ToString();
        }

        var directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(origin))
            ?? Directory.GetCurrentDirectory();
        return System.IO.Path.GetFullPath(
            System.IO.Path.Combine(directory, url.Replace('/', System.IO.Path.DirectorySeparatorChar)));
    }

    private static string? ValidateEntry(ModuleRegistryEntry entry, int schemaVersion)
    {
        if (!IsSafeModuleId(entry.Id))
            return $"entry id '{entry.Id}' is not a safe module id.";
        if (!ModuleVersion.TryParse(entry.Version, out _, out var versionError))
            return $"entry '{entry.Id}' has an invalid version: {versionError}";
        if (entry.Kind is not (ModuleKinds.Game or ModuleKinds.Extension or "assets"))
            return $"entry '{entry.Id}' has unknown kind '{entry.Kind}'.";
        if (!SafeText(entry.DisplayName, 120) || string.IsNullOrWhiteSpace(entry.DisplayName))
            return $"entry '{entry.Id}' needs a display name without control characters.";
        if (!SafeText(entry.Summary, 512) || string.IsNullOrWhiteSpace(entry.Summary))
            return $"entry '{entry.Id}' needs a summary without control characters.";
        if (entry.Package is null
            || string.IsNullOrWhiteSpace(entry.Package.Url)
            || entry.Package.Url.Length > 2048
            || !SafeText(entry.Package.Url, 2048)
            || !IsSha256(entry.Package.Sha256))
            return $"entry '{entry.Id}' needs a package URL and a 64-character sha256.";
        if (entry.MinHostApi < 1 || entry.MinHostApi > MaximumDeclaredHostApi)
            return $"entry '{entry.Id}' declares an invalid host API {entry.MinHostApi}; valid "
                + $"offers declare 1..{MaximumDeclaredHostApi}.";
        if (entry.Platforms is { Count: > 0 } && schemaVersion < 2)
            return $"entry '{entry.Id}' declares platforms under registry schema {schemaVersion}; "
                + "platforms require schema 2.";
        if (ModulePlatforms.Validate(entry.Platforms) is { } platformError)
            return $"entry '{entry.Id}' {platformError}";
        if (entry.Triggers is not null && schemaVersion < 3)
            return $"entry '{entry.Id}' declares triggers under registry schema {schemaVersion}; "
                + "triggers require schema 3.";
        if (ValidateTriggers(entry) is { } triggerError)
            return triggerError;
        if (entry.Group is { Length: > 64 } || !SafeText(entry.Group))
            return $"entry '{entry.Id}' has an invalid group.";
        if (entry.License is { Length: > 64 } || !SafeText(entry.License))
            return $"entry '{entry.Id}' has an invalid license.";
        if (entry.Homepage is { Length: > 2048 } || !SafeText(entry.Homepage))
            return $"entry '{entry.Id}' has an invalid homepage.";
        if (entry.Source is { Length: > 2048 } || !SafeText(entry.Source))
            return $"entry '{entry.Id}' has an invalid source.";
        if (entry.Tags is { Count: > 16 })
            return $"entry '{entry.Id}' declares more than 16 tags.";
        foreach (var tag in entry.Tags ?? [])
        {
            if (!IsTag(tag))
                return $"entry '{entry.Id}' has an invalid tag '{tag}'.";
        }

        if (string.Equals(entry.Kind, "assets", StringComparison.Ordinal)
            && entry.Dependencies is { Count: > 0 })
        {
            return $"asset entry '{entry.Id}' cannot declare module dependencies.";
        }

        foreach (var dependency in entry.Dependencies ?? [])
        {
            if (!IsSafeModuleId(dependency.Id))
                return $"entry '{entry.Id}' has a dependency with an unsafe id.";
            if (!ModuleVersionRange.TryParse(dependency.Range, out _, out var rangeError))
                return $"entry '{entry.Id}' has an invalid dependency range for '{dependency.Id}': "
                    + rangeError;
        }

        return null;
    }

    private static string? ValidateTriggers(ModuleRegistryEntry entry)
    {
        if (entry.Triggers is not { } triggers)
            return null;
        if (triggers.Count > ApplicationTriggerIds.MaximumPerOffer)
        {
            return $"entry '{entry.Id}' declares more than "
                + $"{ApplicationTriggerIds.MaximumPerOffer} triggers.";
        }

        string? previous = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var trigger in triggers)
        {
            if (!ApplicationTriggerIds.IsValidToken(trigger))
                return $"entry '{entry.Id}' has an invalid trigger '{trigger}'.";
            if (!ApplicationTriggerIds.IsKnown(trigger))
                return $"entry '{entry.Id}' has an unknown trigger '{trigger}'.";
            if (!seen.Add(trigger))
                return $"entry '{entry.Id}' declares trigger '{trigger}' twice.";
            if (previous is not null && string.CompareOrdinal(previous, trigger) > 0)
                return $"entry '{entry.Id}' triggers must be sorted ordinally.";
            previous = trigger;
        }

        return null;
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static bool IsSafeModuleId(string? id) =>
        id is { Length: > 0 and <= 64 }
        && char.IsAsciiLetterOrDigit(id[0])
        && id.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');

    /// <summary>Text fields use tabs and newlines as canonical delimiters, so they cannot carry
    /// them. Control characters are refused rather than escaped; a display label never needs one.</summary>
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

    private static string? FutureHostApiWarning(ModuleRegistryDocument document)
    {
        var hidden = (document.Modules ?? [])
            .Where(entry => entry.MinHostApi > ModuleContract.Version)
            .OrderBy(entry => entry.Id, StringComparer.Ordinal)
            .ThenBy(entry => entry.Version, StringComparer.Ordinal)
            .ToArray();
        if (hidden.Length == 0)
            return null;
        return $"{hidden.Length} registry offer(s) require a host API newer than "
            + $"{ModuleContract.Version} and are hidden: "
            + string.Join(", ", hidden.Select(entry =>
                $"{entry.Id} {entry.Version} requires host API {entry.MinHostApi}"));
    }

    private sealed record Constraint(ModuleVersionRange Range, string RequiredBy);

    private sealed record Candidate(
        string Id,
        ModuleVersion Version,
        string VersionText,
        ModuleRegistryEntry? Entry);

    private sealed record CandidateSet(
        IReadOnlyList<Candidate> RawOffers,
        IReadOnlyList<Candidate> EligibleOffers,
        Candidate? Provided,
        string? ProvidedText,
        string? ProvidedError);
}
