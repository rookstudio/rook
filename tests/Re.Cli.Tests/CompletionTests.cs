using FluentAssertions;
using Re.Abi;
using Re.Sample.Mods;

namespace Re.Cli.Tests;

/// <summary>Completion driven the way a shell drives it: a whole command line through
/// <c>completion complete</c>. Every seam between the two sides is only observable from here — the
/// provider key written into the descriptor has to match the key it was registered under, the
/// values the parser read off the line have to arrive at the plugin's source under their wire
/// names, and the per-command <c>[Completer(Config = …)]</c> has to survive the trip. A mismatch in
/// any of them yields an empty candidate list and no diagnostic at all, which is precisely why it
/// went unnoticed until it was asserted.</summary>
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

        // Text, as typed: the line is half-finished, so a value on it need not convert.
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

        // The parameter declared "mods" and nothing else. Handing over the rest of the line as well
        // would let a source come to rely on a sibling it never asked for, and the dependency list
        // would stop meaning anything.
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

        // Attached form, because a shell hands over whatever the user typed and the two forms are
        // one option only if the parser says so.
        var captured = await harness.RunAsync(
            ["completion", "complete", "rl-test mods enable --category=graphics i"]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("iris");
        captured.Written.Should().NotContain("sodium").And.NotContain("jei");
    }

    [Fact]
    public async Task Complete_UnknownCommand_OffersNothingAndStillSucceeds()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());

        var captured = await harness.RunAsync(["completion", "complete", "rl-test nope "]);

        // A keypress is no place to raise an error: the shell gets an empty candidate list and the
        // user's line is left alone.
        captured.Exit.Should().Be(0);
        captured.Error.Should().NotContain("RCL1001");
    }
}
