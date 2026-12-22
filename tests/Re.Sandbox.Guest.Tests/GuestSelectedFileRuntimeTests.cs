using System.Text.Json;
using FluentAssertions;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestSelectedFileRuntimeTests
{
    private static GuestBootstrapConfig SelectedFileConfig(
        TempRoot temp,
        params string[] availableServices) =>
        TestSupport.Config(
            temp,
            entry: "Re.Sandbox.Guest.Fixture.SelectedFileFixtureModule",
            moduleId: "fixture-selected-file") with
        {
            AvailableServices = availableServices,
        };

    [Fact]
    public async Task SelectedFileServiceIsRegisteredAndStagesThroughHostProxyWhenDeclared()
    {
        using var temp = new TempRoot();
        var source = Path.Combine(temp.Root, "selected.bin");
        var destinationRoot = temp.State;
        var stagedPath = Path.Combine(destinationRoot, ".selected-file-stage-abc");
        const string digest = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var transport = new FakeHostTransport().On(
            "selected-file.stage-input",
            _ => GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                true,
                JsonSerializer.SerializeToElement(new
                {
                    path = stagedPath,
                    bytes = 12,
                    sha256 = digest,
                }))));
        await using var runtime = await GuestModuleRuntime.StartAsync(
            SelectedFileConfig(temp, "selected-file").ToJson(),
            transport);

        var snapshot = runtime.GetRegistrationSnapshot();
        snapshot.Plugins.Should().ContainSingle()
            .Which.Commands.Should().Contain(command =>
                command.Id.Value == "re.product/selected-file.probe");

        var request = JsonSerializer.Serialize(new
        {
            commandId = "re.product/selected-file.probe",
            values = new Dictionary<string, object?>
            {
                ["source"] = source,
                ["destination-root"] = destinationRoot,
            },
        });
        var reply = TestSupport.SuccessValue(
            await runtime.InvokeCommandJsonAsync(request));

        reply.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        var payload = reply.GetProperty("payload");
        payload.GetProperty("kind").GetString().Should().Be("stage");
        payload.GetProperty("path").GetString().Should().Be(Path.GetFullPath(stagedPath));
        payload.GetProperty("bytes").GetInt64().Should().Be(12);
        payload.GetProperty("sha256").GetString().Should().Be(digest);

        var call = transport.Calls.Should().ContainSingle().Subject;
        call.Operation.Should().Be("selected-file.stage-input");
        using var arguments = JsonDocument.Parse(call.Arguments);
        arguments.RootElement.GetProperty("sourcePath").GetString().Should().Be(source);
        arguments.RootElement.GetProperty("destinationRoot").GetString().Should().Be(destinationRoot);
    }

    [Fact]
    public async Task ExportCommandCallsHostProxyWithReplaceFlag()
    {
        using var temp = new TempRoot();
        var source = Path.Combine(temp.State, "result.bin");
        var destination = Path.Combine(temp.Root, "exported.bin");
        var transport = new FakeHostTransport().On(
            "selected-file.export-output",
            _ => GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                true,
                JsonSerializer.SerializeToElement(new { path = destination, bytes = 9 }))));
        await using var runtime = await GuestModuleRuntime.StartAsync(
            SelectedFileConfig(temp, "selected-file").ToJson(),
            transport);

        var request = JsonSerializer.Serialize(new
        {
            commandId = "re.product/selected-file.probe",
            values = new Dictionary<string, object?>
            {
                ["source"] = source,
                ["destination"] = destination,
                ["replace"] = true,
            },
        });
        var reply = TestSupport.SuccessValue(
            await runtime.InvokeCommandJsonAsync(request));

        reply.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        var payload = reply.GetProperty("payload");
        payload.GetProperty("kind").GetString().Should().Be("export");
        payload.GetProperty("path").GetString().Should().Be(Path.GetFullPath(destination));
        payload.GetProperty("bytes").GetInt64().Should().Be(9);

        var call = transport.Calls.Should().ContainSingle().Subject;
        call.Operation.Should().Be("selected-file.export-output");
        using var arguments = JsonDocument.Parse(call.Arguments);
        arguments.RootElement.GetProperty("sourcePath").GetString().Should().Be(source);
        arguments.RootElement.GetProperty("destinationPath").GetString().Should().Be(destination);
        arguments.RootElement.GetProperty("replace").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task SelectedFileCommandIsAbsentWhenHostServiceIsNotReported()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            SelectedFileConfig(temp).ToJson(),
            transport);

        runtime.GetRegistrationSnapshot().Plugins.Should().BeEmpty();
        transport.Calls.Should().BeEmpty();
    }
}
