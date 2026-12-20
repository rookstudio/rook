using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Sandbox.Guest;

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

    private sealed class RecordingHttpHandler : HttpMessageHandler
    {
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
                Content = new ByteArrayContent([1, 2, 3]),
            };
            response.Headers.TryAddWithoutValidation("X-Test", "ok");
            return response;
        }
    }
}
