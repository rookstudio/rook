using FluentAssertions;
using Re.Eco.Minecraft.Catalog;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft.Tests.Catalog;

public sealed class MinecraftVersionCatalogRefreshTests : IDisposable
{
    private readonly string _cacheDir = Path.Combine(
        Path.GetTempPath(), "relx-refresh-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task RefreshReadsTheSourceAndDropsTheStaleIndexTheEngineRevalidatesAgainst()
    {
        Directory.CreateDirectory(_cacheDir);
        var indexFile = Path.Combine(_cacheDir, "index.json");
        await File.WriteAllTextAsync(indexFile, "[stale index the engine would still serve]");
        var source = new CatalogTestSource([
            Reference(WellKnownUids.Minecraft, "1.20.1"),
            Reference(WellKnownUids.Minecraft, "1.21.1"),
        ]);
        var catalog = new MinecraftVersionCatalog(new MinecraftCatalog(source), _cacheDir);

        var result = await catalog.RefreshAsync();

        source.IndexReads.Should().Be(1, "a refresh proves the source is reachable, live");
        result.VersionCount.Should().Be(2);
        result.IndexCacheCleared.Should().BeTrue();
        File.Exists(indexFile).Should().BeFalse(
            "the next install or launch must revalidate rather than serve the stale index");
    }

    [Fact]
    public async Task RefreshReportsNoClearWhenNoIndexCacheExistsYet()
    {
        Directory.CreateDirectory(_cacheDir);
        var source = new CatalogTestSource([Reference(WellKnownUids.Minecraft, "1.20.1")]);
        var catalog = new MinecraftVersionCatalog(new MinecraftCatalog(source), _cacheDir);

        var result = await catalog.RefreshAsync();

        result.VersionCount.Should().Be(1);
        result.IndexCacheCleared.Should().BeFalse();
    }

    [Fact]
    public async Task AnUnreachableSourceFailsTheRefreshBeforeTheCachedIndexIsTouched()
    {
        Directory.CreateDirectory(_cacheDir);
        var indexFile = Path.Combine(_cacheDir, "index.json");
        await File.WriteAllTextAsync(indexFile, "[the offline launch still needs this]");
        var source = new CatalogTestSource(failure: new HttpRequestException("no network"));
        var catalog = new MinecraftVersionCatalog(new MinecraftCatalog(source), _cacheDir);

        var act = () => catalog.RefreshAsync();

        await act.Should().ThrowAsync<HttpRequestException>();
        File.Exists(indexFile).Should().BeTrue(
            "a failed refresh must leave an installed instance launchable offline");
    }

    private static MetaComponentRef Reference(string uid, string version) => new()
    {
        Uid = uid,
        Version = version,
        Name = version,
        Kind = ComponentKind.Game,
    };

    public void Dispose()
    {
        try { Directory.Delete(_cacheDir, recursive: true); }
        catch (DirectoryNotFoundException) { /* never created */ }
    }
}
