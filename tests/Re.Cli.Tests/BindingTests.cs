using FluentAssertions;
using Re.Abi;

namespace Re.Cli.Tests;

/// <summary>What the user types becomes the command's <c>TIn</c>; each case asserts on the bound input, not rendered text.</summary>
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

        var captured = await harness.RunAsync(["bind", "widget", "-l", "high"]);

        captured.Exit.Should().Be(0);
        SurfaceFixture.BindCommand.Last!.TargetIdentifier.Should().Be("widget");
    }

    [Fact]
    public async Task LongAndShortOption_BindTheSameParameter()
    {
        var harness = await Fixture();

        await harness.RunAsync(["bind", "a", "--level", "high"]);
        SurfaceFixture.BindCommand.Last!.Level.Should().Be("high");

        await harness.RunAsync(["bind", "a", "-l", "low"]);
        SurfaceFixture.BindCommand.Last!.Level.Should().Be("low");
    }

    [Fact]
    public async Task MissingRequiredOption_IsAUsageError()
    {
        var harness = await Fixture();

        var captured = await harness.RunAsync(["bind", "widget"]);

        captured.Exit.Should().Be(2);
        captured.Error.Should().Contain("level");
        SurfaceFixture.BindCommand.Last.Should().BeNull("the command must not run on incomplete input");
    }

    [Fact]
    public async Task RequiredOption_WithoutItsValue_IsAUsageError()
    {
        var harness = await Fixture();

        // Present without its value: a usage error, not an eaten token or an empty level.
        var captured = await harness.RunAsync(["bind", "widget", "--level"]);

        captured.Exit.Should().Be(2);
        captured.Error.Should().Contain("level");
        SurfaceFixture.BindCommand.Last.Should().BeNull();
    }

    [Fact]
    public async Task EnumValue_BindsItsLowercaseToken()
    {
        var harness = await Fixture();

        // The accepted token is the member name lowercased — exactly what completion and help offer.
        var captured = await harness.RunAsync(["bind", "a", "-l", "x", "--mode", "careful"]);

        captured.Exit.Should().Be(0);
        SurfaceFixture.BindCommand.Last!.Mode.Should().Be(SurfaceFixture.BindMode.Careful);
    }

    [Fact]
    public async Task MixedCaseEnumValue_IsAcceptedCaseInsensitively_AndBindsTheDeclaredToken()
    {
        var harness = await Fixture();

        // Respect matches a closed set OrdinalIgnoreCase and hands the converter the author's
        // declared spelling, so the CLR-cased "Careful" binds the same lowercase token "careful"
        // would — a value typed in the wrong case can no longer be rejected by the set that accepts it.
        var captured = await harness.RunAsync(["bind", "a", "-l", "x", "--mode", "Careful"]);

        captured.Exit.Should().Be(0);
        SurfaceFixture.BindCommand.Last!.Mode.Should().Be(SurfaceFixture.BindMode.Careful);
    }

    [Fact]
    public async Task UnknownEnumValue_IsAUsageError_ListingWhatIsAllowed()
    {
        var harness = await Fixture();

        var captured = await harness.RunAsync(["bind", "a", "-l", "x", "--mode", "sideways"]);

        captured.Exit.Should().Be(2);
        captured.Error.Should().Contain("careful");
    }

    [Fact]
    public async Task AbsentEnumAndFlag_TakeTheirDefaults()
    {
        var harness = await Fixture();

        var captured = await harness.RunAsync(["bind", "a", "-l", "x"]);

        captured.Exit.Should().Be(0);
        SurfaceFixture.BindCommand.Last!.Mode.Should().Be(SurfaceFixture.BindMode.Fast);
        SurfaceFixture.BindCommand.Last!.DryRun.Should().BeFalse();
    }

    [Fact]
    public async Task Flag_BindsWithoutInventingItsNegation()
    {
        var harness = await Fixture();

        var set = await harness.RunAsync(["bind", "a", "-l", "x", "--dry-run"]);
        set.Exit.Should().Be(0);
        SurfaceFixture.BindCommand.Last!.DryRun.Should().BeTrue();

        // No negation was declared, so it must not exist.
        var negated = await harness.RunAsync(["bind", "a", "-l", "x", "--no-dry-run"]);
        negated.Exit.Should().Be(2);
    }
}
