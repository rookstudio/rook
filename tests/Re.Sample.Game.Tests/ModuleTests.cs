using FluentAssertions;
using Re.Abi;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Sample.Game;
using Xunit;

namespace Re.Sample.Game.Tests;

public sealed class ModuleTests
{
    [Fact]
    public void ModulePassesConformance()
    {
        var report = ModuleConformance.Inspect(new GameModule(), kind: ModuleKind.Game);

        report.IsValid.Should().BeTrue(
            string.Join("; ", report.Issues.Select(issue => issue.Message)));
        report.ModuleId.Should().Be("sample-game");
        report.Commands.Should().ContainSingle();
    }

    [Fact]
    public async Task ModuleLoadsRunsAndReportsReadiness()
    {
        await using var host = await ModuleTestHost.StartAsync(new GameModule());

        var command = host.Commands.Should().ContainSingle().Subject;
        command.Route.Should().Be("re.product/sample.status");
        command.Declaration.PayloadType.Should().Be("SampleStatus");

        host.Readiness.Should().ContainSingle().Which.Id.Should().Be("eco:sample");
        host.Host.State(new PluginId("re.sample")).Should().Be(PluginState.Active);

        var report = await host.Readiness[0].InspectAsync();
        report.Ready.Should().BeTrue();
        report.DisplayName.Should().Be("Re.Sample.Game");
        report.Capabilities.ManagesInstall.Should().BeTrue();

        var run = await host.RunAsync("sample", "status");
        run.Succeeded.Should().BeTrue(run.StandardError);
        run.StandardOutput.Should().Contain("Re.Sample.Game").And.Contain("Engine");
    }
}
