using Re.LauncherHost;
using FluentAssertions;
using Re.Cli;
using Re.Cli.App;
using Respect.CommandLine;

namespace Re.Cli.Tests;

/// <summary>
/// Locks the launcher bootstrap contract: profile/root values are scanned with Respect's option
/// rules before composition, the original arguments stay intact for the application, and the same
/// declarations reach help and completion.
/// </summary>
public sealed class CliArgumentsTests
{
    [Fact]
    public void BootstrapScanConsumesGlobalValuesAndPreservesTheCommandTail()
    {
        var scan = CliArguments.Scan(["--root", "/tmp/root", "status", "--profile=dev"]);

        scan.HasErrors.Should().BeFalse();
        CliArguments.BootstrapValue(scan, "root", out var rootError).Should().Be("/tmp/root");
        rootError.Should().BeNull();
        CliArguments.BootstrapValue(scan, "profile", out var profileError).Should().Be("dev");
        profileError.Should().BeNull();
        scan.Remaining.Select(token => token.Text).Should().Equal("status");
    }

    [Fact]
    public void RepeatedOrEmptyBootstrapValuesAreRefused()
    {
        var repeated = CliArguments.Scan(["--root", "one", "--root", "two"]);

        repeated.HasErrors.Should().BeTrue();
        repeated.Diagnostics.Should().Contain(
            diagnostic => diagnostic.Code == DiagnosticCodes.RepeatedOption);

        var empty = CliArguments.Scan(["--profile="]);
        CliArguments.BootstrapValue(empty, "profile", out var error);
        error.Should().Be("--profile needs a directory.");
    }

    [Fact]
    public async Task BootstrapOptionsReachCommandHelpThroughTheRespectParser()
    {
        using var output = new StringWriter();
        var app = new CommandLineApplication(new CommandRegistry(), new ApplicationOptions
        {
            Name = "rl",
            StandardOutput = output,
            StandardError = TextWriter.Null,
            Terminal = TerminalCapabilities.Plain,
            Parser = CliArguments.ApplicationParser,
            Help = HelpOptions.Compact with
            {
                Renderer = LauncherGuide.CreateRenderer(new HashSet<string>()),
            },
        });
        app.Registry.Register(new CommandContribution
        {
            SourceId = "tests",
            Descriptor = CommandBuilder.Create("tests.status", "status").Summary("Show status.").Build(),
        });

        var exit = await app.RunAsync(["status", "--help"]);

        exit.Should().Be(0);
        output.ToString().Should().Contain("--profile").And.Contain("--root");
    }
}
