using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Tests.Support;

internal static class ModuleTestData
{
    public static readonly DateTimeOffset At = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

    public static ModuleInfo Info(
        string id,
        string version = "1.0.0",
        string? healthState = "loaded",
        IReadOnlyList<string>? healthErrors = null,
        IReadOnlyDictionary<string, string>? plugins = null,
        string kind = ModuleKinds.Extension,
        string distribution = "bundled",
        string origin = "user",
        string root = "/modules",
        bool signed = false,
        string? verification = null,
        IReadOnlyList<string>? permissions = null,
        IReadOnlyList<string>? settings = null,
        IReadOnlyList<string>? capabilities = null,
        IReadOnlyList<ModuleGameContribution>? games = null) =>
        new(
            id,
            version,
            kind,
            distribution,
            "in-process",
            origin,
            root,
            root.TrimEnd('/') + "/" + id,
            "Sample.Module",
            "Sample.Module.dll",
            Signed: signed,
            Verification: verification ?? (signed ? "verified" : "unsigned"),
            Permissions: permissions ?? ["filesystem:read"],
            Settings: settings ?? ["sample-setting"],
            Capabilities: capabilities ?? ["example:hello"],
            Games: games ??
            [
                new ModuleGameContribution(
                    "eco:fixture",
                    "Fixture Game",
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["local"] = "fixture" },
                    "game.exe",
                    ["fixture"],
                    ["java"]),
            ],
            Health: healthState is null
                ? null
                : new ModuleHealthState(
                    id,
                    healthState,
                    healthErrors ?? [],
                    plugins ?? new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["re.sample"] = "active",
                    }));

    public static ModuleAuditSummary Audit(
        bool healthy = true,
        IReadOnlyList<string>? errors = null,
        IReadOnlyList<string>? notes = null,
        string revocation = "not-configured",
        string trustStore = "absent",
        string trustStorePath = "/modules/.trust/modules.json",
        int trustRecords = 0) =>
        new(
            healthy,
            errors ?? [],
            notes ?? ["trust store note"],
            revocation,
            trustStore,
            trustStorePath,
            trustRecords);

    public static ModuleCatalogObservation Catalog(
        IReadOnlyList<ModuleInfo>? modules = null,
        string trustMode = "permissive",
        string root = "/modules",
        IReadOnlyList<string>? bundledRoots = null,
        ModuleAuditSummary? audit = null,
        IReadOnlyList<string>? warnings = null,
        IReadOnlyList<string>? duplicateIds = null,
        bool healthAvailable = true,
        DateTimeOffset? observedAt = null) =>
        new(
            modules ?? [Info("module-a")],
            trustMode,
            root,
            bundledRoots ?? ["/bundle/modules"],
            audit ?? Audit(),
            warnings ?? ["Modules run as trusted code."],
            duplicateIds ?? [],
            healthAvailable,
            observedAt ?? At);

    public static ModuleDetail Detail(
        ModuleInfo module,
        string generation,
        long revision,
        string trustMode = "permissive",
        ModuleAuditSummary? audit = null,
        IReadOnlyList<string>? warnings = null,
        bool healthAvailable = true,
        string daemonEpoch = "epoch-1") =>
        new(
            module,
            trustMode,
            audit ?? Audit(),
            warnings ?? ["Modules run as trusted code."],
            healthAvailable,
            generation,
            revision)
        {
            DaemonEpoch = daemonEpoch,
        };

    public static ModuleOffer Offer(
        string id,
        string version = "2.0.0",
        bool installed = false,
        string? installedVersion = null,
        bool updateAvailable = false,
        string source = "registry",
        bool optional = false,
        bool defaultOffer = true,
        string? group = "Samples",
        IReadOnlyList<string>? tags = null,
        IReadOnlyList<string>? platforms = null,
        IReadOnlyList<string>? triggers = null,
        IReadOnlyList<ModuleOfferDependency>? dependencies = null,
        string kind = ModuleKinds.Extension,
        string? displayName = null) =>
        new(
            id,
            version,
            kind,
            displayName ?? "Module " + id,
            "A registry offer.",
            Optional: optional,
            Default: defaultOffer,
            Group: group,
            Tags: tags ?? ["sample"],
            Platforms: platforms ?? ["linux"],
            Dependencies: dependencies ?? [new ModuleOfferDependency("re.base", "^1.0.0")],
            PackageUrl: $"https://example.invalid/{id}-{version}.tar.gz",
            Sha256: new string('a', 64),
            License: "MIT",
            Homepage: $"https://example.invalid/{id}",
            Source: source,
            Installed: installed,
            InstalledVersion: installedVersion,
            UpdateAvailable: updateAvailable)
        {
            Triggers = triggers ?? [],
        };

    public static ModuleRegistryObservation Registry(
        IReadOnlyList<ModuleOffer>? offers = null,
        string source = "https://example.invalid/registry.json",
        string name = "Test Registry",
        bool stale = false,
        string? warning = "unsigned registry accepted under permissive trust",
        IReadOnlyList<ModuleRegistrySourceInfo>? sources = null,
        int hiddenForPlatform = 0) =>
        new(
            source,
            name,
            At,
            At.AddDays(30),
            stale,
            warning,
            offers ?? [Offer("module-a")],
            sources ??
            [
                new ModuleRegistrySourceInfo(
                    "Test Registry",
                    "https://example.invalid/registry.json",
                    Stale: false,
                    Warning: null),
            ],
            hiddenForPlatform);

    public static ModulesPage Page(
        IReadOnlyList<ModuleInfo> items,
        string? cursor,
        StateStamp stamp,
        string trustMode = "permissive",
        string root = "/modules",
        IReadOnlyList<string>? bundledRoots = null,
        ModuleAuditSummary? audit = null,
        IReadOnlyList<string>? warnings = null,
        IReadOnlyList<string>? duplicateIds = null,
        bool healthAvailable = true,
        DateTimeOffset? observedAt = null) =>
        new(
            items,
            cursor,
            stamp.CatalogGeneration,
            stamp.Revision,
            stamp.DaemonEpoch,
            trustMode,
            root,
            bundledRoots ?? ["/bundle/modules"],
            audit ?? Audit(),
            warnings ?? ["Modules run as trusted code."],
            duplicateIds ?? [],
            healthAvailable,
            observedAt ?? At);

    public static ModuleRegistryPage RegistryPage(
        IReadOnlyList<ModuleOffer> items,
        string? cursor,
        StateStamp stamp,
        string source = "https://example.invalid/registry.json",
        string name = "Test Registry",
        bool stale = false,
        string? warning = "unsigned registry accepted under permissive trust",
        IReadOnlyList<ModuleRegistrySourceInfo>? sources = null,
        int hiddenForPlatform = 0) =>
        new(
            items,
            cursor,
            stamp.CatalogGeneration,
            stamp.Revision,
            stamp.DaemonEpoch,
            source,
            name,
            At,
            At.AddDays(30),
            stale,
            warning,
            sources ??
            [
                new ModuleRegistrySourceInfo(
                    "Test Registry",
                    "https://example.invalid/registry.json",
                    Stale: false,
                    Warning: null),
            ],
            hiddenForPlatform);
}

internal sealed class FakeModuleCatalogSource : IModuleCatalogSource
{
    public ModuleCatalogObservation Catalog { get; set; } = ModuleTestData.Catalog();

    public ModuleRegistryObservation Registry { get; set; } = ModuleTestData.Registry();

    public ApiException? ModulesError { get; set; }

    public ApiException? RegistryError { get; set; }

    public Func<bool, CancellationToken, Task<ModuleCatalogObservation>>? ReadModules { get; set; }

    public Func<bool, CancellationToken, Task<ModuleRegistryObservation>>? ReadRegistry { get; set; }

    public int ModuleReads { get; private set; }

    public int RegistryReads { get; private set; }

    public bool? LastIncludeHealth { get; private set; }

    public bool? LastRefresh { get; private set; }

    public async Task<ModuleCatalogObservation> ReadModulesAsync(
        bool includeHealth,
        CancellationToken ct = default)
    {
        ModuleReads++;
        LastIncludeHealth = includeHealth;
        if (ReadModules is not null)
            return await ReadModules(includeHealth, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (ModulesError is not null)
            throw ModulesError;
        return Catalog;
    }

    public async Task<ModuleRegistryObservation> ReadRegistryAsync(
        bool refresh,
        CancellationToken ct = default)
    {
        RegistryReads++;
        LastRefresh = refresh;
        if (ReadRegistry is not null)
            return await ReadRegistry(refresh, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (RegistryError is not null)
            throw RegistryError;
        return Registry;
    }
}
