using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.Launching;
using Re.Kernel.Contracts;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local.Sandbox;
using Re.Sandbox.Guest;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

public sealed class GuestLaunchCredentialBridgeTests
{
    private const string LaunchSecret = "launch-secret-sentinel";
    private const string ToolSecret = "tool-secret-sentinel";
    private const string LaunchPlaceholder = "${launch_token}";
    private const string ToolPlaceholder = "${tool_token}";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void ResolveAcceptsValidLaunchAndToolBindingsAndSkipsOptionalMissing()
    {
        var grants = Parse(
            """
            {"schemaVersion":1,"origins":[{"name":"api","host":"example.com"}],
             "credentials":[
               {"name":"launch-token","origins":["api"],"usage":"launch","setting":"RL_LAUNCH_TOKEN","placeholder":"${launch_token}"},
               {"name":"tool-token","origins":["api"],"usage":"tool","setting":"RL_TOOL_TOKEN","placeholder":"${tool_token}"},
               {"name":"optional-token","origins":["api"],"usage":"launch","setting":"RL_OPTIONAL_TOKEN","placeholder":"${optional_token}","optional":true}
             ]}
            """);
        var declared = new HashSet<string>(StringComparer.Ordinal)
        {
            "RL_LAUNCH_TOKEN",
            "RL_TOOL_TOKEN",
            "RL_OPTIONAL_TOKEN",
        };
        var config = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["RL_LAUNCH_TOKEN"] = LaunchSecret,
            ["RL_TOOL_TOKEN"] = ToolSecret,
        };

        var resolved = GuestLaunchCredentialBindings.Resolve(grants, declared, config);

        resolved.Should().HaveCount(2);
        resolved[0].Should().Be(new GuestLaunchCredentialBinding(
            "launch-token", "launch", LaunchPlaceholder, LaunchSecret, Optional: false));
        resolved[1].Should().Be(new GuestLaunchCredentialBinding(
            "tool-token", "tool", ToolPlaceholder, ToolSecret, Optional: false));
    }

    [Fact]
    public void ResolveRejectsInvalidBindingsWithoutEchoingValues()
    {
        var origin = new[] { new SandboxOriginGrant("api", "example.com") };
        const string leaked = "resolver-secret-sentinel";
        var config = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["RL_LAUNCH_TOKEN"] = leaked,
        };
        var declared = new HashSet<string>(StringComparer.Ordinal)
        {
            "RL_LAUNCH_TOKEN",
            "RL_LAUNCH_URL",
        };

        ModuleSandboxGrants Grants(params SandboxCredentialGrant[] credentials) =>
            new([], [], [], origin, credentials, [], [], []);

        var notSecret = () => GuestLaunchCredentialBindings.Resolve(
            Grants(new SandboxCredentialGrant(
                "c", ["api"], "launch", Setting: "RL_LAUNCH_URL", Placeholder: "${token}")),
            declared,
            config);
        var notSecretError = notSecret.Should().Throw<InvalidOperationException>();
        notSecretError.WithMessage("*secret-looking*");
        notSecretError.Which.Message.Should().NotContain(leaked);

        var undeclared = () => GuestLaunchCredentialBindings.Resolve(
            Grants(new SandboxCredentialGrant(
                "c", ["api"], "launch", Setting: "RL_LAUNCH_TOKEN", Placeholder: "${token}")),
            new HashSet<string>(StringComparer.Ordinal),
            config);
        undeclared.Should().Throw<InvalidOperationException>()
            .WithMessage("*does not declare*")
            .Which.Message.Should().NotContain(leaked);

        var missingRequired = () => GuestLaunchCredentialBindings.Resolve(
            Grants(new SandboxCredentialGrant(
                "c", ["api"], "launch", Setting: "RL_LAUNCH_TOKEN", Placeholder: "${token}")),
            declared,
            new Dictionary<string, string>(StringComparer.Ordinal));
        missingRequired.Should().Throw<InvalidOperationException>()
            .WithMessage("*requires the host setting*")
            .Which.Message.Should().NotContain(leaked);

        var invalidPlaceholder = () => GuestLaunchCredentialBindings.Resolve(
            Grants(new SandboxCredentialGrant(
                "c", ["api"], "launch", Setting: "RL_LAUNCH_TOKEN", Placeholder: "bad token")),
            declared,
            config);
        invalidPlaceholder.Should().Throw<InvalidOperationException>()
            .WithMessage("*launch placeholder*");

        var duplicatePlaceholder = () => GuestLaunchCredentialBindings.Resolve(
            Grants(
                new SandboxCredentialGrant(
                    "one", ["api"], "launch", Setting: "RL_LAUNCH_TOKEN", Placeholder: "${shared}"),
                new SandboxCredentialGrant(
                    "two", ["api"], "tool", Setting: "RL_LAUNCH_TOKEN", Placeholder: "${shared}")),
            declared,
            config);
        duplicatePlaceholder.Should().Throw<InvalidOperationException>()
            .WithMessage("*distinct placeholders*");

        var unknownOrigin = () => GuestLaunchCredentialBindings.Resolve(
            Grants(new SandboxCredentialGrant(
                "c", ["missing"], "launch", Setting: "RL_LAUNCH_TOKEN", Placeholder: "${token}")),
            declared,
            config);
        unknownOrigin.Should().Throw<InvalidOperationException>()
            .WithMessage("*unknown origin*")
            .Which.Message.Should().NotContain(leaked);
    }

    [Fact]
    public async Task LaunchWorkflowReceivesHostLaunchMaterialWithoutLeakingSecret()
    {
        var workflow = new RecordingLaunchWorkflow();
        var services = new ModuleServices();
        services.Provide<ILaunchWorkflow>(workflow);
        var grants = Parse(
            """
            {"schemaVersion":1,"origins":[{"name":"api","host":"example.com"}],
             "credentials":[
               {"name":"launch-token","origins":["api"],"usage":"launch","setting":"RL_LAUNCH_TOKEN","placeholder":"${launch_token}"}
             ]}
            """);
        var bindings = Resolve(grants, ["RL_LAUNCH_TOKEN"], new Dictionary<string, string>
        {
            ["RL_LAUNCH_TOKEN"] = LaunchSecret,
        });
        var bridge = CreateBridge(services, grants, bindings);

        var outcome = await Call(
            bridge,
            "launch.workflow.launch",
            JsonSerializer.Serialize(new
            {
                request = new ApplicationLaunchRequest(
                    new LaunchTarget("eco:fixture", "eco:fixture"),
                    AllowLaunch: true),
            }, Json),
            new GuestDispatchConsent());

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        outcome.Value.Should().NotContain(LaunchSecret);
        outcome.Message.Should().NotContain(LaunchSecret);
        workflow.CallCount.Should().Be(1);
        var material = workflow.LastMaterials.Should().ContainSingle().Subject;
        material.Placeholder.Should().Be(LaunchPlaceholder);
        var value = await material.Source.UseAsync(
            material.Reference,
            static secret => Task.FromResult(secret));
        value.Should().Be(LaunchSecret);
    }

    [Fact]
    public async Task LaunchWorkflowSkipsOptionalMissingAndRefusesRequiredMissingSetting()
    {
        var optionalWorkflow = new RecordingLaunchWorkflow();
        var optionalServices = new ModuleServices();
        optionalServices.Provide<ILaunchWorkflow>(optionalWorkflow);
        var optionalGrants = Parse(
            """
            {"schemaVersion":1,"origins":[{"name":"api","host":"example.com"}],
             "credentials":[
               {"name":"launch-token","origins":["api"],"usage":"launch","setting":"RL_LAUNCH_TOKEN","placeholder":"${launch_token}","optional":true}
             ]}
            """);
        var optionalBridge = CreateBridge(
            optionalServices,
            optionalGrants,
            Resolve(optionalGrants, ["RL_LAUNCH_TOKEN"], new Dictionary<string, string>()));

        var request = JsonSerializer.Serialize(new
        {
            request = new ApplicationLaunchRequest(
                new LaunchTarget("eco:fixture", "eco:fixture"),
                AllowLaunch: true),
        }, Json);
        var skipped = await Call(
            optionalBridge,
            "launch.workflow.launch",
            request,
            new GuestDispatchConsent());

        skipped.Succeeded.Should().BeTrue(skipped.Message);
        optionalWorkflow.CallCount.Should().Be(1);
        optionalWorkflow.LastMaterials.Should().BeEmpty();

        var requiredWorkflow = new RecordingLaunchWorkflow();
        var requiredServices = new ModuleServices();
        requiredServices.Provide<ILaunchWorkflow>(requiredWorkflow);
        var requiredGrants = Parse(
            """
            {"schemaVersion":1,"origins":[{"name":"api","host":"example.com"}],
             "credentials":[
               {"name":"launch-token","origins":["api"],"usage":"launch","setting":"RL_LAUNCH_TOKEN","placeholder":"${launch_token}"}
             ]}
            """);
        var requiredBridge = CreateBridge(requiredServices, requiredGrants, []);
        var refused = await Call(
            requiredBridge,
            "launch.workflow.launch",
            request,
            new GuestDispatchConsent());

        refused.Succeeded.Should().BeFalse();
        refused.Code.Should().Be("host.grant-denied");
        refused.Message.Should().Contain("unavailable");
        requiredWorkflow.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task ProcessSessionStartSubstitutesToolPlaceholdersAndCensorsSecret()
    {
        using var temp = new TempRoot();
        var runner = Path.Combine(temp.Root, "runner");
        File.WriteAllBytes(runner, [1]);
        var sessions = new RecordingProcessSessions();
        var services = new ModuleServices();
        services.Provide<IProcessSessions>(sessions);
        var grants = Parse(
            """
            {"schemaVersion":1,
             "roots":[{"name":"game","role":"game","access":"read"}],
             "origins":[{"name":"api","host":"example.com"}],
             "credentials":[
               {"name":"tool-token","origins":["api"],"usage":"tool","setting":"RL_TOOL_TOKEN","placeholder":"${tool_token}"}
             ]}
            """);
        var bindings = Resolve(grants, ["RL_TOOL_TOKEN"], new Dictionary<string, string>
        {
            ["RL_TOOL_TOKEN"] = ToolSecret,
        });
        var bridge = CreateBridge(
            services,
            grants,
            bindings,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["game"] = temp.Root });

        var outcome = await Call(
            bridge,
            "process-session.start",
            ProcessSessionJson(
                runner,
                temp.Root,
                new Dictionary<string, string> { ["TOKEN"] = "prefix-" + ToolPlaceholder },
                ["--token", ToolPlaceholder, "arg-" + ToolPlaceholder],
                new Dictionary<string, string> { ["guest-literal"] = "[masked]" }),
            new GuestDispatchConsent());

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        outcome.Value.Should().NotContain(ToolSecret);
        outcome.Message.Should().NotContain(ToolSecret);
        sessions.Starts.Should().Be(1);
        var started = sessions.LastSpec!;
        started.Arguments.Should().Equal(
            "--token",
            ToolSecret,
            "arg-" + ToolSecret);
        started.Arguments.Should().NotContain(ToolPlaceholder);
        started.Environment["TOKEN"].Should().Be("prefix-" + ToolSecret);
        started.Censor.Should().Contain(ToolSecret, "[secret]");
        started.Censor.Should().Contain("guest-literal", "[masked]");
    }

    [Fact]
    public async Task ProcessSessionStartSkipsOptionalMissingToolSettingAndFailsUnresolvedPlaceholder()
    {
        using var temp = new TempRoot();
        var runner = Path.Combine(temp.Root, "runner");
        File.WriteAllBytes(runner, [1]);
        var sessions = new RecordingProcessSessions();
        var services = new ModuleServices();
        services.Provide<IProcessSessions>(sessions);
        var grants = Parse(
            """
            {"schemaVersion":1,
             "roots":[{"name":"game","role":"game","access":"read"}],
             "origins":[{"name":"api","host":"example.com"}],
             "credentials":[
               {"name":"tool-token","origins":["api"],"usage":"tool","setting":"RL_TOOL_TOKEN","placeholder":"${tool_token}","optional":true}
             ]}
            """);
        var bridge = CreateBridge(
            services,
            grants,
            Resolve(grants, ["RL_TOOL_TOKEN"], new Dictionary<string, string>()),
            new Dictionary<string, string>(StringComparer.Ordinal) { ["game"] = temp.Root });

        var started = await Call(
            bridge,
            "process-session.start",
            ProcessSessionJson(
                runner,
                temp.Root,
                new Dictionary<string, string> { ["FOO"] = "bar" },
                ["--flag"]),
            new GuestDispatchConsent());
        started.Succeeded.Should().BeTrue(started.Message);
        sessions.Starts.Should().Be(1);
        sessions.LastSpec!.Arguments.Should().Equal("--flag");

        var unresolved = await Call(
            bridge,
            "process-session.start",
            ProcessSessionJson(
                runner,
                temp.Root,
                new Dictionary<string, string>(),
                [ToolPlaceholder]),
            new GuestDispatchConsent());
        unresolved.Succeeded.Should().BeFalse();
        unresolved.Code.Should().Be("host.grant-denied");
        unresolved.Message.Should().Contain("no host secret");
        sessions.Starts.Should().Be(1);
    }

    [Fact]
    public async Task ProcessSessionStartRefusesRequiredMissingToolSetting()
    {
        using var temp = new TempRoot();
        var runner = Path.Combine(temp.Root, "runner");
        File.WriteAllBytes(runner, [1]);
        var sessions = new RecordingProcessSessions();
        var services = new ModuleServices();
        services.Provide<IProcessSessions>(sessions);
        var grants = Parse(
            """
            {"schemaVersion":1,
             "roots":[{"name":"game","role":"game","access":"read"}],
             "origins":[{"name":"api","host":"example.com"}],
             "credentials":[
               {"name":"tool-token","origins":["api"],"usage":"tool","setting":"RL_TOOL_TOKEN","placeholder":"${tool_token}"}
             ]}
            """);
        var bridge = CreateBridge(
            services,
            grants,
            [],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["game"] = temp.Root });

        var outcome = await Call(
            bridge,
            "process-session.start",
            ProcessSessionJson(
                runner,
                temp.Root,
                new Dictionary<string, string>(),
                [ToolPlaceholder]),
            new GuestDispatchConsent());

        outcome.Succeeded.Should().BeFalse();
        outcome.Code.Should().Be("host.grant-denied");
        outcome.Message.Should().Contain("unavailable");
        sessions.Starts.Should().Be(0);
    }

    [Fact]
    public async Task ProcessSessionStartValidatesPostSubstitutionBounds()
    {
        using var temp = new TempRoot();
        var runner = Path.Combine(temp.Root, "runner");
        File.WriteAllBytes(runner, [1]);
        var sessions = new RecordingProcessSessions();
        var services = new ModuleServices();
        services.Provide<IProcessSessions>(sessions);
        var grants = Parse(
            """
            {"schemaVersion":1,
             "roots":[{"name":"game","role":"game","access":"read"}],
             "origins":[{"name":"api","host":"example.com"}],
             "credentials":[
               {"name":"tool-token","origins":["api"],"usage":"tool","setting":"RL_TOOL_TOKEN","placeholder":"${tool_token}"}
             ]}
            """);
        var longSecret = new string('s', 4000);
        var bindings = Resolve(grants, ["RL_TOOL_TOKEN"], new Dictionary<string, string>
        {
            ["RL_TOOL_TOKEN"] = longSecret,
        });
        var bridge = CreateBridge(
            services,
            grants,
            bindings,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["game"] = temp.Root });

        var tooLongArgument = await Call(
            bridge,
            "process-session.start",
            ProcessSessionJson(
                runner,
                temp.Root,
                new Dictionary<string, string>(),
                [new string('x', 100) + ToolPlaceholder]),
            new GuestDispatchConsent());
        tooLongArgument.Succeeded.Should().BeFalse();
        tooLongArgument.Code.Should().Be("host.invalid-request");
        tooLongArgument.Message.Should().NotContain(longSecret);
        sessions.Starts.Should().Be(0);

        var censorMap = Enumerable.Range(0, 32)
            .ToDictionary(index => $"k{index}", _ => "[masked]", StringComparer.Ordinal);
        var tooManyCensorEntries = await Call(
            bridge,
            "process-session.start",
            ProcessSessionJson(
                runner,
                temp.Root,
                new Dictionary<string, string>(),
                [ToolPlaceholder],
                censorMap),
            new GuestDispatchConsent());
        tooManyCensorEntries.Succeeded.Should().BeFalse();
        tooManyCensorEntries.Code.Should().Be("host.invalid-request");
        sessions.Starts.Should().Be(0);
    }

    [Fact]
    public async Task LaunchableProcessStartDoesNotInjectHostCredentials()
    {
        var starter = new RecordingProcessStarter();
        var services = new ModuleServices();
        var grants = Parse(
            """
            {"schemaVersion":1,"origins":[{"name":"api","host":"example.com"}],
             "credentials":[
               {"name":"launch-token","origins":["api"],"usage":"launch","setting":"RL_LAUNCH_TOKEN","placeholder":"${launch_token}"},
               {"name":"tool-token","origins":["api"],"usage":"tool","setting":"RL_TOOL_TOKEN","placeholder":"${tool_token}"}
             ]}
            """);
        var bindings = Resolve(grants, ["RL_LAUNCH_TOKEN", "RL_TOOL_TOKEN"], new Dictionary<string, string>
        {
            ["RL_LAUNCH_TOKEN"] = LaunchSecret,
            ["RL_TOOL_TOKEN"] = ToolSecret,
        });
        var bridge = CreateBridge(services, grants, bindings);
        var token = bridge.RegisterProcessStarter(starter);
        var spec = JsonSerializer.Serialize(
            new ProcessSpec(
                "/bin/true",
                [LaunchPlaceholder],
                "/tmp",
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                new Dictionary<string, SecretRef>(),
                WaitForExit: true,
                new Dictionary<string, string>(),
                ProcessOwnership.Platform),
            GuestModuleSession.JsonOptions);

        var outcome = await bridge.HandleAsync(
            new SandboxHostCallRequest("launchable.process-start", token, spec),
            CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        starter.LastSpec!.Arguments.Should().Equal(LaunchPlaceholder);
        starter.LastSpec.Arguments.Should().NotContain(LaunchSecret);
        outcome.Value.Should().NotContain(LaunchSecret).And.NotContain(ToolSecret);
    }

    private static ModuleSandboxGrants Parse(string json)
    {
        ModuleSandboxGrants.TryParse(json, out var grants, out var error)
            .Should().BeTrue(error);
        return grants!;
    }

    private static IReadOnlyList<GuestLaunchCredentialBinding> Resolve(
        ModuleSandboxGrants grants,
        IEnumerable<string> declaredSettings,
        IReadOnlyDictionary<string, string> configuration) =>
        GuestLaunchCredentialBindings.Resolve(
            grants,
            declaredSettings.ToHashSet(StringComparer.Ordinal),
            configuration);

    private static GuestHostServiceBridge CreateBridge(
        ModuleServices services,
        ModuleSandboxGrants grants,
        IReadOnlyList<GuestLaunchCredentialBinding>? launchCredentials = null,
        IReadOnlyDictionary<string, string>? resolvedRoots = null) =>
        new(
            services,
            grants,
            resolvedRoots ?? new Dictionary<string, string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal) { "eco:fixture" },
            prompt: null,
            promptBridge: false,
            confineProcessSession: spec => spec,
            launchCredentials: launchCredentials);

    private static Task<SandboxHostCallOutcome> Call(
        GuestHostServiceBridge bridge,
        string operation,
        string arguments,
        GuestDispatchConsent? consent = null) =>
        bridge.HandleAsync(
            new SandboxHostCallRequest(operation, null, arguments),
            CancellationToken.None,
            consent);

    private static string ProcessSessionJson(
        string executable,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? censor = null) =>
        JsonSerializer.Serialize(new
        {
            executable,
            arguments,
            workingDirectory,
            environment,
            censor = censor ?? new Dictionary<string, string>(StringComparer.Ordinal),
        }, Json);

    private sealed class TempRoot : IDisposable
    {
        public TempRoot()
        {
            Root = Directory.CreateTempSubdirectory("rook-guest-credentials-").FullName;
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class RecordingLaunchWorkflow : ILaunchWorkflow
    {
        public int CallCount { get; private set; }

        public IReadOnlyList<LaunchSecretMaterial> LastMaterials { get; private set; } = [];

        public Task<ApplicationLaunchResult> LaunchAsync(
            ApplicationLaunchRequest input,
            CancellationToken ct = default) => LaunchAsync(input, [], ct);

        public Task<ApplicationLaunchResult> LaunchAsync(
            ApplicationLaunchRequest input,
            LaunchSecretMaterial secret,
            CancellationToken ct = default) => LaunchAsync(input, [secret], ct);

        public Task<ApplicationLaunchResult> LaunchAsync(
            ApplicationLaunchRequest input,
            IReadOnlyList<LaunchSecretMaterial> materials,
            CancellationToken ct = default)
        {
            CallCount++;
            LastMaterials = materials;
            return Task.FromResult(new ApplicationLaunchResult(
                new PluginId("fixture.plugin"),
                new EntityRef("eco:fixture", "subject"),
                Approved: true,
                Started: true,
                Successful: true,
                ExitCode: 0,
                Error: null,
                Consent: "fixture consent",
                Caveat: null,
                Recovered: []));
        }
    }

    private sealed class RecordingProcessStarter : IProcessStarter
    {
        public ProcessSpec? LastSpec { get; private set; }

        public Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            LastSpec = spec;
            return Task.FromResult(new ProcessOutcome(
                true, true, 0, null, null, null, TimeSpan.Zero));
        }
    }

    private sealed class RecordingProcessSessions : IProcessSessions
    {
        private readonly DummySession _session = new();

        public int Starts { get; private set; }

        public ProcessSessionSpec? LastSpec { get; private set; }

        public Task<IProcessSession> StartAsync(
            ProcessSessionSpec spec,
            CancellationToken ct = default)
        {
            Starts++;
            LastSpec = spec;
            return Task.FromResult<IProcessSession>(_session);
        }

        public IReadOnlyList<IProcessSession> List() => [_session];

        public IProcessSession? Find(string id) =>
            string.Equals(id, _session.Id, StringComparison.Ordinal) ? _session : null;
    }

    private sealed class DummySession : IProcessSession
    {
        public string Id => "proc-1";

        public int? ProcessId => 123;

        public bool HasExited => false;

        public int? ExitCode => null;

        public string? OutputPath => null;

        public Task<ProcessSessionResult> WaitAsync(CancellationToken ct = default) =>
            Task.FromResult(new ProcessSessionResult(
                true, true, 0, null, TimeSpan.Zero));

        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<string> ReadOutputAsync(int maxChars = 64 * 1024, CancellationToken ct = default) =>
            Task.FromResult(string.Empty);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
