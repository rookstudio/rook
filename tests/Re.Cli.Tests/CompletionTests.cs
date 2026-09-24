using FluentAssertions;
using Re.Abi;
using Re.Sample.Mods;

namespace Re.Cli.Tests;

/// <summary>Completion driven as a shell drives it: a whole line through <c>completion complete</c>,
/// where any seam mismatch yields an empty candidate list and no diagnostic.</summary>
public class CompletionTests
{
    [Fact]
    public async Task Complete_HandsTheSourceItsSiblingValuesAndItsConfig()
    {
        SurfaceFixture.DisabledModsSource.Captured = null;
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));

        var captured = await harness.RunAsync(
            ["completion", "complete", "rl-test mod enable --mods x st"]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("stonecutter", "the argument's provider was asked");

        var seen = SurfaceFixture.DisabledModsSource.Captured;
        seen.Should().NotBeNull("a key only one side knows completes to nothing, silently");

        // Sibling values arrive as typed text; a half-finished line need not convert.
        seen!.Value.SiblingValues.Should().ContainKey("mods").WhoseValue.Should().Be("x");

        // Declared on the parameter, resolved by the host — the surface never sees the source type.
        seen.Value.Config.Should().Be(SurfaceFixture.EnabledFilter.Disabled);
    }

    [Fact]
    public async Task Complete_UndeclaredSiblings_DoNotReachTheSource()
    {
        SurfaceFixture.DisabledModsSource.Captured = null;
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));

        await harness.RunAsync(["completion", "complete", "rl-test mod enable --mods x st"]);

        // Only declared siblings reach the source, or the dependency list stops meaning anything.
        SurfaceFixture.DisabledModsSource.Captured!.Value.SiblingValues.Keys.Should().Equal("mods");
    }

    [Fact]
    public async Task Complete_FiltersByTheSiblingValueTypedOnTheLine()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (ModsPlugin.Id, new ModsPlugin(), TrustLevel.Signed));

        var all = await harness.RunAsync(["completion", "complete", "rl-test mods enable "]);
        all.Written.Should().Contain("sodium").And.Contain("iris").And.Contain("jei");

        var performance = await harness.RunAsync(
            ["completion", "complete", "rl-test mods enable --category performance "]);
        performance.Exit.Should().Be(0);
        performance.Written.Should().Contain("sodium").And.Contain("lithium");
        performance.Written.Should().NotContain("iris").And.NotContain("jei");
    }

    [Fact]
    public async Task Complete_FiltersByPrefixAndSiblingTogether()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (ModsPlugin.Id, new ModsPlugin(), TrustLevel.Signed));

        // Attached form: both spellings are one option only if the parser says so.
        var captured = await harness.RunAsync(
            ["completion", "complete", "rl-test mods enable --category=graphics i"]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("iris");
        captured.Written.Should().NotContain("sodium").And.NotContain("jei");
    }

    [Fact]
    public async Task Complete_EnumOption_OffersItsLowercaseTokens_WithoutAProvider()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));

        // The enum carries no completion provider; its closed set travels on the declaration as
        // lowercase tokens and Respect offers them straight from AllowedValues — no network, no source.
        var all = await harness.RunAsync(["completion", "complete", "rl-test bind t --mode "]);

        all.Exit.Should().Be(0);
        all.Written.Should().Contain("fast").And.Contain("careful");
    }

    [Fact]
    public async Task Complete_EnumOption_FiltersByPrefix_CaseSensitiveOnTheLowercaseSet()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));

        // Respect's Matching is ordinal StartsWith, so the lowercase 'c' selects careful and only it.
        var captured = await harness.RunAsync(["completion", "complete", "rl-test bind t --mode c"]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("careful").And.NotContain("fast");
    }

    [Fact]
    public async Task Complete_UnknownCommand_OffersNothingAndStillSucceeds()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());

        var captured = await harness.RunAsync(["completion", "complete", "rl-test nope "]);

        // A keypress must not raise: empty candidates, exit zero, the line left alone.
        captured.Exit.Should().Be(0);
        captured.Error.Should().NotContain("RCL1001");
    }
}
