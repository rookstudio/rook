using FluentAssertions;
using Re.Eco.Minecraft.Catalog;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft.Tests.Catalog;

public sealed class MinecraftCatalogTests
{
    [Fact]
    public async Task VersionsPreservePublisherFactsAndUseDeterministicNewestFirstOrder()
    {
        var source = new CatalogTestSource([
            Reference(WellKnownUids.Minecraft, "1.20.1", ComponentKind.Game,
                releaseType: "release", releaseTime: "2023-06-12T13:25:51Z", recommended: true),
            Reference(WellKnownUids.Minecraft, "1.21", ComponentKind.Game,
                releaseType: "snapshot", releaseTime: "2024-06-13T08:00:00Z"),
            Reference(WellKnownUids.Fabric, "0.16.0", ComponentKind.Loader),
        ]);

        var versions = await new MinecraftCatalog(source).ListVersionsAsync();

        versions.Select(version => version.Version).Should().Equal("1.21", "1.20.1");
        versions[1].Should().Be(new MinecraftVersionEntry(
            "1.20.1", "1.20.1", "release", "2023-06-12T13:25:51Z", true, true));
    }

    [Fact]
    public async Task LoadersAreFilteredByExactAndRangeMinecraftConstraints()
    {
        var source = new CatalogTestSource([
            Reference(WellKnownUids.Fabric, "exact", ComponentKind.Loader, mcVersion: "1.20.1"),
            Reference(WellKnownUids.Fabric, "wrong", ComponentKind.Loader, mcVersion: "1.19.4"),
            Reference(WellKnownUids.Fabric, "range", ComponentKind.Loader,
                mcVersionRange: "[1.20,1.20.4]"),
            Reference(WellKnownUids.Fabric, "open", ComponentKind.Loader,
                mcVersionRange: "(1.20.1,1.21)"),
            Reference(WellKnownUids.Fabric, "any", ComponentKind.Loader),
        ]);

        var loaders = await new MinecraftCatalog(source).ListLoadersAsync("1.20.1");

        loaders.Select(loader => loader.Version)
            .Should().BeEquivalentTo(["exact", "range", "any"]);
    }

    [Fact]
    public async Task OnlyFabricLoaderEntriesAreMarkedSupported()
    {
        var source = new CatalogTestSource([
            Reference(WellKnownUids.Fabric, "0.16.0", ComponentKind.Loader),
            Reference(WellKnownUids.Forge, "47.3.0", ComponentKind.Loader),
            Reference(WellKnownUids.NeoForge, "20.4.1", ComponentKind.Loader),
            Reference(WellKnownUids.Quilt, "0.27.1", ComponentKind.Loader),
        ]);

        var loaders = await new MinecraftCatalog(source).ListLoadersAsync("1.20.1");

        loaders.Single(loader => loader.Uid == WellKnownUids.Fabric).Supported.Should().BeTrue();
        loaders.Where(loader => loader.Uid != WellKnownUids.Fabric)
            .Should().OnlyContain(loader => !loader.Supported);
    }

    [Fact]
    public async Task TheCatalogUsesOnlyItsInjectedSource()
    {
        var source = new CatalogTestSource([
            Reference(WellKnownUids.Minecraft, "1.20.1", ComponentKind.Game),
        ]);
        var catalog = new MinecraftCatalog(source);

        await catalog.ListVersionsAsync();
        await catalog.ListVersionsAsync();

        source.IndexReads.Should().Be(2,
            "cache and offline policy belong to the injected source rather than the catalog");
    }

    private static MetaComponentRef Reference(
        string uid,
        string version,
        ComponentKind kind,
        string? releaseType = null,
        string? releaseTime = null,
        bool recommended = false,
        string? mcVersion = null,
        string? mcVersionRange = null) => new()
    {
        Uid = uid,
        Version = version,
        Name = version,
        Kind = kind,
        ReleaseType = releaseType,
        ReleaseTime = releaseTime,
        Recommended = recommended,
        McVersion = mcVersion,
        McVersionRange = mcVersionRange,
    };
}
