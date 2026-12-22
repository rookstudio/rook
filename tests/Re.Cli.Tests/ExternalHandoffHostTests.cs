using System.Text.Json;
using FluentAssertions;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local.Sandbox;
using Re.Sandbox.Guest;

namespace Re.Cli.Tests;

public sealed class ExternalHandoffHostTests
{
    private const string SteamGrant = """
        {
          "schemaVersion": 1,
          "launchables": [
            { "name": "steam", "target": "external-uri", "schemes": ["steam"] }
          ]
        }
        """;

    [Fact]
    public async Task AllowedExternalUriHandoffForwardsNormalizedRequestOncePerConsent()
    {
        var handoff = new RecordingHandoff();
        var bridge = CreateBridge(handoff, SteamGrant);
        var consent = new GuestDispatchConsent();

        var outcome = await Call(
            bridge,
            """{"target":"steam://run/4000","scheme":"steam","name":"steam"}""",
            consent);

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        var reply = GuestHostReplyCodec.Parse(outcome.Value!);
        reply.Ok.Should().BeTrue(reply.ErrorMessage);
        reply.Value!.Value.GetProperty("started").GetBoolean().Should().BeTrue();
        reply.Value!.Value.GetProperty("processId").GetInt32().Should().Be(91);
        var request = handoff.Requests.Should().ContainSingle().Subject;
        request.Target.Should().Be("steam://run/4000");
        request.Scheme.Should().Be("steam");
        request.Name.Should().Be("steam");

        var replayed = await Call(
            bridge,
            """{"target":"steam://run/4000","scheme":"steam","name":"steam"}""",
            consent);
        replayed.Succeeded.Should().BeFalse();
        replayed.Code.Should().Be("host.grant-denied");
        handoff.Requests.Should().HaveCount(1);
    }

    [Fact]
    public async Task HandoffDeniedWithoutDeclaredLaunchableGrant()
    {
        var handoff = new RecordingHandoff();
        var bridge = CreateBridge(handoff, """{"schemaVersion":1}""");

        var outcome = await Call(
            bridge,
            """{"target":"steam://run/4000","scheme":"steam","name":"steam"}""",
            new GuestDispatchConsent());

        outcome.Succeeded.Should().BeFalse();
        outcome.Code.Should().Be("host.grant-denied");
        handoff.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task HandoffDeniedWithoutDispatchConsent()
    {
        var handoff = new RecordingHandoff();
        var bridge = CreateBridge(handoff, SteamGrant);

        var outcome = await Call(
            bridge,
            """{"target":"steam://run/4000","scheme":"steam","name":"steam"}""",
            consent: null);

        outcome.Succeeded.Should().BeFalse();
        outcome.Code.Should().Be("host.grant-denied");
        handoff.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{"target":"file:///etc/passwd","scheme":"file"}""", "host.invalid-request")]
    [InlineData("""{"target":"http://example.com/x","scheme":"http"}""", "host.invalid-request")]
    [InlineData("""{"target":"https://example.com/x","scheme":"https"}""", "host.invalid-request")]
    [InlineData("""{"target":"steam://localhost/run/4000","scheme":"steam"}""", "host.invalid-request")]
    [InlineData("""{"target":"steam://127.0.0.1/run/4000","scheme":"steam"}""", "host.invalid-request")]
    [InlineData("""{"target":"custom://run/4000","scheme":"custom"}""", "host.grant-denied")]
    [InlineData("""{"target":"steam://run/4000","scheme":"steam","arguments":["--bad"]}""", "host.invalid-request")]
    [InlineData("""{"target":"steam://run/4000","scheme":"other"}""", "host.invalid-request")]
    [InlineData("""{"target":"relative/launcher"}""", "host.invalid-request")]
    [InlineData("""{"target":"bad\u0001target"}""", "host.invalid-request")]
    [InlineData("""{"target":"steam://run/4000","unknown":true}""", "host.invalid-request")]
    public async Task InvalidHandoffTargetOrSchemeIsRefused(string arguments, string expectedCode)
    {
        var handoff = new RecordingHandoff();
        var bridge = CreateBridge(handoff, SteamGrant);

        var outcome = await Call(bridge, arguments, new GuestDispatchConsent());

        outcome.Succeeded.Should().BeFalse(arguments);
        outcome.Code.Should().Be(expectedCode);
        handoff.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task StoreAppHandoffRequiresDeclaredReadRootAndAllowsArguments()
    {
        var root = Directory.CreateTempSubdirectory("rook-handoff-store-").FullName;
        try
        {
            var executable = Path.Combine(root, "store-launcher");
            File.WriteAllBytes(executable, [1]);
            var outside = Directory.CreateTempSubdirectory("rook-handoff-outside-").FullName;
            try
            {
                var outsideExecutable = Path.Combine(outside, "outside-launcher");
                File.WriteAllBytes(outsideExecutable, [1]);
                var handoff = new RecordingHandoff();
                var bridge = CreateBridge(
                    handoff,
                    """
                    {
                      "schemaVersion": 1,
                      "roots": [
                        { "name": "store", "role": "runtime", "access": "read" }
                      ],
                      "launchables": [
                        { "name": "store", "target": "store-app" }
                      ]
                    }
                    """,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["store"] = root,
                    });

                var allowed = await Call(
                    bridge,
                    JsonSerializer.Serialize(new
                    {
                        target = executable,
                        arguments = new[] { "-applaunch", "4000" },
                        name = "store",
                    }),
                    new GuestDispatchConsent());
                allowed.Succeeded.Should().BeTrue(allowed.Message);
                var request = handoff.Requests.Should().ContainSingle().Subject;
                request.Target.Should().Be(executable);
                request.Arguments.Should().Equal("-applaunch", "4000");

                var denied = await Call(
                    bridge,
                    JsonSerializer.Serialize(new
                    {
                        target = outsideExecutable,
                        arguments = new[] { "-applaunch", "4000" },
                        name = "store",
                    }),
                    new GuestDispatchConsent());
                denied.Succeeded.Should().BeFalse();
                denied.Code.Should().Be("host.grant-denied");
                handoff.Requests.Should().HaveCount(1);

                var bare = await Call(
                    bridge,
                    """{"target":"store","arguments":["-applaunch","4000"]}""",
                    new GuestDispatchConsent());
                bare.Succeeded.Should().BeTrue(bare.Message);
                handoff.Requests.Should().HaveCount(2);
                handoff.Requests[1].Target.Should().Be("store");
            }
            finally
            {
                Directory.Delete(outside, recursive: true);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DispatchConsentGrantsExternalHandoffOnceOnlyWhenProcessEffectPresent()
    {
        var withoutProcess = GuestDispatchConsent.Derive(
            ReleaseCapabilityTestSupport.Declaration,
            new Dictionary<string, object?>
            {
                ["source"] = "/tmp",
            });
        withoutProcess.Should().NotBeNull();
        withoutProcess!.TryConsumeExternalHandoff().Should().BeFalse();

        var withProcess = GuestDispatchConsent.Derive(
            ReleaseCapabilityTestSupport.Declaration,
            new Dictionary<string, object?>
            {
                ["allow-launch"] = JsonSerializer.SerializeToElement(true),
            });
        withProcess.Should().NotBeNull();
        withProcess!.TryConsumeExternalHandoff().Should().BeTrue();
        withProcess.TryConsumeExternalHandoff().Should().BeFalse();
        withProcess.TryConsumeLaunch().Should().BeTrue();
        withProcess.TryConsumeProcessSession().Should().BeTrue();
    }

    private static GuestHostServiceBridge CreateBridge(
        IExternalHandoff handoff,
        string grantsJson,
        IReadOnlyDictionary<string, string>? resolvedRoots = null)
    {
        ModuleSandboxGrants.TryParse(grantsJson, out var grants, out var error)
            .Should().BeTrue(error);
        var services = new ModuleServices();
        services.Provide<IExternalHandoff>(handoff);
        return new GuestHostServiceBridge(
            services,
            grants!,
            resolvedRoots ?? new Dictionary<string, string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal),
            prompt: null,
            promptBridge: false);
    }

    private static Task<SandboxHostCallOutcome> Call(
        GuestHostServiceBridge bridge,
        string arguments,
        GuestDispatchConsent? consent) =>
        bridge.HandleAsync(
            new SandboxHostCallRequest("external.handoff", null, arguments),
            CancellationToken.None,
            consent);

    private sealed class RecordingHandoff : IExternalHandoff
    {
        public List<ExternalHandoffRequest> Requests { get; } = [];

        public Task<ExternalHandoffResult> HandoffAsync(
            ExternalHandoffRequest request,
            CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(new ExternalHandoffResult(
                Started: true,
                ProcessId: 91));
        }
    }
}
