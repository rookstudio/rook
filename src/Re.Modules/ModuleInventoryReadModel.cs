using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Modules.Management;
using Re.Platform.Local;
using Re.Product;

namespace Re.Modules;

/// <summary>One module projected from an admitted catalog descriptor and the loader's verified
/// manifest metadata. This is a host-owned observation for passive projections; it carries no
/// live provider, plugin host or load context reference.</summary>
internal sealed record ModuleInventoryModule(
    string Id,
    string Version,
    string Entry,
    string Assembly,
    string Directory,
    string Kind,
    string Distribution,
    string Execution,
    string Root,
    string Origin,
    bool Signed,
    string Verification,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> Settings,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<ModuleGameContribution> Games)
{
    internal string? Error { get; init; }

    /// <summary>Validated desktop companion evidence from the loaded in-process generation, or
    /// null when the package is unsigned, guest-placed, revoked, duplicated or otherwise not
    /// authorized for a desktop view. Never persisted into the passive snapshot.</summary>
    internal ModuleDesktopCompanion? DesktopCompanion { get; init; }
}

/// <summary>Audit observations captured when the catalog generation was projected. A passive
/// audit renders this observation and never opens a package tree or trust store.</summary>
internal sealed record ModuleInventoryAudit(
    bool Healthy,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Notes,
    string Revocation,
    string TrustStore,
    string TrustStorePath,
    int TrustRecords);

/// <summary>Bounded host-owned inventory read model bound to one immutable catalog generation.
/// It is the only source for passive module list/show/audit rendering; a missing, mismatched or
/// corrupt snapshot is unavailable rather than a package rescan.</summary>
internal sealed record ModuleInventorySnapshot(
    int SchemaVersion,
    string Origin,
    string Scope,
    DateTimeOffset ObservedAt,
    ReadModelValidationContext ValidationContext,
    string Root,
    IReadOnlyList<string> BundledRoots,
    IReadOnlyList<ModuleInventoryModule> Modules,
    ModuleInventoryAudit Audit,
    string Warning)
{
    internal const int CurrentSchemaVersion = 2;

    [JsonIgnore]
    internal string CatalogGeneration => ValidationContext?.CatalogGeneration ?? string.Empty;

    [JsonIgnore]
    internal string TrustMode => ValidationContext?.TrustMode ?? string.Empty;
}

/// <summary>Atomic bounded store for module inventory snapshots under <c>catalog/v1/read-models</c>.
/// The store validates a snapshot against its catalog generation before returning it and never
/// creates files on a read path.</summary>
internal sealed class ModuleInventoryReadModelStore
{
    internal const string SnapshotFileName = "module-inventory.json";
    internal const int MaximumSnapshotBytes = 16 * 1024 * 1024;
    internal const int MaximumModules = 4096;

    private static readonly JsonSerializerOptions Json = CreateJsonOptions();

    private readonly string _catalogRoot;
    private readonly string? _bundleRoot;

    internal ModuleInventoryReadModelStore(string catalogRoot, string? bundleRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogRoot);
        _catalogRoot = Path.GetFullPath(catalogRoot);
        _bundleRoot = string.IsNullOrWhiteSpace(bundleRoot)
            ? null
            : Path.GetFullPath(bundleRoot);
    }

    internal static ModuleInventoryReadModelStore ForPaths(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new ModuleInventoryReadModelStore(Path.Combine(paths.Data, "catalog"));
    }

    internal static ModuleInventoryReadModelStore ForBundle(string releaseRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(releaseRoot);
        return new ModuleInventoryReadModelStore(
            Path.Combine(releaseRoot, "catalog"),
            releaseRoot);
    }

    internal string CatalogRoot => _catalogRoot;
    internal string ReadModelsRoot => Path.Combine(_catalogRoot, "v1", "read-models");
    internal string SnapshotPath => Path.Combine(ReadModelsRoot, SnapshotFileName);
    internal bool HasCatalogState =>
        Directory.Exists(_catalogRoot) || File.Exists(SnapshotPath);

    /// <summary>Drops the published inventory so a passive module read cannot serve an observation
    /// older than a committed module mutation. The next active composition republishes it.</summary>
    internal void Invalidate()
    {
        try
        {
            if (File.Exists(SnapshotPath))
                File.Delete(SnapshotPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Reads a snapshot only when the current catalog pointer exists and its generation
    /// matches the snapshot. A pointer mismatch reports stale/unknown rather than a bundled
    /// fallback.</summary>
    internal bool TryRead(
        ReadModelCompatibility expected,
        out ModuleInventorySnapshot? snapshot,
        out string? error)
    {
        snapshot = null;
        error = null;
        var catalogStore = new ModuleCatalogStore(_catalogRoot);
        if (!catalogStore.TryReadCurrentGeneration(out var catalogGeneration, out var catalogError)
            || string.IsNullOrWhiteSpace(catalogGeneration))
        {
            error = "Module catalog is unavailable: "
                + (catalogError ?? "no catalog generation has been published.");
            return false;
        }
        if (!File.Exists(SnapshotPath))
        {
            error = "No module inventory snapshot has been published for the current catalog.";
            return false;
        }

        try
        {
            var bytes = RegularFile.ReadAllBytes(SnapshotPath, MaximumSnapshotBytes);
            ModuleInventorySnapshot? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<ModuleInventorySnapshot>(bytes, Json);
            }
            catch (JsonException exception)
            {
                error = $"Module inventory snapshot is corrupt: {exception.Message}";
                return false;
            }
            catch (NotSupportedException exception)
            {
                error = $"Module inventory snapshot is not supported: {exception.Message}";
                return false;
            }

            if (parsed is null)
            {
                error = "Module inventory snapshot is empty.";
                return false;
            }
            if (!Validate(parsed, out var validationError))
            {
                error = validationError;
                return false;
            }
            var effective = expected with
            {
                CatalogGeneration = catalogGeneration,
                RequireCatalogGeneration = true,
            };
            if (!ReadModelCompatibilityRules.ValidateCompatibility(
                    parsed.Scope,
                    parsed.ValidationContext,
                    effective,
                    out var compatibilityError))
            {
                error = compatibilityError;
                return false;
            }
            snapshot = parsed;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or NotSupportedException)
        {
            error = $"Module inventory snapshot could not be read: {exception.Message}";
            return false;
        }
    }

    internal bool TryReadForBundle(
        ProductPaths paths,
        ReadModelCompatibility expected,
        out ModuleInventorySnapshot? snapshot,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (ForPaths(paths).HasCatalogState)
        {
            snapshot = null;
            error = "The profile has catalog state; a bundled seed cannot answer for it.";
            return false;
        }
        if (!TryRead(expected with { RequireScope = false }, out snapshot, out error)
            || snapshot is null
            || _bundleRoot is null)
        {
            return false;
        }
        var bundledRoot = Path.Combine(_bundleRoot, "modules");
        var modules = new List<ModuleInventoryModule>(snapshot.Modules.Count);
        foreach (var module in snapshot.Modules)
        {
            var origin = string.Equals(module.Origin, "bundled", StringComparison.Ordinal)
                ? "bundled"
                : "user";
            var root = origin == "bundled" ? bundledRoot : paths.UserModules;
            var directory = origin == "bundled"
                ? RebaseDirectory(module.Directory, snapshot.BundledRoots, bundledRoot)
                : RebaseSingleDirectory(module.Directory, snapshot.Root, paths.UserModules);
            modules.Add(module with { Root = root, Directory = directory });
        }
        snapshot = snapshot with
        {
            Root = paths.UserModules,
            BundledRoots = [bundledRoot],
            Modules = modules,
        };
        return true;
    }

    private static string RebaseDirectory(
        string directory,
        IReadOnlyList<string> roots,
        string replacementRoot)
    {
        foreach (var root in roots)
        {
            var rebased = RebaseSingleDirectory(directory, root, replacementRoot);
            if (!string.Equals(rebased, directory, StringComparison.Ordinal)
                || string.Equals(directory, root, StringComparison.Ordinal))
                return rebased;
        }
        return directory;
    }

    private static string RebaseSingleDirectory(
        string directory,
        string previousRoot,
        string replacementRoot)
    {
        if (string.IsNullOrWhiteSpace(directory)
            || string.IsNullOrWhiteSpace(previousRoot))
            return directory;
        var normalizedDirectory = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(directory));
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(previousRoot));
        if (string.Equals(normalizedDirectory, normalizedRoot, StringComparison.Ordinal))
            return replacementRoot;
        if (!normalizedDirectory.StartsWith(
                normalizedRoot + Path.DirectorySeparatorChar,
                StringComparison.Ordinal))
            return directory;
        var relative = normalizedDirectory[(normalizedRoot.Length + 1)..];
        return Path.Combine(replacementRoot, relative);
    }

    internal void Write(ModuleInventorySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!Validate(snapshot, out var error))
            throw new ArgumentException(error, nameof(snapshot));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, Json);
        if (bytes.Length > MaximumSnapshotBytes)
        {
            throw new InvalidOperationException(
                $"Module inventory snapshot is {bytes.Length} bytes, above the "
                + $"{MaximumSnapshotBytes}-byte limit.");
        }
        Directory.CreateDirectory(ReadModelsRoot);
        AtomicFile.Write(SnapshotPath, bytes);
    }

    internal static bool Validate(ModuleInventorySnapshot snapshot, out string error)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.SchemaVersion != ModuleInventorySnapshot.CurrentSchemaVersion)
        {
            error = $"Module inventory schema {snapshot.SchemaVersion} is unsupported.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(snapshot.Origin))
        {
            error = "Module inventory snapshot has no origin.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(snapshot.Scope))
        {
            error = "Module inventory snapshot has no scope.";
            return false;
        }
        if (snapshot.ObservedAt == default)
        {
            error = "Module inventory snapshot has no observation time.";
            return false;
        }
        if (snapshot.ValidationContext is not { } validation
            || string.IsNullOrWhiteSpace(validation.ProductVersion)
            || string.IsNullOrWhiteSpace(validation.ModuleContractVersion))
        {
            error = "Module inventory snapshot has no validation context.";
            return false;
        }
        if (!ModuleCatalogStore.IsSafeGeneration(snapshot.CatalogGeneration))
        {
            error = "Module inventory snapshot has an invalid catalog generation.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(snapshot.TrustMode))
        {
            error = "Module inventory snapshot has no trust mode.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(snapshot.Root)
            || snapshot.BundledRoots is null
            || snapshot.BundledRoots.Count > MaximumModules)
        {
            error = "Module inventory snapshot has an invalid root set.";
            return false;
        }
        if (snapshot.Modules is null || snapshot.Modules.Count > MaximumModules)
        {
            error = "Module inventory snapshot has an invalid module list.";
            return false;
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in snapshot.Modules)
        {
            if (module is null)
            {
                error = "Module inventory snapshot contains a null module.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(module.Id)
                || string.IsNullOrWhiteSpace(module.Version)
                || string.IsNullOrWhiteSpace(module.Entry)
                || string.IsNullOrWhiteSpace(module.Assembly)
                || string.IsNullOrWhiteSpace(module.Kind)
                || string.IsNullOrWhiteSpace(module.Distribution)
                || string.IsNullOrWhiteSpace(module.Execution)
                || string.IsNullOrWhiteSpace(module.Origin)
                || string.IsNullOrWhiteSpace(module.Verification))
            {
                error = $"Module inventory entry '{module.Id}' is missing required fields.";
                return false;
            }
            if (!ids.Add(module.Id))
            {
                error = $"Module inventory snapshot contains duplicate module id '{module.Id}'.";
                return false;
            }
            if (module.Permissions is null
                || module.Settings is null
                || module.Capabilities is null
                || module.Games is null)
            {
                error = $"Module inventory entry '{module.Id}' has missing declaration lists.";
                return false;
            }
        }
        if (snapshot.Audit is null
            || snapshot.Audit.Errors is null
            || snapshot.Audit.Notes is null
            || string.IsNullOrWhiteSpace(snapshot.Audit.Revocation)
            || string.IsNullOrWhiteSpace(snapshot.Audit.TrustStore))
        {
            error = "Module inventory snapshot has an invalid audit record.";
            return false;
        }
        error = string.Empty;
        return true;
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = false,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}

/// <summary>Projects a verified startup or daemon generation into a passive inventory snapshot.
/// No package tree is read again: descriptors and loader verification are joined by module id.
/// Publication is best-effort and never blocks active startup.</summary>
internal static class ModuleInventoryProjection
{
    internal const string ActiveOrigin = "active-module-inventory";

    internal static ModuleInventorySnapshot? Publish(
        ProductPaths paths,
        ModuleDeployment deployment,
        LauncherModuleSet modules,
        ModuleInventoryProjectionInput input)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(deployment);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(input);
        if (input.Catalog is null)
            return null;
        try
        {
            var snapshot = Build(paths, deployment, modules, input.Catalog, input.Revocations,
                input.RevocationError, input.Now);
            ModuleInventoryReadModelStore.ForPaths(paths).Write(snapshot);
            return snapshot;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or ArgumentException
            or NotSupportedException)
        {
            return null;
        }
    }

    internal static ModuleInventorySnapshot Build(
        ProductPaths paths,
        ModuleDeployment deployment,
        LauncherModuleSet modules,
        ModuleCatalogSnapshot catalog,
        ModuleRevocationList? revocations,
        string? revocationError,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(deployment);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(catalog);

        var userRoot = Normalize(deployment.Root);
        var loadedById = modules.Modules
            .GroupBy(module => module.Module.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var inventory = new List<ModuleInventoryModule>(catalog.Descriptors.Count);
        foreach (var descriptor in catalog.Descriptors)
        {
            loadedById.TryGetValue(descriptor.Id, out var loaded);
            var directory = loaded?.SnapshotPath ?? string.Empty;
            var root = ResolveRoot(deployment.LoadRoots, directory, out var origin);
            var verification = loaded?.Verification ?? ModuleVerification.Unsigned;
            inventory.Add(new ModuleInventoryModule(
                descriptor.Id,
                descriptor.Version,
                descriptor.Entry,
                descriptor.Assembly,
                directory,
                descriptor.Kind,
                descriptor.Distribution,
                descriptor.Execution,
                root,
                origin,
                verification == ModuleVerification.Signed,
                VerificationText(verification),
                descriptor.Permissions,
                descriptor.Settings,
                descriptor.Capabilities,
                descriptor.Games)
            {
                Error = null,
                DesktopCompanion = DesktopCompanionFor(
                    descriptor, loaded, modules, revocations),
            });
        }
        inventory.Sort((left, right) => StringComparer.Ordinal.Compare(left.Id, right.Id));

        var errors = ModuleReleaseRefusalSummary.ErrorsWithoutUserRootRefusals(
            modules,
            userRoot,
            out _).ToArray();
        if (!string.IsNullOrWhiteSpace(revocationError))
            errors = [.. errors, revocationError!];
        var trustStore = ModuleTrustStore.Inspect(userRoot, [], null);
        var revocationState = revocations is not null
            ? revocations.Stale ? "stale" : "fresh"
            : "not-configured";
        var notes = new List<string>();
        if (trustStore.Findings.Count > 0)
            notes.AddRange(trustStore.Findings);
        var observed = now ?? DateTimeOffset.UtcNow;
        return new ModuleInventorySnapshot(
            ModuleInventorySnapshot.CurrentSchemaVersion,
            ActiveOrigin,
            Scope(paths),
            observed.ToUniversalTime(),
            ReadModelValidationContext.Current(
                catalog.Generation,
                deployment.TrustPolicy.Mode.ToString().ToLowerInvariant(),
                ProductCatalogRevision.Read(paths)),
            userRoot,
            (deployment.BundledRoots ?? []).ToArray(),
            inventory,
            new ModuleInventoryAudit(
                errors.Length == 0,
                errors,
                notes,
                revocationState,
                trustStore.State,
                trustStore.Path,
                trustStore.Records),
            ModuleManagementOperations.TrustWarning);
    }

    private static ModuleDesktopCompanion? DesktopCompanionFor(
        ModuleDescriptor descriptor,
        LoadedModule? loaded,
        LauncherModuleSet modules,
        ModuleRevocationList? revocations)
    {
        if (loaded is null
            || loaded.Guest
            || loaded.Verification != ModuleVerification.Signed
            || !string.Equals(loaded.Module.Id, descriptor.Id, StringComparison.Ordinal)
            || !string.Equals(loaded.GenerationId, modules.GenerationId, StringComparison.Ordinal)
            || !string.Equals(loaded.Execution, ModuleExecution.InProcess, StringComparison.Ordinal)
            || loaded.DesktopCompanion is not { } companion
            || string.IsNullOrWhiteSpace(loaded.SignerId)
            || !string.Equals(companion.Signer, loaded.SignerId, StringComparison.Ordinal)
            || !string.Equals(loaded.ManifestVersion, descriptor.Version, StringComparison.Ordinal)
            || !string.Equals(loaded.ManifestAssembly, descriptor.Assembly, StringComparison.Ordinal)
            || !string.Equals(loaded.ManifestEntry, descriptor.Entry, StringComparison.Ordinal)
            || !string.Equals(loaded.ManifestKind, descriptor.Kind, StringComparison.Ordinal)
            || !ModuleExecution.IsKnown(descriptor.Execution)
            || descriptor.MinHostApi > ModuleContract.Version
            || !ModulePlatforms.Supports(descriptor.Platforms)
            || revocations?.Match(
                descriptor.Id, descriptor.Version, loaded.ManifestSha256) is not null)
            return null;
        return companion;
    }

    private static string ResolveRoot(
        IReadOnlyList<string> roots,
        string directory,
        out string origin)
    {
        if (!string.IsNullOrWhiteSpace(directory))
        {
            var normalizedDirectory = Normalize(directory);
            foreach (var root in roots)
            {
                var normalizedRoot = Normalize(root);
                if (string.Equals(normalizedDirectory, normalizedRoot, StringComparison.Ordinal)
                    || normalizedDirectory.StartsWith(
                        normalizedRoot + Path.DirectorySeparatorChar,
                        StringComparison.Ordinal))
                {
                    origin = roots.Count > 0
                        && string.Equals(
                            normalizedRoot,
                            Normalize(roots[^1]),
                            StringComparison.Ordinal)
                            ? "user"
                            : "bundled";
                    return normalizedRoot;
                }
            }
        }
        origin = "user";
        return roots.Count > 0 ? Normalize(roots[^1]) : string.Empty;
    }

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static string Scope(ProductPaths paths) =>
        ReadModelCompatibilityRules.ScopeFor(paths.ProfileRoot, paths.PortableRoot);

    private static string VerificationText(ModuleVerification verification) => verification switch
    {
        ModuleVerification.Signed => "signed",
        ModuleVerification.DigestOnly => "digest-only",
        ModuleVerification.Revoked => "revoked",
        _ => "unsigned",
    };
}

/// <summary>Inputs for publishing one startup or reload projection.</summary>
internal sealed record ModuleInventoryProjectionInput(
    ModuleCatalogSnapshot? Catalog,
    ModuleRevocationList? Revocations = null,
    string? RevocationError = null,
    DateTimeOffset? Now = null);
