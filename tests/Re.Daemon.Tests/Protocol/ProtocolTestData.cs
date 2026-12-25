using Re.Accounts;
using Re.Application;
using Re.Application.Doctor;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Client;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;

namespace Re.Daemon.Tests.Protocol;

internal static class ProtocolTestData
{
    public static readonly DateTimeOffset At =
        new(2026, 12, 17, 1, 2, 3, TimeSpan.Zero);

    public static readonly IReadOnlyList<(DaemonCall Call, string Type)> Calls = BuildCalls();
    public static readonly IReadOnlyList<(DaemonReply Reply, string Type)> Replies = BuildReplies();
    public static readonly IReadOnlyList<(OperationResultValue Value, string Type)> ResultValues =
        BuildResultValues();
    public static readonly IReadOnlyList<(DaemonStreamEvent Event, string Type)> StreamEvents =
        BuildStreamEvents();

    public static HelloRequest HelloRequest()
    {
        const string nonce = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        return new HelloRequest(
            string.Empty,
            DaemonWire.WireVersion,
            ApplicationApiVersion.Major,
            ApplicationApiVersion.Minor,
            "client-1",
            "1.2.3",
            "4",
            DaemonCapabilities.Queries | DaemonCapabilities.Operations,
            "catalog-1",
            "digest-1",
            "permissive",
            "epoch-1")
        {
            ClientNonce = nonce,
            ClientProof = DaemonHandshake.ComputeClientProof(
                "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                nonce),
        };
    }

    public static HelloResponse HelloResponse() =>
        new(
            DaemonWire.WireVersion,
            ApplicationApiVersion.Major,
            ApplicationApiVersion.Minor,
            ApplicationApiVersion.Minor,
            "daemon-1",
            4242,
            "epoch-1",
            "4",
            "catalog-1",
            "digest-1",
            "permissive",
            17,
            DaemonCapabilities.Queries | DaemonCapabilities.Plans | DaemonCapabilities.Operations,
            DaemonLimits.MaxFrameBytes,
            DaemonLimits.MaxEventHistory,
            DaemonLimits.MaxRetainedOperations,
            DaemonLimits.MaxConcurrentCallsPerConnection,
            DaemonLimits.MaxStreamsPerConnection,
            false)
        {
            ServerNonce = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210",
            ServerProof = new string('a', 64),
        };

    public static DaemonStatusSnapshot StatusSnapshot() =>
        new(
            "1.2.3",
            DaemonWire.WireVersion,
            ApplicationApiVersion.Major,
            ApplicationApiVersion.Minor,
            "epoch-1",
            4242,
            "4",
            "catalog-1",
            "digest-1",
            "permissive",
            17,
            At,
            2,
            3,
            4,
            false,
            DaemonCapabilities.Queries | DaemonCapabilities.DaemonControl,
            DaemonLimits.MaxFrameBytes,
            DaemonLimits.MaxEventHistory,
            DaemonLimits.MaxRetainedOperations,
            DaemonLimits.MaxConcurrentCallsPerConnection,
            DaemonLimits.MaxStreamsPerConnection);

    private static List<(DaemonCall Call, string Type)> BuildCalls()
    {
        var consent = Consent();
        var singleStepWrite = new ConsentGrant(Granted: [EffectKind.Write]);
        var singleStepLogin = new ConsentGrant(
            Granted: [EffectKind.Write, EffectKind.Network, EffectKind.Secret]);
        var page = new PageRequest(25, "cursor-1");
        var launch = LaunchCommand();
        var selection = new ContentSelection("pkg:mod", "1.0.0", true);
        var contentPolicy = new ContentUpdatePolicy("manual", "01:00", "03:00");
        var idempotency = "act_0123456789abcdef0123456789abcdef";

        return
        [
            (new GetOverviewCall(new OverviewQuery(true, false)), "get-overview"),
            (new GetGameCall("game"), "get-game"),
            (new GetDoctorReportCall(), "get-doctor-report"),
            (new QueryInstanceDiagnosticsCall(new InstanceDiagnosticsQuery("game", "instance", "log", 200)), "query-instance-diagnostics"),
            (new GetLastInstanceDiagnosticsCall("game", "instance"), "get-last-instance-diagnostics"),
            (new ReadInstanceLogCall(new InstanceLogQuery("game", "instance", "log", 200, "warn", "needle")), "read-instance-log"),
            (new QueryTargetsCall(new TargetsQuery("game", GameTargetKind.Profile, "launch", page)), "query-targets"),
            (new GetTargetCall("game", "target"), "get-target"),
            (new PlanTargetSwitchCall("game", "target"), "plan-target-switch"),
            (new QueryCheckpointsCall(new CheckpointQuery("game", "target", page)), "query-checkpoints"),
            (new PreviewLaunchCall(launch), "preview-launch"),
            (new QueryContentProfilesCall(new ContentProfilesQuery("game", "instance", "mod", true, page)), "query-content-profiles"),
            (new GetContentProfileCall("game", "instance"), "get-content-profile"),
            (new SearchContentCall(new ContentSearchQuery("query", "game", "instance", "mod", "source", page)), "search-content"),
            (new PlanContentCall(new ContentPlanCommand("instance", [selection], "game", "latest")), "plan-content"),
            (new SetContentEnabledCall(new ContentToggleCommand("instance", ["entry"], true, consent, "game")), "set-content-enabled"),
            (new ReorderContentCall(new ContentOrderCommand("instance", ["entry"], consent, "game")), "reorder-content"),
            (new SortContentCall(new ContentSortCommand("instance", consent, "game", true)), "sort-content"),
            (new GetDeploymentStateCall(new DeploymentQuery("instance", "game", "auto")), "get-deployment-state"),
            (new PlanDeploymentCall(new DeploymentQuery("instance", "game", "auto")), "plan-deployment"),
            (new VerifyDeploymentCall(new DeploymentQuery("instance", "game", "auto")), "verify-deployment"),
            (new PlanDeploymentPurgeCall(new DeploymentPurgePlanQuery("instance", "game", true)), "plan-deployment-purge"),
            (new QueryPackGenerationsCall(new PackQuery("game", "instance", page)), "query-pack-generations"),
            (new CheckPackCall(new PackCheckQuery("game", "instance", "pack")), "check-pack"),
            (new PlanPackApplyCall(new PackApplyPlanQuery("game", "instance", "pack", "gen", false)), "plan-pack-apply"),
            (new PlanPackRollbackCall(new PackRollbackPlanQuery("game", "instance", "pack", "gen")), "plan-pack-rollback"),
            (new QueryContentUpdatesCall(new ContentUpdatesQuery("game", "instance", page)), "query-content-updates"),
            (new PlanContentUpdateCheckCall(new ContentUpdateCheckQuery("game", "instance")), "plan-content-update-check"),
            (new SetContentUpdatePolicyCall(new ContentUpdatePolicyCommand("game", contentPolicy, singleStepWrite)), "set-content-update-policy"),
            (new PlanContentUpdateCall(new ContentUpdatePlanQuery("game", "instance")), "plan-content-update"),
            (new QueryAccountsCall(new AccountsQuery(true, "consumer")), "query-accounts"),
            (new QueryAccountBindingsCall("consumer", page), "query-account-bindings"),
            (new SetAccountBindingCall("consumer", "account", singleStepWrite), "set-account-binding"),
            (new EditSurfaceCall(SurfaceEdit()), "edit-surface"),
            (new ExchangeSurfaceCall(SurfaceExchange()), "exchange-surface"),
            (new PlanSurfaceInstallCall(SurfaceInstall()), "plan-surface-install"),
            (new PlanSurfaceFormCall(SurfaceForm()), "plan-surface-form"),
            (new PlanSurfaceExchangeCall(SurfaceExchange()), "plan-surface-exchange"),
            (new QueryOperationsCall(new OperationsQuery(OperationStatus.Running, "game", "module", true, page)), "query-operations"),
            (new GetOperationCall("op-1"), "get-operation"),
            (new CancelOperationCall("op-1"), "cancel-operation"),
            (new AnswerPromptCall("op-1", new PromptAnswer("prompt-1", true, "secret-text", 1)), "answer-prompt"),
            (new GetSettingsCall(), "get-settings"),
            (new GetSettingCall("theme"), "get-setting"),
            (new SetSettingCall("theme", "dark", singleStepWrite), "set-setting"),
            (new GetLocalIdentityCall(), "get-local-identity"),
            (new RenameLocalIdentityCall("Player One", singleStepWrite), "rename-local-identity"),
            (new QueryModulesCall(new ModulesQuery(true, page)), "query-modules"),
            (new GetModuleCall("external-sample"), "get-module"),
            (new QueryModuleRegistryCall(new ModuleRegistryQuery(false, page)), "query-module-registry"),
            (new QueryApplicationInstallTriggersCall(true), "query-application-install-triggers"),
            (new PlanModuleInstallCall(new ModuleInstallRequest("external-sample", Version: "1.0.0", Range: ">=1.0.0")), "plan-module-install"),
            (new PlanModuleUnsandboxedGrantCall("external-sample"), "plan-module-unsandboxed-grant"),
            (new PlanModuleUnsandboxedRevokeCall("external-sample"), "plan-module-unsandboxed-revoke"),
            (new SelectTargetCall(new TargetSelectCommand("game", "target", consent), idempotency), "select-target"),
            (new CreateTargetCall(new GameTargetCreateCommand("game", "name", GameTargetKind.Profile, new Dictionary<string, string> { ["k"] = "v" }, consent), idempotency), "create-target"),
            (new DeleteTargetCall(new GameTargetDeleteCommand("game", "target", consent), idempotency), "delete-target"),
            (new CreateCheckpointCall(new CheckpointCreateCommand("game", "target", "reason", consent), idempotency), "create-checkpoint"),
            (new RestoreCheckpointCall(new CheckpointRestoreCommand("checkpoint", consent), idempotency), "restore-checkpoint"),
            (new LaunchCall(launch, consent, idempotency), "launch"),
            (new ApplyContentCall(new ContentApplyCommand("instance", [selection], consent, "game", "latest"), idempotency), "apply-content"),
            (new ApplyDeploymentCall(new DeploymentApplyCommand("instance", consent, "game", "auto"), idempotency), "apply-deployment"),
            (new IngestDeploymentCall(new DeploymentIngestCommand("instance", consent, "game", null), idempotency), "ingest-deployment"),
            (new PurgeDeploymentCall(new DeploymentPurgeCommand("instance", consent, "game", true), idempotency), "purge-deployment"),
            (new ApplyPackCall(new PackApplyCommand("game", "instance", "pack", consent, "gen", false), idempotency), "apply-pack"),
            (new PinPackCall(new PackPinCommand("game", "instance", "pack", true, consent), idempotency), "pin-pack"),
            (new RollbackPackCall(new PackRollbackCommand("game", "instance", "pack", consent, "gen"), idempotency), "rollback-pack"),
            (new CheckContentUpdateCall(new ContentUpdateCheckCommand("game", "instance", consent), idempotency), "check-content-update"),
            (new ApplyContentUpdateCall(new ContentUpdateApplyCommand("game", "instance", consent), idempotency), "apply-content-update"),
            (new StartLoginCall(new AccountLoginCommand("offline", "name", "hint"), singleStepLogin, idempotency), "start-login"),
            (new RefreshAccountCall("account", singleStepLogin, idempotency), "refresh-account"),
            (new RemoveAccountCall("account", consent, idempotency), "remove-account"),
            (new InstallModuleCall(
                new ModuleInstallRequest("external-sample", Version: "1.0.0"),
                new ConsentGrant(
                    "module-plan-1",
                    "module-hash-1",
                    [EffectKind.Write, EffectKind.Network, EffectKind.Execute]),
                idempotency), "install-module"),
            (new InstallSurfacePackageCall(
                SurfaceInstall(), singleStepWrite, idempotency), "install-surface-package"),
            (new SubmitSurfaceFormCall(
                SurfaceForm(), singleStepWrite, idempotency), "submit-surface-form"),
            (new SubmitSurfaceExchangeCall(
                SurfaceExchange(), singleStepWrite), "submit-surface-exchange"),
            (new GrantModuleUnsandboxedCall(
                "external-sample",
                new ConsentGrant(
                    "module-plan-1",
                    "module-hash-1",
                    [EffectKind.Write, EffectKind.Execute]),
                idempotency), "grant-module-unsandboxed"),
            (new RevokeModuleUnsandboxedCall(
                "external-sample",
                new ConsentGrant(
                    "module-plan-1",
                    "module-hash-1",
                    [EffectKind.Write, EffectKind.Execute]),
                idempotency), "revoke-module-unsandboxed"),
            (new GetOperationOutcomeCall("op-1", OperationResultContracts.For(typeof(string))), "get-operation-outcome"),
            (new WatchOperationCall("op-1", 42), "watch-operation"),
            (new WatchStateCall(new StateCursor(17, "catalog-1", "epoch-1"), new StateQuery(["targets"], "game", "instance")), "watch-state"),
            (new AcknowledgeResyncCall(
                new StateCursor(17, "catalog-1", "epoch-1")), "acknowledge-resync"),
            (new StatusCall(), "status"),
            (new StopCall(10, true), "stop"),
            (new DrainCall(15), "drain"),
            (new CancelDrainCall(), "cancel-drain"),
            (new ReloadCall(), "reload"),
        ];
    }

    private static List<(DaemonReply Reply, string Type)> BuildReplies()
    {
        var consent = Consent();
        var target = GameTarget();
        var checkpoint = new GameTargetCheckpoint(
            "cp-1", "game", "Game", "target", "Target", At, "before update", 3, 128, ["warning"]);
        var restore = new GameTargetCheckpointRestore(
            "cp-1", 3, 128, ["restored"], ["none"]);
        var package = new ContentPackage("pkg:mod", "Mod", "mod", "1.0.0", "source", "summary");
        var profile = ContentProfile();
        var deploymentState = new ContentDeploymentState(
            "instance", "revision-1", "auto", [], [], []);
        var updateStatus = new ContentUpdateStatus(
            "game", "instance", "manual", "1.0.0", "1.1.0", true, false, "up to date");
        var updatePolicy = new ContentUpdatePolicy("manual", "01:00", "03:00");
        var accountBinding = new AccountBinding("consumer", "account") { SchemaVersion = 1 };
        var accountSummary = AccountSummary();
        var identity = LocalIdentity();
        var doctorReport = new DoctorReport(
            [
                new DoctorDiagnostic(
                    DoctorArea.ProductState,
                    "probe",
                    "code",
                    DoctorSeverity.Information,
                    null,
                    DoctorRepairDisposition.None)
                {
                    Message = "healthy",
                    Details = new Dictionary<string, string> { ["count"] = "0" },
                },
            ],
            false);
        var settings = new SettingsSnapshot(
            [new SettingView("theme", "dark", "profile", "light", "Theme", ["light", "dark"], "choice")],
            "catalog-1",
            17)
        {
            DaemonEpoch = "epoch-1",
        };
        var accountsState = new AccountsState([accountSummary], [new LauncherAccountProvider("offline", "Offline")], "account", [accountBinding])
        {
            CatalogGeneration = "catalog-1",
            StateRevision = 17,
            DaemonEpoch = "epoch-1",
        };
        var operation = OperationSummary();
        var error = new ApiError(
            ApiErrorCodes.CatalogReloadFailed,
            "reload failed",
            new Dictionary<string, string> { ["reason"] = "invalid" },
            [Diagnostic()]);

        return
        [
            (new OverviewReply(Overview() with { Surfaces = [Surface()] }), "overview"),
            (new SurfaceReply(Surface()), "surface"),
            (new SurfaceExchangeReply(new SurfaceExchangeResult()), "surface-exchange"),
            (new GameReply(GameCard()), "game"),
            (new DoctorReportReply(doctorReport), "doctor-report"),
            (new InstanceDiagnosticsReply(DiagnosticsReport()), "instance-diagnostics"),
            (new LastInstanceDiagnosticsReply(DiagnosticsReport()), "last-instance-diagnostics"),
            (new InstanceLogReply(InstanceLogTail()), "instance-log"),
            (new TargetsPageReply(new Page<GameTarget>([target], null, "catalog-1", 17, "epoch-1")), "targets-page"),
            (new TargetReply(target), "target"),
            (new EffectPlanReply(EffectPlan()), "effect-plan"),
            (new CheckpointsPageReply(new Page<GameTargetCheckpoint>([checkpoint], null, "catalog-1", 17, "epoch-1")), "checkpoints-page"),
            (new LaunchPlanReply(LaunchPlan(consent)), "launch-plan"),
            (new ContentProfilesPageReply(new Page<ContentProfile>([profile], null, "catalog-1", 17, "epoch-1")), "content-profiles-page"),
            (new ContentProfileReply(profile), "content-profile"),
            (new ContentSearchPageReply(new Page<ContentPackage>([package], null, "catalog-1", 17, "epoch-1")), "content-search-page"),
            (new ContentPlanReply(ContentPlan(consent, package)), "content-plan"),
            (new DeploymentStateReply(deploymentState), "deployment-state"),
            (new DeploymentPlanReply(DeploymentPlan(consent)), "deployment-plan"),
            (new DeploymentVerificationReply(new LauncherContentDeploymentVerification("instance", true, "rev", 2, 2, 0, 0, 0, [], [], [])), "deployment-verification"),
            (new PackGenerationsPageReply(new Page<ContentPackGeneration>([new ContentPackGeneration("pack", "gen", "1.0.0", "digest", "src", true, false, false)], null, "catalog-1", 17, "epoch-1")), "pack-generations-page"),
            (new PackCheckReply(new ContentPackCheck("game", "instance", "pack", "1.0.0", "1.1.0", true, false, "available", ["update"])), "pack-check"),
            (new ContentUpdatesPageReply(new Page<ContentUpdateStatus>([updateStatus], null, "catalog-1", 17, "epoch-1")), "content-updates-page"),
            (new ContentUpdatePolicyReply(updatePolicy), "content-update-policy"),
            (new AccountsReply(accountsState), "accounts"),
            (new AccountBindingsPageReply(new Page<AccountBinding>([accountBinding], null, "catalog-1", 17, "epoch-1")), "account-bindings-page"),
            (new AccountBindingReply(accountBinding), "account-binding"),
            (new OperationsPageReply(new Page<OperationSummary>([operation], null, "catalog-1", 17, "epoch-1")), "operations-page"),
            (new OperationSummaryReply(operation), "operation-summary"),
            (new CancelReply(new CancelResult(true, "operation.cancel-requested", "cancel requested")), "cancel"),
            (new PromptAnswerReply(new PromptAnswerResult(true)), "prompt-answer"),
            (new SettingsReply(settings), "settings"),
            (new SettingReply(settings.Settings[0]), "setting"),
            (new LocalIdentityReply(identity), "local-identity"),
            (new ModulesReply(ClientTestData.ModulesPage()), "modules"),
            (new ModuleDetailReply(ClientTestData.ModuleDetail()), "module-detail"),
            (new ModuleRegistryReply(ClientTestData.ModuleRegistryPage()), "module-registry"),
            (new ApplicationInstallTriggersReply(ClientTestData.ApplicationInstallTriggers(fromCache: true)), "application-install-triggers"),
            (new ModuleInstallPlanReply(new ModuleInstallPlanView(
                "module-plan-install:0123456789abcdef",
                "module-plan-hash",
                true,
                [
                    new Effect(EffectKind.Network, "module:external-sample/registry"),
                    new Effect(EffectKind.Write, "module:external-sample/store"),
                    new Effect(EffectKind.Execute, "module:external-sample/activation"),
                ],
                [EffectKind.Write, EffectKind.Network, EffectKind.Execute],
                [Diagnostic()],
                "external-sample",
                "2.0.0",
                new string('a', 64),
                OfficialAddon: true,
                AlreadyInstalled: false,
                InstalledVersion: "1.0.0",
                Warnings: ["warning"])), "module-install-plan"),
            (new ModuleUnsandboxedPlanReply(new ModuleUnsandboxedPlanView(
                "module.unsandboxed.grant:0123456789abcdef",
                "module-unsandboxed-hash",
                true,
                [
                    new Effect(EffectKind.Write, "module:external-sample/unsandboxed-grant"),
                    new Effect(EffectKind.Execute, "module:external-sample/activation"),
                ],
                [EffectKind.Write, EffectKind.Execute],
                [Diagnostic()],
                "grant",
                "external-sample",
                "1.0.0",
                new string('a', 64),
                new string('b', 64),
                new string('c', 64),
                "Re.Sample.ExternalModule.dll",
                "signed",
                "release",
                new string('d', 64),
                "linux-x64",
                "profile:/tmp/rook",
                "official-guest",
                "publisher-registry",
                "guest",
                "none",
                null,
                null,
                null,
                null,
                ["trusted code"],
                ["warning"])), "module-unsandboxed-plan"),
            (new OperationStartedReply("op-1", true, operation), "operation-started"),
            (new OperationOutcomeReply(true, "op-1", OperationStatus.Succeeded, OperationResultContracts.For(typeof(string)), new StringValue("result"), null, [Diagnostic()]), "operation-outcome"),
            (new StreamOpenedReply(9), "stream-opened"),
            (new AcknowledgeResyncReply(
                new StateCursor(17, "catalog-1", "epoch-1"),
                "digest-1",
                "permissive"), "acknowledge-resync"),
            (new StatusReply(StatusSnapshot()), "status"),
            (new StopReply(true), "stop"),
            (new DrainReply(false), "drain"),
            (new ControlOkReply(), "control-ok"),
            (new ReloadReply("catalog-1", "digest-1", "permissive", "4", ["module-a"]), "reload"),
        ];
    }

    private static List<(OperationResultValue Value, string Type)> BuildResultValues() =>
    [
        (new GameTargetValue(GameTarget()), "game-target"),
        (new GameTargetCheckpointValue(new GameTargetCheckpoint("cp-1", "game", "Game", "target", "Target", At, "reason", 1, 2, [])), "game-target-checkpoint"),
        (new GameTargetCheckpointRestoreValue(new GameTargetCheckpointRestore("cp-1", 1, 2, [], [])), "game-target-checkpoint-restore"),
        (new LaunchOutcomeValue(LaunchOutcome()), "launch-outcome"),
        (new ContentApplyOutcomeValue(new ContentApplyOutcome(true, "game", "instance", [new ContentPackage("pkg", "Pkg", "mod")], [])), "content-apply-outcome"),
        (new ContentDeploymentResultValue(new ContentDeploymentResult(true, "op-1", "rev", 1, 2, 3, [])), "content-deployment-result"),
        (new ContentDeploymentIngestResultValue(new ContentDeploymentIngestResult(true, "op-1", "rev", 1, 2, [])), "content-deployment-ingest-result"),
        (new ContentPackResultValue(new ContentPackResult(true, "game", "instance", "pack", "1.0.0", "1.1.0", "moved", ["changed"])), "content-pack-result"),
        (new ContentUpdateResultValue(new ContentUpdateResult("game", "instance", true, "1.0.0", "1.1.0", 2, "updated", ["changed"])), "content-update-result"),
        (new ContentUpdateCheckOutcomeValue(new ContentUpdateCheckOutcome([new ContentUpdateStatus("game", "instance", "manual", "1.0", "1.1", true, true, "due")], "catalog-1", 17)
        {
            DaemonEpoch = "epoch-1",
        }), "content-update-check-outcome"),
        (new AccountLoginOutcomeValue(new AccountLoginOutcome(AccountSummary(), true)), "account-login-outcome"),
        (new AccountRefreshOutcomeValue(new AccountRefreshOutcome(AccountSummary(), true, false)), "account-refresh-outcome"),
        (new AccountRemoveOutcomeValue(new AccountRemoveOutcome("account", true)), "account-remove-outcome"),
        (new ModuleInstallOutcomeValue(new ModuleInstallOutcome(
            "external-sample",
            "2.0.0",
            "1.0.0",
            Installed: true,
            Changed: true,
            Activated: true,
            RestartRequired: false,
            OfficialAddon: true,
            CatalogGeneration: "catalog-1",
            ReloadDiagnostics: [Diagnostic()],
            Warnings: ["warning"])), "module-install-outcome"),
        (new ModuleUnsandboxedOutcomeValue(new ModuleUnsandboxedOutcome(
            "grant",
            "external-sample",
            "1.0.0",
            Granted: true,
            Revoked: false,
            GrantId: "grant-1",
            State: "active",
            Changed: true,
            Activated: true,
            RestartRequired: false,
            CatalogGeneration: "catalog-1",
            ReloadDiagnostics: [Diagnostic()],
            Warnings: ["warning"])), "module-unsandboxed-outcome"),
        (new Int32Value(-7), "int32"),
        (new Int64Value(long.MaxValue), "int64"),
        (new BooleanValue(true), "boolean"),
        (new StringValue("value"), "string"),
    ];

    private static List<(DaemonStreamEvent Event, string Type)> BuildStreamEvents() =>
    [
        (new OperationStreamEvent(new OperationProgressEvent("op-1", 1, At, new OperationProgress("op-1", OperationStatus.Running, "stage", "Stage", 0.5, 1, 2, 3, 4, "item", "summary"))), "operation"),
        (new OperationStreamEvent(new OperationLogEvent("op-1", 2, At, "info", "log line")), "operation"),
        (new OperationStreamEvent(new OperationPromptEvent("op-1", 3, At, new OperationPrompt("prompt-1", PromptKind.Text, "Label", "default", false, [new PromptOption("v", "Label")], 0, ["line"], true))), "operation"),
        (new OperationStreamEvent(new OperationFinishedEvent("op-1", 4, At, OperationStatus.Succeeded, "done", null, OperationResultContracts.For(typeof(int)), [Diagnostic()])), "operation"),
        (new StateStreamEvent(new DomainChangedEvent(1, At, "targets", "game", "instance", "target", "op-1", [Diagnostic()]) { DaemonEpoch = "epoch-1" }), "state"),
        (new StateStreamEvent(new CatalogChangedEvent(2, At, "catalog-1", "digest-1", "permissive", "4", ["module-a"])), "state"),
        (new StateStreamEvent(new ResyncRequiredEvent(3, At, StateResyncReasons.StreamOverflow) { CatalogGeneration = "catalog-1", DaemonEpoch = "epoch-1" }), "state"),
    ];

    public static ModuleSurface Surface() =>
        new(
            "library.catalog",
            "Library Catalog",
            [
                new SurfaceSection(
                    "favorites",
                    "Favorites",
                    [
                        new SurfaceItem(
                            "entry:terraria",
                            "Terraria",
                            "2.1",
                            "eco:terraria")
                        {
                            Package = new SurfacePackage(
                                "2.1",
                                "proton",
                                "stable",
                                "linux-x64",
                                1024,
                                new string('b', 128),
                                Compatible: true,
                                Installed: false)
                            {
                                Target = "Rook",
                                ReleaseTag = "v2.1",
                                UpdateFrom = "2.0",
                                CanRemove = true,
                            },
                            RelatedItemId = "item:terraria-tool",
                        },
                        new SurfaceItem(
                            "item:terraria-settings",
                            "Terraria Settings",
                            "Server options",
                            "eco:terraria")
                        {
                            Form = new SurfaceForm(
                                [
                                    new SettingField(
                                        "difficulty",
                                        "enum",
                                        "Difficulty",
                                        "normal",
                                        ["easy", "normal", "hard"],
                                        ReadOnly: false),
                                    new SettingField(
                                        "seed",
                                        "string",
                                        "Seed",
                                        null,
                                        null,
                                        ReadOnly: false),
                                ],
                                Submit: "Apply",
                                Revision: "rev-form-1",
                                Effects: ["write"]),
                        },
                    ]),
            ])
        {
            Version = 1,
            Catalog = new SurfaceCatalog(
                [
                    new SurfaceGame("entry:terraria", "eco:terraria", "Terraria", true, false)
                    {
                        Aliases = ["old:terraria"],
                        Image = new ImageRef(ImageRole.Generic, "art/terraria.png"),
                        Branding = new GameBranding
                        {
                            Logo = new ImageRef(ImageRole.Emblem, "art/terraria-logo.png"),
                            Lettering = GameLettering.Block,
                        },
                    },
                ],
                [new SurfaceCollection("Favorites", ["entry:terraria"])]),
        };

    public static SurfaceEdit SurfaceEdit() =>
        new("library.catalog", SurfaceEditKinds.SetFavorite)
        {
            ItemId = "entry:terraria",
            Value = true,
        };

    public static SurfaceInstallRequest SurfaceInstall() =>
        new("library.catalog", "entry:terraria", new string('b', 128));

    public static SurfaceExchangeRequest SurfaceExchange() =>
        new(
            "library.catalog",
            "inspect",
            ItemId: "entry:terraria",
            Input: "sample-ish-but-safe",
            Options: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["mode"] = "preview",
            },
            Revision: "rev-exchange-1");

    public static SurfaceFormRequest SurfaceForm() =>
        new(
            "library.catalog",
            "item:terraria-settings",
            "rev-form-1",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["difficulty"] = "hard",
                ["seed"] = "world-42",
            });

    private static ConsentGrant Consent() =>
        new("plan-1", "hash-1", [EffectKind.Read, EffectKind.Write]);

    private static LaunchCommand LaunchCommand() =>
        new("game", "target", "identity", "game.exe", false, "127.0.0.1", 25565, "server", true);

    private static LaunchOutcome LaunchOutcome() =>
        new(
            true,
            true,
            true,
            null,
            null,
            "consent",
            "caveat",
            ["recovered"],
            new LaunchRefusalView("code", "message"),
            false,
            [Diagnostic()],
            "session-1",
            true);

    public static InstanceDiagnosticsReport DiagnosticsReport() =>
        new(
            "game",
            "instance",
            At,
            [new InstanceDiagnosticSource("log", "session-log", "latest.log")],
            [
                new InstanceDiagnosticFinding(
                    "library.log.boom",
                    ApiSeverity.Error,
                    "Boom",
                    "diagnostics.library.log.boom.title",
                    "Boom detail",
                    "diagnostics.library.log.boom.detail",
                    0.9,
                    [new InstanceDiagnosticEvidence("log", 12, "BOOM")],
                    [new NextAction("view-source", "session-log")],
                    "library.diagnostics"),
            ],
            ["warning"],
            Truncated: false,
            FromLastRun: true,
            Stale: false,
            StaleReason: null,
            RuleCatalogDigest: new string('a', 64),
            SessionId: "session-1",
            ExitCode: 0,
            CatalogGeneration: "catalog-1",
            StateRevision: 17,
            DaemonEpoch: "epoch-1");

    public static InstanceLogTail InstanceLogTail() =>
        new(
            "game",
            "instance",
            new InstanceDiagnosticSource("log", "session-log", "latest.log"),
            [new InstanceLogLine(1, "[INFO] starting", "info")],
            TotalLines: 1,
            StartLine: 0,
            Windowed: false,
            Truncated: false,
            GeneratedAt: At,
            Warnings: []);

    private static ApiDiagnostic Diagnostic() =>
        new(
            "diag.code",
            ApiSeverity.Warning,
            "message",
            "hint",
            new Dictionary<string, string> { ["key"] = "value" },
            [new NextAction("retry", "subject", "op-1", new Dictionary<string, string> { ["step"] = "1" })],
            "path");

    private static EffectPlanView EffectPlan() =>
        new(
            "plan-1",
            "hash-1",
            true,
            [new Effect(EffectKind.Write, "scope", "detail")],
            [EffectKind.Write],
            [Diagnostic()]);

    private static LaunchPlanView LaunchPlan(ConsentGrant consent) =>
        new(
            "plan-1",
            "hash-1",
            true,
            [new Effect(EffectKind.Process, "launch", "game")],
            [EffectKind.Process],
            [Diagnostic()],
            "plugin",
            "server",
            "subject",
            consent.PlanId,
            "caveat");

    private static ContentPlanView ContentPlan(ConsentGrant consent, ContentPackage package) =>
        new(
            "plan-1",
            "hash-1",
            true,
            [new Effect(EffectKind.Write, "content", "instance")],
            [EffectKind.Write],
            [Diagnostic()],
            "game",
            "instance",
            "Display",
            [package],
            [new ContentConflict("pkg", "missing", "message")],
            ["warning"],
            [new ContentSource("kind", "prefix:", "purpose")]);

    private static ContentDeploymentPlanView DeploymentPlan(ConsentGrant consent) =>
        new(
            "plan-1",
            "hash-1",
            true,
            [new Effect(EffectKind.Write, "deployment", "instance")],
            [EffectKind.Write],
            [Diagnostic()],
            "game",
            "instance",
            "auto",
            [new ContentOperation("link", new ContentFileTarget("mods", "mod.jar"), "pkg", "planned")],
            [new ContentFileConflict(new ContentFileTarget("mods", "mod.jar"), ["pkg"], "duplicate", "message")],
            ["warning"]);

    private static ContentProfile ContentProfile() =>
        new(
            "game",
            "instance",
            "Display",
            "1.0.0",
            [new ContentEntry("entry", "Entry", "mod", "1.0.0", "source", true, false)],
            new ContentPolicy());

    private static GameTarget GameTarget() =>
        new(
            "game",
            "Game",
            "target",
            "Target",
            GameTargetKind.Instance,
            GameTargetIsolation.Isolated,
            "1.0.0",
            2,
            true)
        {
            Detail = "detail",
            Facts = new Dictionary<string, string> { ["loader"] = "vanilla" },
            Capabilities = ["launch"],
            CheckpointSets = ["default"],
        };

    private static AccountSummary AccountSummary() =>
        new("account", "offline", "user", "profile", new Dictionary<string, string> { ["svc"] = "id" }, false, true, At);

    private static LocalIdentity LocalIdentity() =>
        new("identity-1", "Player One", At, At.AddMinutes(5));

    private static OperationSummary OperationSummary() =>
        new(
            "op-1",
            "Title",
            "content.apply",
            OperationStatus.Running,
            0.5,
            "Stage",
            At,
            null,
            4,
            "game",
            "target",
            "module",
            OperationResultContracts.For(typeof(string)),
            "act_key",
            "catalog-1",
            null,
            null,
            [Diagnostic()])
        {
            PendingPrompts =
            [
                new OperationPrompt(
                    "op-1:p1", PromptKind.Confirm, "Proceed?", RequiresAnswer: true),
            ],
        };

    private static OverviewSnapshot Overview() =>
        new(
            [GameCard()],
            [AccountSummary()],
            "account",
            "catalog-1",
            17,
            At,
            [Diagnostic()])
        {
            DaemonEpoch = "epoch-1",
        };

    private static GameCard GameCard() =>
        new(
            "game",
            "Game",
            true,
            "summary",
            "installed",
            "detail",
            new LauncherGameInstallEvidence("source", "build", At),
            new GameCapabilities(),
            new ImageRef(ImageRole.Icon, "icon.png"),
            "instance",
            "account",
            new LauncherIdentityView("account", "account", "Player"),
            new GameSubjectRef("instance", "instance", "Instance"),
            [new GameReadinessStep("Ready", true, new NextAction("launch"))],
            [
                new LauncherInstanceView(
                    "instance",
                    "Instance",
                    "game",
                    "1.0.0",
                    true,
                    true,
                    false,
                    "account"),
            ],
            new Dictionary<string, string> { ["fact"] = "value" },
            new LauncherPlayGameStatsView("game", 60, 1, At, At, 60, 60, [], true, 30),
            "store",
            "source",
            "module",
            new GameExternalIdentity("kind", "value"),
            new NextAction("launch"),
            Diagnostic())
        {
            CatalogGeneration = "catalog-1",
            StateRevision = 17,
            DaemonEpoch = "epoch-1",
        };
}
