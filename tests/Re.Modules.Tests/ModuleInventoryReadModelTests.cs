using FluentAssertions;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;

namespace Re.Modules.Tests;

public sealed class ModuleInventoryReadModelTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rook-inventory-model-").FullName;

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void StoreRejectsMismatchedScopeVersionContractTrustAndGeneration()
    {
        var paths = Paths("profile");
        var catalog = new ModuleCatalogStore(Path.Combine(paths.Data, "catalog"))
            .Publish([], DateTimeOffset.UtcNow, "gen-1");
        var store = ModuleInventoryReadModelStore.ForPaths(paths);
        var snapshot = Snapshot(paths, catalog.Generation);
        var expected = Expected(paths, trustMode: "Permissive", requireCatalogGeneration: true);
        store.Write(snapshot);

        store.TryRead(expected, out _, out _).Should().BeTrue();
        store.TryRead(expected with { Scope = "profile:/other" }, out _, out var error)
            .Should().BeFalse();
        error.Should().Contain("scope");

        store.Write(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with { ProductVersion = "other" },
        });
        store.TryRead(expected, out _, out error).Should().BeFalse();
        error.Should().Contain("product version");

        store.Write(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with { ModuleContractVersion = "999" },
        });
        store.TryRead(expected, out _, out error).Should().BeFalse();
        error.Should().Contain("module contract version");

        store.Write(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with { TrustMode = "Pinned" },
        });
        store.TryRead(expected, out _, out error).Should().BeFalse();
        error.Should().Contain("trust mode");

        store.Write(snapshot with
        {
            ValidationContext = snapshot.ValidationContext with { CatalogGeneration = "gen-2" },
        });
        store.TryRead(expected, out _, out error).Should().BeFalse();
        error.Should().Contain("catalog generation");
    }

    [Fact]
    public void BundleSeedIsAllowedOnlyWhenTheProfileHasNoCatalogState()
    {
        var now = DateTimeOffset.UtcNow;
        var fresh = Paths("fresh");
        var bundleCatalog = new ModuleCatalogStore(Path.Combine(_root, "bundle", "catalog"))
            .Publish([], now, "bundle-gen");
        var bundleStore = ModuleInventoryReadModelStore.ForBundle(Path.Combine(_root, "bundle"));
        bundleStore.Write(Snapshot(fresh, bundleCatalog.Generation));

        var freshExpected = Expected(fresh, trustMode: "Permissive", requireCatalogGeneration: true);
        freshExpected = freshExpected with { RequireScope = false };
        bundleStore.TryReadForBundle(fresh, freshExpected, out var loaded, out var error)
            .Should().BeTrue(error);
        loaded!.Root.Should().Be(fresh.UserModules);

        var withCatalog = Paths("with-catalog");
        _ = new ModuleCatalogStore(Path.Combine(withCatalog.Data, "catalog"))
            .Publish([], now, "profile-gen");
        var withCatalogExpected = freshExpected with { Scope = "user" };
        bundleStore.TryReadForBundle(withCatalog, withCatalogExpected, out var refused, out var refusedError)
            .Should().BeFalse();
        refused.Should().BeNull();
        refusedError.Should().Contain("catalog state");
    }

    private ProductPaths Paths(string name) => new(
        Path.Combine(_root, name, "data"),
        Path.Combine(_root, name, "config"),
        Path.Combine(_root, name, "cache"),
        Path.Combine(_root, name, "run"));

    private static ReadModelCompatibility Expected(
        ProductPaths paths, string trustMode, bool requireCatalogGeneration) =>
        new(
            ReadModelCompatibilityRules.ScopeFor(paths.ProfileRoot, paths.PortableRoot),
            trustMode,
            CatalogGeneration: null,
            RequireCatalogGeneration: requireCatalogGeneration,
            RequireScope: true);

    private static ModuleInventorySnapshot Snapshot(
        ProductPaths paths, string catalogGeneration) =>
        new(
            ModuleInventorySnapshot.CurrentSchemaVersion,
            "test-inventory",
            "user",
            DateTimeOffset.UtcNow,
            ReadModelValidationContext.Current(catalogGeneration, "Permissive"),
            paths.UserModules,
            [],
            [],
            new ModuleInventoryAudit(
                true,
                [],
                [],
                "not-configured",
                "absent",
                Path.Combine(paths.UserModules, ".trust", "modules.json"),
                0),
            "test warning");
}
