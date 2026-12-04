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
    public async Task ModuleLoadsRunsAndReportsStatus()
    {
        await using var host = await ModuleTestHost.StartAsync(new GameModule());

        var command = host.Commands.Should().ContainSingle().Subject;
        command.Route.Should().Be("re.product/sample.status");
        command.Declaration.PayloadType.Should().Be("SampleStatus");

        host.Games.Should().ContainSingle().Which.Id.Should().Be("eco:sample");
        host.Host.State(new PluginId("re.sample")).Should().Be(PluginState.Active);

        var status = await host.Games[0].InspectAsync();
        status.Ready.Should().BeTrue();
        status.DisplayName.Should().Be("Re.Sample.Game");
        status.Capabilities.ManagesInstall.Should().BeTrue();
        status.Capabilities.ContributesInstances.Should().BeTrue();
        status.SelectedInstanceId.Should().Be("default");
        status.Instances.Should().ContainSingle()
            .Which.Facts["engine"].Should().Be("SampleEngine 0.1");

        var run = await host.RunAsync("sample", "status");
        run.Succeeded.Should().BeTrue(run.StandardError);
        run.StandardOutput.Should().Contain("Re.Sample.Game").And.Contain("Engine");
    }
}
