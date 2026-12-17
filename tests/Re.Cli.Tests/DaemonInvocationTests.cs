using Re.LauncherHost;
using FluentAssertions;
using Re.Cli.App;

namespace Re.Cli.Tests;

public sealed class DaemonInvocationTests
{
    [Fact]
    public void PlainInvocationIsTheDaemon()
        => DaemonInvocation.IsRun(["daemon", "run"]).Should().BeTrue();

    [Fact]
    public void StandardSwitchesBeforeTheSubcommandAreIgnored()
        => DaemonInvocation.IsRun(["--no-color", "--json", "daemon", "run", "--socket", "s"]).Should().BeTrue();

    [Fact]
    public void BootstrapOptionsBeforeTheSubcommandAreIgnored()
    {
        DaemonInvocation.IsRun(["--profile", "/tmp/rook", "daemon", "run"]).Should().BeTrue();
        DaemonInvocation.IsRun(["--root=/tmp/rook", "--json", "daemon", "run"]).Should().BeTrue();
    }

    [Fact]
    public void OperandsAfterTheTerminatorDoNotChangeTheSubcommand()
    {
        DaemonInvocation.IsRun(["daemon", "run", "--", "daemon", "run"]).Should().BeTrue();
        DaemonInvocation.IsRun(["daemon", "--", "run"]).Should().BeFalse();
        DaemonInvocation.IsRun(["--", "daemon", "run"]).Should().BeFalse();
    }

    [Theory]
    [InlineData("run", "daemon")]
    [InlineData("daemon", "stop")]
    [InlineData("daemon")]
    [InlineData("--json=true", "daemon", "run")]
    public void WrongOrderOrSpellingIsNotTheDaemon(params string[] args)
        => DaemonInvocation.IsRun(args).Should().BeFalse();
}
