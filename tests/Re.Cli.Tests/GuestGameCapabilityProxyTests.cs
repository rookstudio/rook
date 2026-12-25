using System.Collections.Immutable;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Application.Captures;
using Re.Application.Diagnostics;
using Re.Application.Doctor;
using Re.Application.GameUpdates;
using Re.Application.Operations;
using Re.Cli.App;
using Re.Contracts.Commands;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform;
using Re.Platform.Local;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Product.Sharing;
using Re.Sandbox.Guest;

namespace Re.Cli.Tests;

public sealed class GuestGameCapabilityProxyTests
{
    private static readonly ModuleManifest Manifest = new()
    {
        Id = "capability-module",
        Assembly = "Capability.dll",
        Entry = "Capability.Entry",
        Version = "1.0.0",
        SchemaVersion = ModuleManifest.CurrentSchemaVersion,
    };

    [Fact]
    public async Task StatusOnlyGuestGame_ExposesOnlyGameStatus()
    {
        var dispatcher = new ScriptedGuestDispatcher(_ =>
            throw new InvalidOperationException("A status-only game must not dispatch."));
        var session = CreateSession(dispatcher);
        var games = RegisterProxies(
            session,
            new GuestGameSummary("eco:plain", "Plain Game"));

        var game = games.Should().ContainSingle().Subject;
        game.Id.Should().Be("eco:plain");
        game.DisplayName.Should().Be("Plain Game");
        game.Should().NotBeAssignableTo<IGameUpdate>();
        game.Should().NotBeAssignableTo<IGameVerify>();
        game.Should().NotBeAssignableTo<IDiagnostics>();
        game.Should().NotBeAssignableTo<ICaptureSource>();
        game.Should().NotBeAssignableTo<IExternalStoreGame>();

        var registry = new GameStatusRegistry();
        registry.Register(game);
        var listed = await registry.ListAsync();
        listed.Should().ContainSingle(entry => entry.Id == "eco:plain");
        listed.OfType<IGameUpdate>().Should().BeEmpty();
        listed.OfType<IGameVerify>().Should().BeEmpty();
        listed.OfType<IDiagnostics>().Should().BeEmpty();
        listed.OfType<ICaptureSource>().Should().BeEmpty();
        listed.OfType<IExternalStoreGame>().Should().BeEmpty();

        var status = await game.InspectAsync();
        status.Id.Should().Be("eco:plain");
        dispatcher.DispatchCount.Should().Be(0);
    }

    [Fact]
    public void RegisteredGameShapes_MapToExactProxyTypesWithoutExtraCapabilities()
    {
        var dispatcher = new ScriptedGuestDispatcher(_ =>
            throw new InvalidOperationException("Shape registration must not dispatch."));
        var session = CreateSession(dispatcher);
        static GuestGameSummary Summary(string id, params string[] capabilities)
        {
            var set = capabilities.ToHashSet(StringComparer.Ordinal);
            return new GuestGameSummary(id, id + " Game")
            {
                Capabilities = capabilities,
                ExternalStores = set.Contains(GuestCapabilityNames.ExternalStore) ? ["steam"] : [],
                ContentEdit = set.Contains(GuestCapabilityNames.ContentEdit)
                    ? new ContentEditView(Enabled: true, Order: true, Sort: false)
                    : null,
                ConflictKinds = set.Contains(GuestCapabilityNames.ContentConflict)
                    ? [new ContentConflictAlias("cycle", ContentSortConflictKinds.Cycle)]
                    : null,
            };
        }

        var drg = Summary(
            "eco:drg-shape",
            GuestCapabilityNames.Backup,
            GuestCapabilityNames.Content,
            GuestCapabilityNames.ContentApply,
            GuestCapabilityNames.ContentConflict,
            GuestCapabilityNames.ContentDeployment,
            GuestCapabilityNames.ContentDeploymentIngest,
            GuestCapabilityNames.ContentEdit,
            GuestCapabilityNames.ContentUpdate,
            GuestCapabilityNames.ExternalStore,
            GuestCapabilityNames.TargetLifecycle,
            GuestCapabilityNames.TargetSwitch);
        var minecraft = Summary(
            "eco:minecraft-shape",
            GuestCapabilityNames.Backup,
            GuestCapabilityNames.Content,
            GuestCapabilityNames.ContentApply,
            GuestCapabilityNames.ContentConflict,
            GuestCapabilityNames.ContentDeployment,
            GuestCapabilityNames.ContentDeploymentIngest,
            GuestCapabilityNames.ContentEdit,
            GuestCapabilityNames.ContentInstaller,
            GuestCapabilityNames.ContentPack,
            GuestCapabilityNames.ContentUpdate,
            GuestCapabilityNames.Capture,
            GuestCapabilityNames.Diagnostics,
            GuestCapabilityNames.Save,
            GuestCapabilityNames.TargetLifecycle,
            GuestCapabilityNames.TargetSwitch,
            GuestCapabilityNames.GameVersions);

        var games = RegisterProxies(session, drg, minecraft);
        var drgGame = games.Should().ContainSingle(game => game.Id == drg.Id).Subject;
        var minecraftGame = games.Should().ContainSingle(game => game.Id == minecraft.Id).Subject;

        drgGame.Should().BeOfType<GuestGameStatusProxyEBGAIKWPQXY>();
        drgGame.Should().NotBeAssignableTo<IGameUpdate>();
        drgGame.Should().NotBeAssignableTo<IGameVerify>();
        drgGame.Should().NotBeAssignableTo<IDiagnostics>();
        drgGame.Should().NotBeAssignableTo<ICaptureSource>();
        drgGame.Should().NotBeAssignableTo<ISaveGame>();
        drgGame.Should().NotBeAssignableTo<IContentInstaller>();
        drgGame.Should().NotBeAssignableTo<IContentPackLifecycle>();
        drgGame.Should().NotBeAssignableTo<IGameVersions>();

        minecraftGame.Should().BeOfType<GuestGameStatusProxyDCBSGAIKWPQNLXYZ>();
        minecraftGame.Should().NotBeAssignableTo<IGameUpdate>();
        minecraftGame.Should().NotBeAssignableTo<IGameVerify>();
        minecraftGame.Should().NotBeAssignableTo<IExternalStoreGame>();

        dispatcher.DispatchCount.Should().Be(0);
    }

    [Fact]
    public async Task HoyoCapableGuestGame_ExposesAllFiveCapabilitiesAndMetadata()
    {
        var dispatcher = new ScriptedGuestDispatcher(_ =>
            throw new InvalidOperationException("Metadata reads must not dispatch."));
        var session = CreateSession(dispatcher);
        var summary = new GuestGameSummary("eco:hoyo", "HoYo Game")
        {
            Capabilities =
            [
                GuestCapabilityNames.Update,
                GuestCapabilityNames.Verify,
                GuestCapabilityNames.Diagnostics,
                GuestCapabilityNames.Capture,
                GuestCapabilityNames.ExternalStore,
            ],
            RequiresCurrentVersion = true,
            ExternalStores = ["steam", "hoyoplay"],
        };
        var game = RegisterProxies(session, summary).Should().ContainSingle().Subject;

        game.Should().BeAssignableTo<IGameStatus>();
        game.Should().BeAssignableTo<IGameUpdate>();
        game.Should().BeAssignableTo<IGameVerify>();
        game.Should().BeAssignableTo<IDiagnostics>();
        game.Should().BeAssignableTo<ICaptureSource>();
        game.Should().BeAssignableTo<IExternalStoreGame>();
        game.Id.Should().Be("eco:hoyo");
        game.DisplayName.Should().Be("HoYo Game");

        var update = (IGameUpdate)game;
        var verify = (IGameVerify)game;
        var diagnostics = (IDiagnostics)game;
        var capture = (ICaptureSource)game;
        var externalStore = (IExternalStoreGame)game;
        update.GameId.Should().Be("eco:hoyo");
        verify.GameId.Should().Be("eco:hoyo");
        diagnostics.GameId.Should().Be("eco:hoyo");
        capture.GameId.Should().Be("eco:hoyo");
        update.RequiresCurrentVersion.Should().BeTrue();
        externalStore.ExternalStores.Should().Equal("steam", "hoyoplay");

        var registry = new GameStatusRegistry();
        registry.Register(game);
        var listed = await registry.ListAsync();
        listed.OfType<IGameUpdate>().Should().ContainSingle(entry => entry.GameId == "eco:hoyo");
        listed.OfType<IGameVerify>().Should().ContainSingle(entry => entry.GameId == "eco:hoyo");
        listed.OfType<IDiagnostics>().Should().ContainSingle(entry => entry.GameId == "eco:hoyo");
        listed.OfType<ICaptureSource>().Should().ContainSingle(entry => entry.GameId == "eco:hoyo");
        listed.OfType<IExternalStoreGame>().Should().ContainSingle();

        var status = await game.InspectAsync();
        status.Id.Should().Be("eco:hoyo");
        dispatcher.DispatchCount.Should().Be(0);
    }

    [Fact]
    public async Task PartialCapabilities_ExposeExactImplementedSubset()
    {
        var dispatcher = new ScriptedGuestDispatcher(_ =>
            throw new InvalidOperationException("Metadata reads must not dispatch."));
        var session = CreateSession(dispatcher);
        var summary = new GuestGameSummary("eco:partial", "Partial Game")
        {
            Capabilities =
            [
                GuestCapabilityNames.Update,
                GuestCapabilityNames.Diagnostics,
                GuestCapabilityNames.ExternalStore,
            ],
        };
        var game = RegisterProxies(session, summary).Should().ContainSingle().Subject;

        game.Should().BeAssignableTo<IGameUpdate>();
        game.Should().BeAssignableTo<IDiagnostics>();
        game.Should().BeAssignableTo<IExternalStoreGame>();
        game.Should().NotBeAssignableTo<IGameVerify>();
        game.Should().NotBeAssignableTo<ICaptureSource>();
        game.Should().BeOfType<GuestGameStatusProxyUDE>();

        var registry = new GameStatusRegistry();
        registry.Register(game);
        var listed = await registry.ListAsync();
        listed.OfType<IGameUpdate>().Should().ContainSingle();
        listed.OfType<IDiagnostics>().Should().ContainSingle();
        listed.OfType<IExternalStoreGame>().Should().ContainSingle();
        listed.OfType<IGameVerify>().Should().BeEmpty();
        listed.OfType<ICaptureSource>().Should().BeEmpty();
        dispatcher.DispatchCount.Should().Be(0);
    }

    [Fact]
    public async Task CapabilityMethods_ForwardArgumentsAndReturnResults()
    {
        var dispatcher = new ScriptedGuestDispatcher(request =>
        {
            var capability = request.GetProperty("capability").GetString();
            var method = request.GetProperty("method").GetString();
            return (capability, method) switch
            {
                (GuestCapabilityNames.Update, "check") => Success(new GameUpdateCheck(
                    "eco:hoyo", "default", "1.0", "2.0", true, true, "Update available")
                {
                    Source = "official",
                    Changes = ["one"],
                }),
                (GuestCapabilityNames.Update, "apply") => Success(new GameUpdateResult(
                    "eco:hoyo", "default", true, "1.0", "2.0", "Updated")
                {
                    Steps = ["write"],
                }),
                (GuestCapabilityNames.Verify, "verify") => Success(new GameVerifyResult(
                    "eco:hoyo", "default", true, 2, 0, 0, "Verified")),
                (GuestCapabilityNames.Verify, "repair") => Success(new GameVerifyResult(
                    "eco:hoyo", "default", true, 2, 0, 1, "Repaired")),
                (GuestCapabilityNames.Diagnostics, "listSources") => Success(
                    new DiagnosticSource[]
                    {
                        new("log", DiagnosticSourceKinds.GameLog, "/tmp/capability.log")
                        {
                            Root = "/tmp",
                        },
                    }),
                (GuestCapabilityNames.Diagnostics, "diagnose") => Success(new DiagnosticReport(
                    "eco:hoyo",
                    "default",
                    "2026-01-01T00:00:00Z",
                    [],
                    ["fixture-warning"])),
                (GuestCapabilityNames.Capture, "listRoots") => Success(
                    new CaptureRoot[]
                    {
                        new("screenshots", "default", "/tmp/captures", [".png"], "Screenshots"),
                    }),
                _ => Failure("game.capability-method", "unexpected capability method"),
            };
        });
        var session = CreateSession(dispatcher);
        var summary = new GuestGameSummary("eco:hoyo", "HoYo Game")
        {
            Capabilities =
            [
                GuestCapabilityNames.Update,
                GuestCapabilityNames.Verify,
                GuestCapabilityNames.Diagnostics,
                GuestCapabilityNames.Capture,
                GuestCapabilityNames.ExternalStore,
            ],
            RequiresCurrentVersion = true,
            ExternalStores = ["steam", "hoyoplay"],
        };
        var game = RegisterProxies(session, summary).Should().ContainSingle().Subject;
        var update = (IGameUpdate)game;
        var verify = (IGameVerify)game;
        var diagnostics = (IDiagnostics)game;
        var capture = (ICaptureSource)game;

        var check = await update.CheckAsync("default");
        check.GameId.Should().Be("eco:hoyo");
        check.Available.Should().BeTrue();
        check.Mandatory.Should().BeTrue();
        check.Source.Should().Be("official");

        var progress = new RecordingProgress();
        var applied = await update.ApplyAsync(
            new GameUpdateRequest("eco:hoyo", "default", Confirmed: true, AllowDownload: true)
            {
                Version = "2.0",
            },
            progress);
        applied.Updated.Should().BeTrue();
        applied.ToVersion.Should().Be("2.0");
        applied.Steps.Should().Equal("write");
        progress.Reports.Should().BeEmpty();

        var verified = await verify.VerifyAsync("default");
        verified.Complete.Should().BeTrue();
        var repaired = await verify.RepairAsync(
            new GameRepairRequest("eco:hoyo", "default", Confirmed: true, AllowDownload: true));
        repaired.Repaired.Should().Be(1);

        var sources = await diagnostics.ListSourcesAsync("default");
        sources.Should().ContainSingle(source => source.Id == "log" && source.Root == "/tmp");
        var report = await diagnostics.DiagnoseAsync(
            new DiagnosticRequest("default", "log", 50));
        report.Warnings.Should().Equal("fixture-warning");

        var roots = await capture.ListRootsAsync(new CaptureSourceRequest("default"));
        roots.Should().ContainSingle(root => root.Id == "screenshots");

        dispatcher.DispatchCount.Should().Be(7);
        dispatcher.Operations.Should().OnlyContain(
            operation => operation == SandboxGuestOperations.Status);
        dispatcher.Invocations[0].GetProperty("gameId").GetString().Should().Be("eco:hoyo");
        dispatcher.Invocations[0].GetProperty("capability").GetString().Should().Be("update");
        dispatcher.Invocations[0].GetProperty("method").GetString().Should().Be("check");
        dispatcher.Invocations[0].GetProperty("arguments")[0].GetString().Should().Be("default");

        var applyArguments = dispatcher.Invocations[1].GetProperty("arguments")[0];
        applyArguments.GetProperty("instanceId").GetString().Should().Be("default");
        applyArguments.GetProperty("confirmed").GetBoolean().Should().BeTrue();
        applyArguments.GetProperty("allowDownload").GetBoolean().Should().BeTrue();
        applyArguments.GetProperty("version").GetString().Should().Be("2.0");

        var diagnoseArguments = dispatcher.Invocations[5].GetProperty("arguments")[0];
        diagnoseArguments.GetProperty("instanceId").GetString().Should().Be("default");
        diagnoseArguments.GetProperty("sourceId").GetString().Should().Be("log");
        diagnoseArguments.GetProperty("tailLines").GetInt32().Should().Be(50);

        var captureArguments = dispatcher.Invocations[6].GetProperty("arguments")[0];
        captureArguments.GetProperty("instanceId").GetString().Should().Be("default");
        _ = game;
    }

    [Fact]
    public async Task CapabilityFailures_MapTypedCodesAndUnknownErrors()
    {
        var dispatcher = new ScriptedGuestDispatcher(request =>
        {
            var capability = request.GetProperty("capability").GetString();
            var method = request.GetProperty("method").GetString();
            return (capability, method) switch
            {
                (GuestCapabilityNames.Update, "check") =>
                    Failure(GameUpdateErrorCodes.GameRunning, "The game is running."),
                (GuestCapabilityNames.Update, "apply") =>
                    Failure("game.capability-failed", "worker crashed"),
                (GuestCapabilityNames.Verify, "verify") =>
                    Failure(GameUpdateErrorCodes.VerifyFailed, "Verification failed."),
                (GuestCapabilityNames.Diagnostics, "listSources") =>
                    Failure(DiagnosticErrorCodes.NoInstance, "No such instance."),
                (GuestCapabilityNames.Capture, "listRoots") =>
                    Failure(CaptureErrorCodes.NoSource, "No capture source."),
                _ => Failure("game-update.apply-failed", "Mismatched capability error."),
            };
        });
        var session = CreateSession(dispatcher);
        var summary = new GuestGameSummary("eco:hoyo", "HoYo Game")
        {
            Capabilities =
            [
                GuestCapabilityNames.Update,
                GuestCapabilityNames.Verify,
                GuestCapabilityNames.Diagnostics,
                GuestCapabilityNames.Capture,
                GuestCapabilityNames.ExternalStore,
            ],
        };
        var game = RegisterProxies(session, summary).Should().ContainSingle().Subject;
        var update = (IGameUpdate)game;
        var verify = (IGameVerify)game;
        var diagnostics = (IDiagnostics)game;
        var capture = (ICaptureSource)game;

        var updateFailure = await FluentActions.Awaiting(() => update.CheckAsync("default"))
            .Should().ThrowAsync<GameUpdateException>();
        updateFailure.Which.Code.Should().Be(GameUpdateErrorCodes.GameRunning);
        updateFailure.Which.Message.Should().Be("The game is running.");

        var verifyFailure = await FluentActions.Awaiting(() => verify.VerifyAsync("default"))
            .Should().ThrowAsync<GameUpdateException>();
        verifyFailure.Which.Code.Should().Be(GameUpdateErrorCodes.VerifyFailed);
        verifyFailure.Which.Message.Should().Be("Verification failed.");

        var diagnosticFailure = await FluentActions.Awaiting(
                () => diagnostics.ListSourcesAsync("default"))
            .Should().ThrowAsync<DiagnosticException>();
        diagnosticFailure.Which.Code.Should().Be(DiagnosticErrorCodes.NoInstance);
        diagnosticFailure.Which.Message.Should().Be("No such instance.");

        var captureFailure = await FluentActions.Awaiting(
                () => capture.ListRootsAsync(new CaptureSourceRequest("default")))
            .Should().ThrowAsync<CaptureException>();
        captureFailure.Which.Code.Should().Be(CaptureErrorCodes.NoSource);
        captureFailure.Which.Message.Should().Be("No capture source.");

        var unknownFailure = await FluentActions.Awaiting(
                () => update.ApplyAsync(new GameUpdateRequest("eco:hoyo", "default", Confirmed: true)))
            .Should().ThrowAsync<GuestModuleFailure>();
        unknownFailure.Which.Code.Should().Be("game.capability-failed");
        unknownFailure.Which.Message.Should().Be("worker crashed");

        var mismatched = await FluentActions.Awaiting(
                () => diagnostics.DiagnoseAsync(new DiagnosticRequest("default")))
            .Should().ThrowAsync<GuestModuleFailure>();
        mismatched.Which.Code.Should().Be("game-update.apply-failed");
        mismatched.Which.Message.Should().Be("Mismatched capability error.");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await FluentActions.Awaiting(() => update.CheckAsync("default", cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task HoyoGuestGameThroughLoader_IsVisibleInRegistryAndRunsFreshWorkers()
    {
        var root = Directory.CreateTempSubdirectory("rook-guest-capabilities-").FullName;
        try
        {
            var moduleRoot = Path.Combine(root, "modules");
            var moduleDirectory = Path.Combine(moduleRoot, "fixture-capabilities");
            Directory.CreateDirectory(moduleDirectory);
            var fixtureAssembly = Path.Combine(
                AppContext.BaseDirectory,
                "Re.Sandbox.Guest.Fixture.dll");
            File.Exists(fixtureAssembly).Should().BeTrue(
                "the guest fixture module reference must copy its assembly to the test output");
            File.Copy(
                fixtureAssembly,
                Path.Combine(moduleDirectory, "Re.Sandbox.Guest.Fixture.dll"));
            File.WriteAllText(Path.Combine(moduleDirectory, "module.json"), """
                {
                  "schemaVersion": 5,
                  "kind": "game",
                  "contributes": {
                    "games": [
                      { "id": "eco:capability", "name": "Capability Game" },
                      { "id": "eco:capability-plain", "name": "Capability Plain Game" }
                    ]
                  },
                  "distribution": "registry",
                  "version": "1.0.0",
                  "id": "fixture-capabilities",
                  "assembly": "Re.Sandbox.Guest.Fixture.dll",
                  "entry": "Re.Sandbox.Guest.Fixture.CapabilityFixtureModule",
                  "minHostApi": 5,
                  "settings": ["RL_VAR"],
                  "packageFormat": 2
                }
                """);
            File.WriteAllText(Path.Combine(moduleDirectory, "sandbox.grants.json"), """
                {
                  "schemaVersion": 1,
                  "state": [{ "name": "data", "maxBytes": 1048576 }],
                  "cache": [{ "name": "scratch", "maxBytes": 1048576 }],
                  "roots": [{ "name": "var", "role": "runtime", "access": "read" }]
                }
                """);

            var data = Path.Combine(root, "data");
            var config = Path.Combine(root, "config");
            var cache = Path.Combine(root, "cache");
            var runtimeDirectory = Path.Combine(root, "runtime");
            Directory.CreateDirectory(data);
            Directory.CreateDirectory(config);
            Directory.CreateDirectory(cache);
            Directory.CreateDirectory(runtimeDirectory);
            var paths = new ProductPaths(data, config, cache, runtimeDirectory);
            var services = new ModuleServices();
            services.Provide(new DynamicCommandSourceRegistry());
            services.Provide(new ModuleOptions(
                true,
                null,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["RL_VAR"] = "/var",
                }));
            services.Provide<IPlatformEnvironment>(new FakePlatformEnvironment());
            services.Provide<IPlatformPaths>(new FakePlatformPaths(root));
            services.Provide<IHostInfo>(new FakeHostInfo(paths, root));

            var dispatcher = new InProcessGuestDispatcher();
            var guestHost = new GuestModuleHost(
                dispatcher,
                services,
                paths,
                grantConsent: new AllowAllGrantConsent());
            using var loaded = LauncherModuleLoader.Load(
                moduleRoot,
                services,
                authority: null,
                trustPolicy: ModuleTrustPolicy.Permissive,
                snapshotCacheRoot: null,
                guestHost: guestHost);

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle();
            loaded.Modules[0].Module.Should().BeOfType<GuestModuleShim>();
            dispatcher.DispatchCount.Should().Be(1);

            var registry = new GameStatusRegistry();
            foreach (var game in loaded.Games)
                registry.Register(game);
            var listed = await registry.ListAsync();

            var capable = listed.Should().ContainSingle(game => game.Id == "eco:capability").Subject;
            capable.Should().BeAssignableTo<IGameUpdate>();
            capable.Should().BeAssignableTo<IGameVerify>();
            capable.Should().BeAssignableTo<IDiagnostics>();
            capable.Should().BeAssignableTo<ICaptureSource>();
            capable.Should().BeAssignableTo<IExternalStoreGame>();
            listed.OfType<IGameUpdate>().Should().ContainSingle(update => update.GameId == "eco:capability");
            listed.OfType<IGameVerify>().Should().ContainSingle(verify => verify.GameId == "eco:capability");
            listed.OfType<IDiagnostics>().Should().ContainSingle(diagnostics => diagnostics.GameId == "eco:capability");
            listed.OfType<ICaptureSource>().Should().ContainSingle(capture => capture.GameId == "eco:capability");
            listed.OfType<IExternalStoreGame>().Should().ContainSingle();

            var plain = listed.Should().ContainSingle(game => game.Id == "eco:capability-plain").Subject;
            plain.Should().NotBeAssignableTo<IGameUpdate>();
            plain.Should().NotBeAssignableTo<IGameVerify>();
            plain.Should().NotBeAssignableTo<IDiagnostics>();
            plain.Should().NotBeAssignableTo<ICaptureSource>();
            plain.Should().NotBeAssignableTo<IExternalStoreGame>();

            var update = (IGameUpdate)capable;
            var verify = (IGameVerify)capable;
            var diagnostics = (IDiagnostics)capable;
            var capture = (ICaptureSource)capable;
            var externalStore = (IExternalStoreGame)capable;
            update.RequiresCurrentVersion.Should().BeTrue();
            externalStore.ExternalStores.Should().Equal("steam", "hoyoplay");

            var status = await capable.InspectAsync();
            status.Id.Should().Be("eco:capability");
            status.Summary.Should().Be("capability-ready");
            status.Capabilities.RequiresCurrentVersion.Should().BeTrue();
            dispatcher.DispatchCount.Should().Be(1);

            var updateWorkflow = new GameUpdateWorkflow(registry);
            var check = await updateWorkflow.CheckAsync("eco:capability", "default");
            check.Mandatory.Should().BeTrue();
            check.AvailableVersion.Should().Be("2.0");
            dispatcher.DispatchCount.Should().Be(2);

            var diagnosticsWorkflow = new DiagnosticsWorkflow(registry);
            var report = await diagnosticsWorkflow.DiagnoseAsync(
                "eco:capability",
                new DiagnosticRequest("default", "log", 50));
            report.Findings.Should().Contain(finding => finding.Code == "capability.test");
            dispatcher.DispatchCount.Should().Be(4);

            var captureWorkflow = new CaptureWorkflow(registry);
            var captures = await captureWorkflow.ListAsync("eco:capability", "default");
            captures.Captures.Should().BeEmpty();
            dispatcher.DispatchCount.Should().Be(5);

            var verified = await updateWorkflow.VerifyAsync("eco:capability", "default");
            verified.Complete.Should().BeTrue();
            dispatcher.DispatchCount.Should().Be(6);

            var backupPlanner = new BackupPlanBuilder(paths, registry);
            var backupPlan = await backupPlanner.BuildAsync(recipe: false, CancellationToken.None);
            backupPlan.Omissions.Should().Contain(omission =>
                omission.GameId == "eco:capability"
                && omission.Reason.Contains("steam", StringComparison.Ordinal)
                && omission.Reason.Contains("hoyoplay", StringComparison.Ordinal));
            dispatcher.DispatchCount.Should().Be(6);

            var targets = new GameTargetRegistry(registry);
            var target = (await targets.ListAsync("eco:capability")).Should().ContainSingle().Subject;
            target.Capabilities.Should().Contain(GameTargetCapabilities.Capture);
            target.Capabilities.Should().Contain(GameTargetCapabilities.Diagnostics);
            dispatcher.DispatchCount.Should().Be(6);

            var verifyResult = await verify.VerifyAsync("default");
            verifyResult.Complete.Should().BeTrue();
            var sources = await diagnostics.ListSourcesAsync("default");
            sources.Should().ContainSingle(source => source.Id == "log");
            var roots = await capture.ListRootsAsync(new CaptureSourceRequest("default"));
            roots.Should().ContainSingle(rootEntry => rootEntry.Id == "screenshots");
            dispatcher.DispatchCount.Should().Be(9);
            dispatcher.Operations.Should().Equal(
                SandboxGuestOperations.Register,
                SandboxGuestOperations.Status,
                SandboxGuestOperations.Status,
                SandboxGuestOperations.Status,
                SandboxGuestOperations.Status,
                SandboxGuestOperations.Status,
                SandboxGuestOperations.Status,
                SandboxGuestOperations.Status,
                SandboxGuestOperations.Status);
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static GuestModuleSession CreateSession(ISandboxModuleDispatcher dispatcher)
    {
        var bootstrap = new GuestBootstrapConfig
        {
            ModuleId = Manifest.Id,
            ModulePath = AppContext.BaseDirectory,
            Assembly = Manifest.Assembly,
            Entry = Manifest.Entry,
            StateRoot = Path.Combine(Path.GetTempPath(), "rook-capability-state"),
            CacheRoot = Path.Combine(Path.GetTempPath(), "rook-capability-cache"),
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
                Configuration = new Dictionary<string, string>(StringComparer.Ordinal),
                DeclaredSettings = [],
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
        var grants = new ModuleSandboxGrants(
            [],
            [],
            [new SandboxRootGrant("tmp", "runtime", "read")],
            [],
            [],
            [],
            [],
            []);
        var resolvedRoots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["tmp"] = "/tmp",
        };
        var launch = new SandboxGuestModule(
            Manifest.Id,
            AppContext.BaseDirectory,
            Manifest.Assembly,
            Manifest.Entry,
            grants,
            resolvedRoots,
            new Dictionary<string, string>(StringComparer.Ordinal),
            ImmutableArray<string>.Empty);
        var services = new ModuleServices();
        var bridge = new GuestHostServiceBridge(
            services,
            grants,
            resolvedRoots,
            new HashSet<string>(StringComparer.Ordinal),
            prompt: null,
            promptBridge: false);
        return new GuestModuleSession(Manifest, bootstrap, launch, dispatcher, "Signed", bridge);
    }

    private static IReadOnlyList<IGameStatus> RegisterProxies(
        GuestModuleSession session,
        params GuestGameSummary[] games)
    {
        var snapshot = new GuestRegistrationSnapshot(
            Manifest.Id,
            [],
            games,
            [],
            [],
            []);
        var statuses = new Dictionary<string, GameStatus>(StringComparer.Ordinal);
        foreach (var game in games)
        {
            statuses[game.Id] = new GameStatus(
                game.Id,
                game.DisplayName,
                true,
                $"{game.Id} ready",
                []);
        }

        var shim = new GuestModuleShim(
            Manifest,
            session,
            new GuestRegistrationResult(snapshot, statuses));
        var builder = new CapturingModuleConfiguration();
        shim.Configure(builder);
        return builder.Games;
    }

    private static string Success(object result) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(
            true,
            JsonSerializer.SerializeToElement(
                result,
                result.GetType(),
                GuestModuleSession.JsonOptions)));

    private static string Failure(string code, string message) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(false, null, code, message));

    private static void TryDelete(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class RecordingProgress : IProgress<GameUpdateProgress>
    {
        public List<GameUpdateProgress> Reports { get; } = [];

        public void Report(GameUpdateProgress value) => Reports.Add(value);
    }

    private sealed class AllowAllGrantConsent : IGuestGrantConsent
    {
        public void EnsureApproved(
            ModuleManifest manifest,
            string snapshotDirectory,
            ModuleSandboxGrants grants,
            IReadOnlyDictionary<string, string> resolvedRoots,
            IReadOnlyDictionary<string, string> resolvedWritableRoots)
        {
        }
    }

    private sealed class CapturingModuleConfiguration : IModuleConfiguration
    {
        public CapturingModuleConfiguration() =>
            Services.Provide(new DynamicCommandSourceRegistry());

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

    private sealed class ScriptedGuestDispatcher(Func<JsonElement, string> responder)
        : ISandboxModuleDispatcher
    {
        public List<JsonElement> Invocations { get; } = [];

        public List<string> Operations { get; } = [];

        public int DispatchCount => Operations.Count;

        public async Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            ct.ThrowIfCancellationRequested();
            Operations.Add(request.Operation);
            if (request.HostCallHandler is null)
            {
                return SandboxModuleDispatchResult.Refused(
                    "fake.calls-missing",
                    "No host call handler was supplied.");
            }

            var outcome = await request.HostCallHandler(
                    new SandboxHostCallRequest("guest.invoke", null, "{}"),
                    ct)
                .ConfigureAwait(false);
            if (!outcome.Succeeded || outcome.Value is null)
            {
                return SandboxModuleDispatchResult.Refused(
                    outcome.Code ?? "fake.failed",
                    outcome.Message ?? "The scripted guest failed.");
            }

            GuestHostCallReply envelope;
            try
            {
                envelope = GuestHostReplyCodec.Parse(outcome.Value);
            }
            catch (GuestHostProtocolException exception)
            {
                return SandboxModuleDispatchResult.Refused(
                    "fake.invalid",
                    exception.Message);
            }

            if (!envelope.Ok
                || envelope.Value is not { } spec
                || !spec.TryGetProperty("kind", out var kind)
                || kind.GetString() != "game-capability"
                || !spec.TryGetProperty("request", out var invocation)
                || invocation.ValueKind != JsonValueKind.Object)
            {
                return SandboxModuleDispatchResult.Refused(
                    "fake.invalid",
                    "Expected a game-capability invocation.");
            }

            var requestElement = invocation.Clone();
            Invocations.Add(requestElement);
            return SandboxModuleDispatchResult.Completed(responder(requestElement));
        }
    }

    private sealed class FakePlatformEnvironment : IPlatformEnvironment
    {
        public string? GetEnvironmentVariable(string name) => null;

        public string GetFolderPath(Environment.SpecialFolder folder) =>
            folder == Environment.SpecialFolder.UserProfile ? "/home/fixture" : string.Empty;

        public string ExpandEnvironmentVariables(string value) => value;

        public string UserName => "fixture";

        public bool IsWindows => false;

        public bool IsLinux => true;
    }

    private sealed class FakePlatformPaths(string root) : IPlatformPaths
    {
        public string Home { get; } = Path.Combine(root, "home");

        public string DataHome { get; } = Path.Combine(root, "xdg-data");

        public string ConfigHome { get; } = Path.Combine(root, "xdg-config");

        public string CacheHome { get; } = Path.Combine(root, "xdg-cache");
    }

    private sealed class FakeHostInfo(ProductPaths paths, string root) : IHostInfo
    {
        public string Executable => "rl";

        public string BaseDirectory => AppContext.BaseDirectory;

        public string ProductData => paths.Data;

        public string? ActiveRoot => null;

        public string DaemonSocket => Path.Combine(root, "run", "rook.sock");

        public bool IsDaemon => false;
    }

    /// <summary>Simulates a fresh module worker process in-process by wiring the real
    /// <see cref="GuestModuleRuntime"/> to the host-call protocol for each dispatch.</summary>
    private sealed class InProcessGuestDispatcher : ISandboxModuleDispatcher
    {
        private readonly List<string> _operations = [];

        public IReadOnlyList<string> Operations => _operations;

        public int DispatchCount { get; private set; }

        public async Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            DispatchCount++;
            _operations.Add(request.Operation);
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
                    var reply = GuestHostReplyCodec.Serialize(
                        new GuestHostCallReply(true, value));
                    return SandboxModuleDispatchResult.Completed(reply);
                }
                case "game-capability":
                {
                    var requestJson = spec.GetProperty("request").GetRawText();
                    var result = await runtime.InvokeGameCapabilityJsonAsync(requestJson, ct);
                    return SandboxModuleDispatchResult.Completed(result);
                }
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
