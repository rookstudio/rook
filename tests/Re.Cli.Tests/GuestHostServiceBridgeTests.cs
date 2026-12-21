using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.Reconciliation;
using Re.Kernel.Contracts;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Sandbox.Guest;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

public sealed class GuestHostServiceBridgeTests
{
    [Fact]
    public async Task LaunchGateForwardsOwnedGameAndSerializesDecision()
    {
        var gate = new FakeLaunchGate();
        var services = new ModuleServices();
        services.Provide<IGameLaunchGate>(gate);
        var bridge = CreateBridge(
            services,
            grantsJson: """{"schemaVersion":1}""",
            ownedGames: ["eco:test"]);

        var outcome = await Call(bridge, "gate.launch", """{"gameId":"eco:test","instanceId":"default"}""");

        outcome.Succeeded.Should().BeTrue();
        var reply = GuestHostReplyCodec.Parse(outcome.Value!);
        reply.Ok.Should().BeTrue();
        reply.Value!.Value.GetProperty("allowed").GetBoolean().Should().BeFalse();
        reply.Value!.Value.GetProperty("blockingReason").GetString().Should().Be("blocked");
        reply.Value!.Value.GetProperty("next").GetString().Should().Be("rl test update");
        gate.LastGameId.Should().Be("eco:test");
        gate.LastInstanceId.Should().Be("default");

        var denied = await Call(bridge, "gate.launch", """{"gameId":"eco:other","instanceId":null}""");
        denied.Succeeded.Should().BeFalse();
        denied.Code.Should().Be("host.grant-denied");
        gate.LastGameId.Should().Be("eco:test");
    }

    [Fact]
    public async Task ContentUpdateGateForwardsOwnedGameAndSerializesResult()
    {
        var gate = new FakeContentUpdateGate
        {
            Result = new ContentUpdateGate(true, true, "policy warning", "1.0", "2.0"),
        };
        var services = new ModuleServices();
        services.Provide<IContentUpdateGate>(gate);
        var bridge = CreateBridge(
            services,
            grantsJson: """{"schemaVersion":1}""",
            ownedGames: ["eco:test"]);

        var outcome = await Call(
            bridge,
            "gate.content-update",
            """{"gameId":"eco:test","instanceId":"default"}""");

        outcome.Succeeded.Should().BeTrue();
        var reply = GuestHostReplyCodec.Parse(outcome.Value!);
        reply.Ok.Should().BeTrue();
        var value = reply.Value!.Value;
        value.GetProperty("attempted").GetBoolean().Should().BeTrue();
        value.GetProperty("updated").GetBoolean().Should().BeTrue();
        value.GetProperty("warning").GetString().Should().Be("policy warning");
        value.GetProperty("fromVersion").GetString().Should().Be("1.0");
        value.GetProperty("toVersion").GetString().Should().Be("2.0");
        gate.CallCount.Should().Be(1);
        gate.LastGameId.Should().Be("eco:test");
        gate.LastInstanceId.Should().Be("default");

        var denied = await Call(
            bridge,
            "gate.content-update",
            """{"gameId":"eco:other","instanceId":null}""");
        denied.Succeeded.Should().BeFalse();
        denied.Code.Should().Be("host.grant-denied");
        gate.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task ContentUpdateGateRejectsInvalidArgumentsAndExtraFields()
    {
        var gate = new FakeContentUpdateGate();
        var services = new ModuleServices();
        services.Provide<IContentUpdateGate>(gate);
        var bridge = CreateBridge(
            services,
            grantsJson: """{"schemaVersion":1}""",
            ownedGames: ["eco:test"]);

        var overlongGame = JsonSerializer.Serialize(new
        {
            gameId = new string('g', 257),
            instanceId = (string?)null,
        });
        var overlongInstance = JsonSerializer.Serialize(new
        {
            gameId = "eco:test",
            instanceId = new string('i', 4097),
        });
        var invalidArguments = new[]
        {
            "{}",
            """{"gameId":null,"instanceId":null}""",
            """{"gameId":"","instanceId":null}""",
            """{"gameId":"   ","instanceId":null}""",
            """{"gameId":"eco:\u0001test","instanceId":null}""",
            """{"gameId":"eco:test","instanceId":"bad\u0001"}""",
            """{"gameId":"eco:test","instanceId":null,"target":"other"}""",
            """{"gameId":"eco:test","gameId":"eco:test","instanceId":null}""",
            "[]",
            overlongGame,
            overlongInstance,
        };

        foreach (var arguments in invalidArguments)
        {
            var outcome = await Call(bridge, "gate.content-update", arguments);
            outcome.Succeeded.Should().BeFalse(arguments);
            outcome.Code.Should().Be("host.invalid-request", arguments);
        }

        gate.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task ContentUpdateGateReportsMissingServiceAndAdapterFailure()
    {
        var emptyServices = new ModuleServices();
        var missingBridge = CreateBridge(
            emptyServices,
            grantsJson: """{"schemaVersion":1}""",
            ownedGames: ["eco:test"]);
        var missing = await Call(
            missingBridge,
            "gate.content-update",
            """{"gameId":"eco:test","instanceId":null}""");
        missing.Succeeded.Should().BeFalse();
        missing.Code.Should().Be("host.service-unavailable");

        var failing = new FakeContentUpdateGate
        {
            Failure = new InvalidOperationException("content adapter boom"),
        };
        var failingServices = new ModuleServices();
        failingServices.Provide<IContentUpdateGate>(failing);
        var failingBridge = CreateBridge(
            failingServices,
            grantsJson: """{"schemaVersion":1}""",
            ownedGames: ["eco:test"]);
        var failed = await Call(
            failingBridge,
            "gate.content-update",
            """{"gameId":"eco:test","instanceId":null}""");
        failed.Succeeded.Should().BeFalse();
        failed.Code.Should().Be("host.operation-failed");
        failed.Message.Should().Contain("content adapter boom");
    }

    [Fact]
    public async Task ContentUpdateGatePropagatesCancellation()
    {
        using var cts = new CancellationTokenSource();
        var gate = new FakeContentUpdateGate
        {
            OnPrepareLaunch = token =>
            {
                cts.Cancel();
                token.ThrowIfCancellationRequested();
            },
        };
        var services = new ModuleServices();
        services.Provide<IContentUpdateGate>(gate);
        var bridge = CreateBridge(
            services,
            grantsJson: """{"schemaVersion":1}""",
            ownedGames: ["eco:test"]);

        await FluentActions.Awaiting(() => bridge.HandleAsync(
                new SandboxHostCallRequest(
                    "gate.content-update",
                    null,
                    """{"gameId":"eco:test","instanceId":null}"""),
                cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        gate.CallCount.Should().Be(1);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var skippedGate = new FakeContentUpdateGate();
        var skippedServices = new ModuleServices();
        skippedServices.Provide<IContentUpdateGate>(skippedGate);
        var skippedBridge = CreateBridge(
            skippedServices,
            grantsJson: """{"schemaVersion":1}""",
            ownedGames: ["eco:test"]);
        await FluentActions.Awaiting(() => skippedBridge.HandleAsync(
                new SandboxHostCallRequest(
                    "gate.content-update",
                    null,
                    """{"gameId":"eco:test","instanceId":null}"""),
                cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        skippedGate.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task HttpRequestEnforcesOriginPathAndForbiddenHeaders()
    {
        var handler = new RecordingHttpHandler();
        var services = new ModuleServices();
        var bridge = CreateBridge(
            services,
            grantsJson: """
                {"schemaVersion":1,"origins":[
                  {"name":"api","host":"api.example.com","pathPrefix":"/v1"}
                ]}
                """,
            ownedGames: [],
            http: new HttpClient(handler));

        var success = await Call(bridge,
            "http.request",
            """
            {"method":"POST","url":"https://api.example.com/v1/status","headers":[{"name":"X-Guest","values":["yes"]}],"bodyBase64":"aGVsbG8="}
            """);
        success.Succeeded.Should().BeTrue();
        var reply = GuestHostReplyCodec.Parse(success.Value!);
        reply.Value!.Value.GetProperty("status").GetInt32().Should().Be(200);
        reply.Value!.Value.GetProperty("bodyBase64").GetString().Should().Be("AQID");
        handler.Method.Should().Be("POST");
        handler.Uri.Should().Be("https://api.example.com/v1/status");
        handler.Body.Should().Be("hello");
        handler.Headers.Should().ContainKey("X-Guest");

        var wrongHost = await Call(bridge,
            "http.request",
            """{"method":"GET","url":"https://evil.example.com/v1/status","headers":[]}""");
        wrongHost.Succeeded.Should().BeFalse();
        wrongHost.Code.Should().Be("host.grant-denied");

        var wrongPath = await Call(bridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/v2/status","headers":[]}""");
        wrongPath.Succeeded.Should().BeFalse();
        wrongPath.Code.Should().Be("host.grant-denied");

        var forbiddenHeader = await Call(bridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/v1/status","headers":[{"name":"Host","values":["evil.example"]}]}""");
        forbiddenHeader.Succeeded.Should().BeFalse();
        forbiddenHeader.Code.Should().Be("host.invalid-request");

        var plainHttp = await Call(bridge,
            "http.request",
            """{"method":"GET","url":"http://api.example.com/v1/status","headers":[]}""");
        plainHttp.Succeeded.Should().BeFalse();
        plainHttp.Code.Should().Be("host.grant-denied");
    }

    [Fact]
    public async Task HttpRedirectsRevalidateEveryGrantedOriginAndRespectBounds()
    {
        var handler = new RedirectHttpHandler();
        var bridge = CreateBridge(
            new ModuleServices(),
            grantsJson: """
                {"schemaVersion":1,"origins":[
                  {"name":"api","host":"api.example.com","pathPrefix":"/v1"},
                  {"name":"cdn","host":"cdn.example.com"}
                ]}
                """,
            ownedGames: [],
            http: new HttpClient(handler));

        var success = await Call(bridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/v1/start","headers":[]}""");
        success.Succeeded.Should().BeTrue();
        var reply = GuestHostReplyCodec.Parse(success.Value!);
        reply.Value!.Value.GetProperty("status").GetInt32().Should().Be(200);
        reply.Value!.Value.GetProperty("bodyBase64").GetString().Should().Be("CQgH");
        handler.Calls.Should().Equal(
            "GET https://api.example.com/v1/start",
            "GET https://cdn.example.com/file.bin");

        handler.Calls.Clear();
        var denied = await Call(bridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/v1/denied","headers":[]}""");
        denied.Succeeded.Should().BeFalse();
        denied.Code.Should().Be("host.grant-denied");
        handler.Calls.Should().ContainSingle();

        handler.Calls.Clear();
        var looped = await Call(bridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/v1/loop","headers":[]}""");
        looped.Succeeded.Should().BeFalse();
        looped.Code.Should().Be("host.operation-failed");
        handler.Calls.Count.Should().Be(6);

        handler.Calls.Clear();
        var post = await Call(bridge,
            "http.request",
            """{"method":"POST","url":"https://api.example.com/v1/post","headers":[{"name":"X-Guest","values":["yes"]}],"bodyBase64":"aGVsbG8="}""");
        post.Succeeded.Should().BeTrue();
        handler.Calls.Should().Equal(
            "POST https://api.example.com/v1/post",
            "GET https://cdn.example.com/file.bin");
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("198.18.0.1", false)]
    [InlineData("198.19.255.255", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("64:ff9b::a00:1", false)]
    [InlineData("64:ff9b:1::1", false)]
    [InlineData("fec0::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("93.184.216.34", true)]
    [InlineData("2606:2800:220:1:248:1893:25c8:1946", true)]
    public void GuestHttpGuardRejectsPrivateAndLocalTargets(string address, bool expected)
    {
        GuestHostServiceBridge.IsPublicAddress(IPAddress.Parse(address))
            .Should().Be(expected);
    }

    [Fact]
    public async Task JavaInspectRequiresJavaInsideGrantedReadRoot()
    {
        var root = Directory.CreateTempSubdirectory("rook-guest-java-").FullName;
        try
        {
            var java = Path.Combine(root, "java");
            File.WriteAllBytes(java, [1]);
            var probe = new FakeJavaProbe();
            var services = new ModuleServices();
            services.Provide<IJavaRuntimeProbe>(probe);
            var resolvedRoots = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["runtime"] = root,
            };
            var bridge = CreateBridge(
                services,
                grantsJson: """
                    {"schemaVersion":1,"roots":[{"name":"runtime","role":"runtime","access":"read"}]}
                    """,
                ownedGames: [],
                resolvedRoots: resolvedRoots);

            var allowed = await Call(bridge,
                "java.inspect",
                JsonSerializer.Serialize(new { executable = java, minimumMajor = 17 }));
            allowed.Succeeded.Should().BeTrue();
            probe.LastExecutable.Should().Be(Path.GetFullPath(java));
            var denied = await Call(bridge,
                "java.inspect",
                JsonSerializer.Serialize(new { executable = "/bin/sh", minimumMajor = 17 }));
            denied.Succeeded.Should().BeFalse();
            denied.Code.Should().Be("host.grant-denied");
            probe.CallCount.Should().Be(1);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task JavaInspectRejectsExecutableInsideWriteGrant()
    {
        var root = Directory.CreateTempSubdirectory("rook-guest-java-write-").FullName;
        try
        {
            var java = Path.Combine(root, "java");
            File.WriteAllBytes(java, [1]);
            var probe = new FakeJavaProbe();
            var services = new ModuleServices();
            services.Provide<IJavaRuntimeProbe>(probe);
            var bridge = CreateBridge(
                services,
                grantsJson: """
                    {"schemaVersion":1,"roots":[{"name":"runtime","role":"runtime","access":"write"}]}
                    """,
                ownedGames: [],
                resolvedRoots: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["runtime"] = root,
                });

            var denied = await Call(
                bridge,
                "java.inspect",
                JsonSerializer.Serialize(new { executable = java, minimumMajor = 17 }));
            denied.Succeeded.Should().BeFalse();
            denied.Code.Should().Be("host.grant-denied");
            probe.CallCount.Should().Be(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReconciliationStageOverridesValidatesGuestSteps()
    {
        var archiveRoot = Directory.CreateTempSubdirectory("rook-guest-archive-").FullName;
        var writeRoot = Directory.CreateTempSubdirectory("rook-guest-stage-").FullName;
        try
        {
            var archivePath = Path.Combine(archiveRoot, "overrides.zip");
            File.WriteAllBytes(archivePath, [1]);
            var writeTarget = Path.Combine(writeRoot, "content.bin");
            var promise = "sha256:" + new string('a', 64);
            var resolvedRoots = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["archive"] = archiveRoot,
                ["stage"] = writeRoot,
            };
            var bridge = CreateBridge(
                new ModuleServices(),
                grantsJson: """
                    {"schemaVersion":1,"roots":[
                      {"name":"archive","role":"content-store","access":"read"},
                      {"name":"stage","role":"instance","access":"write"}
                    ]}
                    """,
                ownedGames: ["eco:test"],
                resolvedRoots: resolvedRoots);

            Re.Kernel.Contracts.Effect[] ValidEffects() =>
            [
                new("file", "managed/content.bin", Write: false, ExactBytes: 1),
                new("fs", writeTarget, Write: true),
            ];

            PlannedStep Step(
                IReadOnlyList<Re.Kernel.Contracts.Effect>? effects = null,
                string? root = null,
                byte[]? body = null,
                IReadOnlyDictionary<string, string>? expected = null)
            {
                var bytes = body is null
                    ? ReadOnlyMemory<byte>.Empty
                    : new ReadOnlyMemory<byte>(body);
                return new PlannedStep(
                    new StepEnvelope(
                        new StepId("override:content"),
                        effects ?? ValidEffects(),
                        Reversibility.Compensable,
                        Interruptible: true,
                        new Payload("test.overrides/write@1", bytes))
                    {
                        Root = root,
                    },
                    expected ?? new Dictionary<string, string> { [writeTarget] = promise });
            }

            Task<SandboxHostCallOutcome> Stage(IReadOnlyList<PlannedStep> steps) =>
                Call(
                    bridge,
                    "reconciliation.stage-overrides",
                    JsonSerializer.Serialize(
                        new
                        {
                            target = new ReconciliationTarget("eco:test"),
                            archivePath,
                            steps,
                        },
                        GuestModuleSession.JsonOptions));

            var valid = await Stage([Step()]);
            valid.Succeeded.Should().BeFalse();
            valid.Code.Should().Be("host.service-unavailable");

            var hostRoot = await Stage([Step(root: writeRoot)]);
            hostRoot.Succeeded.Should().BeFalse();
            hostRoot.Code.Should().Be("host.grant-denied");

            var inlineBody = await Stage([Step(body: [1])]);
            inlineBody.Succeeded.Should().BeFalse();
            inlineBody.Code.Should().Be("host.grant-denied");

            var readOnlyTarget = await Stage(
            [
                Step(effects:
                [
                    new("file", "managed/content.bin", Write: false, ExactBytes: 1),
                    new("fs", Path.Combine(archiveRoot, "content.bin"), Write: true),
                ]),
            ]);
            readOnlyTarget.Succeeded.Should().BeFalse();
            readOnlyTarget.Code.Should().Be("host.grant-denied");

            var secondWrite = await Stage(
            [
                Step(effects:
                [
                    new("file", "managed/content.bin", Write: false, ExactBytes: 1),
                    new("fs", writeTarget, Write: true),
                    new("fs", Path.Combine(writeRoot, "other.bin"), Write: true),
                ]),
            ]);
            secondWrite.Succeeded.Should().BeFalse();
            secondWrite.Code.Should().Be("host.invalid-request");

            var nonFsWrite = await Stage(
            [
                Step(effects:
                [
                    new("file", "managed/content.bin", Write: false, ExactBytes: 1),
                    new("file", writeTarget, Write: true),
                ]),
            ]);
            nonFsWrite.Succeeded.Should().BeFalse();
            nonFsWrite.Code.Should().Be("host.invalid-request");

            var missingArchiveRead = await Stage(
            [
                Step(effects:
                [
                    new("fs", writeTarget, Write: true),
                    new("fs", Path.Combine(writeRoot, "other.bin"), Write: true),
                ]),
            ]);
            missingArchiveRead.Succeeded.Should().BeFalse();
            missingArchiveRead.Code.Should().Be("host.invalid-request");

            var missingPromise = await Stage(
                [Step(expected: new Dictionary<string, string>())]);
            missingPromise.Succeeded.Should().BeFalse();
            missingPromise.Code.Should().Be("host.invalid-request");

            var wrongTargetPromise = await Stage(
            [
                Step(expected: new Dictionary<string, string>
                {
                    [Path.Combine(writeRoot, "other.bin")] = promise,
                }),
            ]);
            wrongTargetPromise.Succeeded.Should().BeFalse();
            wrongTargetPromise.Code.Should().Be("host.invalid-request");

            var invalidPromise = await Stage(
            [
                Step(expected: new Dictionary<string, string> { [writeTarget] = "not-a-blob" }),
            ]);
            invalidPromise.Succeeded.Should().BeFalse();
            invalidPromise.Code.Should().Be("host.invalid-request");
        }
        finally
        {
            Directory.Delete(archiveRoot, recursive: true);
            Directory.Delete(writeRoot, recursive: true);
        }
    }

    [Fact]
    public async Task LargeHttpResponsesStreamThroughBoundedChunks()
    {
        var payload = new byte[40_000];
        for (var index = 0; index < payload.Length; index++)
            payload[index] = (byte)(index % 251);
        var handler = new RecordingHttpHandler(payload);
        var services = new ModuleServices();
        var bridge = CreateBridge(
            services,
            grantsJson: """
                {"schemaVersion":1,"origins":[{"name":"api","host":"api.example.com"}]}
                """,
            ownedGames: [],
            http: new HttpClient(handler));

        var first = await Call(
            bridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/data","headers":[]}""");
        first.Succeeded.Should().BeTrue();
        var firstReply = GuestHostReplyCodec.Parse(first.Value!);
        var continuation = firstReply.Value!.Value.GetProperty("continuationId").GetString();
        continuation.Should().NotBeNullOrWhiteSpace();
        using var stream = new MemoryStream();
        var firstChunk = Convert.FromBase64String(
            firstReply.Value!.Value.GetProperty("bodyBase64").GetString()!);
        stream.Write(firstChunk);

        var reads = 0;
        while (true)
        {
            var chunkReply = await Call(
                bridge,
                "http.read",
                JsonSerializer.Serialize(new { continuationId = continuation }));
            chunkReply.Succeeded.Should().BeTrue();
            var chunk = GuestHostReplyCodec.Parse(chunkReply.Value!);
            var body = chunk.Value!.Value.GetProperty("bodyBase64").GetString();
            if (body is not null)
                stream.Write(Convert.FromBase64String(body));
            reads++;
            if (!chunk.Value!.Value.GetProperty("more").GetBoolean())
                break;
            reads.Should().BeLessThan(16);
        }

        reads.Should().BeGreaterThan(0);
        stream.ToArray().Should().Equal(payload);
        var closed = await Call(
            bridge,
            "http.close",
            JsonSerializer.Serialize(new { continuationId = continuation }));
        closed.Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task ReadOnlyHostServicesForwardWithoutMutation()
    {
        var services = new ModuleServices();
        services.Provide<IPlayStats>(new FakePlayStats());
        services.Provide<ISettingsService>(new FakeSettings());
        services.Provide<ILaunchSessionOutputs>(new FakeLaunchOutputs());
        services.Provide<IContentReferences>(new FakeContentReferences());
        var bridge = CreateBridge(
            services,
            grantsJson: """{"schemaVersion":1}""",
            ownedGames: ["eco:test"]);

        var running = await Call(bridge, "play-stats.running", "{}");
        running.Succeeded.Should().BeTrue();
        GuestHostReplyCodec.Parse(running.Value!).Value!.Value.GetArrayLength()
            .Should().Be(0);

        var current = await Call(bridge, "play-stats.current", """{"gameId":"eco:test"}""");
        current.Succeeded.Should().BeTrue();
        GuestHostReplyCodec.Parse(current.Value!).Value.Should().BeNull();

        var foreignStats = await Call(bridge, "play-stats.current", """{"gameId":"eco:other"}""");
        foreignStats.Succeeded.Should().BeFalse();
        foreignStats.Code.Should().Be("host.grant-denied");

        var settings = await Call(bridge, "settings.list", "{}");
        settings.Succeeded.Should().BeTrue();
        var settingViews = GuestHostReplyCodec.Parse(settings.Value!).Value!.Value
            .GetProperty("settings");
        settingViews.GetArrayLength().Should().Be(1);
        settingViews[0].GetProperty("key").GetString()
            .Should().Be(ProductSettingKeys.TrustMode);

        var output = await Call(bridge, "launch-output.latest", """{"gameId":"eco:test","instanceId":null}""");
        output.Succeeded.Should().BeTrue();
        GuestHostReplyCodec.Parse(output.Value!).Value!.Value
            .GetProperty("sessionId").GetString().Should().Be("ses-1");

        var foreignOutput = await Call(bridge, "launch-output.latest", """{"gameId":"eco:other","instanceId":null}""");
        foreignOutput.Succeeded.Should().BeFalse();
        foreignOutput.Code.Should().Be("host.grant-denied");

        var refs = await Call(bridge, "content-references.list", "{}");
        refs.Succeeded.Should().BeTrue();
        GuestHostReplyCodec.Parse(refs.Value!).Value!.Value[0].GetString()
            .Should().Be("blob-a");

        var invalid = await Call(bridge, "settings.get", """{"key":""}""");
        invalid.Succeeded.Should().BeFalse();
        invalid.Code.Should().Be("host.invalid-request");
    }

    [Fact]
    public async Task ProcessQueryForwardsStrictSpec()
    {
        var query = new FakeProcessQuery();
        var services = new ModuleServices();
        services.Provide<IProcessQuery>(query);
        var bridge = CreateBridge(
            services,
            grantsJson: """{"schemaVersion":1}""",
            ownedGames: []);

        var outcome = await Call(bridge,
            "process.query",
            """{"names":["GenshinImpact"],"commandLines":[{"processNames":["java"],"arguments":["-jar","app.jar"]}]}""");

        outcome.Succeeded.Should().BeTrue();
        var reply = GuestHostReplyCodec.Parse(outcome.Value!);
        reply.Value!.Value.GetProperty("running").GetBoolean().Should().BeTrue();
        reply.Value!.Value.GetProperty("processIds")[0].GetInt32().Should().Be(42);
        query.LastSpec!.Names.Should().Equal("GenshinImpact");
        query.LastSpec.CommandLines!.Single().Arguments.Should().Equal("-jar", "app.jar");
    }

    [Fact]
    public async Task ProcessSessionStartIsFailClosedAndStopIsOwnerScoped()
    {
        var root = Directory.CreateTempSubdirectory("rook-guest-process-").FullName;
        try
        {
            var executable = Path.Combine(root, "launcher");
            File.WriteAllBytes(executable, [1]);
            var sessions = new FakeProcessSessions();
            var services = new ModuleServices();
            services.Provide<IProcessSessions>(sessions);
            var resolvedRoots = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["game"] = root,
            };
            var bridge = CreateBridge(
                services,
                grantsJson: """
                    {"schemaVersion":1,"roots":[{"name":"game","role":"game","access":"read"}]}
                    """,
                ownedGames: [],
                resolvedRoots: resolvedRoots);

            var started = await Call(
                bridge,
                "process-session.start",
                JsonSerializer.Serialize(new
                {
                    executable,
                    arguments = new[] { "--flag" },
                    workingDirectory = root,
                    environment = new Dictionary<string, string> { ["FOO"] = "bar" },
                }));
            started.Succeeded.Should().BeFalse($"{started.Code}: {started.Message}");
            started.Code.Should().Be("host.grant-denied");
            sessions.LastSpec.Should().BeNull();

            var foreign = await Call(
                bridge,
                "process-session.stop",
                """{"sessionId":"proc-other"}""");
            foreign.Succeeded.Should().BeFalse();
            foreign.Code.Should().Be("host.grant-denied");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PromptRequiresBridgeAndAccountSelectIsDenied()
    {
        var services = new ModuleServices();
        var bridge = CreateBridge(
            services,
            grantsJson: """{"schemaVersion":1}""",
            ownedGames: []);

        var prompt = await Call(bridge, "prompt.confirm", """{"question":"Continue?","defaultValue":false}""");
        prompt.Succeeded.Should().BeFalse();
        prompt.Code.Should().Be("prompt.unavailable");

        var select = await Call(bridge,
            "account.select",
            """{"accountId":"a","consumerId":"default"}""");
        select.Succeeded.Should().BeFalse();
        select.Code.Should().Be("host.grant-denied");
    }

    [Fact]
    public async Task DuplicateJsonArgumentsAreRejectedAndEmptyObjectIsAccepted()
    {
        var services = new ModuleServices();
        var bridge = CreateBridge(
            services,
            grantsJson: """{"schemaVersion":1}""",
            ownedGames: []);

        var duplicate = await Call(bridge, "account.list", """{"a":1,"a":2}""");
        duplicate.Succeeded.Should().BeFalse();
        duplicate.Code.Should().Be("host.invalid-request");

        var empty = await Call(bridge, "account.list", "{}");
        empty.Succeeded.Should().BeFalse();
        empty.Code.Should().Be("host.service-unavailable");
    }

    private static GuestHostServiceBridge CreateBridge(
        ModuleServices services,
        string grantsJson,
        IEnumerable<string> ownedGames,
        IReadOnlyDictionary<string, string>? resolvedRoots = null,
        HttpClient? http = null)
    {
        ModuleSandboxGrants.TryParse(grantsJson, out var grants, out var error)
            .Should().BeTrue(error);
        return new GuestHostServiceBridge(
            services,
            grants!,
            resolvedRoots ?? new Dictionary<string, string>(StringComparer.Ordinal),
            ownedGames.ToHashSet(StringComparer.Ordinal),
            prompt: null,
            promptBridge: false,
            http: http);
    }

    private static Task<SandboxHostCallOutcome> Call(
        GuestHostServiceBridge bridge,
        string operation,
        string arguments) =>
        bridge.HandleAsync(
            new SandboxHostCallRequest(operation, null, arguments),
            CancellationToken.None);

    private sealed class FakePlayStats : IPlayStats
    {
        public Task<PlaySession?> CurrentAsync(string? gameId = null, CancellationToken ct = default) =>
            Task.FromResult<PlaySession?>(null);

        public Task<IReadOnlyList<PlaySession>> RunningAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PlaySession>>([]);

        public Task<PlaySession?> RunningForAsync(
            string gameId,
            string? instanceId = null,
            CancellationToken ct = default) =>
            Task.FromResult<PlaySession?>(null);

        public Task<PlaySession?> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult<PlaySession?>(null);

        public Task<PlaySessionList> SessionsAsync(
            PlaySessionQuery query,
            CancellationToken ct = default) =>
            Task.FromException<PlaySessionList>(new NotSupportedException());

        public Task<GameStats?> GetGameAsync(string gameId, CancellationToken ct = default) =>
            Task.FromResult<GameStats?>(null);

        public Task<IReadOnlyList<GameStats>> ListGamesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameStats>>([]);

        public Task<PlayStatsSummary> SummaryAsync(CancellationToken ct = default) =>
            Task.FromException<PlayStatsSummary>(new NotSupportedException());

        public Task<int> ReconcileAsync(CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task ClearAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeSettings : ISettingsService
    {
        public Task<LauncherSettingsList> ListAsync(CancellationToken ct) =>
            Task.FromResult(new LauncherSettingsList(
            [
                new LauncherSettingView(
                    ProductSettingKeys.TrustMode,
                    "permissive",
                    "default",
                    "permissive",
                    null,
                    ["pinned", "permissive"]),
                new LauncherSettingView(
                    "launch.consent",
                    "required",
                    "default",
                    "required",
                    null,
                    ["required", "off"]),
            ]));

        public Task<LauncherSettingView> GetAsync(string key, CancellationToken ct) =>
            Task.FromResult(new LauncherSettingView(
                key,
                "required",
                "default",
                "required",
                null,
                ["required", "off"]));

        public Task<LauncherSettingView> SetAsync(
            string key,
            string value,
            CancellationToken ct) =>
            Task.FromException<LauncherSettingView>(new NotSupportedException());
    }

    private sealed class FakeLaunchOutputs : ILaunchSessionOutputs
    {
        public Task<LaunchSessionOutput?> LatestAsync(
            string gameId,
            string? instanceId = null,
            CancellationToken ct = default) =>
            Task.FromResult<LaunchSessionOutput?>(new LaunchSessionOutput(
                gameId,
                instanceId,
                "ses-1",
                "/tmp/output.log",
                0,
                DateTimeOffset.UnixEpoch));
    }

    private sealed class FakeContentReferences : IContentReferences
    {
        public Task<IReadOnlyList<string>> ListReferencedAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(["blob-a"]);
    }

    private sealed class FakeProcessSessions : IProcessSessions
    {
        public FakeProcessSession Session { get; } = new();

        public ProcessSessionSpec? LastSpec { get; private set; }

        public Task<IProcessSession> StartAsync(
            ProcessSessionSpec spec,
            CancellationToken ct = default)
        {
            LastSpec = spec;
            return Task.FromResult<IProcessSession>(Session);
        }

        public IReadOnlyList<IProcessSession> List() => [Session];

        public IProcessSession? Find(string id) =>
            string.Equals(id, Session.Id, StringComparison.Ordinal) ? Session : null;
    }

    private sealed class FakeProcessSession : IProcessSession
    {
        public string Id => "proc-1";

        public int? ProcessId => 123;

        public bool HasExited => Stopped;

        public int? ExitCode => Stopped ? 0 : null;

        public string? OutputPath => null;

        public bool Stopped { get; private set; }

        public Task<ProcessSessionResult> WaitAsync(CancellationToken ct = default) =>
            Task.FromResult(new ProcessSessionResult(
                Started: true,
                Successful: true,
                ExitCode: 0,
                Error: null,
                Duration: TimeSpan.FromSeconds(1)));

        public Task StopAsync(CancellationToken ct = default)
        {
            Stopped = true;
            return Task.CompletedTask;
        }

        public Task<string> ReadOutputAsync(int maxChars = 64 * 1024, CancellationToken ct = default) =>
            Task.FromResult("output");

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeLaunchGate : IGameLaunchGate
    {
        public string? LastGameId { get; private set; }

        public string? LastInstanceId { get; private set; }

        public Task<LaunchGateDecision> PrepareLaunchAsync(
            string gameId,
            string? instanceId,
            CancellationToken ct = default)
        {
            LastGameId = gameId;
            LastInstanceId = instanceId;
            return Task.FromResult(new LaunchGateDecision(
                Allowed: false,
                BlockingReason: "blocked",
                Next: "rl test update"));
        }
    }

    private sealed class FakeContentUpdateGate : IContentUpdateGate
    {
        public ContentUpdateGate Result { get; set; } = new(true, false);

        public Exception? Failure { get; set; }

        public Action<CancellationToken>? OnPrepareLaunch { get; set; }

        public int CallCount { get; private set; }

        public string? LastGameId { get; private set; }

        public string? LastInstanceId { get; private set; }

        public Task<ContentUpdateGate> PrepareLaunchAsync(
            string gameId,
            string? instanceId,
            CancellationToken ct = default)
        {
            CallCount++;
            LastGameId = gameId;
            LastInstanceId = instanceId;
            OnPrepareLaunch?.Invoke(ct);
            return Failure is not null
                ? Task.FromException<ContentUpdateGate>(Failure)
                : Task.FromResult(Result);
        }
    }

    private sealed class FakeJavaProbe : IJavaRuntimeProbe
    {
        public int CallCount { get; private set; }

        public string? LastExecutable { get; private set; }

        public Task<JavaRuntimeInfo> InspectAsync(
            string executable,
            int minimumMajor,
            CancellationToken ct = default)
        {
            CallCount++;
            LastExecutable = executable;
            return Task.FromResult(new JavaRuntimeInfo(executable, true, true, 21, "Java 21"));
        }
    }

    private sealed class FakeProcessQuery : IProcessQuery
    {
        public ProcessQuerySpec? LastSpec { get; private set; }

        public ProcessQueryResult Find(string processName) => new(true, [42]);

        public ProcessQueryResult Find(ProcessQuerySpec query)
        {
            LastSpec = query;
            return new ProcessQueryResult(true, [42]);
        }
    }

    private sealed class RedirectHttpHandler : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var uri = request.RequestUri?.AbsoluteUri ?? string.Empty;
            Calls.Add($"{request.Method.Method} {uri}");
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            HttpResponseMessage response;
            if (path is "/v1/start" or "/v1/post")
            {
                response = new HttpResponseMessage(HttpStatusCode.Found);
                response.Headers.Location = new Uri("https://cdn.example.com/file.bin");
            }
            else if (path == "/v1/denied")
            {
                response = new HttpResponseMessage(HttpStatusCode.Found);
                response.Headers.Location = new Uri("https://evil.example.com/file.bin");
            }
            else if (path == "/v1/loop")
            {
                response = new HttpResponseMessage(HttpStatusCode.Found);
                response.Headers.Location = new Uri("/v1/loop", UriKind.Relative);
            }
            else
            {
                response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([9, 8, 7]),
                };
            }
            return Task.FromResult(response);
        }
    }

    private sealed class RecordingHttpHandler(byte[]? body = null) : HttpMessageHandler
    {
        private readonly byte[] _body = body ?? [1, 2, 3];

        public string? Method { get; private set; }

        public string? Uri { get; private set; }

        public string? Body { get; private set; }

        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Method = request.Method.Method;
            Uri = request.RequestUri?.AbsoluteUri;
            Headers.Clear();
            foreach (var header in request.Headers)
                Headers[header.Key] = string.Join(",", header.Value);
            if (request.Content is not null)
            {
                foreach (var header in request.Content.Headers)
                    Headers[header.Key] = string.Join(",", header.Value);
            }
            Body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(_body),
            };
            response.Headers.TryAddWithoutValidation("X-Test", "ok");
            return response;
        }
    }
}
