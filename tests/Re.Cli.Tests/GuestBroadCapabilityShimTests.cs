using System.Collections.Immutable;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Doctor;
using Re.Application.Operations;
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

public sealed class GuestBroadCapabilityShimTests
{
    private const string FixtureAssembly = "Re.Sandbox.Guest.Fixture.dll";
    private const string BroadModuleId = "fixture-broad";

    [Fact]
    public async Task BroadGuestGame_RegisteredThroughShim_DispatchesEveryMethodOverFreshWorkers()
    {
        var root = Directory.CreateTempSubdirectory("rook-broad-shim-").FullName;
        try
        {
            var manifest = Module(
                BroadModuleId,
                "Re.Sandbox.Guest.Fixture.BroadCapabilityFixtureModule",
                [
                    new ModuleGameContribution("eco:broad", "Broad Capability Game"),
                    new ModuleGameContribution("eco:broad-plain", "Broad Plain Game"),
                ]);
            var dispatcher = new FixtureInProcessDispatcher();
            var session = CreateSession(
                manifest,
                Bootstrap(root, manifest.Id, manifest.Entry),
                dispatcher);
            var registration = await session.RegisterAsync(CancellationToken.None);
            dispatcher.DispatchCount.Should().Be(1);

            var broadSummary = registration.Snapshot.Games
                .Should().ContainSingle(game => game.Id == "eco:broad").Subject;
            broadSummary.Capabilities.Should().Equal(GuestCapabilityNames.All);
            broadSummary.ContentEdit.Should().Be(new ContentEditView(true, true, true));
            broadSummary.ConflictKinds.Should().Equal(
                new ContentConflictAlias("missing-dependency", ContentSortConflictKinds.MissingMaster),
                new ContentConflictAlias("duplicate-package-id", ContentSortConflictKinds.Duplicate),
                new ContentConflictAlias("cycle", ContentSortConflictKinds.Cycle));

            var registry = new GameStatusRegistry();
            var builder = new CapturingModuleConfiguration(registry);
            var shim = new GuestModuleShim(manifest, session, registration);
            shim.Configure(builder);
            builder.Games.Should().HaveCount(2);
            var broad = builder.Games.Should().ContainSingle(game => game.Id == "eco:broad").Subject;
            var plain = builder.Games.Should().ContainSingle(game => game.Id == "eco:broad-plain").Subject;
            AssertBroadProxy(broad);
            plain.Should().NotBeAssignableTo<IBackupGame>();
            plain.Should().NotBeAssignableTo<IContentGame>();
            plain.Should().NotBeAssignableTo<ISaveGame>();

            async Task<T> Fresh<T>(Func<Task<T>> action)
            {
                var before = dispatcher.DispatchCount;
                var result = await action();
                dispatcher.DispatchCount.Should().Be(before + 1);
                return result;
            }

            async Task FreshAction(Func<Task> action)
            {
                var before = dispatcher.DispatchCount;
                await action();
                dispatcher.DispatchCount.Should().Be(before + 1);
            }

            async Task<TException> FreshFailure<TException>(Func<Task> action)
                where TException : Exception
            {
                var before = dispatcher.DispatchCount;
                var exception = await FluentActions.Awaiting(action)
                    .Should().ThrowExactlyAsync<TException>();
                dispatcher.DispatchCount.Should().Be(before + 1);
                return exception.Which;
            }

            var backup = (IBackupGame)broad;
            (await Fresh(() => backup.DescribeBackupAsync()))
                .Should().ContainSingle(set => set.Id == "set-1");
            var restored = await Fresh(() => backup.RestoreAsync(new BackupRestoreContext(
                "eco:broad",
                [
                    new BackupRestoreSet(
                        "set-1",
                        "/data/broad",
                        null,
                        [
                            new BackupRestoreItem(
                                "/data/broad/file.dat",
                                BackupContentClass.Metadata,
                                Bundled: true,
                                Reason: null,
                                Remote: null),
                        ]),
                ],
                AllowNetwork: true)));
            restored.Restored.Should().Be(1);
            restored.Fetched.Should().Be(1);
            restored.Warnings.Should().Equal("restored-warning");

            var save = (ISaveGame)broad;
            (await Fresh(() => save.ListAsync()))
                .Should().ContainSingle(set => set.InstanceId == "default");
            (await Fresh(() => save.GetAsync("default")))!.InstanceId.Should().Be("default");
            (await Fresh(() => save.GetAsync("missing"))).Should().BeNull();

            var content = (IContentGame)broad;
            (await Fresh(() => content.ListProfilesAsync()))
                .Should().ContainSingle(profile => profile.DisplayName == "Broad Profile");
            (await Fresh(() => content.SearchAsync(new ContentQuery("default", "sodium"))))
                .Should().ContainSingle(package => package.Id == "mod:sodium");
            (await Fresh(() => content.ResolveAsync(
                    new ContentPlanRequest("default", [new ContentSelection("mod:one")]))))
                .CanApply.Should().BeTrue();

            var contentApply = (IContentApply)broad;
            (await Fresh(() => contentApply.ApplyAsync(
                    new ContentApplyRequest("default", [new ContentSelection("mod:one")], Confirmed: true),
                    progress: null)))
                .Applied.Should().BeTrue();

            var edit = (IContentEdit)broad;
            edit.Edits.Should().Be(new ContentEditView(true, true, true));
            (await Fresh(() => edit.SetEnabledAsync(
                    new ContentToggleRequest("default", ["a"], Enabled: false))))
                .DisplayName.Should().Be("disabled");
            (await Fresh(() => edit.ReorderAsync(
                    new ContentOrderRequest("default", ["z", "a"]))))
                .DisplayName.Should().Be("reordered");
            (await Fresh(() => edit.SortAsync(
                    new ContentSortRequest("default", Force: true))))
                .DisplayName.Should().Be("sorted-force");

            var conflictMap = ((IContentConflictKindSource)broad).ConflictKindMap;
            conflictMap.TryMap("cycle", out var cycleKind).Should().BeTrue();
            cycleKind.Should().Be(ContentSortConflictKinds.Cycle);
            conflictMap.TryMap("missing-dependency", out var masterKind).Should().BeTrue();
            masterKind.Should().Be(ContentSortConflictKinds.MissingMaster);

            var contentUpdate = (IContentUpdate)broad;
            (await Fresh(() => contentUpdate.CheckAsync("default"))).Available.Should().BeTrue();
            (await Fresh(() => contentUpdate.ApplyAsync(
                    new ContentUpdateApplyRequest("eco:broad", "default", Confirmed: true),
                    progress: null)))
                .Updated.Should().BeTrue();

            var deployment = (IContentDeployment)broad;
            (await Fresh(() => deployment.InspectAsync("default", deep: true)))
                .Method.Should().Be("deep");
            (await Fresh(() => deployment.PlanAsync("default", "copy")))
                .Method.Should().Be("copy");
            var beforeApply = await broad.InspectAsync();
            (await Fresh(() => deployment.ApplyAsync(
                    new ContentDeploymentRequest("default", Confirmed: true, ExpectedPlanHash: "plan-hash-1"),
                    progress: null)))
                .Applied.Should().BeTrue();
            var afterApply = await Fresh(() => broad.InspectAsync());
            afterApply.Should().NotBeSameAs(beforeApply);
            (await broad.InspectAsync()).Should().BeSameAs(afterApply);
            (await Fresh(() => deployment.RecoverAsync("default")))
                .Outcome.Should().Be(ContentDeploymentRecoveryOutcomes.None);
            (await Fresh(() => deployment.PurgeAsync(
                    new ContentDeploymentPurgeRequest("default", Confirmed: true),
                    progress: null)))
                .OperationId.Should().Be("op-purge");

            (await Fresh(() => ((IContentDeploymentIngest)broad).IngestAsync(
                    new ContentDeploymentIngestRequest("default", Confirmed: true))))
                .Adopted.Should().Be(0);

            var installer = (IContentInstaller)broad;
            (await Fresh(() => installer.PlanAsync(
                    "default",
                    "/tmp/archive.zip",
                    [new ContentArchiveMapping("", "mods", "root")],
                    new ContentInstallChoices(new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["choice"] = "alpha",
                    }))))
                .Warnings.Should().Equal("mappings:1", "choice:alpha");
            (await Fresh(() => installer.ApplyAsync(
                    new ContentArchiveInstallRequest(
                        "eco:broad",
                        "default",
                        "/tmp/archive.zip",
                        [],
                        new ContentInstallChoices(),
                        Confirmed: true,
                        ExpectedPlanHash: "install-plan-1"),
                    progress: null)))
                .Installed.Should().Be(1);

            var pack = (IContentPackLifecycle)broad;
            (await Fresh(() => pack.ListGenerationsAsync("default")))
                .Should().ContainSingle(generation => generation.PackId == "pack-1");
            (await Fresh(() => pack.CheckAsync("default", "pack-1"))).Available.Should().BeTrue();
            (await Fresh(() => pack.PinAsync(
                    new ContentPackPinRequest("eco:broad", "default", "pack-1", Pinned: true, Confirmed: true))))
                .Summary.Should().Be("pinned");
            (await Fresh(() => pack.ApplyAsync(
                    new ContentPackApplyRequest("eco:broad", "default", "pack-1", Confirmed: true),
                    progress: null)))
                .Summary.Should().Be("pack-applied");
            (await Fresh(() => pack.RollbackAsync(
                    new ContentPackRollbackRequest("eco:broad", "default", "pack-1", Confirmed: true),
                    progress: null)))
                .Summary.Should().Be("pack-rollback");

            (await Fresh(() => ((IGameTargetSwitch)broad).SelectTargetAsync("profile-2")))
                .Id.Should().Be("profile-2");
            var targets = (IGameTargetLifecycle)broad;
            (await Fresh(() => targets.CreateTargetAsync(
                    new GameTargetCreateRequest("New Profile", Options: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["mode"] = "fast",
                    }))))
                .Detail.Should().Be("mode=fast");
            await FreshAction(() => targets.DeleteTargetAsync("old-target"));
            var refreshed = await Fresh(() => broad.InspectAsync());
            refreshed.Id.Should().Be(broad.Id);
            (await broad.InspectAsync()).Should().BeSameAs(refreshed);

            (await Fresh(() => ((IGameVersions)broad).ListAsync("default")))
                .Should().HaveCount(2);

            var update = (IGameUpdate)broad;
            (await Fresh(() => update.CheckAsync("default"))).Available.Should().BeTrue();
            (await Fresh(() => update.ApplyAsync(
                    new GameUpdateRequest("eco:broad", "default", Confirmed: true))))
                .Updated.Should().BeTrue();

            var verify = (IGameVerify)broad;
            (await Fresh(() => verify.VerifyAsync("default"))).Complete.Should().BeTrue();
            (await Fresh(() => verify.RepairAsync(
                    new GameRepairRequest("eco:broad", "default", Confirmed: true))))
                .Repaired.Should().Be(1);

            (await Fresh(() => ((IDiagnostics)broad).ListSourcesAsync("default")))
                .Should().ContainSingle(source => source.Id == "log");
            (await Fresh(() => ((IDiagnostics)broad).DiagnoseAsync(
                    new DiagnosticRequest("default", "log", 50))))
                .Findings.Should().ContainSingle(finding => finding.Code == "broad.test");
            (await Fresh(() => ((ICaptureSource)broad).ListRootsAsync(
                    new CaptureSourceRequest("default"))))
                .Should().ContainSingle(rootEntry => rootEntry.Id == "screenshots");
            ((IExternalStoreGame)broad).ExternalStores.Should().Equal("steam", "hoyoplay");

            var saveFailure = await FreshFailure<SaveException>(
                () => ((ISaveGame)broad).GetAsync("save-fail"));
            saveFailure.Code.Should().Be(SaveErrorCodes.NoSaveSet);
            saveFailure.Message.Should().Contain("save set is missing");

            var contentFailure = await FreshFailure<ContentCapabilityException>(
                () => ((IContentGame)broad).ResolveAsync(new ContentPlanRequest("content-fail", [])));
            contentFailure.Code.Should().Be(ContentErrorCodes.NoInstance);
            contentFailure.Message.Should().Contain("content instance is missing");

            var applyFailure = await FreshFailure<ContentCapabilityException>(
                () => ((IContentApply)broad).ApplyAsync(
                    new ContentApplyRequest("content-apply-fail", []),
                    progress: null));
            applyFailure.Code.Should().Be(ContentErrorCodes.ConsentRequired);
            applyFailure.Message.Should().Contain("content apply needs consent");

            var deploymentFailure = await FreshFailure<ContentCapabilityException>(
                () => ((IContentDeployment)broad).InspectAsync("deploy-fail", deep: true));
            deploymentFailure.Code.Should().Be(ContentDeploymentErrorCodes.JournalInvalid);
            deploymentFailure.Message.Should().Contain("deployment journal is invalid");

            var ingestFailure = await FreshFailure<ContentCapabilityException>(
                () => ((IContentDeploymentIngest)broad).IngestAsync(
                    new ContentDeploymentIngestRequest("ingest-fail")));
            ingestFailure.Code.Should().Be(ContentDeploymentErrorCodes.ConsentRequired);
            ingestFailure.Message.Should().Contain("deployment ingest needs consent");

            var installFailure = await FreshFailure<ContentCapabilityException>(
                () => ((IContentInstaller)broad).PlanAsync(
                    "default",
                    "install-fail",
                    [],
                    new ContentInstallChoices()));
            installFailure.Code.Should().Be(ContentInstallErrorCodes.SourceMissing);
            installFailure.Message.Should().Contain("installer archive is missing");

            var updateFailure = await FreshFailure<ContentUpdateException>(
                () => ((IContentUpdate)broad).CheckAsync("content-update-fail"));
            updateFailure.Code.Should().Be(ContentUpdateErrorCodes.CheckFailed);
            updateFailure.Message.Should().Contain("content update check failed");

            var packFailure = await FreshFailure<ContentPackException>(
                () => ((IContentPackLifecycle)broad).CheckAsync("default", "pack-fail"));
            packFailure.Code.Should().Be(ContentPackErrorCodes.NoPack);
            packFailure.Message.Should().Contain("pack is missing");

            var switchFailure = await FreshFailure<GameTargetException>(
                () => ((IGameTargetSwitch)broad).SelectTargetAsync("target-fail"));
            switchFailure.Code.Should().Be(GameTargetErrorCodes.SelectFailed);
            switchFailure.Message.Should().Contain("target cannot switch");

            var deleteFailure = await FreshFailure<GameTargetException>(
                () => ((IGameTargetLifecycle)broad).DeleteTargetAsync("target-fail"));
            deleteFailure.Code.Should().Be(GameTargetErrorCodes.DeleteFailed);
            deleteFailure.Message.Should().Contain("target cannot be deleted");

            var gameUpdateFailure = await FreshFailure<GameUpdateException>(
                () => ((IGameUpdate)broad).CheckAsync("update-fail"));
            gameUpdateFailure.Code.Should().Be(GameUpdateErrorCodes.GameRunning);
            gameUpdateFailure.Message.Should().Contain("game is running");

            var unknownFailure = await FreshFailure<GuestModuleFailure>(
                () => ((IGameVersions)broad).ListAsync("throw"));
            unknownFailure.Code.Should().Be("game.capability-failed");
            unknownFailure.Message.Should().Contain("broad versions boom");

            var tooLargeFailure = await FreshFailure<GuestModuleFailure>(
                () => ((IContentPackLifecycle)broad).ListGenerationsAsync("large"));
            tooLargeFailure.Code.Should().Be("result.too-large");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task BroadProviderModule_ValidatesMetadataAndPreservesProviderIndexForEveryCapability()
    {
        var root = Directory.CreateTempSubdirectory("rook-broad-provider-").FullName;
        try
        {
            var manifest = Module(
                "fixture-broad-provider",
                "Re.Sandbox.Guest.Fixture.BroadProviderFixtureModule");
            var dispatcher = new FixtureInProcessDispatcher();
            var session = CreateSession(
                manifest,
                Bootstrap(root, manifest.Id, manifest.Entry),
                dispatcher);
            var registration = await session.RegisterAsync(CancellationToken.None);
            dispatcher.DispatchCount.Should().Be(1);
            registration.Snapshot.Games.Should().BeEmpty();
            registration.Snapshot.StatusProviders.Should().ContainSingle(provider => provider.Index == 0);

            var registry = new GameStatusRegistry();
            var builder = new CapturingModuleConfiguration(registry);
            var shim = new GuestModuleShim(manifest, session, registration);
            shim.Configure(builder);

            var beforeProviderRead = dispatcher.DispatchCount;
            var games = await registry.ListAsync();
            dispatcher.DispatchCount.Should().Be(beforeProviderRead + 1);
            var broad = games.Should().ContainSingle(game => game.Id == "eco:broad").Subject;
            var plain = games.Should().ContainSingle(game => game.Id == "eco:broad-plain").Subject;
            AssertBroadProxy(broad);
            plain.Should().NotBeAssignableTo<IBackupGame>();
            plain.Should().NotBeAssignableTo<IContentGame>();
            plain.Should().NotBeAssignableTo<ISaveGame>();
            plain.Should().NotBeAssignableTo<IGameUpdate>();

            async Task ProviderCall(Func<Task> action)
            {
                var before = dispatcher.DispatchCount;
                await action();
                dispatcher.DispatchCount.Should().Be(before + 1);
                dispatcher.Invocations.Should().NotBeEmpty();
                var request = dispatcher.Invocations[^1];
                request.GetProperty("capability").GetString().Should().NotBeNullOrWhiteSpace();
                request.GetProperty("providerIndex").GetInt32().Should().Be(0);
            }

            await ProviderCall(async () =>
            {
                var check = await ((IGameUpdate)broad).CheckAsync("default");
                check.Available.Should().BeTrue();
            });
            await ProviderCall(() => ((IGameVerify)broad).VerifyAsync("default"));
            await ProviderCall(() => ((IDiagnostics)broad).ListSourcesAsync("default"));
            await ProviderCall(() => ((ICaptureSource)broad).ListRootsAsync(
                new CaptureSourceRequest("default")));
            await ProviderCall(() => ((IBackupGame)broad).DescribeBackupAsync());
            await ProviderCall(() => ((ISaveGame)broad).ListAsync());
            await ProviderCall(async () =>
            {
                var missing = await ((ISaveGame)broad).GetAsync("missing");
                missing.Should().BeNull();
            });
            await ProviderCall(() => ((IContentGame)broad).ListProfilesAsync());
            await ProviderCall(() => ((IContentApply)broad).ApplyAsync(
                new ContentApplyRequest("default", []),
                progress: null));
            await ProviderCall(() => ((IContentEdit)broad).SortAsync(
                new ContentSortRequest("default")));
            await ProviderCall(() => ((IContentUpdate)broad).CheckAsync("default"));
            await ProviderCall(() => ((IContentDeployment)broad).InspectAsync("default", deep: true));
            await ProviderCall(() => ((IContentDeploymentIngest)broad).IngestAsync(
                new ContentDeploymentIngestRequest("default")));
            await ProviderCall(() => ((IContentInstaller)broad).PlanAsync(
                "default",
                "/tmp/archive.zip",
                [],
                new ContentInstallChoices()));
            await ProviderCall(() => ((IContentPackLifecycle)broad).ListGenerationsAsync("default"));
            await ProviderCall(() => ((IGameTargetSwitch)broad).SelectTargetAsync("profile-1"));
            await ProviderCall(() => ((IGameTargetLifecycle)broad).DeleteTargetAsync("old-target"));
            await ProviderCall(() => ((IGameVersions)broad).ListAsync("default"));

            dispatcher.Invocations.Should().HaveCount(18);
            dispatcher.Invocations
                .Select(request => request.GetProperty("capability").GetString())
                .Should()
                .Contain([
                    GuestCapabilityNames.Update,
                    GuestCapabilityNames.Verify,
                    GuestCapabilityNames.Diagnostics,
                    GuestCapabilityNames.Capture,
                    GuestCapabilityNames.Backup,
                    GuestCapabilityNames.Save,
                    GuestCapabilityNames.Content,
                    GuestCapabilityNames.ContentApply,
                    GuestCapabilityNames.ContentEdit,
                    GuestCapabilityNames.ContentUpdate,
                    GuestCapabilityNames.ContentDeployment,
                    GuestCapabilityNames.ContentDeploymentIngest,
                    GuestCapabilityNames.ContentInstaller,
                    GuestCapabilityNames.ContentPack,
                    GuestCapabilityNames.TargetSwitch,
                    GuestCapabilityNames.TargetLifecycle,
                    GuestCapabilityNames.GameVersions,
                ]);
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static void AssertBroadProxy(IGameStatus game)
    {
        game.Should().BeAssignableTo<IGameUpdate>();
        game.Should().BeAssignableTo<IGameVerify>();
        game.Should().BeAssignableTo<IDiagnostics>();
        game.Should().BeAssignableTo<ICaptureSource>();
        game.Should().BeAssignableTo<IExternalStoreGame>();
        game.Should().BeAssignableTo<IBackupGame>();
        game.Should().BeAssignableTo<ISaveGame>();
        game.Should().BeAssignableTo<IContentGame>();
        game.Should().BeAssignableTo<IContentApply>();
        game.Should().BeAssignableTo<IContentEdit>();
        game.Should().BeAssignableTo<IContentConflictKindSource>();
        game.Should().BeAssignableTo<IContentUpdate>();
        game.Should().BeAssignableTo<IContentDeployment>();
        game.Should().BeAssignableTo<IContentDeploymentIngest>();
        game.Should().BeAssignableTo<IContentInstaller>();
        game.Should().BeAssignableTo<IContentPackLifecycle>();
        game.Should().BeAssignableTo<IGameTargetSwitch>();
        game.Should().BeAssignableTo<IGameTargetLifecycle>();
        game.Should().BeAssignableTo<IGameVersions>();

        ((IContentEdit)game).Edits.Should().Be(new ContentEditView(true, true, true));
        var map = ((IContentConflictKindSource)game).ConflictKindMap;
        map.TryMap("cycle", out var cycle).Should().BeTrue();
        cycle.Should().Be(ContentSortConflictKinds.Cycle);
        map.TryMap("missing-dependency", out var master).Should().BeTrue();
        master.Should().Be(ContentSortConflictKinds.MissingMaster);
        map.TryMap("duplicate-package-id", out var duplicate).Should().BeTrue();
        duplicate.Should().Be(ContentSortConflictKinds.Duplicate);
        ((IExternalStoreGame)game).ExternalStores.Should().Equal("steam", "hoyoplay");
        ((IGameUpdate)game).RequiresCurrentVersion.Should().BeTrue();
    }

    private static ModuleManifest Module(
        string id,
        string entry,
        IReadOnlyList<ModuleGameContribution>? games = null) => new()
    {
        Id = id,
        Assembly = FixtureAssembly,
        Entry = entry,
        Version = "1.0.0",
        SchemaVersion = ModuleManifest.CurrentSchemaVersion,
        Contributes = games is null ? null : new ModuleContributions(games),
    };

    private static GuestBootstrapConfig Bootstrap(string root, string moduleId, string entry)
    {
        var state = Path.Combine(root, "state");
        var cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(state);
        Directory.CreateDirectory(cache);
        return new GuestBootstrapConfig
        {
            ModuleId = moduleId,
            ModulePath = AppContext.BaseDirectory,
            Assembly = FixtureAssembly,
            Entry = entry,
            StateRoot = state,
            CacheRoot = cache,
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
    }

    private static GuestModuleSession CreateSession(
        ModuleManifest manifest,
        GuestBootstrapConfig bootstrap,
        ISandboxModuleDispatcher dispatcher)
    {
        var grants = new ModuleSandboxGrants(
            [],
            [],
            [new SandboxRootGrant("var", "runtime", "read")],
            [],
            [],
            [],
            [],
            []);
        var resolvedRoots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["var"] = "/var",
        };
        var launch = new SandboxGuestModule(
            manifest.Id,
            AppContext.BaseDirectory,
            manifest.Assembly,
            manifest.Entry,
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
        return new GuestModuleSession(manifest, bootstrap, launch, dispatcher, "Signed", bridge);
    }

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

    private sealed class CapturingModuleConfiguration : IModuleConfiguration
    {
        public CapturingModuleConfiguration(IGameStatusRegistry registry)
        {
            Services.Provide(new DynamicCommandSourceRegistry());
            Services.Provide(registry);
        }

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

    /// <summary>Simulates a fresh module worker process in-process by wiring the real
    /// <see cref="GuestModuleRuntime"/> to the host-call protocol for each dispatch.</summary>
    private sealed class FixtureInProcessDispatcher : ISandboxModuleDispatcher
    {
        private readonly List<JsonElement> _invocations = [];

        public IReadOnlyList<JsonElement> Invocations => _invocations;

        public int DispatchCount { get; private set; }

        public async Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            DispatchCount++;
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
                case "status":
                {
                    var gameId = spec.GetProperty("request").GetProperty("gameId").GetString()!;
                    var status = await runtime.InspectGameAsync(gameId, ct);
                    var value = JsonSerializer.SerializeToElement(status, GuestModuleSession.JsonOptions);
                    return SandboxModuleDispatchResult.Completed(
                        GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, value)));
                }
                case "game-capability":
                {
                    var requestJson = spec.GetProperty("request").GetRawText();
                    _invocations.Add(spec.GetProperty("request").Clone());
                    var result = await runtime.InvokeGameCapabilityJsonAsync(requestJson, ct);
                    return SandboxModuleDispatchResult.Completed(result);
                }
                case "status-provider-list":
                {
                    var requestJson = spec.GetProperty("request").GetRawText();
                    var result = await runtime.InvokeStatusProviderListJsonAsync(requestJson, ct);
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
