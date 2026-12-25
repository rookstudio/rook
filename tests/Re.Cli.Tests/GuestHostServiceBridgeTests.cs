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

    [Theory]
    [InlineData("198.18.0.72", "198.18.0.1", true)]
    [InlineData("198.18.0.1", "198.18.0.1", false)]
    [InlineData("198.18.0.2", "198.18.0.1", false)]
    [InlineData("198.18.0.72", "192.168.1.1", false)]
    [InlineData("169.254.169.254", "198.18.0.1", false)]
    public void SyntheticDnsExcludesTunnelEndpointsAndPrivateNetworks(string answer, string local, bool allowed)
    {
        GuestHostServiceBridge.IsSyntheticPeer(IPAddress.Parse(answer), IPAddress.Parse(local), 30)
            .Should().Be(allowed);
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
    public async Task AdditionalResolvedRootsAuthorizeReadAndWriteHostPaths()
    {
        var root = Directory.CreateTempSubdirectory("rook-guest-additional-").FullName;
        try
        {
            var readPrimary = Directory.CreateDirectory(
                Path.Combine(root, "read-primary")).FullName;
            var readAdditional = Directory.CreateDirectory(
                Path.Combine(root, "read-additional")).FullName;
            var writePrimary = Directory.CreateDirectory(
                Path.Combine(root, "write-primary")).FullName;
            var writeAdditional = Directory.CreateDirectory(
                Path.Combine(root, "write-additional")).FullName;
            var writable = Directory.CreateDirectory(
                Path.Combine(root, "module-writable")).FullName;
            var java = Path.Combine(readAdditional, "java");
            File.WriteAllBytes(java, [1]);
            var source = Path.Combine(readAdditional, "input.txt");
            File.WriteAllText(source, "selected");
            var archivePath = Path.Combine(readAdditional, "overrides.zip");
            File.WriteAllBytes(archivePath, [1]);
            var writeTarget = Path.Combine(writeAdditional, "content.bin");
            var promise = "sha256:" + new string('a', 64);
            var probe = new FakeJavaProbe();
            var services = new ModuleServices();
            services.Provide<IJavaRuntimeProbe>(probe);
            var resolvedRoots = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["runtime"] = readPrimary,
                ["archive"] = readPrimary,
                ["stage"] = writePrimary,
            };
            var resolvedWritableRoots = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["writes"] = writable,
            };
            var resolvedAdditionalRoots = new Dictionary<string, IReadOnlyList<string>>(
                StringComparer.Ordinal)
            {
                ["runtime"] = [readAdditional],
                ["archive"] = [readAdditional],
                ["stage"] = [writeAdditional],
            };
            var bridge = CreateBridge(
                services,
                grantsJson: """
                    {"schemaVersion":1,
                     "state":[{"name":"writes","maxBytes":1048576}],
                     "roots":[
                       {"name":"runtime","role":"runtime","access":"read"},
                       {"name":"archive","role":"content-store","access":"read"},
                       {"name":"stage","role":"instance","access":"write"}
                     ]}
                    """,
                ownedGames: ["eco:test"],
                resolvedRoots: resolvedRoots,
                resolvedWritableRoots: resolvedWritableRoots,
                resolvedAdditionalRoots: resolvedAdditionalRoots);

            var javaOutcome = await Call(
                bridge,
                "java.inspect",
                JsonSerializer.Serialize(new { executable = java, minimumMajor = 17 }));
            javaOutcome.Succeeded.Should().BeTrue(javaOutcome.Message);
            probe.LastExecutable.Should().Be(Path.GetFullPath(java));

            var staged = await Call(
                bridge,
                "selected-file.stage-input",
                JsonSerializer.Serialize(new { sourcePath = source, destinationRoot = writable }));
            staged.Succeeded.Should().BeTrue(staged.Message);

            var step = new PlannedStep(
                new StepEnvelope(
                    new StepId("override:content"),
                    [
                        new("file", "managed/content.bin", Write: false, ExactBytes: 1),
                        new("fs", writeTarget, Write: true),
                    ],
                    Reversibility.Compensable,
                    Interruptible: true,
                    new Payload("test.overrides/write@1", ReadOnlyMemory<byte>.Empty)),
                new Dictionary<string, string> { [writeTarget] = promise });
            var reconciliation = await Call(
                bridge,
                "reconciliation.stage-overrides",
                JsonSerializer.Serialize(
                    new
                    {
                        target = new ReconciliationTarget("eco:test"),
                        archivePath,
                        steps = new[] { step },
                    },
                    GuestModuleSession.JsonOptions));
            reconciliation.Succeeded.Should().BeFalse();
            reconciliation.Code.Should().Be("host.service-unavailable");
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
    public async Task StreamingHttpResponseAboveFourMiBStreamsWithoutWholeBodyBuffering()
    {
        var payload = new byte[5 * 1024 * 1024 + 137];
        for (var index = 0; index < payload.Length; index++)
            payload[index] = (byte)((index * 31 + 7) % 251);
        var handler = new StreamingHttpHandler(payload);
        var bridge = CreateBridge(
            new ModuleServices(),
            grantsJson: """
                {"schemaVersion":1,"origins":[{"name":"api","host":"api.example.com"}]}
                """,
            ownedGames: [],
            http: new HttpClient(handler));

        var first = await Call(
            bridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/large.bin","headers":[],"streaming":true}""");
        first.Succeeded.Should().BeTrue();
        var firstValue = GuestHostReplyCodec.Parse(first.Value!).Value!.Value;
        firstValue.GetProperty("status").GetInt32().Should().Be(200);
        var continuationId = firstValue.GetProperty("continuationId").GetString();
        continuationId.Should().NotBeNullOrWhiteSpace();
        var firstBodyBase64 = firstValue.GetProperty("bodyBase64").GetString();
        firstBodyBase64.Should().NotBeNull();
        Convert.FromBase64String(firstBodyBase64!).Length
            .Should().Be(GuestHostServiceBridge.HttpResponseChunkBytes);
        handler.Stream!.BytesRead
            .Should().Be(GuestHostServiceBridge.HttpResponseChunkBytes);

        var (body, reads) = await ReadHttpContinuationAsync(
            bridge,
            continuationId!,
            firstBodyBase64);
        reads.Should().BeGreaterThan(250);
        body.Length.Should().Be(payload.Length);
        body.AsSpan().SequenceEqual(payload).Should().BeTrue();
        handler.Stream.Disposed.Should().BeTrue();

        var afterEnd = await Call(
            bridge,
            "http.read",
            JsonSerializer.Serialize(new { continuationId }));
        afterEnd.Succeeded.Should().BeFalse();
        afterEnd.Code.Should().Be("host.http-stream-not-found");
    }

    [Fact]
    public async Task StreamingHttpResponseRejectsDeclaredLengthAndCumulativeOverflow()
    {
        var declaredPayload = new byte[30_000];
        var declaredHandler = new StreamingHttpHandler(
            declaredPayload,
            byteArrayContent: true);
        var declaredBridge = CreateBridge(
            new ModuleServices(),
            grantsJson: """
                {"schemaVersion":1,"origins":[{"name":"api","host":"api.example.com"}]}
                """,
            ownedGames: [],
            http: new HttpClient(declaredHandler),
            maxHttpStreamingResponseBodyBytes: 20_000);
        var declared = await Call(
            declaredBridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/declared","headers":[],"streaming":true}""");
        declared.Succeeded.Should().BeFalse();
        declared.Code.Should().Be("host.operation-failed");
        declared.Message.Should().Contain("exceeds");
        declaredHandler.SendCount.Should().Be(1);
        declaredHandler.Stream.Should().BeNull();

        var payload = new byte[25_000];
        for (var index = 0; index < payload.Length; index++)
            payload[index] = (byte)(index % 251);
        var handler = new StreamingHttpHandler(payload);
        var bridge = CreateBridge(
            new ModuleServices(),
            grantsJson: """
                {"schemaVersion":1,"origins":[{"name":"api","host":"api.example.com"}]}
                """,
            ownedGames: [],
            http: new HttpClient(handler),
            maxHttpStreamingResponseBodyBytes: 20_000);

        var first = await Call(
            bridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/overflow","headers":[],"streaming":true}""");
        first.Succeeded.Should().BeTrue();
        var firstValue = GuestHostReplyCodec.Parse(first.Value!).Value!.Value;
        var continuationId = firstValue.GetProperty("continuationId").GetString();
        continuationId.Should().NotBeNullOrWhiteSpace();
        using var stream = new MemoryStream();
        stream.Write(Convert.FromBase64String(
            firstValue.GetProperty("bodyBase64").GetString()!));

        var second = await Call(
            bridge,
            "http.read",
            JsonSerializer.Serialize(new { continuationId }));
        second.Succeeded.Should().BeTrue();
        var secondValue = GuestHostReplyCodec.Parse(second.Value!).Value!.Value;
        stream.Write(Convert.FromBase64String(
            secondValue.GetProperty("bodyBase64").GetString()!));
        secondValue.GetProperty("more").GetBoolean().Should().BeTrue();
        stream.Length.Should().Be(20_000);

        var overflow = await Call(
            bridge,
            "http.read",
            JsonSerializer.Serialize(new { continuationId }));
        overflow.Succeeded.Should().BeFalse();
        overflow.Code.Should().Be("host.operation-failed");
        overflow.Message.Should().Contain("exceeds");
        handler.Stream!.Disposed.Should().BeTrue();

        var afterOverflow = await Call(
            bridge,
            "http.read",
            JsonSerializer.Serialize(new { continuationId }));
        afterOverflow.Succeeded.Should().BeFalse();
        afterOverflow.Code.Should().Be("host.http-stream-not-found");
    }

    [Fact]
    public async Task StreamingHttpResponseCloseAndCleanupDisposeAbandonedStreams()
    {
        var payload = new byte[64 * 1024];
        var cleanupHandler = new StreamingHttpHandler(payload);
        var cleanupBridge = CreateBridge(
            new ModuleServices(),
            grantsJson: """
                {"schemaVersion":1,"origins":[{"name":"api","host":"api.example.com"}]}
                """,
            ownedGames: [],
            http: new HttpClient(cleanupHandler));
        var abandoned = await Call(
            cleanupBridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/abandoned","headers":[],"streaming":true}""");
        abandoned.Succeeded.Should().BeTrue();
        var abandonedId = GuestHostReplyCodec.Parse(abandoned.Value!)
            .Value!.Value.GetProperty("continuationId").GetString();
        abandonedId.Should().NotBeNullOrWhiteSpace();
        cleanupHandler.Stream!.Disposed.Should().BeFalse();
        cleanupBridge.Dispose();
        cleanupHandler.Stream.Disposed.Should().BeTrue();
        var afterCleanup = await Call(
            cleanupBridge,
            "http.read",
            JsonSerializer.Serialize(new { continuationId = abandonedId }));
        afterCleanup.Succeeded.Should().BeFalse();
        afterCleanup.Code.Should().Be("host.http-stream-not-found");

        var closeHandler = new StreamingHttpHandler(payload);
        var closeBridge = CreateBridge(
            new ModuleServices(),
            grantsJson: """
                {"schemaVersion":1,"origins":[{"name":"api","host":"api.example.com"}]}
                """,
            ownedGames: [],
            http: new HttpClient(closeHandler));
        var explicitFirst = await Call(
            closeBridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/closeme","headers":[],"streaming":true}""");
        explicitFirst.Succeeded.Should().BeTrue();
        var closeId = GuestHostReplyCodec.Parse(explicitFirst.Value!)
            .Value!.Value.GetProperty("continuationId").GetString();
        closeId.Should().NotBeNullOrWhiteSpace();
        var closed = await Call(
            closeBridge,
            "http.close",
            JsonSerializer.Serialize(new { continuationId = closeId }));
        closed.Succeeded.Should().BeTrue();
        closeHandler.Stream!.Disposed.Should().BeTrue();
        var afterClose = await Call(
            closeBridge,
            "http.read",
            JsonSerializer.Serialize(new { continuationId = closeId }));
        afterClose.Succeeded.Should().BeFalse();
        afterClose.Code.Should().Be("host.http-stream-not-found");
    }

    [Fact]
    public async Task StreamingHttpResponseCancellationAndIdleTimeoutDisposeState()
    {
        var payload = new byte[64 * 1024];
        var blockedHandler = new StreamingHttpHandler(
            payload,
            blockAfterBytes: GuestHostServiceBridge.HttpResponseChunkBytes);
        var timeoutBridge = CreateBridge(
            new ModuleServices(),
            grantsJson: """
                {"schemaVersion":1,"origins":[{"name":"api","host":"api.example.com"}]}
                """,
            ownedGames: [],
            http: new HttpClient(blockedHandler),
            httpChunkTimeout: TimeSpan.FromMilliseconds(100));
        var blocked = await Call(
            timeoutBridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/blocked","headers":[],"streaming":true}""");
        blocked.Succeeded.Should().BeTrue();
        var blockedId = GuestHostReplyCodec.Parse(blocked.Value!)
            .Value!.Value.GetProperty("continuationId").GetString();
        blockedId.Should().NotBeNullOrWhiteSpace();

        var timedOut = await Call(
            timeoutBridge,
            "http.read",
            JsonSerializer.Serialize(new { continuationId = blockedId }));
        timedOut.Succeeded.Should().BeFalse();
        timedOut.Code.Should().Be("host.operation-failed");
        timedOut.Message.Should().Contain("timed out");
        blockedHandler.Stream!.Disposed.Should().BeTrue();
        var afterTimeout = await Call(
            timeoutBridge,
            "http.read",
            JsonSerializer.Serialize(new { continuationId = blockedId }));
        afterTimeout.Succeeded.Should().BeFalse();
        afterTimeout.Code.Should().Be("host.http-stream-not-found");

        var cancelHandler = new StreamingHttpHandler(
            payload,
            blockAfterBytes: GuestHostServiceBridge.HttpResponseChunkBytes);
        var cancelBridge = CreateBridge(
            new ModuleServices(),
            grantsJson: """
                {"schemaVersion":1,"origins":[{"name":"api","host":"api.example.com"}]}
                """,
            ownedGames: [],
            http: new HttpClient(cancelHandler),
            httpChunkTimeout: TimeSpan.FromSeconds(30));
        var cancelledFirst = await Call(
            cancelBridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/cancel","headers":[],"streaming":true}""");
        cancelledFirst.Succeeded.Should().BeTrue();
        var cancelledId = GuestHostReplyCodec.Parse(cancelledFirst.Value!)
            .Value!.Value.GetProperty("continuationId").GetString();
        cancelledId.Should().NotBeNullOrWhiteSpace();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await FluentActions.Awaiting(() => cancelBridge.HandleAsync(
                new SandboxHostCallRequest(
                    "http.read",
                    null,
                    JsonSerializer.Serialize(new { continuationId = cancelledId })),
                cancellation.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        cancelHandler.Stream!.Disposed.Should().BeTrue();
        var afterCancel = await Call(
            cancelBridge,
            "http.read",
            JsonSerializer.Serialize(new { continuationId = cancelledId }));
        afterCancel.Succeeded.Should().BeFalse();
        afterCancel.Code.Should().Be("host.http-stream-not-found");

        var headerHandler = new StreamingHttpHandler(
            payload,
            delayHeaders: true);
        var headerBridge = CreateBridge(
            new ModuleServices(),
            grantsJson: """
                {"schemaVersion":1,"origins":[{"name":"api","host":"api.example.com"}]}
                """,
            ownedGames: [],
            http: new HttpClient(headerHandler),
            httpHeadersTimeout: TimeSpan.FromMilliseconds(100));
        var headerTimeout = await Call(
            headerBridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/slow-headers","headers":[],"streaming":true}""");
        headerTimeout.Succeeded.Should().BeFalse();
        headerTimeout.Code.Should().Be("host.operation-failed");
        headerTimeout.Message.Should().Contain("timed out");
        headerHandler.SendCount.Should().Be(1);
    }

    [Fact]
    public async Task StreamingHttpResponseChunkTimeoutIsPerChunkNotTotal()
    {
        var payload = new byte[4 * GuestHostServiceBridge.HttpResponseChunkBytes];
        for (var index = 0; index < payload.Length; index++)
            payload[index] = (byte)(index % 251);
        var handler = new StreamingHttpHandler(
            payload,
            perReadDelay: TimeSpan.FromMilliseconds(80));
        var bridge = CreateBridge(
            new ModuleServices(),
            grantsJson: """
                {"schemaVersion":1,"origins":[{"name":"api","host":"api.example.com"}]}
                """,
            ownedGames: [],
            http: new HttpClient(handler),
            httpChunkTimeout: TimeSpan.FromMilliseconds(250));
        var first = await Call(
            bridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/slow","headers":[],"streaming":true}""");
        first.Succeeded.Should().BeTrue();
        var value = GuestHostReplyCodec.Parse(first.Value!).Value!.Value;
        var continuationId = value.GetProperty("continuationId").GetString();
        continuationId.Should().NotBeNullOrWhiteSpace();

        var (body, reads) = await ReadHttpContinuationAsync(
            bridge,
            continuationId!,
            value.GetProperty("bodyBase64").GetString());
        reads.Should().BeGreaterThanOrEqualTo(4);
        body.Length.Should().Be(payload.Length);
        body.AsSpan().SequenceEqual(payload).Should().BeTrue();
    }

    [Fact]
    public async Task HttpRedirectToSameHostDifferentPortStripsSensitiveHeaders()
    {
        var handler = new OriginRecordingRedirectHandler();
        var bridge = CreateBridge(
            new ModuleServices(),
            grantsJson: """
                {"schemaVersion":1,"origins":[
                  {"name":"api","host":"api.example.com","pathPrefix":"/v1"},
                  {"name":"api-alt","host":"api.example.com","port":8443,"pathPrefix":"/v1"}
                ]}
                """,
            ownedGames: [],
            http: new HttpClient(handler));

        var success = await Call(
            bridge,
            "http.request",
            """
            {"method":"GET","url":"https://api.example.com/v1/start","streaming":true,
             "headers":[
               {"name":"Authorization","values":["Bearer secret"]},
               {"name":"Cookie","values":["session=abc"]},
               {"name":"X-Guest","values":["yes"]}
             ]}
            """);
        success.Succeeded.Should().BeTrue();
        handler.Calls.Should().HaveCount(2);
        handler.Calls[0].Uri.Port.Should().Be(443);
        handler.Calls[0].Headers.Should().ContainKey("Authorization");
        handler.Calls[0].Headers.Should().ContainKey("Cookie");
        handler.Calls[0].Headers.Should().ContainKey("X-Guest");
        handler.Calls[1].Uri.Port.Should().Be(8443);
        handler.Calls[1].Headers.Should().NotContainKey("Authorization");
        handler.Calls[1].Headers.Should().NotContainKey("Cookie");
        handler.Calls[1].Headers.Should().ContainKey("X-Guest");

        handler.Calls.Clear();
        var denied = await Call(
            bridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/v1/denied-port","headers":[],"streaming":true}""");
        denied.Succeeded.Should().BeFalse();
        denied.Code.Should().Be("host.grant-denied");
        handler.Calls.Should().ContainSingle();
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

    private static async Task<(byte[] Body, int Reads)> ReadHttpContinuationAsync(
        GuestHostServiceBridge bridge,
        string continuationId,
        string? firstBodyBase64)
    {
        using var stream = new MemoryStream();
        if (!string.IsNullOrEmpty(firstBodyBase64))
            stream.Write(Convert.FromBase64String(firstBodyBase64));
        var reads = 0;
        while (true)
        {
            var reply = await Call(
                bridge,
                "http.read",
                JsonSerializer.Serialize(new { continuationId }));
            reply.Succeeded.Should().BeTrue();
            var value = GuestHostReplyCodec.Parse(reply.Value!).Value!.Value;
            var body = value.GetProperty("bodyBase64").GetString();
            if (!string.IsNullOrEmpty(body))
                stream.Write(Convert.FromBase64String(body));
            reads++;
            if (!value.GetProperty("more").GetBoolean())
                break;
        }

        return (stream.ToArray(), reads);
    }

    private static GuestHostServiceBridge CreateBridge(
        ModuleServices services,
        string grantsJson,
        IEnumerable<string> ownedGames,
        IReadOnlyDictionary<string, string>? resolvedRoots = null,
        HttpClient? http = null,
        TimeSpan? httpHeadersTimeout = null,
        TimeSpan? httpChunkTimeout = null,
        long? maxHttpStreamingResponseBodyBytes = null,
        IReadOnlyDictionary<string, string>? resolvedWritableRoots = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? resolvedAdditionalRoots = null)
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
            http: http,
            httpHeadersTimeout: httpHeadersTimeout,
            httpChunkTimeout: httpChunkTimeout,
            maxHttpStreamingResponseBodyBytes: maxHttpStreamingResponseBodyBytes
                ?? GuestHostServiceBridge.MaxHttpStreamingResponseBodyBytes,
            resolvedWritableRoots: resolvedWritableRoots,
            resolvedAdditionalRoots: resolvedAdditionalRoots);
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

    private sealed class StreamingHttpHandler : HttpMessageHandler
    {
        private readonly byte[] _payload;
        private readonly bool _byteArrayContent;
        private readonly TimeSpan _perReadDelay;
        private readonly int? _blockAfterBytes;
        private readonly bool _delayHeaders;

        public StreamingHttpHandler(
            byte[] payload,
            bool byteArrayContent = false,
            TimeSpan? perReadDelay = null,
            int? blockAfterBytes = null,
            bool delayHeaders = false)
        {
            _payload = payload;
            _byteArrayContent = byteArrayContent;
            _perReadDelay = perReadDelay ?? TimeSpan.Zero;
            _blockAfterBytes = blockAfterBytes;
            _delayHeaders = delayHeaders;
        }

        public TrackingReadStream? Stream { get; private set; }

        public int SendCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            SendCount++;
            if (_delayHeaders)
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            HttpContent content;
            if (_byteArrayContent)
            {
                content = new ByteArrayContent(_payload);
            }
            else
            {
                Stream = new TrackingReadStream(
                    _payload,
                    _perReadDelay,
                    _blockAfterBytes);
                content = new StreamContent(Stream);
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content,
            };
            response.Headers.TryAddWithoutValidation("X-Test", "ok");
            return response;
        }
    }

    private sealed class TrackingReadStream : Stream
    {
        private readonly byte[] _payload;
        private readonly TimeSpan _perReadDelay;
        private readonly int? _blockAfterBytes;
        private int _offset;
        private int _disposeCount;

        public TrackingReadStream(
            byte[] payload,
            TimeSpan perReadDelay,
            int? blockAfterBytes)
        {
            _payload = payload;
            _perReadDelay = perReadDelay;
            _blockAfterBytes = blockAfterBytes;
        }

        public int BytesRead => Volatile.Read(ref _offset);

        public bool Disposed => Volatile.Read(ref _disposeCount) != 0;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _payload.Length;

        public override long Position
        {
            get => _offset;
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(Disposed, this);
            if (_perReadDelay > TimeSpan.Zero)
                await Task.Delay(_perReadDelay, cancellationToken).ConfigureAwait(false);
            if (_blockAfterBytes is { } limit && _offset >= limit)
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            if (_offset >= _payload.Length)
                return 0;
            var count = Math.Min(buffer.Length, _payload.Length - _offset);
            _payload.AsSpan(_offset, count).CopyTo(buffer.Span);
            _offset += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                Interlocked.Increment(ref _disposeCount);
            base.Dispose(disposing);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    private sealed class OriginRecordingRedirectHandler : HttpMessageHandler
    {
        public List<(Uri Uri, Dictionary<string, string> Headers)> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in request.Headers)
                headers[header.Key] = string.Join(",", header.Value);
            Calls.Add((uri, headers));
            var path = uri.AbsolutePath;
            if (path == "/v1/start")
            {
                var response = new HttpResponseMessage(HttpStatusCode.Found);
                response.Headers.Location = new Uri("https://api.example.com:8443/v1/next");
                return Task.FromResult(response);
            }
            if (path == "/v1/denied-port")
            {
                var response = new HttpResponseMessage(HttpStatusCode.Found);
                response.Headers.Location = new Uri("https://api.example.com:9443/v1/next");
                return Task.FromResult(response);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([4, 5, 6]),
            });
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
