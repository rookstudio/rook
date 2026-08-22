using FluentAssertions;
using Re.Abi;

namespace Re.Cli.Tests;

/// <summary>Binding: what the user types on the line becomes the command's <c>TIn</c>. Every case
/// here failed silently before — a wrong or missing value reached the command with no diagnostic —
/// so each one asserts on the bound input, not on rendered text.</summary>
public class BindingTests
{
    private static async Task<SurfaceFixture.CliHarness> Fixture()
    {
        SurfaceFixture.BindCommand.Last = null;
        return await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
    }

    [Fact]
    public async Task ArgumentName_ComesFromTheAttribute_NotTheClrName()
    {
        var harness = await Fixture();

        var captured = await SurfaceFixture.CaptureAsync(
            () => harness.App.RunAsync(["bind", "widget", "-l", "high"]));

        captured.Exit.Should().Be(0);
        SurfaceFixture.BindCommand.Last!.TargetIdentifier.Should().Be("widget");
    }

    [Fact]
    public async Task LongAndShortOption_BindTheSameParameter()
    {
        var harness = await Fixture();

        await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["bind", "a", "--level", "high"]));
        SurfaceFixture.BindCommand.Last!.Level.Should().Be("high");

        await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["bind", "a", "-l", "low"]));
        SurfaceFixture.BindCommand.Last!.Level.Should().Be("low");
    }

    [Fact]
    public async Task MissingRequiredOption_IsAUsageError()
    {
        var harness = await Fixture();

        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["bind", "widget"]));

        captured.Exit.Should().Be(2);
        captured.Error.Should().Contain("level");
        SurfaceFixture.BindCommand.Last.Should().BeNull("the command must not run on incomplete input");
    }

    [Fact]
    public async Task EnumValue_BindsCaseInsensitively()
    {
        var harness = await Fixture();

        var captured = await SurfaceFixture.CaptureAsync(
            () => harness.App.RunAsync(["bind", "a", "-l", "x", "--mode", "careful"]));

        captured.Exit.Should().Be(0);
        SurfaceFixture.BindCommand.Last!.Mode.Should().Be(SurfaceFixture.BindMode.Careful);
    }

    [Fact]
    public async Task UnknownEnumValue_IsAUsageError_ListingWhatIsAllowed()
    {
        var harness = await Fixture();

        var captured = await SurfaceFixture.CaptureAsync(
            () => harness.App.RunAsync(["bind", "a", "-l", "x", "--mode", "sideways"]));

        captured.Exit.Should().Be(2);
        captured.Error.Should().Contain("Careful");
    }

    [Fact]
    public async Task AbsentEnumAndFlag_TakeTheirDefaults()
    {
        var harness = await Fixture();

        var captured = await SurfaceFixture.CaptureAsync(
            () => harness.App.RunAsync(["bind", "a", "-l", "x"]));

        captured.Exit.Should().Be(0);
        SurfaceFixture.BindCommand.Last!.Mode.Should().Be(SurfaceFixture.BindMode.Fast);
        SurfaceFixture.BindCommand.Last!.DryRun.Should().BeFalse();
    }

    [Fact]
    public async Task Flag_BindsWithoutInventingItsNegation()
    {
        var harness = await Fixture();

        var set = await SurfaceFixture.CaptureAsync(
            () => harness.App.RunAsync(["bind", "a", "-l", "x", "--dry-run"]));
        set.Exit.Should().Be(0);
        SurfaceFixture.BindCommand.Last!.DryRun.Should().BeTrue();

        // Nothing declared --no-dry-run, so it must not exist: an invented negation is a CLI
        // contract nobody wrote and could never be withdrawn.
        var negated = await SurfaceFixture.CaptureAsync(
            () => harness.App.RunAsync(["bind", "a", "-l", "x", "--no-dry-run"]));
        negated.Exit.Should().Be(2);
    }
}
