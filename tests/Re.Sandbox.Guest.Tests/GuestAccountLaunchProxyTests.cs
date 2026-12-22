using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.Launching;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestAccountLaunchProxyTests
{
    [Fact]
    public async Task ProxyForwardsBoundedRequestAndDeserializesVisibleFacts()
    {
        var launch = new ApplicationLaunchResult(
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
        var expected = new AccountLaunchResult(
            launch,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["username"] = "Player",
            });
        var transport = new FakeHostTransport().Reply(
            "launch.workflow.account-launch",
            JsonSerializer.Serialize(expected, TestSupport.Json));
        var proxy = new GuestAccountLaunchWorkflow(new GuestHostCaller(transport));
        var request = new ApplicationLaunchRequest(
            new LaunchTarget("eco:fixture@one", "eco:fixture"),
            Arguments: ["--windowed"]);
        var materials = new AccountLaunchMaterialRequest(
            "fixture:one",
            "game-session",
            Parameters: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["instance"] = "one",
            },
            Placeholders: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["access-token"] = "${re_game_access_token}",
            });

        var result = await proxy.LaunchAsync(request, materials);

        result.Launch.Source.Value.Should().Be("fixture.plugin");
        result.Launch.Subject.Id.Should().Be("subject");
        result.VisibleValues.Should().Contain("username", "Player");
        var call = transport.Calls.Should().ContainSingle().Subject;
        call.Operation.Should().Be("launch.workflow.account-launch");
        call.ResourceId.Should().BeNull();
        using var arguments = JsonDocument.Parse(call.Arguments);
        var root = arguments.RootElement;
        root.GetProperty("request").GetProperty("target").GetProperty("subject").GetString()
            .Should().Be("eco:fixture@one");
        root.GetProperty("materials").GetProperty("accountId").GetString().Should().Be("fixture:one");
        root.GetProperty("materials").GetProperty("capability").GetString().Should().Be("game-session");
        root.GetProperty("materials").GetProperty("placeholders")
            .GetProperty("access-token").GetString().Should().Be("${re_game_access_token}");
    }

    [Fact]
    public async Task ProxyRejectsInvalidArgumentsBeforeAnyHostCall()
    {
        var transport = new FakeHostTransport();
        var proxy = new GuestAccountLaunchWorkflow(new GuestHostCaller(transport));
        var validRequest = new ApplicationLaunchRequest(
            new LaunchTarget("eco:fixture@one", "eco:fixture"));

        var invalidRequests = new ApplicationLaunchRequest[]
        {
            new(new LaunchTarget("", "eco:fixture")),
            new(new LaunchTarget("eco:fixture@one", "eco:fixture"), Arguments: ["bad\u0001arg"]),
            new(new LaunchTarget("eco:fixture@one", "eco:fixture"),
                Arguments: Enumerable.Range(0, 257).Select(index => $"{index}").ToArray()),
        };
        foreach (var invalid in invalidRequests)
        {
            var launch = () => proxy.LaunchAsync(
                invalid,
                new AccountLaunchMaterialRequest(
                    "fixture:one",
                    "game-session",
                    Placeholders: new Dictionary<string, string> { ["access-token"] = "${token}" }));
            await launch.Should().ThrowAsync<ArgumentException>();
        }

        var invalidMaterials = new AccountLaunchMaterialRequest[]
        {
            new("", "game-session"),
            new("fixture:one", ""),
            new("fixture:one", "game-session",
                Placeholders: new Dictionary<string, string>
                {
                    ["username"] = "${same}",
                    ["uuid"] = "${same}",
                }),
            new("fixture:one", "game-session",
                Placeholders: new Dictionary<string, string>
                {
                    ["access-token"] = "bad placeholder",
                }),
        };
        foreach (var materials in invalidMaterials)
        {
            var launch = () => proxy.LaunchAsync(validRequest, materials);
            await launch.Should().ThrowAsync<ArgumentException>();
        }

        transport.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ProxyRejectsNonStrictReplyWithUnknownMember()
    {
        var transport = new FakeHostTransport().Reply(
            "launch.workflow.account-launch",
            """
            {"launch":{"source":{"value":"p"},"subject":{"kind":"k","id":"s"},"approved":false,"started":false,"successful":false,"exitCode":null,"error":null,"consent":"","caveat":null,"recovered":[],"refusal":null,"recoveryRequired":false,"diagnostics":null,"preview":null,"sessionId":null,"detached":false,"succeeded":false},"visibleValues":{},"unexpected":true}
            """);
        var proxy = new GuestAccountLaunchWorkflow(new GuestHostCaller(transport));

        var failure = await FluentActions.Awaiting(() => proxy.LaunchAsync(
                new ApplicationLaunchRequest(new LaunchTarget("eco:fixture@one", "eco:fixture")),
                new AccountLaunchMaterialRequest("fixture:one", "game-session")))
            .Should().ThrowAsync<GuestHostCallException>();
        failure.Which.Operation.Should().Be("launch.workflow.account-launch");
        failure.Which.ErrorCode.Should().Be("host.invalid-reply");
    }
}
