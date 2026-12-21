using System.Text.Json;
using FluentAssertions;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestContentUpdateGateRuntimeTests
{
    private const string Entry =
        "Re.Sandbox.Guest.Fixture.ContentUpdateGateFixtureModule";

    private static GuestBootstrapConfig Config(
        TempRoot temp,
        params string[] availableServices) =>
        TestSupport.Config(
                temp,
                moduleId: "content-gate-fixture",
                entry: Entry)
            with
            {
                AvailableServices = availableServices,
            };

    [Fact]
    public async Task Fixture_ForwardsGateCallsThroughHostProxy()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport()
            .Reply(
                "gate.content-update",
                """{"attempted":true,"updated":true,"warning":"policy warning","fromVersion":"1.0","toVersion":"2.0"}""");
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, "content-update-gate").ToJson(), transport);

        var value = TestSupport.SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/content-gate.probe","input":{"gameId":"eco:fixture","instanceId":"default"}}"""));

        var payload = value.GetProperty("payload");
        payload.GetProperty("attempted").GetBoolean().Should().BeTrue();
        payload.GetProperty("updated").GetBoolean().Should().BeTrue();
        payload.GetProperty("warning").GetString().Should().Be("policy warning");
        payload.GetProperty("fromVersion").GetString().Should().Be("1.0");
        payload.GetProperty("toVersion").GetString().Should().Be("2.0");

        var call = transport.Calls.Should().ContainSingle().Subject;
        call.Operation.Should().Be("gate.content-update");
        call.ResourceId.Should().BeNull();
        using var arguments = JsonDocument.Parse(call.Arguments);
        arguments.RootElement.GetProperty("gameId").GetString().Should().Be("eco:fixture");
        arguments.RootElement.GetProperty("instanceId").GetString().Should().Be("default");

        TestSupport.SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/content-gate.probe","input":{"gameId":"eco:fixture"}}"""));
        transport.Calls.Should().HaveCount(2);
        using var defaultArguments = JsonDocument.Parse(transport.Calls[1].Arguments);
        defaultArguments.RootElement.GetProperty("gameId").GetString().Should().Be("eco:fixture");
        defaultArguments.RootElement.GetProperty("instanceId").ValueKind
            .Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Fixture_RejectsInvalidArgumentsBeforeHostCall()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport()
            .Reply("gate.content-update", """{"attempted":false,"updated":false}""");
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, "content-update-gate").ToJson(), transport);

        var cases = new (object Input, string Label)[]
        {
            (new { gameId = new string('g', 257), instanceId = (string?)null }, "gameId"),
            (new { gameId = "eco:\u0001fixture", instanceId = (string?)null }, "gameId"),
            (new { gameId = "eco:fixture", instanceId = new string('i', 257) }, "instanceId"),
            (new { gameId = "eco:fixture", instanceId = "bad\u0001" }, "instanceId"),
        };

        foreach (var (input, label) in cases)
        {
            var inputJson = JsonSerializer.Serialize(input, input.GetType(), TestSupport.Json);
            var request =
                "{\"commandId\":\"re.product/content-gate.probe\",\"input\":" + inputJson + "}";
            var reply = await runtime.InvokeCommandJsonAsync(request);
            TestSupport.ShouldFail(reply, "command.failed");
            TestSupport.Reply(reply).ErrorMessage.Should().Contain(label);
        }

        transport.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Fixture_RequiresAvailableServiceToken()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        var failure = await FluentActions.Awaiting(() => GuestModuleRuntime.StartAsync(
                Config(temp, "process-query").ToJson(), transport))
            .Should().ThrowAsync<GuestModuleLoadException>();
        failure.WithMessage("*configure failed*IContentUpdateGate*not available*");
        transport.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Fixture_PropagatesCancellationWithoutHostCall()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, "content-update-gate").ToJson(), transport);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await FluentActions.Awaiting(() => runtime.InvokeCommandJsonAsync(
                """{"commandId":"re.product/content-gate.probe","input":{"gameId":"eco:fixture"}}""",
                cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        transport.Calls.Should().BeEmpty();
    }
}
