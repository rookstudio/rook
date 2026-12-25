using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Api;
using Re.Application.Launching;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Product;
using Re.Product.Api;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Application.Tests.Api;

public sealed class OverviewAndGamesApiTests
{
    [Fact]
    public async Task Overview_returns_typed_cards_with_state_stamp_and_no_argv_fields()
    {
        var game = new ApiFakeGame(ApiFixtures.Status() with
        {
            Image = new(ImageRole.Generic, "/art/cover.png"),
            Branding = new() { Logo = new(ImageRole.Emblem, "/art/title.png"), Lettering = "block" },
        });
        var runtime = ApiFixtures.Runtime([game]);
        var snapshot = await runtime.Api.GetOverviewAsync();

        snapshot.CatalogGeneration.Should().Be("gen-1");
        snapshot.StateRevision.Should().Be(0);
        snapshot.DaemonEpoch.Should().Be(runtime.State.Snapshot().DaemonEpoch);
        snapshot.Games.Should().ContainSingle();
        var card = snapshot.Games[0];
        card.GameId.Should().Be("eco:test");
        card.Ready.Should().BeTrue();
        card.NextAction!.Kind.Should().Be("game.launch");
        card.CatalogGeneration.Should().Be("gen-1");
        card.StateRevision.Should().Be(snapshot.StateRevision);
        card.DaemonEpoch.Should().Be(snapshot.DaemonEpoch);
        card.Steps.Should().ContainSingle().Which.Done.Should().BeTrue();
        card.Instances.Should().ContainSingle(instance => instance.Id == "main");
        card.Stats.Should().BeNull();
        var json = JsonSerializer.Serialize(card, ApplicationApiJsonContext.Default.GameCard);
        var received = JsonSerializer.Deserialize(json, ApplicationApiJsonContext.Default.GameCard)!;
        received.Image!.Source.Should().Be("/art/cover.png");
        received.Branding!.Logo!.Source.Should().Be("/art/title.png");
        received.Branding.Lettering.Should().Be("block");
        json.Should().NotContain("nextCommand").And.NotContain("\"steps\":[{\"label\":\"Setup\",\"done\":true,\"command\"");
        json.Should().NotContain("presentation").And.NotContain("fields");
    }

    [Fact]
    public async Task Overview_isolates_a_broken_game_as_a_diagnostic()
    {
        var broken = new ApiFakeGame(ApiFixtures.Status("eco:broken", "Broken"))
        {
            InspectFailure = ApiFixtures.Status("eco:broken", "Broken") with
            {
                Summary = "probe exploded",
            },
        };
        var runtime = ApiFixtures.Runtime([broken]);

        var snapshot = await runtime.Api.GetOverviewAsync();

        snapshot.Games.Should().ContainSingle(game => !game.Ready);
        snapshot.Games[0].UnavailableReason!.Code.Should().Be("game.inspection-failed");
        snapshot.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == "game.inspection-failed");
    }

    [Fact]
    public async Task GetGame_returns_one_card_and_refuses_unknown_ids_with_a_typed_code()
    {
        var runtime = ApiFixtures.Runtime([new ApiFakeGame(ApiFixtures.Status())]);

        var card = await runtime.Api.GetGameAsync("eco:test");
        card.GameId.Should().Be("eco:test");
        card.CatalogGeneration.Should().Be("gen-1");
        card.StateRevision.Should().Be(runtime.State.Snapshot().Revision);

        var action = () => runtime.Api.GetGameAsync("eco:missing");
        (await action.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.GameNotFound);
    }

    [Fact]
    public async Task GetOverView_includes_accounts_and_isolates_account_failure()
    {
        var store = new InMemoryStore();
        var accounts = new AccountRepository(store);
        var service = new AccountService(
            accounts, new AccountProviderRegistry(), () => new InMemorySecretVault());
        await accounts.SaveAsync(new Account
        {
            Id = "offline:player",
            Provider = AccountProviders.Offline,
            Username = "Player",
        });
        await accounts.SelectAsync("offline:player");
        var runtime = ApiFixtures.Runtime(
            [new ApiFakeGame(ApiFixtures.Status())],
            configure: deps =>
            {
                deps.Accounts = accounts;
                deps.AccountService = service;
                deps.AccountBroker = service;
            });

        var snapshot = await runtime.Api.GetOverviewAsync();

        snapshot.Accounts.Should().ContainSingle();
        snapshot.SelectedAccountId.Should().Be("offline:player");
        snapshot.Accounts![0].Username.Should().Be("Player");
        snapshot.Accounts[0].Health!.State.Should().Be(AccountHealthStates.Offline);
    }

    [Fact]
    public async Task GetDoctorReport_returns_the_typed_report_and_requires_the_capability()
    {
        var runtime = ApiFixtures.Runtime(
            [new ApiFakeGame(ApiFixtures.Status())],
            configure: deps => deps.Doctor = new ApiFakeDoctor());
        var report = await runtime.Api.GetDoctorReportAsync();
        report.Diagnostics.Should().ContainSingle();

        var missing = ApiFixtures.Runtime([new ApiFakeGame(ApiFixtures.Status())]);
        var action = () => missing.Api.GetDoctorReportAsync();
        (await action.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
    }

    [Fact]
    public async Task QueryTargets_pages_with_bound_cursors_and_validates_filters()
    {
        var runtime = ApiFixtures.Runtime([new ApiFakeGame(ApiFixtures.Status())]);

        var first = await runtime.Api.QueryTargetsAsync(
            new TargetsQuery(GameId: "eco:test", Page: new PageRequest(1)));
        first.Items.Should().ContainSingle();
        first.Generation.Should().Be("gen-1");
        first.NextCursor.Should().NotBeNull();

        var second = await runtime.Api.QueryTargetsAsync(
            new TargetsQuery(GameId: "eco:test", Page: new PageRequest(1, first.NextCursor)));
        second.Items.Should().ContainSingle();
        second.NextCursor.Should().BeNull();
        second.Items[0].Id.Should().NotBe(first.Items[0].Id);

        var filtered = await runtime.Api.QueryTargetsAsync(
            new TargetsQuery(GameId: "eco:test", Capability: GameTargetCapabilities.Launch));
        filtered.Items.Should().ContainSingle(target => target.Id == "main");

        runtime.NotifyCatalogChanged("gen-2", "digest-2", "pinned", "4", ["eco:test"]);
        var stale = () => runtime.Api.QueryTargetsAsync(
            new TargetsQuery(GameId: "eco:test", Page: new PageRequest(1, first.NextCursor)));
        (await stale.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.StaleCursor);

        var invalid = () => runtime.Api.QueryTargetsAsync(
            new TargetsQuery(GameId: "eco:test", Page: new PageRequest(1, "not-a-cursor")));
        (await invalid.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.InvalidCursor);
    }

    [Fact]
    public async Task Target_switch_is_plan_first_and_replans_under_lock()
    {
        var game = new ApiFakeGame(ApiFixtures.Status());
        var runtime = ApiFixtures.Runtime([game]);

        var plan = await runtime.Api.PlanTargetSwitchAsync("eco:test", "alt");
        plan.CanApply.Should().BeTrue();
        plan.RequiredGrants.Should().Equal(EffectKind.Write);
        plan.PlanId.Should().NotBeNullOrWhiteSpace();
        plan.PlanHash.Should().NotBeNullOrWhiteSpace();

        var missing = () => runtime.Api.SelectTargetAsync(
            new TargetSelectCommand("eco:test", "alt", new ConsentGrant()));
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var mismatch = () => runtime.Api.SelectTargetAsync(
            new TargetSelectCommand(
                "eco:test", "alt", new ConsentGrant(plan.PlanId, "wrong", [EffectKind.Write])));
        (await mismatch.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        var handle = await runtime.Api.SelectTargetAsync(
            new TargetSelectCommand(
                "eco:test", "alt", new ConsentGrant(plan.PlanId, plan.PlanHash, [EffectKind.Write])));
        handle.AlreadyRunning.Should().BeFalse();
        var outcome = await handle.WaitAsync();
        outcome.IsSuccess.Should().BeTrue();
        outcome.Value!.Id.Should().Be("alt");
        outcome.Value.Active.Should().BeTrue();
        game.LifecycleCalls.Should().Contain("select:alt");
        var target = await runtime.Api.GetTargetAsync("eco:test", "alt");
        target.Active.Should().BeTrue();
        runtime.State.Snapshot().Revision.Should().Be(1);
    }

    [Fact]
    public async Task Target_switch_refuses_a_plan_that_cannot_apply()
    {
        var status = ApiFixtures.Status() with
        {
            Targets =
            [
                new GameTarget(
                    "eco:test", "Test Game", "fixed", "Fixed", GameTargetKind.Global,
                    GameTargetIsolation.GlobalMutation, null, 0, Active: true)
                {
                    Rules = new GameTargetRules(CanSelect: false),
                },
            ],
        };
        var runtime = ApiFixtures.Runtime([new ApiFakeGame(status)]);
        var plan = await runtime.Api.PlanTargetSwitchAsync("eco:test", "fixed");
        plan.CanApply.Should().BeFalse();
        plan.Diagnostics.Should().Contain(diagnostic => diagnostic.Code == GameTargetErrorCodes.NoSwitch);

        var action = () => runtime.Api.SelectTargetAsync(
            new TargetSelectCommand(
                "eco:test", "fixed", new ConsentGrant(plan.PlanId, plan.PlanHash, [EffectKind.Write])));
        (await action.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
    }

    [Fact]
    public async Task Create_and_delete_target_require_the_matching_single_step_grant()
    {
        var game = new ApiFakeGame(ApiFixtures.Status());
        var runtime = ApiFixtures.Runtime([game]);

        var missing = () => runtime.Api.CreateTargetAsync(
            new GameTargetCreateCommand("eco:test", "New"));
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var planGrant = () => runtime.Api.CreateTargetAsync(
            new GameTargetCreateCommand(
                "eco:test", "New", Consent: new ConsentGrant("p", "h", [EffectKind.Write])));
        (await planGrant.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        var created = await runtime.Api.CreateTargetAsync(new GameTargetCreateCommand(
            "eco:test", "New", Consent: new ConsentGrant(Granted: [EffectKind.Write])));
        (await created.WaitAsync()).Value!.Name.Should().Be("New");

        var deleteWrongGrant = () => runtime.Api.DeleteTargetAsync(new GameTargetDeleteCommand(
            "eco:test", "new", new ConsentGrant(Granted: [EffectKind.Write])));
        (await deleteWrongGrant.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var deleted = await runtime.Api.DeleteTargetAsync(new GameTargetDeleteCommand(
            "eco:test", "new", new ConsentGrant(Granted: [EffectKind.Delete])));
        (await deleted.WaitAsync()).IsSuccess.Should().BeTrue();
        game.LifecycleCalls.Should().Contain("delete:new");
    }

    [Fact]
    public async Task Checkpoints_list_create_and_restore_with_paging_and_consent()
    {
        var checkpoints = new ApiFakeCheckpoints();
        var runtime = ApiFixtures.Runtime(
            [new ApiFakeGame(ApiFixtures.Status())],
            configure: deps => deps.Checkpoints = checkpoints);

        var first = await runtime.Api.CreateCheckpointAsync(new CheckpointCreateCommand(
            "eco:test", "main", "before mods",
            new ConsentGrant(Granted: [EffectKind.Write])));
        var created = await first.WaitAsync();
        created.Value!.TargetId.Should().Be("main");

        var page = await runtime.Api.QueryCheckpointsAsync(new CheckpointQuery(GameId: "eco:test"));
        page.Items.Should().ContainSingle();

        var missing = () => runtime.Api.RestoreCheckpointAsync(
            new CheckpointRestoreCommand(created.Value.Id, new ConsentGrant()));
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var restore = await runtime.Api.RestoreCheckpointAsync(new CheckpointRestoreCommand(
            created.Value.Id, new ConsentGrant(Granted: [EffectKind.Write])));
        (await restore.WaitAsync()).Value!.CheckpointId.Should().Be(created.Value.Id);
        checkpoints.Restores.Should().Be(1);
    }

    [Fact]
    public async Task Launch_preview_and_apply_are_plan_first_and_record_state()
    {
        var fixture = await LaunchFixture.CreateAsync();
        var status = ApiFixtures.Status();
        var game = new ApiFakeGame(status with
        {
            Targets =
            [
                status.Targets[0] with
                {
                    Id = "display-id",
                    Facts = new Dictionary<string, string>
                    {
                        ["launch.kind"] = LaunchFixture.Kind,
                        ["launch.subject"] = "main",
                    },
                },
                status.Targets[1],
            ],
        });
        var registry = new GameStatusRegistry();
        registry.Add(game);
        var runtime = ApplicationRuntime.Create(new ApplicationApiDependencies
        {
            Games = registry,
            Targets = new GameTargetRegistry(registry),
            Launch = fixture.Workflow,
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
        });

        var unbound = await runtime.Api.PreviewLaunchAsync(new LaunchCommand("eco:test", "alt"));
        unbound.CanApply.Should().BeFalse("another build must not inherit a loaded runner");
        unbound.Diagnostics.Should().Contain(d => d.Code == "launch.no-provider");

        var command = new LaunchCommand("eco:test", "display-id");
        var plan = await runtime.Api.PreviewLaunchAsync(command);
        plan.CanApply.Should().BeTrue();
        plan.SubjectKind.Should().Be(LaunchFixture.Kind);
        plan.SubjectId.Should().Be("main");
        plan.Effects.Should().Contain(effect => effect.Kind == EffectKind.Process);
        plan.RequiredGrants.Should().Contain(EffectKind.Process);
        plan.Consent.Should().NotBeNullOrWhiteSpace();

        var missing = () => runtime.Api.LaunchAsync(command, new ConsentGrant());
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var mismatch = () => runtime.Api.LaunchAsync(
            command, new ConsentGrant(plan.PlanId, "stale", plan.RequiredGrants));
        (await mismatch.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        var handle = await runtime.Api.LaunchAsync(
            command, new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants));
        var outcome = await handle.WaitAsync();
        outcome.IsSuccess.Should().BeTrue();
        outcome.Value!.Started.Should().BeTrue();
        outcome.Value.Successful.Should().BeTrue();
        fixture.Runner.Starts.Should().Be(1);

        var events = ApiFixtures.CollectSync(
            runtime.Api.WatchOperationAsync(handle.OperationId, 0));
        events.Should().Contain(evt => evt is OperationFinishedEvent);
        events.Select(evt => evt.Sequence).Should().BeInAscendingOrder();
        runtime.State.Snapshot().Revision.Should().Be(1);
    }

    [Fact]
    public async Task Launch_preview_surfaces_two_process_effects_when_a_hook_reuses_the_game_executable()
    {
        var fixture = await LaunchFixture.CreateAsync();
        fixture.Runner.PostExitSameExecutable = true;
        var game = new ApiFakeGame(ApiFixtures.Status());
        var registry = new GameStatusRegistry();
        registry.Add(game);
        var runtime = ApplicationRuntime.Create(new ApplicationApiDependencies
        {
            Games = registry,
            Targets = new GameTargetRegistry(registry),
            Launch = fixture.Workflow,
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
        });

        var plan = await runtime.Api.PreviewLaunchAsync(
            new LaunchCommand("eco:test", "main", SubjectKind: LaunchFixture.Kind));

        plan.CanApply.Should().BeTrue();
        var processes = plan.Effects
            .Where(effect => effect.Kind == EffectKind.Process)
            .ToArray();
        processes.Should().HaveCount(2);
        processes.Select(effect => effect.Scope).Distinct().Should().ContainSingle();
        plan.RequiredGrants.Should().Equal(EffectKind.Process);
    }

    [Fact]
    public async Task Target_cursor_is_invalidated_by_a_domain_mutation_at_the_same_generation()
    {
        var game = new ApiFakeGame(ApiFixtures.Status());
        var runtime = ApiFixtures.Runtime([game]);
        var first = await runtime.Api.QueryTargetsAsync(
            new TargetsQuery(GameId: "eco:test", Page: new PageRequest(1)));
        first.NextCursor.Should().NotBeNull();
        first.StateRevision.Should().Be(0);

        var plan = await runtime.Api.PlanTargetSwitchAsync("eco:test", "alt");
        var selected = await runtime.Api.SelectTargetAsync(new TargetSelectCommand(
            "eco:test", "alt", new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants)));
        (await selected.WaitAsync()).IsSuccess.Should().BeTrue();
        runtime.State.Snapshot().CatalogGeneration.Should().Be("gen-1");
        runtime.State.Snapshot().Revision.Should().Be(1);

        var stale = () => runtime.Api.QueryTargetsAsync(
            new TargetsQuery(GameId: "eco:test", Page: new PageRequest(1, first.NextCursor)));
        var error = (await stale.Should().ThrowAsync<ApiException>()).Which.Error;
        error.Code.Should().Be(ApiErrorCodes.StaleCursor);
        error.Details!["stateRevision"].Should().Be("1");
    }

    [Fact]
    public async Task Different_target_requests_get_distinct_operation_ids()
    {
        var game = new ApiFakeGame(ApiFixtures.Status());
        var runtime = ApiFixtures.Runtime([game]);
        var write = new ConsentGrant(Granted: [EffectKind.Write]);
        var profile = await runtime.Api.CreateTargetAsync(new GameTargetCreateCommand(
            "eco:test", "New", GameTargetKind.Profile, Consent: write));
        (await profile.WaitAsync()).IsSuccess.Should().BeTrue();
        var instance = await runtime.Api.CreateTargetAsync(new GameTargetCreateCommand(
            "eco:test", "New", GameTargetKind.Instance, Consent: write));
        (await instance.WaitAsync()).IsSuccess.Should().BeTrue();
        profile.OperationId.Should().NotBe(instance.OperationId);
    }

    [Fact]
    public async Task Overview_redacts_nested_instance_identity_evidence_and_stats_fields()
    {
        var instances = new List<LauncherInstanceView>
        {
            new("main", "Main", "eco:test", "1.0", Selected: true, Installed: true,
                PendingInstall: false, AccountId: null)
            {
                Facts = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["apiKey"] = "nested-secret-key",
                    ["note"] = "token: nested-secret-note",
                },
                Metadata = new LauncherInstanceMetadata(
                    "password=\"nested env secret\"",
                    0,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["refresh_token"] = "env-secret",
                        ["other"] = "token: other-env-secret",
                    }),
            },
        };
        var status = ApiFixtures.Status() with
        {
            Instances = instances,
            Branding = new()
            {
                Logo = new(ImageRole.Emblem, "token: logo-secret"),
                Backdrop = new(ImageRole.Generic, "/art/bg.png") { Caption = "token: caption-secret" },
                Lettering = "token: lettering-secret",
            },
            SelectedIdentity = new LauncherIdentityView(
                "account", "acc-1", "password=\"identity secret\""),
            InstallEvidence = new LauncherGameInstallEvidence(
                "store token: evidence-secret",
                "build password=\"build secret\"",
                ApiFixtures.Start),
        };
        var stats = new ApiFakePlayStats
        {
            Games =
            [
                new GameStats(
                    "eco:test",
                    "Test Game",
                    10,
                    1,
                    ApiFixtures.Start,
                    ApiFixtures.Start,
                    10,
                    10,
                    [
                        new PlayInstanceStats(
                            "main", "instance token: stats-secret", 10, 1, ApiFixtures.Start),
                    ]),
            ],
        };
        var game = new ApiFakeGame(status);
        var runtime = ApiFixtures.Runtime(
            [game], configure: deps => deps.Stats = stats);

        var snapshot = await runtime.Api.GetOverviewAsync();

        snapshot.Games[0].Instances[0].Facts["apiKey"].Should().Be("***");
        var json = JsonSerializer.Serialize(
            snapshot, ApplicationApiJsonContext.Default.OverviewSnapshot);
        json.Should().NotContain("nested-secret-key")
            .And.NotContain("logo-secret")
            .And.NotContain("caption-secret")
            .And.NotContain("lettering-secret")
            .And.NotContain("nested-secret-note")
            .And.NotContain("nested env secret")
            .And.NotContain("env-secret")
            .And.NotContain("other-env-secret")
            .And.NotContain("identity secret")
            .And.NotContain("evidence-secret")
            .And.NotContain("build secret")
            .And.NotContain("stats-secret");
    }

    [Fact]
    public async Task Overview_redacts_secret_bearing_inspection_failures()
    {
        var broken = new ApiFakeGame(ApiFixtures.Status("eco:broken", "Broken"))
        {
            InspectFailure = ApiFixtures.Status("eco:broken", "Broken") with
            {
                Summary = "token: broken-secret",
            },
        };
        var runtime = ApiFixtures.Runtime([broken]);
        var snapshot = await runtime.Api.GetOverviewAsync();

        snapshot.Games[0].Summary.Should().NotContain("broken-secret");
        snapshot.Games[0].UnavailableReason!.Message.Should().NotContain("broken-secret");
        var json = JsonSerializer.Serialize(
            snapshot, ApplicationApiJsonContext.Default.OverviewSnapshot);
        json.Should().NotContain("broken-secret");
    }

    [Fact]
    public async Task Launch_preview_reports_a_typed_refusal_when_no_ecosystem_matches()
    {
        var fixture = await LaunchFixture.CreateAsync();
        var game = new ApiFakeGame(ApiFixtures.Status());
        var registry = new GameStatusRegistry();
        registry.Add(game);
        var runtime = ApplicationRuntime.Create(new ApplicationApiDependencies
        {
            Games = registry,
            Targets = new GameTargetRegistry(registry),
            Launch = fixture.Workflow,
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
        });

        var plan = await runtime.Api.PreviewLaunchAsync(
            new LaunchCommand("eco:test", "main", SubjectKind: "eco:unknown/launch"));

        plan.CanApply.Should().BeFalse();
        plan.Diagnostics.Should().Contain(diagnostic => diagnostic.Severity == ApiSeverity.Error);
        var action = () => runtime.Api.LaunchAsync(
            new LaunchCommand("eco:test", "main", SubjectKind: "eco:unknown/launch"),
            new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants));
        (await action.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
    }

    private sealed class LaunchFixture
    {
        public const string Kind = "eco:test/launch";

        private LaunchFixture(LaunchWorkflow workflow, RecordingLaunch runner, KernelWorkspace workspace)
        {
            Workflow = workflow;
            Runner = runner;
            Workspace = workspace;
        }

        public LaunchWorkflow Workflow { get; }
        public RecordingLaunch Runner { get; }
        public KernelWorkspace Workspace { get; }

        public static async Task<LaunchFixture> CreateAsync()
        {
            var runner = new RecordingLaunch();
            var host = new PluginHost(
                new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(),
                new InMemorySecretVault());
            host.AddPlugin(new PluginId("test.vocabulary"), new VocabularyPlugin(), TrustLevel.Trusted);
            host.AddPlugin(new PluginId("test.launch"), new LaunchPlugin(runner), TrustLevel.Signed);
            host.AddPlugin(new PluginId("other.launch"),
                new LaunchPlugin(new RecordingLaunch(), "eco:other/launch"), TrustLevel.Signed);
            await host.BuildAsync();
            var workspace = new KernelWorkspace(Path.Combine(
                Path.GetTempPath(), $"re-api-launch-{Guid.NewGuid():N}"));
            Directory.CreateDirectory(Path.Combine(workspace.World, "main"));
            return new LaunchFixture(new LaunchWorkflow(host, workspace), runner, workspace);
        }
    }

    private sealed class VocabularyPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            var policy = new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                TrustLevel.Signed,
                WireMode.Serializable);
            builder.DefineExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds, policy);
            builder.DefineExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources, policy);
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class LaunchPlugin(RecordingLaunch runner, string kind = LaunchFixture.Kind) : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(kind, [Aspects.Launchable], "Launch test"));
            builder.Export<ILaunchable>(_ => runner);
            builder.Export<IStorageBoundaryProvider>(_ => new Boundaries());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Boundaries : IStorageBoundaryProvider
    {
        public Task<StorageBoundaryDeclaration> DescribeAsync(
            EntityRef subject, CancellationToken ct) =>
            Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", subject.Id, Custody.Owned)], []));
    }

    private sealed class RecordingLaunch : ILaunchable
    {
        private static readonly string Executable = TestProcess.Executable(
            Path.Combine(Path.GetTempPath(), $"re-api-launch-bin-{Guid.NewGuid():N}"),
            "exit 0");

        public int Starts { get; private set; }

        public bool PostExitSameExecutable { get; set; }

        public Task<LaunchDescription> DescribeAsync(
            EntityRef subject, LaunchRequest request, CancellationToken ct) =>
            Task.FromResult(new LaunchDescription(
                Executable,
                [],
                subject.Id,
                new Dictionary<string, string>(),
                new Dictionary<string, SecretRef>(),
                ProcessOwnership.Platform,
                Caveat: "test caveat")
            {
                Environment = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["RE_API_TEST"] = "1",
                },
                PostExit = PostExitSameExecutable
                    ? [new LaunchHook(
                        "Same-executable post-exit hook",
                        Executable,
                        [],
                        subject.Id,
                        new Dictionary<string, string>(),
                        new Dictionary<string, string>())]
                    : null,
            });

        public async Task<ProcessOutcome> StartAsync(
            EntityRef subject,
            LaunchRequest request,
            LaunchDescription approved,
            IProcessStarter starter,
            CancellationToken ct)
        {
            Starts++;
            var spec = new ProcessSpec(
                approved.Executable,
                approved.Arguments,
                approved.WorkingArea,
                approved.Areas,
                approved.Environment,
                new Dictionary<string, SecretRef>(),
                WaitForExit: true,
                new Dictionary<string, string>(),
                approved.Ownership);
            return await starter.StartAsync(spec, ct);
        }
    }
}
