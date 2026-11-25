using FluentAssertions;
using Re.Abi;
using Re.Cli.App;
using Re.Cli.Commands.Product;
using Re.Eco.Minecraft.Catalog;

namespace Re.Acceptance.Tests.Product;

/// <summary>The interactive version and loader prompts of <c>rl minecraft play</c>. The chooser is
/// tested with a scripted prompt and a canned catalog, so the prompt text, recommended-first order
/// and typed fallback are deterministic and reach no network.</summary>
public sealed class MinecraftPlayChooserTests
{
    [Fact]
    public async Task Version_PutsTheRecommendedReleaseFirst()
    {
        var prompt = new FakePrompt { Selection = 0 };
        var catalog = new Catalog(
        [
            Version("1.21", release: true),
            Version("1.21.1", release: true, recommended: true),
            Version("26w01a", release: false),
        ]);

        var chosen = await MinecraftPlayChooser.ChooseVersionAsync(
            prompt, () => catalog, CancellationToken.None);

        chosen.Should().Be("1.21.1");
        prompt.LastOptions.Should().NotBeNull();
        prompt.LastOptions![0].Should().Be("1.21.1 (recommended)");
        prompt.LastOptions[^1].Should().Be("Other (type a version)");
    }

    [Fact]
    public async Task Version_BlankSelectionTakesTheRecommendedRelease()
    {
        var prompt = new FakePrompt { Selection = null };
        var catalog = new Catalog(
        [
            Version("1.21", release: true),
            Version("1.21.1", release: true, recommended: true),
        ]);

        var chosen = await MinecraftPlayChooser.ChooseVersionAsync(
            prompt, () => catalog, CancellationToken.None);

        chosen.Should().Be("1.21.1");
    }

    [Fact]
    public async Task Version_ManualEntryAcceptsASupportedVersion()
    {
        var prompt = new FakePrompt { Selection = -1, Answer = "1.21" };
        var catalog = new Catalog(
        [
            Version("1.21", release: true),
            Version("1.21.1", release: true, recommended: true),
        ]);

        var chosen = await MinecraftPlayChooser.ChooseVersionAsync(
            prompt, () => catalog, CancellationToken.None);

        chosen.Should().Be("1.21");
    }

    [Fact]
    public async Task Version_ManualEntryRejectsAnUnknownVersion()
    {
        var prompt = new FakePrompt { Selection = -1, Answer = "9.9.9" };
        var catalog = new Catalog([Version("1.21.1", release: true, recommended: true)]);

        var chosen = await MinecraftPlayChooser.ChooseVersionAsync(
            prompt, () => catalog, CancellationToken.None);

        chosen.Should().BeNull();
    }

    [Fact]
    public async Task Version_WithoutACatalogFallsBackToTypedInput()
    {
        var prompt = new FakePrompt { Answer = "1.20.1" };

        var chosen = await MinecraftPlayChooser.ChooseVersionAsync(
            prompt, catalog: null, CancellationToken.None);

        chosen.Should().Be("1.20.1");
        prompt.LastLabel.Should().Be("Minecraft version");
    }

    [Fact]
    public async Task Loader_BlankSelectionIsVanilla()
    {
        var prompt = new FakePrompt { Selection = null };

        var chosen = await MinecraftPlayChooser.ChooseLoaderAsync(
            prompt, CancellationToken.None);

        chosen.Should().BeNull();
        prompt.LastOptions![0].Should().Be("vanilla (no loader)");
    }

    [Fact]
    public async Task Loader_SelectsAFabricFamily()
    {
        var prompt = new FakePrompt { Selection = 1 };

        var chosen = await MinecraftPlayChooser.ChooseLoaderAsync(
            prompt, CancellationToken.None);

        chosen.Should().Be(LoaderKind.Fabric);
    }

    [Fact]
    public async Task LoaderVersion_PutsTheRecommendedReleaseFirst()
    {
        var prompt = new FakePrompt { Selection = 0 };
        var catalog = new Catalog(
            versions: [],
            loaders:
            [
                Loader("0.16.9", recommended: false),
                Loader("0.16.10", recommended: true),
            ]);

        var chosen = await MinecraftPlayChooser.ChooseLoaderVersionAsync(
            prompt, () => catalog, LoaderKind.Fabric, "1.21.1", CancellationToken.None);

        chosen.Should().Be("0.16.10");
        prompt.LastOptions![0].Should().Be("0.16.10 (1.21.1) (recommended)");
        prompt.LastLabel.Should().Be("Fabric version");
    }

    [Fact]
    public async Task LoaderVersion_ManualEntryAcceptsASupportedRelease()
    {
        var prompt = new FakePrompt { Selection = -1, Answer = "0.16.9" };
        var catalog = new Catalog(
            versions: [],
            loaders:
            [
                Loader("0.16.9", recommended: false),
                Loader("0.16.10", recommended: true),
            ]);

        var chosen = await MinecraftPlayChooser.ChooseLoaderVersionAsync(
            prompt, () => catalog, LoaderKind.Fabric, "1.21.1", CancellationToken.None);

        chosen.Should().Be("0.16.9");
    }

    private static MinecraftVersionInfo Version(
        string version,
        bool release,
        bool recommended = false) =>
        new(version, version, release ? "release" : "snapshot", $"2026-01-{version.Length:00}T00:00:00Z",
            recommended, Supported: true);

    private static MinecraftLoaderReleaseInfo Loader(string version, bool recommended) =>
        new("1.21.1", new MinecraftLoaderInfo(
            "fabric", "net.fabricmc.fabric-loader", version, version, "release",
            $"2026-01-{version.Length:00}T00:00:00Z", recommended, Supported: true));

    private sealed class FakePrompt : IPrompt
    {
        public int? Selection { get; init; }
        public string? Answer { get; init; }
        public IReadOnlyList<string>? LastOptions { get; private set; }
        public string? LastLabel { get; private set; }

        public Task<bool> ConfirmAsync(
            string question, bool defaultValue = false, CancellationToken ct = default) =>
            Task.FromResult(defaultValue);

        public Task<string?> AskAsync(
            string label, string? defaultValue = null, CancellationToken ct = default)
        {
            LastLabel = label;
            return Task.FromResult(Answer ?? defaultValue);
        }

        public Task<int?> SelectAsync(
            string label, IReadOnlyList<string> options, CancellationToken ct = default)
        {
            LastLabel = label;
            LastOptions = options;
            return Task.FromResult(Selection == -1 ? options.Count - 1 : Selection);
        }

        public Task ShowAsync(
            string title, IReadOnlyList<string> lines, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class Catalog(
        IReadOnlyList<MinecraftVersionInfo> versions,
        IReadOnlyList<MinecraftLoaderReleaseInfo>? loaders = null)
        : IMinecraftVersionCatalog
    {
        private readonly IReadOnlyList<MinecraftLoaderReleaseInfo> _loaders = loaders ?? [];

        public Task<IReadOnlyList<MinecraftVersionInfo>> ListVersionsAsync(
            CancellationToken ct = default) => Task.FromResult(versions);

        public Task<IReadOnlyList<MinecraftLoaderInfo>> ListLoadersAsync(
            string minecraftVersion, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MinecraftLoaderInfo>>(
                _loaders.Select(item => item.Loader).ToArray());

        public Task<IReadOnlyList<MinecraftLoaderReleaseInfo>> ListLoaderVersionsAsync(
            string loader, string? minecraftVersion = null, CancellationToken ct = default) =>
            Task.FromResult(_loaders);

        public Task<CatalogRefreshResult> RefreshAsync(CancellationToken ct = default) =>
            Task.FromResult(new CatalogRefreshResult(0, false, false, null));
    }
}
