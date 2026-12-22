using System.Text.Json;
using FluentAssertions;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestExternalHandoffRuntimeTests
{
    private static GuestBootstrapConfig HandoffConfig(TempRoot temp, params string[] availableServices) =>
        TestSupport.Config(
            temp,
            entry: "Re.Sandbox.Guest.Fixture.HandoffFixtureModule",
            moduleId: "fixture-handoff") with
        {
            AvailableServices = availableServices,
        };

    [Fact]
    public async Task HandoffServiceIsRegisteredAndCallsHostProxyWhenDeclared()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport().Reply(
            "external.handoff",
            """{"started":true,"errorCode":null,"error":null,"processId":77}""");
        await using var runtime = await GuestModuleRuntime.StartAsync(
            HandoffConfig(temp, "external-handoff").ToJson(),
            transport);

        var snapshot = runtime.GetRegistrationSnapshot();
        snapshot.Plugins.Should().ContainSingle()
            .Which.Commands.Should().Contain(command =>
                command.Id.Value == "re.product/fixture-handoff.run");

        var reply = TestSupport.SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/fixture-handoff.run","values":{"allow-process":true}}"""));

        reply.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        reply.GetProperty("payload").GetProperty("started").GetBoolean().Should().BeTrue();
        reply.GetProperty("payload").GetProperty("processId").GetInt32().Should().Be(77);
        var call = transport.Calls.Should().ContainSingle().Subject;
        call.Operation.Should().Be("external.handoff");
        using var arguments = JsonDocument.Parse(call.Arguments);
        arguments.RootElement.GetProperty("target").GetString()
            .Should().Be("steam://run/4000");
        arguments.RootElement.GetProperty("scheme").GetString().Should().Be("steam");
        arguments.RootElement.GetProperty("name").GetString().Should().Be("steam");
    }

    [Fact]
    public async Task HandoffCommandIsAbsentWhenHostServiceIsNotReported()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            HandoffConfig(temp).ToJson(),
            transport);

        runtime.GetRegistrationSnapshot().Plugins.Should().BeEmpty();
        transport.Calls.Should().BeEmpty();
    }
}
