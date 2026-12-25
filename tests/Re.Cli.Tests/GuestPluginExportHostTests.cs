using System.Collections.Immutable;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Application.Doctor;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Contracts.Commands;
using Re.Host;
using Re.Kernel.Contracts;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform;
using Re.Platform.Local;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Product.Sharing;
using Re.Sandbox.Guest;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

public sealed class GuestPluginExportHostTests
{
    private const string FixtureAssembly = "Re.Sandbox.Guest.Fixture.dll";
    private const string ModuleId = "fixture-exports";
    private const string Entry = "Re.Sandbox.Guest.Fixture.ExportFixtureModule";
    private const string PluginIdValue = "fixture.exports";

    private static readonly ModuleManifest Manifest = new()
    {
        Id = ModuleId,
        Assembly = FixtureAssembly,
        Entry = Entry,
        Version = "1.0.0",
        SchemaVersion = ModuleManifest.CurrentSchemaVersion,
        Contributes = new ModuleContributions(CommandRoots: ["fixture-exports"]),
    };

    [Fact]
    public async Task GuestPluginProxy_ReplaysVocabularyAndExportsThroughHostPluginHost()
    {
        using var temp = new TempRoot();
        var state = Path.Combine(temp.Root, "state");
        Directory.CreateDirectory(state);
        var bootstrap = Bootstrap(temp.Root, ["launch-workflow", "process-sessions"], state);
        var dispatcher = new InProcessGuestDispatcher();
        var session = CreateSession(Manifest, bootstrap, dispatcher, state);
        var registration = await session.RegisterAsync(CancellationToken.None);
        var plugin = registration.Snapshot.Plugins.Should().ContainSingle().Subject;
        plugin.Exports.Should().Equal(
            GuestPluginExportNames.StorageBoundary,
            GuestPluginExportNames.Reconcilable,
            GuestPluginExportNames.Launchable,
            GuestPluginExportNames.Snapshotable,
            GuestPluginExportNames.Presentable);

        var host = SurfaceFixture.NewHost(
            (PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted),
            (new PluginId(PluginIdValue), new GuestPluginProxy(session, plugin), TrustLevel.Signed));
        await host.BuildAsync();

        var kinds = host.ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
            .Contributions;
        kinds.Should().ContainSingle(item =>
            item.Source.Value == PluginIdValue
            && item.Value.Kind == "eco:fixture-exports"
            && item.Value.Aspects.Contains(Aspects.Launchable));
        var sources = host.ExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources)
            .Contributions;
        sources.Should().ContainSingle(item =>
            item.Source.Value == PluginIdValue
            && item.Value.Prefix == "https://fixture.example/");

        var services = host.Services(new PluginId(PluginIdValue));
        var storage = services.GetService(typeof(IStorageBoundaryProvider))
            .Should().BeOfType<GuestStorageBoundaryProviderProxy>().Subject;
        var launchable = services.GetService(typeof(ILaunchable))
            .Should().BeOfType<GuestLaunchableProxy>().Subject;
        var snapshotable = services.GetService(typeof(ISnapshotable))
            .Should().BeOfType<GuestSnapshotableProxy>().Subject;
        var presentable = services.GetService(typeof(IPresentable))
            .Should().BeOfType<GuestPresentableProxy>().Subject;

        var subject = new EntityRef("eco:fixture-exports", "ok");
        var planner = services.GetService(typeof(IReconcilable)).Should().BeAssignableTo<IReconcilable>().Subject;
        var steps = await planner.PlanAsync(subject, CancellationToken.None);
        steps.Should().HaveCount(512);
        steps[^1].Expected["instance/assets/511"].Should().Be(Promise.Of([255]));
        foreach (var id in new[] { "escape", "ungranted" })
        {
            var refused = await FluentActions.Awaiting(() => planner.PlanAsync(
                new EntityRef(subject.Kind, id), CancellationToken.None)).Should().ThrowAsync<GuestModuleFailure>();
            refused.Which.Code.Should().Be("guest.invalid-result");
        }
        var boundary = await storage.DescribeAsync(subject, CancellationToken.None);
        boundary.WritableRoots.Should().ContainSingle(root =>
            root.Kind == "fs" && root.Target == state && root.Custody == Custody.Owned);
        boundary.SealedSubtrees.Should().ContainSingle(seal =>
            seal.Kind == "fs" && seal.Reason == "fixture-seal");

        var description = await launchable.DescribeAsync(
            subject,
            new LaunchRequest(),
            CancellationToken.None);
        description.Executable.Should().Be(Path.Combine(state, "launcher"));
        description.WorkingArea.Should().Be(state);

        var plan = await snapshotable.DescribeAsync(subject, CancellationToken.None);
        plan.Targets.Should().Equal(Path.Combine(state, "saves"));
        plan.Promises.Custody.Should().Be(Custody.Owned);
        plan.Excluded.Should().ContainSingle(entry => entry.Reason == "fixture exclusion");

        var fields = await presentable.DescribeAsync(subject, CancellationToken.None);
        fields.Should().HaveCount(2);
        fields[0].Name.Should().Be("fixture.root");

        foreach (var (capability, call) in new (string, Func<Task>)[]
                 {
                     ("storage", () => storage.DescribeAsync(
                         new EntityRef("eco:fixture-exports", "outside-root"), CancellationToken.None)),
                     ("storage-foreign", () => storage.DescribeAsync(
                         new EntityRef("eco:fixture-exports", "foreign-root"), CancellationToken.None)),
                     ("storage-relative", () => storage.DescribeAsync(
                         new EntityRef("eco:fixture-exports", "relative-root"), CancellationToken.None)),
                     ("storage-seal", () => storage.DescribeAsync(
                         new EntityRef("eco:fixture-exports", "seal-outside"), CancellationToken.None)),
                     ("storage-target", () => storage.DescribeAsync(
                         new EntityRef("eco:fixture-exports", "bad-target"), CancellationToken.None)),
                     ("storage-null", () => storage.DescribeAsync(
                         new EntityRef("eco:fixture-exports", "null-boundary"), CancellationToken.None)),
                     ("launch", () => launchable.DescribeAsync(
                         new EntityRef("eco:fixture-exports", "invalid-description"),
                         new LaunchRequest(),
                         CancellationToken.None)),
                     ("launch-executable", () => launchable.DescribeAsync(
                         new EntityRef("eco:fixture-exports", "outside-executable"),
                         new LaunchRequest(),
                         CancellationToken.None)),
                     ("launch-working", () => launchable.DescribeAsync(
                         new EntityRef("eco:fixture-exports", "outside-working"),
                         new LaunchRequest(),
                         CancellationToken.None)),
                     ("launch-area", () => launchable.DescribeAsync(
                         new EntityRef("eco:fixture-exports", "outside-area"),
                         new LaunchRequest(),
                         CancellationToken.None)),
                     ("launch-env", () => launchable.DescribeAsync(
                         new EntityRef("eco:fixture-exports", "dangerous-env"),
                         new LaunchRequest(),
                         CancellationToken.None)),
                     ("snapshot", () => snapshotable.DescribeAsync(
                         new EntityRef("eco:fixture-exports", "invalid-snapshot"), CancellationToken.None)),
                     ("snapshot-target", () => snapshotable.DescribeAsync(
                         new EntityRef("eco:fixture-exports", "outside-snapshot"), CancellationToken.None)),
                     ("presentable", () => presentable.DescribeAsync(
                         new EntityRef("eco:fixture-exports", "invalid-presentable"), CancellationToken.None)),
                 })
        {
            var failure = await FluentActions.Awaiting(call)
                .Should().ThrowAsync<GuestModuleFailure>(capability);
            failure.Which.Code.Should().Be("guest.invalid-result", capability);
        }

        var starter = new RecordingProcessStarter();
        var outcome = await launchable.StartAsync(
            subject,
            new LaunchRequest(),
            description,
            starter,
            CancellationToken.None);
        outcome.Started.Should().BeTrue();
        outcome.Successful.Should().BeTrue();
        outcome.ProcessId.Should().Be(91);
        starter.LastSpec!.Executable.Should().Be(description.Executable);
        starter.LastSpec.WorkingArea.Should().Be(state);

        var multiline = await launchable.StartAsync(
            subject,
            new LaunchRequest(),
            description,
            new RecordingProcessStarter
            {
                Outcome = new ProcessOutcome(
                    true,
                    true,
                    0,
                    "line one\nline two\tindented\n",
                    "error one\nerror two\n",
                    null,
                    TimeSpan.FromMilliseconds(3),
                    ProcessId: 92),
            },
            CancellationToken.None);
        multiline.StandardOutput.Should().Be("line one\nline two\tindented\n");
        multiline.StandardError.Should().Be("error one\nerror two\n");

        var strictStarter = new RecordingProcessStarter
        {
            StrictAgainst = description,
        };
        var mutated = await launchable.StartAsync(
            new EntityRef("eco:fixture-exports", "mutate-description"),
            new LaunchRequest(),
            description,
            strictStarter,
            CancellationToken.None);
        mutated.Started.Should().BeFalse();
        mutated.Error.Should().Be("launch.process-not-approved");

        var fake = await FluentActions.Awaiting(() => launchable.StartAsync(
                new EntityRef("eco:fixture-exports", "fake-started"),
                new LaunchRequest(),
                description,
                new RecordingProcessStarter(),
                CancellationToken.None))
            .Should().ThrowAsync<GuestModuleFailure>();
        fake.Which.Code.Should().Be("guest.invalid-result");

        var thrown = await FluentActions.Awaiting(() => launchable.StartAsync(
                new EntityRef("eco:fixture-exports", "throw-start"),
                new LaunchRequest(),
                description,
                new RecordingProcessStarter(),
                CancellationToken.None))
            .Should().ThrowAsync<GuestModuleFailure>();
        thrown.Which.Code.Should().Be("plugin-export.failed");
    }

    [Fact]
    public async Task DynamicCommand_LaunchConsentComesOnlyFromHostProcessParameter()
    {
        using var temp = new TempRoot();
        var state = Path.Combine(temp.Root, "state");
        Directory.CreateDirectory(state);
        var workflow = new RecordingLaunchWorkflow();
        var services = new ModuleServices();
        services.Provide<ILaunchWorkflow>(workflow);
        var bootstrap = Bootstrap(temp.Root, ["launch-workflow", "process-sessions"], state);
        var dispatcher = new InProcessGuestDispatcher();
        var session = CreateSession(Manifest, bootstrap, dispatcher, state, services: services);
        var registration = await session.RegisterAsync(CancellationToken.None);
        var source = CreateDynamicSource(session, registration);

        var dryRun = await source.ExecuteAsync(new DynamicCommandInvocation(
            "re.product/fixture-exports.launch",
            new Dictionary<string, object?> { ["allow-launch"] = false },
            [],
            MachineReadable: true));
        dryRun.Should().BeOfType<ProductCommandResult>().Which.Succeeded.Should().BeTrue();
        workflow.Calls.Should().ContainSingle(call => !call.AllowLaunch);

        var allowed = await source.ExecuteAsync(new DynamicCommandInvocation(
            "re.product/fixture-exports.launch",
            new Dictionary<string, object?> { ["allow-launch"] = true },
            [],
            MachineReadable: true));
        allowed.Should().BeOfType<ProductCommandResult>().Which.Succeeded.Should().BeTrue();
        workflow.Calls.Should().ContainSingle(call => call.AllowLaunch);

        var before = workflow.Calls.Count;
        var selfAuthorized = await source.ExecuteAsync(new DynamicCommandInvocation(
            "re.product/fixture-exports.launch-forced",
            new Dictionary<string, object?> { ["force"] = true },
            [],
            MachineReadable: true));
        var refusal = selfAuthorized.Should().BeOfType<ProductCommandResult>().Subject;
        refusal.Succeeded.Should().BeFalse();
        refusal.Error.Should().NotBeNull();
        workflow.Calls.Should().HaveCount(before);
    }

    [Fact]
    public async Task DynamicCommand_ProcessSessionRequiresHostProcessConsentAndConsumesIt()
    {
        using var temp = new TempRoot();
        var state = Path.Combine(temp.Root, "state");
        Directory.CreateDirectory(state);
        File.WriteAllBytes(Path.Combine(state, "launcher"), [1]);
        var sessions = new FakeProcessSessions();
        var services = new ModuleServices();
        services.Provide<IProcessSessions>(sessions);
        var bootstrap = Bootstrap(temp.Root, ["launch-workflow", "process-sessions"], state);
        var dispatcher = new InProcessGuestDispatcher();
        var session = CreateSession(Manifest, bootstrap, dispatcher, state, services: services);
        var registration = await session.RegisterAsync(CancellationToken.None);
        var source = CreateDynamicSource(session, registration);

        var refused = await source.ExecuteAsync(new DynamicCommandInvocation(
            "re.product/fixture-exports.process",
            new Dictionary<string, object?> { ["allow-process"] = false },
            [],
            MachineReadable: true));
        refused.Should().BeOfType<ProductCommandResult>().Which.Succeeded.Should().BeFalse();
        sessions.Starts.Should().Be(0);

        var allowed = await source.ExecuteAsync(new DynamicCommandInvocation(
            "re.product/fixture-exports.process",
            new Dictionary<string, object?> { ["allow-process"] = true },
            [],
            MachineReadable: true));
        allowed.Should().BeOfType<ProductCommandResult>().Which.Succeeded.Should().BeTrue();
        sessions.Starts.Should().Be(1);
        sessions.LastSpec!.Executable.Should().Be(Path.Combine(state, "launcher"));
    }

    [Fact]
    public async Task LaunchWorkflow_RefusesWithoutConsentAndConsumesHostConsentOnce()
    {
        var workflow = new RecordingLaunchWorkflow();
        var services = new ModuleServices();
        services.Provide<ILaunchWorkflow>(workflow);
        var bridge = CreateBridge(
            services,
            grantsJson: """{"schemaVersion":1}""",
            ownedGames: ["eco:fixture-exports"]);

        var request = JsonSerializer.Serialize(new
        {
            request = new ApplicationLaunchRequest(
                new LaunchTarget("eco:fixture-exports"),
                AllowLaunch: true),
        });
        var refused = await Call(bridge, "launch.workflow.launch", request);
        refused.Succeeded.Should().BeFalse();
        refused.Code.Should().Be("host.grant-denied");
        workflow.Calls.Should().BeEmpty();

        var consent = new GuestDispatchConsent();
        var allowed = await Call(bridge, "launch.workflow.launch", request, consent);
        allowed.Succeeded.Should().BeTrue();
        workflow.Calls.Should().ContainSingle(call => call.AllowLaunch);

        var replayed = await Call(bridge, "launch.workflow.launch", request, consent);
        replayed.Succeeded.Should().BeFalse();
        replayed.Code.Should().Be("host.grant-denied");
        workflow.Calls.Should().HaveCount(1);

        var planRequest = JsonSerializer.Serialize(new
        {
            request = new ApplicationLaunchRequest(
                new LaunchTarget("eco:fixture-exports"),
                AllowLaunch: false),
        });
        var planned = await Call(bridge, "launch.workflow.launch", planRequest);
        planned.Succeeded.Should().BeTrue();
        workflow.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task LaunchWorkflow_ForwardsArgumentsAndRejectsInvalidBounds()
    {
        var workflow = new RecordingLaunchWorkflow();
        var services = new ModuleServices();
        services.Provide<ILaunchWorkflow>(workflow);
        var bridge = CreateBridge(
            services,
            grantsJson: """{"schemaVersion":1}""",
            ownedGames: ["eco:fixture-exports"]);

        var forwarded = JsonSerializer.Serialize(new
        {
            request = new ApplicationLaunchRequest(
                new LaunchTarget("eco:fixture-exports"),
                AllowLaunch: false,
                Arguments: ["--windowed", "--name=hello world"]),
        });
        var accepted = await Call(bridge, "launch.workflow.launch", forwarded);
        accepted.Succeeded.Should().BeTrue(accepted.Message);
        workflow.Calls.Should().ContainSingle()
            .Which.Arguments.Should().Equal("--windowed", "--name=hello world");

        var target = new LaunchTarget("eco:fixture-exports");
        foreach (var invalid in new ApplicationLaunchRequest[]
                 {
                     new(target, AllowLaunch: true,
                         Arguments: Enumerable.Range(0, 257).Select(index => $"--{index}").ToArray()),
                     new(target, AllowLaunch: true, Arguments: [new string('a', 4097)]),
                     new(target, AllowLaunch: true, Arguments: ["bad\u0001arg"]),
                     new(target, AllowLaunch: true, Arguments: [null!]),
                 })
        {
            var refused = await Call(
                bridge,
                "launch.workflow.launch",
                JsonSerializer.Serialize(new { request = invalid }));
            refused.Succeeded.Should().BeFalse();
            refused.Code.Should().Be("host.invalid-request");
        }
        workflow.Calls.Should().HaveCount(1);
    }

    [Fact]
    public async Task ProcessSessionStart_RequiresConsentValidatesRootsAndOwnsSessions()
    {
        var root = Directory.CreateTempSubdirectory("rook-guest-process-export-").FullName;
        try
        {
            var state = Directory.CreateDirectory(Path.Combine(root, "state")).FullName;
            var game = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
            var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
            var stateLauncher = Path.Combine(state, "launcher");
            var gameRunner = Path.Combine(game, "runner");
            var outsideRunner = Path.Combine(outside, "evil");
            File.WriteAllBytes(stateLauncher, [1]);
            File.WriteAllBytes(gameRunner, [1]);
            File.WriteAllBytes(outsideRunner, [1]);

            var sessions = new FakeProcessSessions();
            var services = new ModuleServices();
            services.Provide<IProcessSessions>(sessions);
            var bridge = CreateBridge(
                services,
                grantsJson: """
                    {"schemaVersion":1,"roots":[{"name":"game","role":"game","access":"read"}]}
                    """,
                ownedGames: [],
                resolvedRoots: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["game"] = game,
                },
                resolvedWritableRoots: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["state"] = state,
                },
                writableRoots: [state],
                confineProcessSession: spec => spec);

            var stateSpec = ProcessSessionJson(stateLauncher, state, new Dictionary<string, string>());
            var noConsent = await Call(bridge, "process-session.start", stateSpec);
            noConsent.Succeeded.Should().BeFalse();
            noConsent.Code.Should().Be("host.grant-denied");
            sessions.Starts.Should().Be(0);

            var consent = new GuestDispatchConsent();
            var started = await Call(bridge, "process-session.start", stateSpec, consent);
            started.Succeeded.Should().BeTrue(started.Message);
            sessions.Starts.Should().Be(1);
            sessions.LastSpec!.Executable.Should().Be(Path.GetFullPath(stateLauncher));
            sessions.LastSpec.WorkingDirectory.Should().Be(Path.GetFullPath(state));
            sessions.LastSpec.ScrubSensitiveEnvironment.Should().BeTrue();

            var consumed = await Call(bridge, "process-session.start", stateSpec, consent);
            consumed.Succeeded.Should().BeFalse();
            consumed.Code.Should().Be("host.grant-denied");
            sessions.Starts.Should().Be(1);

            var gameStarted = await Call(
                bridge,
                "process-session.start",
                ProcessSessionJson(gameRunner, game, new Dictionary<string, string>()),
                new GuestDispatchConsent());
            gameStarted.Succeeded.Should().BeTrue(gameStarted.Message);

            var outsideExecutable = await Call(
                bridge,
                "process-session.start",
                ProcessSessionJson(outsideRunner, state, new Dictionary<string, string>()),
                new GuestDispatchConsent());
            outsideExecutable.Succeeded.Should().BeFalse();
            outsideExecutable.Code.Should().Be("host.grant-denied");

            var outsideWorking = await Call(
                bridge,
                "process-session.start",
                ProcessSessionJson(stateLauncher, outside, new Dictionary<string, string>()),
                new GuestDispatchConsent());
            outsideWorking.Succeeded.Should().BeFalse();
            outsideWorking.Code.Should().Be("host.grant-denied");

            var dangerousEnv = await Call(
                bridge,
                "process-session.start",
                ProcessSessionJson(
                    stateLauncher,
                    state,
                    new Dictionary<string, string> { ["LD_PRELOAD"] = "/tmp/evil.so" }),
                new GuestDispatchConsent());
            dangerousEnv.Succeeded.Should().BeFalse();
            dangerousEnv.Code.Should().Be("host.grant-denied");

            var mixedCaseEnv = await Call(
                bridge,
                "process-session.start",
                ProcessSessionJson(
                    stateLauncher,
                    state,
                    new Dictionary<string, string> { ["dotnet_startup_hooks"] = "/tmp/evil.dll" }),
                new GuestDispatchConsent());
            mixedCaseEnv.Succeeded.Should().BeFalse();
            mixedCaseEnv.Code.Should().Be("host.grant-denied");

            var controlChar = await Call(
                bridge,
                "process-session.start",
                ProcessSessionJson(
                    stateLauncher,
                    state,
                    new Dictionary<string, string>(),
                    arguments: ["bad\u0001arg"]),
                new GuestDispatchConsent());
            controlChar.Succeeded.Should().BeFalse();
            controlChar.Code.Should().Be("host.invalid-request");

            var extraField = await Call(
                bridge,
                "process-session.start",
                """{"executable":"/tmp/x","arguments":[],"workingDirectory":"/tmp","environment":{},"extra":true}""",
                new GuestDispatchConsent());
            extraField.Succeeded.Should().BeFalse();
            extraField.Code.Should().Be("host.invalid-request");

            var status = await Call(bridge, "process-session.status", """{"sessionId":"proc-1"}""");
            status.Succeeded.Should().BeTrue(status.Message);
            var listed = await Call(bridge, "process-session.list", "{}");
            listed.Succeeded.Should().BeTrue(listed.Message);
            var found = await Call(bridge, "process-session.find", """{"sessionId":"proc-1"}""");
            found.Succeeded.Should().BeTrue(found.Message);
            GuestHostReplyCodec.Parse(found.Value!).Value!.Value.GetProperty("id").GetString()
                .Should().Be("proc-1");

            var foreignStatus = await Call(bridge, "process-session.status", """{"sessionId":"proc-foreign"}""");
            foreignStatus.Succeeded.Should().BeFalse();
            foreignStatus.Code.Should().Be("host.grant-denied");
            var foreignStop = await Call(bridge, "process-session.stop", """{"sessionId":"proc-foreign"}""");
            foreignStop.Succeeded.Should().BeFalse();
            foreignStop.Code.Should().Be("host.grant-denied");
            var foreignFind = await Call(bridge, "process-session.find", """{"sessionId":"proc-foreign"}""");
            foreignFind.Succeeded.Should().BeTrue();
            GuestHostReplyCodec.Parse(foreignFind.Value!).Value.Should().BeNull();
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task LaunchableProcessStart_ConsumesOpaqueTokenOnceAndValidatesSpecStrictly()
    {
        var starter = new RecordingProcessStarter();
        var services = new ModuleServices();
        var bridge = CreateBridge(
            services,
            grantsJson: """{"schemaVersion":1}""",
            ownedGames: []);
        var token = bridge.RegisterProcessStarter(starter);
        var spec = JsonSerializer.Serialize(
            new ProcessSpec(
                "/bin/true",
                [],
                "/tmp",
                new Dictionary<string, string>(StringComparer.Ordinal),
                new Dictionary<string, string>(StringComparer.Ordinal),
                new Dictionary<string, SecretRef>(StringComparer.Ordinal),
                WaitForExit: true,
                new Dictionary<string, string>(StringComparer.Ordinal),
                ProcessOwnership.Platform),
            GuestModuleSession.JsonOptions);

        var started = await bridge.HandleAsync(
            new SandboxHostCallRequest("launchable.process-start", token, spec),
            CancellationToken.None);
        started.Succeeded.Should().BeTrue(started.Message);
        starter.LastSpec!.Executable.Should().Be("/bin/true");

        var replay = await bridge.HandleAsync(
            new SandboxHostCallRequest("launchable.process-start", token, spec),
            CancellationToken.None);
        replay.Succeeded.Should().BeFalse();
        replay.Code.Should().Be("host.invalid-request");

        var invalidToken = bridge.RegisterProcessStarter(starter);
        var invalid = await bridge.HandleAsync(
            new SandboxHostCallRequest(
                "launchable.process-start",
                invalidToken,
                """{"executable":"/bin/true","arguments":[],"workingArea":"/tmp","areas":{},"environment":{},"secrets":{},"waitForExit":true,"censor":{},"ownership":"Platform","extra":true}"""),
            CancellationToken.None);
        invalid.Succeeded.Should().BeFalse();
        invalid.Code.Should().Be("host.invalid-request");
    }

    private static GuestBootstrapConfig Bootstrap(
        string root,
        IReadOnlyList<string> availableServices,
        string fixtureRoot)
    {
        var state = Path.Combine(root, "state");
        var cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(state);
        Directory.CreateDirectory(cache);
        return new GuestBootstrapConfig
        {
            ModuleId = ModuleId,
            ModulePath = AppContext.BaseDirectory,
            Assembly = FixtureAssembly,
            Entry = Entry,
            StateRoot = state,
            CacheRoot = cache,
            AvailableServices = availableServices,
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
                Configuration = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["fixture.root"] = fixtureRoot,
                },
                DeclaredSettings = ["fixture.root"],
            },
            Platform = new GuestPlatformSnapshot
            {
                IsWindows = false,
                IsLinux = true,
                SpecialFolders = new Dictionary<string, string>(StringComparer.Ordinal),
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal),
                UserName = "fixture",
            },
            Paths = new GuestPathsSnapshot
            {
                Home = "/tmp",
                DataHome = "/tmp/data",
                ConfigHome = "/tmp/config",
                CacheHome = "/tmp/cache",
            },
            HostInfo = new GuestHostInfoSnapshot
            {
                Executable = "rl",
                BaseDirectory = AppContext.BaseDirectory,
                ProductData = "/tmp/data",
                ActiveRoot = null,
                DaemonSocket = "/tmp/rook.sock",
                IsDaemon = false,
            },
        };
    }

    private static GuestModuleSession CreateSession(
        ModuleManifest manifest,
        GuestBootstrapConfig bootstrap,
        ISandboxModuleDispatcher dispatcher,
        string writableRoot,
        ModuleServices? services = null,
        Func<ProcessSessionSpec, ProcessSessionSpec?>? confineProcessSession = null)
    {
        var grants = new ModuleSandboxGrants(
            [new SandboxStorageGrant("state", 1 << 20)],
            [],
            [new SandboxRootGrant("var", "runtime", "read"), new SandboxRootGrant("kernel-world", "game", "write")],
            [new SandboxOriginGrant("fixture", "fixture.example", 443, "/")],
            [],
            [],
            [],
            []);
        var resolvedRoots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["var"] = "/var",
            ["kernel-world"] = writableRoot,
        };
        var resolvedWritableRoots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["state"] = writableRoot,
        };
        var launch = new SandboxGuestModule(
            manifest.Id,
            AppContext.BaseDirectory,
            manifest.Assembly,
            manifest.Entry,
            grants,
            resolvedRoots,
            resolvedWritableRoots,
            [writableRoot]);
        services ??= new ModuleServices();
        var bridge = new GuestHostServiceBridge(
            services,
            grants,
            resolvedRoots,
            new HashSet<string>(StringComparer.Ordinal) { "eco:fixture-exports" },
            prompt: null,
            promptBridge: false,
            moduleId: manifest.Id,
            resolvedWritableRoots: resolvedWritableRoots,
            writableRoots: [writableRoot],
            confineProcessSession: confineProcessSession ?? (spec => spec));
        return new GuestModuleSession(manifest, bootstrap, launch, dispatcher, "Signed", bridge);
    }

    private static IDynamicCommandSource CreateDynamicSource(
        GuestModuleSession session,
        GuestRegistrationResult registration)
    {
        var builder = new CapturingModuleConfiguration();
        var shim = new GuestModuleShim(Manifest, session, registration);
        shim.Configure(builder);
        return builder.DynamicSources.Sources.Should().ContainSingle().Subject;
    }

    private static GuestHostServiceBridge CreateBridge(
        ModuleServices services,
        string grantsJson,
        IEnumerable<string> ownedGames,
        IReadOnlyDictionary<string, string>? resolvedRoots = null,
        IReadOnlyDictionary<string, string>? resolvedWritableRoots = null,
        IReadOnlyList<string>? writableRoots = null,
        Func<ProcessSessionSpec, ProcessSessionSpec?>? confineProcessSession = null)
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
            resolvedWritableRoots: resolvedWritableRoots,
            writableRoots: writableRoots,
            confineProcessSession: confineProcessSession);
    }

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
        IReadOnlyList<string>? arguments = null) =>
        JsonSerializer.Serialize(new
        {
            executable,
            arguments = arguments ?? [],
            workingDirectory,
            environment,
        });

    private sealed class TempRoot : IDisposable
    {
        public TempRoot()
        {
            Root = Directory.CreateTempSubdirectory("rook-guest-export-host-").FullName;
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
        public List<ApplicationLaunchRequest> Calls { get; } = [];

        public Task<ApplicationLaunchResult> LaunchAsync(
            ApplicationLaunchRequest input,
            CancellationToken ct = default)
        {
            Calls.Add(input);
            return Task.FromResult(new ApplicationLaunchResult(
                new PluginId(PluginIdValue),
                new EntityRef(input.Target.Kind ?? "eco:fixture-exports", input.Target.Subject),
                Approved: input.AllowLaunch,
                Started: input.AllowLaunch,
                Successful: input.AllowLaunch,
                ExitCode: input.AllowLaunch ? 0 : null,
                Error: null,
                Consent: "fixture",
                Caveat: null,
                Recovered: []));
        }

        public Task<ApplicationLaunchResult> LaunchAsync(
            ApplicationLaunchRequest input,
            LaunchSecretMaterial secret,
            CancellationToken ct = default) =>
            LaunchAsync(input, ct);

        public Task<ApplicationLaunchResult> LaunchAsync(
            ApplicationLaunchRequest input,
            IReadOnlyList<LaunchSecretMaterial> materials,
            CancellationToken ct = default) =>
            LaunchAsync(input, ct);
    }

    private sealed class RecordingProcessStarter : IProcessStarter
    {
        public ProcessSpec? LastSpec { get; private set; }

        public LaunchDescription? StrictAgainst { get; init; }

        public ProcessOutcome? Outcome { get; init; }

        public Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            LastSpec = spec;
            if (StrictAgainst is { } expected
                && (!string.Equals(spec.Executable, expected.Executable, StringComparison.Ordinal)
                    || !spec.Arguments.SequenceEqual(expected.Arguments, StringComparer.Ordinal)))
            {
                return Task.FromResult(new ProcessOutcome(
                    false,
                    false,
                    null,
                    null,
                    null,
                    "launch.process-not-approved",
                    TimeSpan.Zero));
            }
            if (Outcome is not null)
                return Task.FromResult(Outcome);
            return Task.FromResult(new ProcessOutcome(
                true,
                true,
                0,
                "ok",
                null,
                null,
                TimeSpan.FromMilliseconds(5),
                ProcessId: 91));
        }
    }

    private sealed class FakeProcessSessions : IProcessSessions
    {
        private readonly Dictionary<string, FakeProcessSession> _sessions = new(StringComparer.Ordinal)
        {
            ["proc-foreign"] = new FakeProcessSession("proc-foreign"),
        };

        public int Starts { get; private set; }

        public ProcessSessionSpec? LastSpec { get; private set; }

        public Task<IProcessSession> StartAsync(
            ProcessSessionSpec spec,
            CancellationToken ct = default)
        {
            Starts++;
            LastSpec = spec;
            var session = new FakeProcessSession("proc-1");
            _sessions[session.Id] = session;
            return Task.FromResult<IProcessSession>(session);
        }

        public IReadOnlyList<IProcessSession> List() => [.. _sessions.Values];

        public IProcessSession? Find(string id) =>
            _sessions.TryGetValue(id, out var session) ? session : null;
    }

    private sealed class FakeProcessSession(string id) : IProcessSession
    {
        public string Id { get; } = id;

        public int? ProcessId => 42;

        public bool HasExited { get; private set; }

        public int? ExitCode { get; private set; }

        public string? OutputPath => null;

        public Task<ProcessSessionResult> WaitAsync(CancellationToken ct = default) =>
            Task.FromResult(new ProcessSessionResult(
                true,
                true,
                ExitCode ?? 0,
                null,
                TimeSpan.FromSeconds(1)));

        public Task StopAsync(CancellationToken ct = default)
        {
            HasExited = true;
            ExitCode ??= 0;
            return Task.CompletedTask;
        }

        public Task<string> ReadOutputAsync(int maxChars = 64 * 1024, CancellationToken ct = default) =>
            Task.FromResult("output");

        public ValueTask DisposeAsync()
        {
            HasExited = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CapturingModuleConfiguration : IModuleConfiguration
    {
        public CapturingModuleConfiguration()
        {
            Services.Provide(DynamicSources);
            Services.Provide(new GameStatusRegistry());
        }

        public DynamicCommandSourceRegistry DynamicSources { get; } = new();

        public ModuleServices Services { get; } = new();

        public List<IGameStatus> Games { get; } = [];

        public void AddGame(IGameStatus game) => Games.Add(game);

        public void AddAccountProvider(IAccountProvider provider)
        {
        }

        public void AddShareGame(IShareGame game)
        {
        }

        public void AddContentSortProvider(IContentSortProvider provider)
        {
        }

        public void AddPlugin(PluginId id, IPlugin plugin)
        {
        }

        public void AddDoctorProbe(IDoctorProbe probe)
        {
        }

        public void AddDaemonHandler(
            string kind,
            Func<DaemonRequest, CancellationToken, Task<SubmitResolution>> handler)
        {
        }
    }

    /// <summary>Runs the real guest runtime in-process for each dispatch while preserving the
    /// framed host-call protocol.</summary>
    private sealed class InProcessGuestDispatcher : ISandboxModuleDispatcher
    {
        public async Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (request.Guest is null)
                return SandboxModuleDispatchResult.Refused("guest.missing", "no guest launch");
            if (request.HostCallHandler is null)
                return SandboxModuleDispatchResult.Refused("host.calls-missing", "no host calls");

            var transport = new Transport(request.HostCallHandler, ct);
            var bootstrapEnvelope = await transport.CallAsync("guest.bootstrap", null, "{}", ct);
            var bootstrapReply = GuestHostReplyCodec.Parse(bootstrapEnvelope);
            if (!bootstrapReply.Ok || bootstrapReply.Value is not { } bootstrapValue)
            {
                return SandboxModuleDispatchResult.Refused(
                    bootstrapReply.ErrorCode ?? "bootstrap.failed",
                    bootstrapReply.ErrorMessage ?? "bootstrap failed");
            }

            await using var runtime = await GuestModuleRuntime.StartAsync(
                bootstrapValue.GetRawText(),
                transport,
                ct);
            var invokeEnvelope = await transport.CallAsync("guest.invoke", null, "{}", ct);
            var invokeReply = GuestHostReplyCodec.Parse(invokeEnvelope);
            if (!invokeReply.Ok || invokeReply.Value is not { } spec)
            {
                return SandboxModuleDispatchResult.Refused(
                    invokeReply.ErrorCode ?? "invoke.failed",
                    invokeReply.ErrorMessage ?? "invoke failed");
            }

            var kind = spec.GetProperty("kind").GetString();
            switch (kind)
            {
                case "register":
                {
                    var snapshotJson = runtime.GetRegistrationSnapshotJson();
                    using var snapshotDocument = JsonDocument.Parse(snapshotJson);
                    var snapshot = snapshotDocument.RootElement.Clone();
                    var statuses = new List<JsonElement>();
                    foreach (var game in runtime.GetRegistrationSnapshot().Games)
                    {
                        var status = await runtime.InspectGameAsync(game.Id, ct);
                        statuses.Add(JsonSerializer.SerializeToElement(
                            status,
                            GuestModuleSession.JsonOptions));
                    }

                    var value = JsonSerializer.SerializeToElement(
                        new Dictionary<string, object?>
                        {
                            ["registration"] = snapshot,
                            ["statuses"] = statuses,
                        },
                        GuestModuleSession.JsonOptions);
                    return SandboxModuleDispatchResult.Completed(
                        GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, value)));
                }
                case "command":
                    return SandboxModuleDispatchResult.Completed(
                        await runtime.InvokeCommandJsonAsync(
                            spec.GetProperty("request").GetRawText(),
                            ct));
                case "plugin-export":
                    return SandboxModuleDispatchResult.Completed(
                        await runtime.InvokePluginExportJsonAsync(
                            spec.GetProperty("request").GetRawText(),
                            ct));
                default:
                    return SandboxModuleDispatchResult.Refused(
                        "request.invalid",
                        $"unknown guest invocation kind '{kind}'");
            }
        }

        private sealed class Transport(
            SandboxHostCallHandler handler,
            CancellationToken operationToken) : IGuestHostTransport
        {
            public async ValueTask<string> CallAsync(
                string operation,
                string? resourceId,
                string arguments,
                CancellationToken ct = default)
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                    operationToken,
                    ct);
                var outcome = await handler(
                    new SandboxHostCallRequest(operation, resourceId, arguments),
                    linked.Token);
                if (outcome.Succeeded)
                    return outcome.Value ?? "{\"ok\":true}";
                return GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                    false,
                    null,
                    string.IsNullOrWhiteSpace(outcome.Code)
                        ? "host.call-failed"
                        : outcome.Code,
                    outcome.Message));
            }
        }
    }
}
