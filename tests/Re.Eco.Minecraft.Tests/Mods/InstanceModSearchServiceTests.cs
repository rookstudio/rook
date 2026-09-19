using FluentAssertions;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Tests.Instances;
using ReLib.Mods.Abstractions.Models;
using ReLib.Mods.Abstractions.Providers;

namespace Re.Eco.Minecraft.Tests.Mods;

public sealed class InstanceModSearchServiceTests
{
    [Fact]
    public async Task FabricSearchUsesTheDurableInstanceCompatibilityAndDoesNotMutateIt()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        await registry.CreateAsync(new CreateMinecraftInstance(
            "fabric-main", "Fabric", "1.20.1", MinecraftLoader.Fabric("0.15.11")));
        var writesBeforeSearch = store.SetCount;
        var provider = new FakeSearchProvider();
        var service = new InstanceModSearchService(
            new MinecraftInstanceResolver(registry), provider);

        var results = await service.SearchAsync("fabric-main", "performance");

        results.Should().ContainSingle().Which.Should().Be(
            new ModSearchHit("modrinth", "sodium", "Sodium", "Renderer optimization"));
        provider.Calls.Should().ContainSingle().Which.Should()
            .Be(("performance", "1.20.1", "fabric"));
        store.SetCount.Should().Be(writesBeforeSearch);
    }

    [Fact]
    public async Task VanillaSearchIsExplicitlyUnsupportedBeforeTheProviderIsCalled()
    {
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        await registry.CreateAsync(new CreateMinecraftInstance("vanilla", "Vanilla", "1.21"));
        var provider = new FakeSearchProvider();
        var service = new InstanceModSearchService(
            new MinecraftInstanceResolver(registry), provider);

        var act = () => service.SearchAsync("vanilla", "maps");

        await act.Should().ThrowAsync<ModSearchUnsupportedException>()
            .WithMessage("*Vanilla*cannot prove Vanilla compatibility*");
        provider.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task CancellationStopsBeforeInstanceResolutionOrProviderAccess()
    {
        var store = new MemoryStore();
        var provider = new FakeSearchProvider();
        var service = new InstanceModSearchService(
            new MinecraftInstanceResolver(new MinecraftInstanceRegistry(store)), provider);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var act = () => service.SearchAsync("missing", "query", cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        provider.Calls.Should().BeEmpty();
        store.SetCount.Should().Be(0);
    }

    [Fact]
    public async Task ReLibAdapterForwardsCompatibilityCancellationAndReturnsMetadataOnlyProjection()
    {
        var reLib = new FakeReLibProvider();
        var adapter = new ReLibModrinthSearchProvider(reLib);
        using var cancellation = new CancellationTokenSource();

        var results = await adapter.SearchAsync(
            "optimization", "1.20.1", "fabric", cancellation.Token);

        reLib.Searches.Should().ContainSingle().Which.Should()
            .Be(("optimization", 20, 0, "1.20.1", "fabric"));
        reLib.LastCancellationToken.Should().Be(cancellation.Token);
        results.Should().Equal(new ModSearchHit(
            "modrinth", "sodium", "Sodium", "Renderer optimization"));
        typeof(ModSearchHit).GetProperties().Select(property => property.Name).Should()
            .Equal("Provider", "ProjectId", "Title", "Summary");
    }

    private sealed class FakeSearchProvider : IModSearchProvider
    {
        public string Provider => "modrinth";
        public List<(string Query, string MinecraftVersion, string Loader)> Calls { get; } = [];

        public Task<IReadOnlyList<ModSearchHit>> SearchAsync(
            string query,
            string minecraftVersion,
            string loader,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add((query, minecraftVersion, loader));
            return Task.FromResult<IReadOnlyList<ModSearchHit>>(
                [new("modrinth", "sodium", "Sodium", "Renderer optimization")]);
        }
    }

    private sealed class FakeReLibProvider : IModProvider
    {
        public ModSource Source => ModSource.Modrinth;
        public List<(string Query, int Limit, int Offset, string? MinecraftVersion, string? Loader)>
            Searches { get; } = [];
        public CancellationToken LastCancellationToken { get; private set; }

        public Task<IReadOnlyList<ModSearchResult>> SearchAsync(
            string query, int limit = 20, int offset = 0, string? mcVersion = null,
            string? loader = null, CancellationToken ct = default)
        {
            LastCancellationToken = ct;
            Searches.Add((query, limit, offset, mcVersion, loader));
            return Task.FromResult<IReadOnlyList<ModSearchResult>>(
                [new()
                {
                    ProjectId = "sodium",
                    Name = "Sodium",
                    Description = "Renderer optimization",
                    Author = "author",
                    Source = ModSource.Modrinth,
                    LatestVersion = "0.5.8",
                    LatestVersionId = "version-id",
                    Downloads = 42,
                    Categories = ["fabric"],
                }]);
        }

        public Task<Mod?> GetLatestVersionAsync(
            string projectId, string mcVersion, string? loader,
            CancellationToken ct = default) => throw Unexpected();

        public Task<IReadOnlyList<ModVersionCandidate>> GetVersionsAsync(
            string projectId, CancellationToken ct = default) => throw Unexpected();

        public Task<Mod?> GetFileAsync(
            string projectId, string fileId, CancellationToken ct = default) => throw Unexpected();

        public Task<Stream> OpenDownloadStreamAsync(
            Mod mod, CancellationToken ct = default) => throw Unexpected();

        public Task<bool?> CheckForUpdateAsync(
            Mod mod, CancellationToken ct = default) => throw Unexpected();

        private static InvalidOperationException Unexpected() =>
            new("Search must not resolve versions, dependencies, sizes, or downloads.");
    }
}
