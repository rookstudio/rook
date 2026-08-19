using FluentAssertions;
using Re.Abi;
using Re.Surface.Commands;

namespace Re.Surface.Tests;

/// <summary>The completion seam: the host resolves the provider, wires sibling dependencies and
/// the per-command config into the request, and the typed-renderer registry routes results.</summary>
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

    private sealed class MarkerRenderer : IRenderer<PluginListOutput>
    {
        public Task RenderAsync(PluginListOutput output, CancellationToken ct)
        {
            Console.WriteLine("MARKER_RENDERED");
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task RegisteredRenderer_IsUsed()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
        harness.Registry.Register<PluginListOutput>(new MarkerRenderer());

        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["plugin", "list"]));

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("MARKER_RENDERED");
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