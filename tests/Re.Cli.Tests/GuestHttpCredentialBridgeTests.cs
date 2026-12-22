using System.Net;
using System.Net.Http;
using System.Text.Json;
using FluentAssertions;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Platform.Local.Sandbox;
using Re.Sandbox.Guest;

namespace Re.Cli.Tests;

public sealed class GuestHttpCredentialBridgeTests
{
    private const string Secret = "host-header-secret-sentinel";
    private const string ApiUrl = "https://api.example.com/v1/status";
    private const string CdnUrl = "https://cdn.example.com/file.bin";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task AllowedOriginInjectsHostCredentialHeaderWithoutGuestSecret()
    {
        var handler = new RoutingHandler();
        var bridge = CreateBridge(
            """
            {"schemaVersion":1,"origins":[
              {"name":"api","host":"api.example.com","pathPrefix":"/v1"}
            ],"credentials":[
              {"name":"token","origins":["api"],"usage":"http","header":"Authorization","prefix":"Bearer ","setting":"RL_FIXTURE_TOKEN"}
            ]}
            """,
            handler,
            new GuestHttpCredentialBinding(
                "token",
                new HashSet<string>(StringComparer.Ordinal) { "api" },
                "Authorization",
                "Bearer ",
                Secret,
                Optional: false));

        var outcome = await Call(
            bridge,
            "http.request",
            $$"""
            {"method":"GET","url":"{{ApiUrl}}","headers":[{"name":"X-Guest","values":["yes"]}]}
            """);

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        outcome.Value.Should().NotContain(Secret);
        outcome.Message.Should().NotContain(Secret);
        handler.Calls.Should().ContainSingle();
        handler.Calls[0].Headers["Authorization"].Should().Be("Bearer " + Secret);
        handler.Calls[0].Headers["X-Guest"].Should().Be("yes");
        using var reply = JsonDocument.Parse(outcome.Value!);
        var envelope = GuestHostReplyCodec.Parse(outcome.Value!);
        envelope.Ok.Should().BeTrue();
    }

    [Fact]
    public async Task GuestSuppliedBoundHeaderIsRejectedBeforeAnyHttpCall()
    {
        var handler = new RoutingHandler();
        var bridge = CreateBridge(DefaultGrants(), handler, DefaultBinding());

        var outcome = await Call(
            bridge,
            "http.request",
            $$"""
            {"method":"GET","url":"{{ApiUrl}}","headers":[{"name":"authorization","values":["Bearer guest"]}]}
            """);

        outcome.Succeeded.Should().BeFalse();
        outcome.Code.Should().Be("host.grant-denied");
        outcome.Message.Should().Contain("credential binding");
        outcome.Message.Should().NotContain(Secret);
        outcome.Value.Should().BeNull();
        handler.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task RedirectReevaluatesCredentialsPerHopAndNeverForwardsInjectedHeaders()
    {
        var handler = new RoutingHandler(
            Redirect("/v1/start", CdnUrl),
            Redirect("/v1/again", "/v1/final"),
            Redirect("/v1/evil", "https://evil.example.com/escape"));
        var bridge = CreateBridge(
            """
            {"schemaVersion":1,"origins":[
              {"name":"api","host":"api.example.com","pathPrefix":"/v1"},
              {"name":"cdn","host":"cdn.example.com"}
            ],"credentials":[
              {"name":"token","origins":["api"],"usage":"http","header":"Authorization","prefix":"Bearer ","setting":"RL_FIXTURE_TOKEN"}
            ]}
            """,
            handler,
            DefaultBinding());

        var crossOrigin = await Call(
            bridge,
            "http.request",
            $$"""
            {"method":"GET","url":"https://api.example.com/v1/start","headers":[{"name":"X-Guest","values":["yes"]}]}
            """);
        crossOrigin.Succeeded.Should().BeTrue(crossOrigin.Message);
        crossOrigin.Value.Should().NotContain(Secret);
        handler.Calls.Should().HaveCount(2);
        handler.Calls[0].Uri.Should().Be("https://api.example.com/v1/start");
        handler.Calls[0].Headers["Authorization"].Should().Be("Bearer " + Secret);
        handler.Calls[1].Uri.Should().Be(CdnUrl);
        handler.Calls[1].Headers.Should().NotContainKey("Authorization");
        handler.Calls[1].Headers["X-Guest"].Should().Be("yes");

        handler.Calls.Clear();
        var sameOrigin = await Call(
            bridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/v1/again","headers":[]}""");
        sameOrigin.Succeeded.Should().BeTrue(sameOrigin.Message);
        handler.Calls.Should().HaveCount(2);
        handler.Calls[0].Headers["Authorization"].Should().Be("Bearer " + Secret);
        handler.Calls[1].Uri.Should().Be("https://api.example.com/v1/final");
        handler.Calls[1].Headers["Authorization"].Should().Be("Bearer " + Secret);

        handler.Calls.Clear();
        var denied = await Call(
            bridge,
            "http.request",
            """{"method":"GET","url":"https://api.example.com/v1/evil","headers":[]}""");
        denied.Succeeded.Should().BeFalse();
        denied.Code.Should().Be("host.grant-denied");
        denied.Value.Should().BeNull();
        handler.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task MissingRequiredSecretFailsClosedAndOptionalMissingSkipsInjection()
    {
        var handler = new RoutingHandler();
        var requiredWithoutBinding = CreateBridge(DefaultGrants(), handler);
        var missing = await Call(
            requiredWithoutBinding,
            "http.request",
            $$"""{"method":"GET","url":"{{ApiUrl}}","headers":[]}""");
        missing.Succeeded.Should().BeFalse();
        missing.Code.Should().Be("host.grant-denied");
        missing.Message.Should().Contain("unavailable");
        missing.Value.Should().BeNull();
        handler.Calls.Should().BeEmpty();

        var nullValueBridge = CreateBridge(
            DefaultGrants(),
            handler,
            new GuestHttpCredentialBinding(
                "token",
                new HashSet<string>(StringComparer.Ordinal) { "api" },
                "Authorization",
                "Bearer ",
                null,
                Optional: false));
        var nullSecret = await Call(
            nullValueBridge,
            "http.request",
            $$"""{"method":"GET","url":"{{ApiUrl}}","headers":[]}""");
        nullSecret.Succeeded.Should().BeFalse();
        nullSecret.Code.Should().Be("host.grant-denied");
        nullSecret.Message.Should().Contain("no host secret");
        handler.Calls.Should().BeEmpty();

        var optionalBridge = CreateBridge(
            """
            {"schemaVersion":1,"origins":[
              {"name":"api","host":"api.example.com","pathPrefix":"/v1"}
            ],"credentials":[
              {"name":"token","origins":["api"],"usage":"http","header":"Authorization","setting":"RL_FIXTURE_TOKEN","optional":true}
            ]}
            """,
            handler);
        var optional = await Call(
            optionalBridge,
            "http.request",
            $$"""{"method":"GET","url":"{{ApiUrl}}","headers":[]}""");
        optional.Succeeded.Should().BeTrue(optional.Message);
        handler.Calls.Should().ContainSingle();
        handler.Calls[0].Headers.Should().NotContainKey("Authorization");
    }

    [Fact]
    public async Task AmbiguousOverlappingCredentialBindingsFailClosed()
    {
        var handler = new RoutingHandler();
        var bridge = CreateBridge(
            """
            {"schemaVersion":1,"origins":[
              {"name":"api","host":"api.example.com","pathPrefix":"/v1"}
            ],"credentials":[
              {"name":"token-a","origins":["api"],"usage":"http","header":"Authorization","setting":"RL_TOKEN_A"},
              {"name":"token-b","origins":["api"],"usage":"http","header":"authorization","setting":"RL_TOKEN_B"}
            ]}
            """,
            handler,
            new GuestHttpCredentialBinding(
                "token-a",
                new HashSet<string>(StringComparer.Ordinal) { "api" },
                "Authorization",
                null,
                Secret,
                Optional: false),
            new GuestHttpCredentialBinding(
                "token-b",
                new HashSet<string>(StringComparer.Ordinal) { "api" },
                "authorization",
                null,
                "other-secret",
                Optional: false));

        var outcome = await Call(
            bridge,
            "http.request",
            $$"""{"method":"GET","url":"{{ApiUrl}}","headers":[]}""");

        outcome.Succeeded.Should().BeFalse();
        outcome.Code.Should().Be("host.grant-denied");
        outcome.Message.Should().Contain("ambiguous");
        outcome.Message.Should().NotContain(Secret);
        outcome.Value.Should().BeNull();
        handler.Calls.Should().BeEmpty();
    }

    [Fact]
    public void ResolutionUsesDeclaredHostSettingsOnlyAndRejectsAmbiguousBindings()
    {
        var grants = Parse(
            """
            {"schemaVersion":1,"origins":[
              {"name":"api","host":"api.example.com","pathPrefix":"/v1"}
            ],"credentials":[
              {"name":"token","origins":["api"],"usage":"http","header":"Authorization","prefix":"Bearer ","setting":"RL_FIXTURE_TOKEN"}
            ]}
            """);
        var declared = new HashSet<string>(StringComparer.Ordinal) { "RL_FIXTURE_TOKEN" };
        var config = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["RL_FIXTURE_TOKEN"] = Secret,
        };

        var resolved = GuestHttpCredentialBindings.Resolve(grants, declared, config);
        resolved.Should().ContainSingle();
        resolved[0].Name.Should().Be("token");
        resolved[0].Header.Should().Be("Authorization");
        resolved[0].Prefix.Should().Be("Bearer ");
        resolved[0].Value.Should().Be(Secret);
        resolved[0].Optional.Should().BeFalse();

        var undeclared = () => GuestHttpCredentialBindings.Resolve(
            grants,
            new HashSet<string>(StringComparer.Ordinal) { "OTHER_TOKEN" },
            config);
        undeclared.Should().Throw<InvalidOperationException>()
            .WithMessage("*does not declare*");

        var missing = () => GuestHttpCredentialBindings.Resolve(
            grants,
            declared,
            new Dictionary<string, string>(StringComparer.Ordinal));
        missing.Should().Throw<InvalidOperationException>()
            .WithMessage("*requires the host setting*");

        var notSecretLooking = Parse(
            """
            {"schemaVersion":1,"origins":[
              {"name":"api","host":"api.example.com","pathPrefix":"/v1"}
            ],"credentials":[
              {"name":"token","origins":["api"],"usage":"http","header":"Authorization","setting":"RL_FIXTURE_URL"}
            ]}
            """);
        var notSecret = () => GuestHttpCredentialBindings.Resolve(
            notSecretLooking,
            new HashSet<string>(StringComparer.Ordinal) { "RL_FIXTURE_URL" },
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["RL_FIXTURE_URL"] = Secret,
            });
        var notSecretError = notSecret.Should().Throw<InvalidOperationException>();
        notSecretError.WithMessage("*secret-looking*");
        notSecretError.Which.Message.Should().NotContain(Secret);

        var optionalGrants = Parse(
            """
            {"schemaVersion":1,"origins":[
              {"name":"api","host":"api.example.com","pathPrefix":"/v1"}
            ],"credentials":[
              {"name":"token","origins":["api"],"usage":"http","header":"Authorization","setting":"RL_FIXTURE_TOKEN","optional":true}
            ]}
            """);
        GuestHttpCredentialBindings.Resolve(
            optionalGrants,
            declared,
            new Dictionary<string, string>(StringComparer.Ordinal)).Should().BeEmpty();

        var overlapping = Parse(
            """
            {"schemaVersion":1,"origins":[
              {"name":"api","host":"api.example.com","pathPrefix":"/v1"},
              {"name":"api-deep","host":"api.example.com","pathPrefix":"/v1/private"}
            ],"credentials":[
              {"name":"token-a","origins":["api"],"usage":"http","header":"Authorization","setting":"RL_TOKEN_A"},
              {"name":"token-b","origins":["api-deep"],"usage":"http","header":"authorization","setting":"RL_TOKEN_B"}
            ]}
            """);
        var overlap = () => GuestHttpCredentialBindings.Resolve(
            overlapping,
            new HashSet<string>(StringComparer.Ordinal) { "RL_TOKEN_A", "RL_TOKEN_B" },
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["RL_TOKEN_A"] = Secret,
                ["RL_TOKEN_B"] = "other-secret",
            });
        var overlapError = overlap.Should().Throw<InvalidOperationException>();
        overlapError.WithMessage("*overlapping*");
        overlapError.Which.Message.Should().NotContain(Secret);
    }

    private static string DefaultGrants() =>
        """
        {"schemaVersion":1,"origins":[
          {"name":"api","host":"api.example.com","pathPrefix":"/v1"}
        ],"credentials":[
          {"name":"token","origins":["api"],"usage":"http","header":"Authorization","prefix":"Bearer ","setting":"RL_FIXTURE_TOKEN"}
        ]}
        """;

    private static GuestHttpCredentialBinding DefaultBinding() =>
        new(
            "token",
            new HashSet<string>(StringComparer.Ordinal) { "api" },
            "Authorization",
            "Bearer ",
            Secret,
            Optional: false);

    private static ModuleSandboxGrants Parse(string json)
    {
        ModuleSandboxGrants.TryParse(json, out var grants, out var error)
            .Should().BeTrue(error);
        return grants!;
    }

    private static GuestHostServiceBridge CreateBridge(
        string grantsJson,
        HttpMessageHandler handler,
        params GuestHttpCredentialBinding[] bindings) =>
        new(
            new ModuleServices(),
            Parse(grantsJson),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal),
            prompt: null,
            promptBridge: false,
            http: new HttpClient(handler),
            moduleId: "credential-fixture",
            httpCredentials: bindings);

    private static Task<SandboxHostCallOutcome> Call(
        GuestHostServiceBridge bridge,
        string operation,
        string arguments) =>
        bridge.HandleAsync(
            new SandboxHostCallRequest(operation, null, arguments),
            CancellationToken.None);

    private static Func<Uri, HttpResponseMessage?> Redirect(string path, string location) =>
        uri => uri.AbsolutePath == path
            ? new HttpResponseMessage(HttpStatusCode.Found)
            {
                Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) },
            }
            : null;

    private sealed class RoutingHandler(params Func<Uri, HttpResponseMessage?>[] routes)
        : HttpMessageHandler
    {
        private readonly Func<Uri, HttpResponseMessage?>[] _routes = routes;

        public List<(string Uri, Dictionary<string, string> Headers)> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in request.Headers)
                headers[header.Key] = string.Join(",", header.Value);
            Calls.Add((uri.AbsoluteUri, headers));

            foreach (var route in _routes)
            {
                var response = route(uri);
                if (response is not null)
                    return Task.FromResult(response);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3]),
            });
        }
    }
}
