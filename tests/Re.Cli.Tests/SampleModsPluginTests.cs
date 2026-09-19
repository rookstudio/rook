using FluentAssertions;
using Re.Abi;
using Re.Cli.UiKit;
using Re.Contracts.Commands;
using Re.Sample.Mods;
using Re.Testing;
using Spectre.Console;

namespace Re.Cli.Tests;

/// <summary>End-to-end sample-plugin coverage: dispatch, sibling-filtered completion, and rendering.</summary>
public class SampleModsPluginTests
{
    private static async Task<SurfaceFixture.CliHarness> BuildAsync()
        => await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (ModsPlugin.Id, new ModsPlugin(), TrustLevel.Signed));

    [Fact]
    public async Task EnableMod_Dispatches_AndRendersViaUiKit()
    {
        var harness = await BuildAsync();
        var captured = await harness.RunAsync(["mods", "enable", "sodium"]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("sodium").And.Contain("enabled").And.Contain("Mod");
    }

    [Fact]
    public async Task EnableMod_UnknownMod_FailsWithMessage()
    {
        var harness = await BuildAsync();
        var captured = await harness.RunAsync(["mods", "enable", "nope"]);

        captured.Exit.Should().Be(1);

        // On stderr: a failed command produced no result, only a diagnostic.
        captured.Error.Should().Contain("not in the sample catalog");
    }

    [Fact]
    public async Task Completer_SuggestsFromCatalog_All()
    {
        var harness = await BuildAsync();
        var completions = await harness.Host.CompleteAsync(
            ModsPlugin.Id, new CommandId("sample/mods.enable"), "mod-id", string.Empty, CancellationToken.None);

        completions.Select(c => c.Value).Should().Contain("sodium").And.Contain("iris").And.Contain("jei");
    }

    [Fact]
    public async Task Completer_FiltersByPrefix_SiblingKeysReachProvider()
    {
        var harness = await BuildAsync();

        var prefixed = await harness.Host.CompleteAsync(
            ModsPlugin.Id, new CommandId("sample/mods.enable"), "mod-id", "s", CancellationToken.None);
        prefixed.Select(c => c.Value).Should().Contain("sodium").And.NotContain("iris");

        // Proves the dependency key reaches the provider by wire name (value null: no line here);
        // typed --category filtering is proven in CompletionTests.
        await harness.Host.CompleteAsync(
            ModsPlugin.Id, new CommandId("sample/mods.enable"), "mod-id", string.Empty, CancellationToken.None);
        ModsCompleter.LastSiblings.Keys.Should().Contain("category");
    }

    [Fact]
    public async Task PluginDeclaration_VisibleToCli()
    {
        var harness = await BuildAsync();
        harness.Host.Declarations(ModsPlugin.Id)
            .Select(d => d.Id.Value)
            .Should().Contain("sample/mods.enable");
    }
}