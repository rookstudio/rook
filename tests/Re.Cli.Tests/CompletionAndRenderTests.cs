using FluentAssertions;
using Re.Abi;
using Re.Cli.Commands;
using Re.Cli.UiKit;
using Re.Contracts.Commands;

namespace Re.Cli.Tests;

/// <summary>The completion seam: the host resolves the provider, wires sibling dependencies and
/// the per-command config into the request, and the CLI's typed renderer hook routes results.</summary>
public class CompletionAndRenderTests
{
    [Fact]
    public async Task CompleteAsync_ReachesProvider_WithConfigAndSiblingKeys()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
        SurfaceFixture.DisabledModsSource.Captured = null;

        var completions = await harness.Host.CompleteAsync(
            SurfaceFixture.TestPlugin.Id, new CommandId("test.mod.enable"), "mod-id", "ston", CancellationToken.None);

        completions.Should().Contain("stonecutter");
        SurfaceFixture.DisabledModsSource.Captured.Should().NotBeNull();
        SurfaceFixture.DisabledModsSource.Captured!.Value.Config.Should().Be(SurfaceFixture.EnabledFilter.Disabled);
        SurfaceFixture.DisabledModsSource.Captured.Value.SiblingValues.Keys.Should().Contain("mods");
    }

    [Fact]
    public async Task CompleteAsync_NoCompleter_ReturnsEmpty()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));

        var completions = await harness.Host.CompleteAsync(
            SurfaceFixture.TestPlugin.Id, new CommandId("test.echo"), "message", "h", CancellationToken.None);

        completions.Should().BeEmpty();
    }

    [Fact]
    public async Task RegisteredRenderer_IsUsed()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
        harness.App.RegisterRenderer<PluginListOutput>((_, _) => Console.WriteLine("MARKER_RENDERED"));

        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["plugin", "list"]));

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("MARKER_RENDERED");
    }

    [Fact]
    public async Task PluginRegisteredIntoDefaultRegistry_IsUsed()
    {
        // The original reachability gap: a host-side registry was unreachable from plugins, so a
        // third-party output could never get a custom renderer. The shared UiKit Default registry
        // is referenced directly by plugins; the CLI (constructed over the same Default) picks it up.
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
        RendererRegistry.Default.Register<PluginListOutput>((_, _) => Console.WriteLine("DEFAULT_MARKER"));

        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["plugin", "list"]));

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("DEFAULT_MARKER");
    }

    [Fact]
    public async Task UnregisteredResultType_FallsBackToPropertyTable()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());

        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["game"]));

        captured.Exit.Should().Be(0);
        captured.Written.Should().NotBeNullOrWhiteSpace();
    }
}