using Re.Modules;
using Re.Platform.Local;
using Re.Product;

namespace Re.LauncherHost;

/// <summary>Resolves the current passive read-model compatibility facts from the profile, build
/// and environment without opening product.db, loading a module or writing state.</summary>
internal static class ReadModelCompatibilityContext
{
    internal static ReadModelCompatibility ForProfile(
        ProductPaths paths,
        string? catalogGeneration,
        bool requireCatalogGeneration) =>
        new(
            ReadModelCompatibilityRules.ScopeFor(paths.ProfileRoot, paths.PortableRoot),
            CurrentTrustMode(paths),
            catalogGeneration,
            requireCatalogGeneration,
            RequireScope: true);

    /// <summary>The command-surface snapshot is bound to the profile catalog generation and also
    /// to the catalog mutation revision so an active module/trust mutation invalidates the stored
    /// surface before the next active startup republishes a catalog generation.</summary>
    internal static ReadModelCompatibility ForCommandSurface(
        ProductPaths paths,
        string? catalogGeneration) =>
        ForProfile(paths, catalogGeneration, requireCatalogGeneration: true) with
        {
            CatalogRevision = CurrentCatalogRevision(paths),
            RequireCatalogRevision = true,
        };

    /// <summary>A packaged seed is a build-wide artifact, not a profile observation, so its
    /// recorded scope is not compared with the profile. Version, contract, trust and its bundled
    /// catalog generation still bind it to the current build.</summary>
    internal static ReadModelCompatibility ForBundle(
        ProductPaths paths,
        string? bundleCatalogGeneration) =>
        new(
            ReadModelCompatibilityRules.ScopeFor(paths.ProfileRoot, paths.PortableRoot),
            CurrentTrustMode(paths),
            bundleCatalogGeneration,
            RequireCatalogGeneration: true,
            RequireScope: false);

    /// <summary>The module inventory is also bound to the catalog mutation revision: a same-
    /// generation install, update or remove makes the previous inventory stale until an active
    /// composition republishes it.</summary>
    internal static ReadModelCompatibility ForModuleInventory(ProductPaths paths) =>
        ForProfile(paths, catalogGeneration: null, requireCatalogGeneration: false) with
        {
            CatalogRevision = CurrentCatalogRevision(paths),
            RequireCatalogRevision = true,
        };

    internal static string? CurrentCatalogGeneration(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return ReadCatalogGeneration(ModuleCatalogStore.ForPaths(paths));
    }

    internal static string? BundleCatalogGeneration(string releaseRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(releaseRoot);
        return ReadCatalogGeneration(new ModuleCatalogStore(Path.Combine(releaseRoot, "catalog")));
    }

    internal static string? CurrentCatalogRevision(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return ProductCatalogRevision.Read(paths);
    }

    private static string? ReadCatalogGeneration(ModuleCatalogStore catalog) =>
        catalog.TryReadCurrentGeneration(out var generation) ? generation : null;

    internal static ModuleTrustPolicy ApplyStoredTrustMode(
        ModuleTrustPolicy trust, ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(trust);
        ArgumentNullException.ThrowIfNull(paths);
        if (Environment.GetEnvironmentVariable("RL_MODULE_TRUST_MODE") is null
            && StaticReadModelStore.TryReadTrustMode(paths, out var storedTrustMode)
            && storedTrustMode is { Length: > 0 })
        {
            trust = trust with
            {
                Mode = string.Equals(storedTrustMode, "pinned", StringComparison.OrdinalIgnoreCase)
                    ? ModuleTrustMode.Pinned
                    : ModuleTrustMode.Permissive,
            };
        }
        return trust;
    }

    internal static string? CurrentTrustMode(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return ApplyStoredTrustMode(ModuleTrustPolicy.FromEnvironment(), paths).Mode.ToString();
    }
}
