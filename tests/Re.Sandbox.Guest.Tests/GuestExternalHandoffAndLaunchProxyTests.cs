using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.Launching;
using Re.Platform;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestExternalHandoffAndLaunchProxyTests
{
    [Fact]
    public async Task LaunchProxy_ForwardsArgumentsAndDeserializesStrictReply()
    {
        var expected = new ApplicationLaunchResult(
            new PluginId("fixture.plugin"),
            new EntityRef("eco:fixture", "subject"),
            Approved: false,
            Started: false,
            Successful: false,
            ExitCode: null,
            Error: null,
            Consent: "fixture",
            Caveat: null,
            Recovered: []);
        var transport = new FakeHostTransport()
            .Reply("launch.workflow.launch", JsonSerializer.Serialize(expected, TestSupport.Json));
        var proxy = new GuestLaunchWorkflow(new GuestHostCaller(transport));

        var result = await proxy.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", "eco:fixture"),
            Arguments: ["--windowed", "--name=hello world"]));

        result.Source.Should().Be(expected.Source);
        result.Subject.Should().Be(expected.Subject);
        result.Consent.Should().Be("fixture");
        var call = transport.Calls.Should().ContainSingle().Subject;
        call.Operation.Should().Be("launch.workflow.launch");
        using var arguments = JsonDocument.Parse(call.Arguments);
        arguments.RootElement.GetProperty("request").GetProperty("arguments")
            .EnumerateArray().Select(item => item.GetString())
            .Should().Equal("--windowed", "--name=hello world");
    }

    [Fact]
    public async Task LaunchProxy_RejectsInvalidArgumentsBeforeHostCall()
    {
        var transport = new FakeHostTransport();
        var proxy = new GuestLaunchWorkflow(new GuestHostCaller(transport));
        var target = new LaunchTarget("subject", "eco:fixture");

        var invalid = new ApplicationLaunchRequest[]
        {
            new(target, Arguments: Enumerable.Range(0, 257).Select(index => $"--{index}").ToArray()),
            new(target, Arguments: [new string('a', 4097)]),
            new(target, Arguments: ["bad\u0001arg"]),
            new(target, Arguments: [null!]),
        };
        foreach (var request in invalid)
        {
            await FluentActions.Awaiting(() => proxy.LaunchAsync(request))
                .Should().ThrowAsync<ArgumentException>();
        }

        transport.Calls.Should().BeEmpty();
    }

    [Fact]
    public void LaunchAndHandoffRequestsRoundTripThroughStrictJson()
    {
        var launch = new ApplicationLaunchRequest(
            new LaunchTarget("subject", "eco:fixture"),
            Arguments: ["--windowed", "--name=hello world"]);
        var launchJson = JsonSerializer.Serialize(launch, GuestJson.StrictOptions);
        var launchRoundTripped = JsonSerializer.Deserialize<ApplicationLaunchRequest>(
            launchJson, GuestJson.StrictOptions)!;
        launchRoundTripped.Target.Should().Be(launch.Target);
        launchRoundTripped.Arguments.Should().Equal(launch.Arguments);

        var handoff = new ExternalHandoffRequest(
            "steam://run/4000",
            Arguments: ["-applaunch", "4000"],
            Scheme: "steam",
            Name: "steam");
        var handoffJson = JsonSerializer.Serialize(handoff, GuestJson.StrictOptions);
        var handoffRoundTripped = JsonSerializer.Deserialize<ExternalHandoffRequest>(
            handoffJson, GuestJson.StrictOptions)!;
        handoffRoundTripped.Target.Should().Be(handoff.Target);
        handoffRoundTripped.Scheme.Should().Be(handoff.Scheme);
        handoffRoundTripped.Name.Should().Be(handoff.Name);
        handoffRoundTripped.Arguments.Should().Equal(handoff.Arguments);

        var result = new ExternalHandoffResult(true, null, null, 42);
        var resultJson = JsonSerializer.Serialize(result, GuestJson.StrictOptions);
        JsonSerializer.Deserialize<ExternalHandoffResult>(resultJson, GuestJson.StrictOptions)
            .Should().Be(result);
    }

    [Fact]
    public async Task LaunchProxy_RejectsStrictReplyWithUnknownMember()
    {
        var transport = new FakeHostTransport().Reply(
            "launch.workflow.launch",
            """
            {"source":{"value":"p"},"subject":{"kind":"k","id":"s"},"approved":false,"started":false,"successful":false,"exitCode":null,"error":null,"consent":"","caveat":null,"recovered":[],"refusal":null,"recoveryRequired":false,"diagnostics":null,"preview":null,"sessionId":null,"detached":false,"succeeded":false,"unexpected":true}
            """);
        var proxy = new GuestLaunchWorkflow(new GuestHostCaller(transport));

        var failure = await FluentActions.Awaiting(() => proxy.LaunchAsync(
                new ApplicationLaunchRequest(new LaunchTarget("subject", "eco:fixture"))))
            .Should().ThrowAsync<GuestHostCallException>();
        failure.Which.ErrorCode.Should().Be("host.invalid-reply");
    }

    [Fact]
    public async Task ExternalHandoffProxy_ForwardsBoundedCamelCaseRequestAndMapsStrictReply()
    {
        var transport = new FakeHostTransport().Reply(
            "external.handoff",
            """{"started":true,"errorCode":null,"error":null,"processId":77}""");
        var proxy = new GuestExternalHandoff(new GuestHostCaller(transport));

        var result = await proxy.HandoffAsync(new ExternalHandoffRequest(
            Target: "/opt/store/bin/launcher",
            Arguments: ["-applaunch", "4000"],
            Scheme: null,
            Name: "store"));

        result.Started.Should().BeTrue();
        result.ProcessId.Should().Be(77);
        result.ErrorCode.Should().BeNull();

        var call = transport.Calls.Should().ContainSingle().Subject;
        call.Operation.Should().Be("external.handoff");
        using var arguments = JsonDocument.Parse(call.Arguments);
        arguments.RootElement.GetProperty("target").GetString()
            .Should().Be("/opt/store/bin/launcher");
        arguments.RootElement.GetProperty("arguments").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal("-applaunch", "4000");
        arguments.RootElement.GetProperty("scheme").ValueKind.Should().Be(JsonValueKind.Null);
        arguments.RootElement.GetProperty("name").GetString().Should().Be("store");
    }

    [Theory]
    [InlineData("""{"started":true,"errorCode":null,"error":null,"processId":1,"extra":true}""")]
    [InlineData("null")]
    [InlineData("""{"started":"yes"}""")]
    public async Task ExternalHandoffProxy_RejectsInvalidOrNonStrictReplies(string replyJson)
    {
        var transport = new FakeHostTransport().Reply("external.handoff", replyJson);
        var proxy = new GuestExternalHandoff(new GuestHostCaller(transport));

        var failure = await FluentActions.Awaiting(() => proxy.HandoffAsync(
                new ExternalHandoffRequest("steam://run/400", Name: "steam", Scheme: "steam")))
            .Should().ThrowAsync<GuestHostCallException>();
        failure.Which.Operation.Should().Be("external.handoff");
        failure.Which.ErrorCode.Should().Be("host.invalid-reply");
    }

    [Fact]
    public async Task ExternalHandoffProxy_RejectsInvalidRequestBeforeHostCall()
    {
        var transport = new FakeHostTransport();
        var proxy = new GuestExternalHandoff(new GuestHostCaller(transport));

        await FluentActions.Awaiting(() => proxy.HandoffAsync(null!))
            .Should().ThrowAsync<ArgumentNullException>();
        var invalid = new ExternalHandoffRequest[]
        {
            new(""),
            new(new string('x', 4097)),
            new("bad\u0001target"),
            new("steam://run/1", Arguments: Enumerable.Range(0, 257).Select(index => $"{index}").ToArray()),
            new("steam://run/1", Arguments: ["bad\u0001"]),
            new("steam://run/1", Scheme: new string('s', 33)),
            new("steam://run/1", Name: "bad\u0001name"),
        };
        foreach (var request in invalid)
        {
            await FluentActions.Awaiting(() => proxy.HandoffAsync(request))
                .Should().ThrowAsync<ArgumentException>();
        }

        transport.Calls.Should().BeEmpty();
    }
}
