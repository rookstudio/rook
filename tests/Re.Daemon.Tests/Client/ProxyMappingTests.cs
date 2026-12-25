using System.Runtime.CompilerServices;
using System.Text.Json;
using FluentAssertions;
using Re.Accounts;
using Re.Application;
using Re.Application.Doctor;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Protocol;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Client;

/// <summary>Table-driven mapping coverage for every IApplicationApi method implemented by
/// <see cref="DaemonClient"/>: each case asserts the exact request call fields and reply
/// projection, and the coverage guard fails when an interface method is added without a case.</summary>
public sealed class ProxyMappingTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task All_application_api_proxy_methods_map_requests_and_replies()
    {
        var covered = new List<string>();
        await RunReplyMappingsAsync(covered);
        await RunStartMappingsAsync(covered);
        await RunSpecialMappingsAsync(covered);

        var expectedMethods = typeof(IApplicationApi)
            .GetInterfaces()
            .Append(typeof(IApplicationApi))
            .Append(typeof(ISurfaceApi))
            .Append(typeof(ISurfaceInstallApi))
            .Append(typeof(ISurfaceFormApi))
            .Append(typeof(ISurfaceExchangeApi))
            .SelectMany(contract => contract.GetMethods())
            .Where(method => !method.IsSpecialName)
            .Select(method => method.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        covered.Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .Should().Equal(expectedMethods);
    }

    private static async Task RunReplyMappingsAsync(List<string> covered)
    {
        var consent = new ConsentGrant("plan-1", "hash-1");
        var writeConsent = new ConsentGrant(Granted: [EffectKind.Write]);
        var pageRequest = new PageRequest(7, "cursor-1");

        // Overview and games.
        {
            var query = new OverviewQuery(IncludeAccounts: false, IncludeStats: true);
            var snapshot = Raw<OverviewSnapshot>() with { Surfaces = [] };
            await ReplyCaseAsync<OverviewReply, OverviewSnapshot>(
                covered,
                nameof(DaemonClient.GetOverviewAsync),
                new GetOverviewCall(query),
                new OverviewReply(snapshot),
                client => client.GetOverviewAsync(query),
                snapshot);
        }
        {
            var card = Raw<GameCard>() with
            {
                CatalogGeneration = "gen-card",
                StateRevision = 7,
            };
            await ReplyCaseAsync<GameReply, GameCard>(
                covered,
                nameof(DaemonClient.GetGameAsync),
                new GetGameCall("game-A"),
                new GameReply(card),
                client => client.GetGameAsync("game-A"),
                card);
        }
        {
            var edit = ProtocolTestData.SurfaceEdit();
            var surface = ProtocolTestData.Surface();
            await ReplyCaseAsync<SurfaceReply, ModuleSurface>(
                covered,
                nameof(DaemonClient.EditSurfaceAsync),
                new EditSurfaceCall(edit),
                new SurfaceReply(surface),
                client => client.EditSurfaceAsync(edit),
                surface);
        }
        {
            var request = ProtocolTestData.SurfaceInstall();
            var plan = Raw<EffectPlanView>();
            await ReplyCaseAsync<EffectPlanReply, EffectPlanView>(
                covered,
                nameof(DaemonClient.PlanSurfaceInstallAsync),
                new PlanSurfaceInstallCall(request),
                new EffectPlanReply(plan),
                client => client.PlanSurfaceInstallAsync(request),
                plan);
        }
        {
            var request = ProtocolTestData.SurfaceForm();
            var plan = Raw<EffectPlanView>();
            await ReplyCaseAsync<EffectPlanReply, EffectPlanView>(
                covered,
                nameof(DaemonClient.PlanSurfaceFormAsync),
                new PlanSurfaceFormCall(request),
                new EffectPlanReply(plan),
                client => client.PlanSurfaceFormAsync(request),
                plan);
        }
        {
            var request = ProtocolTestData.SurfaceExchange();
            var result = new SurfaceExchangeResult("read-only-output", null, "rev-exchange-2");
            await ReplyCaseAsync<SurfaceExchangeReply, SurfaceExchangeResult>(
                covered,
                nameof(DaemonClient.ExchangeSurfaceAsync),
                new ExchangeSurfaceCall(request),
                new SurfaceExchangeReply(result),
                client => client.ExchangeSurfaceAsync(request),
                result);
        }
        {
            var request = ProtocolTestData.SurfaceExchange();
            var plan = Raw<EffectPlanView>();
            await ReplyCaseAsync<EffectPlanReply, EffectPlanView>(
                covered,
                nameof(DaemonClient.PlanSurfaceExchangeAsync),
                new PlanSurfaceExchangeCall(request),
                new EffectPlanReply(plan),
                client => client.PlanSurfaceExchangeAsync(request),
                plan);
        }
        {
            var request = ProtocolTestData.SurfaceExchange();
            var result = new SurfaceExchangeResult("mutated-output", null, "rev-exchange-3");
            await ReplyCaseAsync<SurfaceExchangeReply, SurfaceExchangeResult>(
                covered,
                nameof(DaemonClient.SubmitSurfaceExchangeAsync),
                new SubmitSurfaceExchangeCall(request, consent),
                new SurfaceExchangeReply(result),
                client => client.SubmitSurfaceExchangeAsync(request, consent),
                result);
        }
        {
            var report = new DoctorReport([], Truncated: false);
            await ReplyCaseAsync<DoctorReportReply, DoctorReport>(
                covered,
                nameof(DaemonClient.GetDoctorReportAsync),
                new GetDoctorReportCall(),
                new DoctorReportReply(report),
                client => client.GetDoctorReportAsync(),
                report);
        }
        {
            var query = new InstanceDiagnosticsQuery("game-A", "inst-1", "log", 150);
            var report = ProtocolTestData.DiagnosticsReport();
            await ReplyCaseAsync<InstanceDiagnosticsReply, InstanceDiagnosticsReport>(
                covered,
                nameof(DaemonClient.QueryInstanceDiagnosticsAsync),
                new QueryInstanceDiagnosticsCall(query),
                new InstanceDiagnosticsReply(report),
                client => client.QueryInstanceDiagnosticsAsync(query),
                report);
        }
        {
            var report = ProtocolTestData.DiagnosticsReport();
            await ReplyCaseAsync<LastInstanceDiagnosticsReply, InstanceDiagnosticsReport?>(
                covered,
                nameof(DaemonClient.GetLastInstanceDiagnosticsAsync),
                new GetLastInstanceDiagnosticsCall("game-A", "inst-1"),
                new LastInstanceDiagnosticsReply(report),
                client => client.GetLastInstanceDiagnosticsAsync("game-A", "inst-1"),
                report);
        }
        {
            var query = new InstanceLogQuery("game-A", "inst-1", "log", 150, "warn", "needle");
            var tail = ProtocolTestData.InstanceLogTail();
            await ReplyCaseAsync<InstanceLogReply, InstanceLogTail>(
                covered,
                nameof(DaemonClient.ReadInstanceLogAsync),
                new ReadInstanceLogCall(query),
                new InstanceLogReply(tail),
                client => client.ReadInstanceLogAsync(query),
                tail);
        }
        {
            var query = new TargetsQuery("game-A", GameTargetKind.Instance, "cap-X", pageRequest);
            var page = new Page<GameTarget>(
                [ClientTestData.Target("target-1")], "next-1", "gen-1", 11, "epoch-1");
            await ReplyCaseAsync<TargetsPageReply, Page<GameTarget>>(
                covered,
                nameof(DaemonClient.QueryTargetsAsync),
                new QueryTargetsCall(query),
                new TargetsPageReply(page),
                client => client.QueryTargetsAsync(query),
                page);
        }
        {
            var target = ClientTestData.Target("target-2");
            await ReplyCaseAsync<TargetReply, GameTarget>(
                covered,
                nameof(DaemonClient.GetTargetAsync),
                new GetTargetCall("game-A", "target-2"),
                new TargetReply(target),
                client => client.GetTargetAsync("game-A", "target-2"),
                target);
        }
        {
            var plan = Raw<EffectPlanView>();
            await ReplyCaseAsync<EffectPlanReply, EffectPlanView>(
                covered,
                nameof(DaemonClient.PlanTargetSwitchAsync),
                new PlanTargetSwitchCall("game-A", "target-2"),
                new EffectPlanReply(plan),
                client => client.PlanTargetSwitchAsync("game-A", "target-2"),
                plan);
        }
        {
            var query = new CheckpointQuery("game-A", "target-2", pageRequest);
            var page = new Page<GameTargetCheckpoint>(
                [ClientTestData.Checkpoint("checkpoint-1")], null, "gen-1", 12, "epoch-1");
            await ReplyCaseAsync<CheckpointsPageReply, Page<GameTargetCheckpoint>>(
                covered,
                nameof(DaemonClient.QueryCheckpointsAsync),
                new QueryCheckpointsCall(query),
                new CheckpointsPageReply(page),
                client => client.QueryCheckpointsAsync(query),
                page);
        }
        {
            var command = new LaunchCommand(
                "game-A",
                "target-2",
                IdentityId: "identity-1",
                Executable: "/opt/game/bin",
                Offline: true,
                ServerAddress: "127.0.0.1",
                ServerPort: 25565,
                SubjectKind: "player",
                Detach: true);
            var plan = Raw<LaunchPlanView>();
            await ReplyCaseAsync<LaunchPlanReply, LaunchPlanView>(
                covered,
                nameof(DaemonClient.PreviewLaunchAsync),
                new PreviewLaunchCall(command),
                new LaunchPlanReply(plan),
                client => client.PreviewLaunchAsync(command),
                plan);
        }

        // Content.
        {
            var query = new ContentProfilesQuery(
                "game-A", "inst-1", "mod", IncludeDisabled: false, pageRequest);
            var page = new Page<ContentProfile>(
                [Profile()], "next-2", "gen-1", 13, "epoch-1");
            await ReplyCaseAsync<ContentProfilesPageReply, Page<ContentProfile>>(
                covered,
                nameof(DaemonClient.QueryContentProfilesAsync),
                new QueryContentProfilesCall(query),
                new ContentProfilesPageReply(page),
                client => client.QueryContentProfilesAsync(query),
                page);
        }
        {
            var profile = Profile();
            await ReplyCaseAsync<ContentProfileReply, ContentProfile>(
                covered,
                nameof(DaemonClient.GetContentProfileAsync),
                new GetContentProfileCall("game-A", "inst-1"),
                new ContentProfileReply(profile),
                client => client.GetContentProfileAsync("game-A", "inst-1"),
                profile);
        }
        {
            var query = new ContentSearchQuery(
                "query-X", "game-A", "inst-1", "mod", "modifold", pageRequest);
            var page = new Page<ContentPackage>(
                [Package()], "next-3", "gen-1", 14, "epoch-1");
            await ReplyCaseAsync<ContentSearchPageReply, Page<ContentPackage>>(
                covered,
                nameof(DaemonClient.SearchContentAsync),
                new SearchContentCall(query),
                new ContentSearchPageReply(page),
                client => client.SearchContentAsync(query),
                page);
        }
        {
            var command = new ContentPlanCommand("inst-1", [], "game-A");
            var plan = Raw<ContentPlanView>();
            await ReplyCaseAsync<ContentPlanReply, ContentPlanView>(
                covered,
                nameof(DaemonClient.PlanContentAsync),
                new PlanContentCall(command),
                new ContentPlanReply(plan),
                client => client.PlanContentAsync(command),
                plan);
        }
        {
            var command = new ContentToggleCommand(
                "inst-1", ["entry-1", "entry-2"], Enabled: true, consent, "game-A");
            var profile = Profile();
            await ReplyCaseAsync<ContentProfileReply, ContentProfile>(
                covered,
                nameof(DaemonClient.SetContentEnabledAsync),
                new SetContentEnabledCall(command),
                new ContentProfileReply(profile),
                client => client.SetContentEnabledAsync(command),
                profile);
        }
        {
            var command = new ContentOrderCommand(
                "inst-1", ["entry-2", "entry-1"], consent, "game-A");
            var profile = Profile();
            await ReplyCaseAsync<ContentProfileReply, ContentProfile>(
                covered,
                nameof(DaemonClient.ReorderContentAsync),
                new ReorderContentCall(command),
                new ContentProfileReply(profile),
                client => client.ReorderContentAsync(command),
                profile);
        }
        {
            var command = new ContentSortCommand("inst-1", consent, "game-A", Force: true);
            var profile = Profile();
            await ReplyCaseAsync<ContentProfileReply, ContentProfile>(
                covered,
                nameof(DaemonClient.SortContentAsync),
                new SortContentCall(command),
                new ContentProfileReply(profile),
                client => client.SortContentAsync(command),
                profile);
        }
        {
            var query = new DeploymentQuery(
                "inst-1", "game-A", ContentDeploymentMethods.Hardlink);
            var state = Raw<ContentDeploymentState>();
            await ReplyCaseAsync<DeploymentStateReply, ContentDeploymentState>(
                covered,
                nameof(DaemonClient.GetDeploymentStateAsync),
                new GetDeploymentStateCall(query),
                new DeploymentStateReply(state),
                client => client.GetDeploymentStateAsync(query),
                state);
        }
        {
            var query = new DeploymentQuery("inst-1", "game-A", ContentDeploymentMethods.Auto);
            var plan = Raw<ContentDeploymentPlanView>();
            await ReplyCaseAsync<DeploymentPlanReply, ContentDeploymentPlanView>(
                covered,
                nameof(DaemonClient.PlanDeploymentAsync),
                new PlanDeploymentCall(query),
                new DeploymentPlanReply(plan),
                client => client.PlanDeploymentAsync(query),
                plan);
        }
        {
            var query = new DeploymentQuery(
                "inst-1", "game-A", ContentDeploymentMethods.Hardlink);
            var verification = Raw<LauncherContentDeploymentVerification>();
            await ReplyCaseAsync<
                DeploymentVerificationReply,
                LauncherContentDeploymentVerification>(
                covered,
                nameof(DaemonClient.VerifyDeploymentAsync),
                new VerifyDeploymentCall(query),
                new DeploymentVerificationReply(verification),
                client => client.VerifyDeploymentAsync(query),
                verification);
        }
        {
            var query = new DeploymentPurgePlanQuery("inst-1", "game-A", Force: true);
            var plan = Raw<EffectPlanView>();
            await ReplyCaseAsync<EffectPlanReply, EffectPlanView>(
                covered,
                nameof(DaemonClient.PlanDeploymentPurgeAsync),
                new PlanDeploymentPurgeCall(query),
                new EffectPlanReply(plan),
                client => client.PlanDeploymentPurgeAsync(query),
                plan);
        }
        {
            var query = new PackQuery("game-A", "inst-1", pageRequest);
            var page = new Page<ContentPackGeneration>(
                [Raw<ContentPackGeneration>()], "next-4", "gen-1", 15, "epoch-1");
            await ReplyCaseAsync<PackGenerationsPageReply, Page<ContentPackGeneration>>(
                covered,
                nameof(DaemonClient.QueryPackGenerationsAsync),
                new QueryPackGenerationsCall(query),
                new PackGenerationsPageReply(page),
                client => client.QueryPackGenerationsAsync(query),
                page);
        }
        {
            var query = new PackCheckQuery("game-A", "inst-1", "pack-1");
            var check = Raw<ContentPackCheck>();
            await ReplyCaseAsync<PackCheckReply, ContentPackCheck>(
                covered,
                nameof(DaemonClient.CheckPackAsync),
                new CheckPackCall(query),
                new PackCheckReply(check),
                client => client.CheckPackAsync(query),
                check);
        }
        {
            var query = new PackApplyPlanQuery(
                "game-A", "inst-1", "pack-1", Generation: "gen-2", AllowNetwork: false);
            var plan = Raw<EffectPlanView>();
            await ReplyCaseAsync<EffectPlanReply, EffectPlanView>(
                covered,
                nameof(DaemonClient.PlanPackApplyAsync),
                new PlanPackApplyCall(query),
                new EffectPlanReply(plan),
                client => client.PlanPackApplyAsync(query),
                plan);
        }
        {
            var query = new PackRollbackPlanQuery(
                "game-A", "inst-1", "pack-1", Generation: "gen-3");
            var plan = Raw<EffectPlanView>();
            await ReplyCaseAsync<EffectPlanReply, EffectPlanView>(
                covered,
                nameof(DaemonClient.PlanPackRollbackAsync),
                new PlanPackRollbackCall(query),
                new EffectPlanReply(plan),
                client => client.PlanPackRollbackAsync(query),
                plan);
        }
        {
            var query = new ContentUpdatesQuery("game-A", "inst-1", pageRequest);
            var page = new Page<ContentUpdateStatus>(
                [Raw<ContentUpdateStatus>()], "next-5", "gen-1", 16, "epoch-1");
            await ReplyCaseAsync<ContentUpdatesPageReply, Page<ContentUpdateStatus>>(
                covered,
                nameof(DaemonClient.QueryContentUpdatesAsync),
                new QueryContentUpdatesCall(query),
                new ContentUpdatesPageReply(page),
                client => client.QueryContentUpdatesAsync(query),
                page);
        }
        {
            var query = new ContentUpdateCheckQuery("game-A", "inst-1");
            var plan = Raw<EffectPlanView>();
            await ReplyCaseAsync<EffectPlanReply, EffectPlanView>(
                covered,
                nameof(DaemonClient.PlanContentUpdateCheckAsync),
                new PlanContentUpdateCheckCall(query),
                new EffectPlanReply(plan),
                client => client.PlanContentUpdateCheckAsync(query),
                plan);
        }
        {
            var policy = new ContentUpdatePolicy(
                ContentUpdateModes.OnLaunch, "01:00", "05:00");
            var command = new ContentUpdatePolicyCommand("game-A", policy, writeConsent);
            await ReplyCaseAsync<ContentUpdatePolicyReply, ContentUpdatePolicy>(
                covered,
                nameof(DaemonClient.SetContentUpdatePolicyAsync),
                new SetContentUpdatePolicyCall(command),
                new ContentUpdatePolicyReply(policy),
                client => client.SetContentUpdatePolicyAsync(command),
                policy);
        }
        {
            var query = new ContentUpdatePlanQuery("game-A", "inst-1");
            var plan = Raw<EffectPlanView>();
            await ReplyCaseAsync<EffectPlanReply, EffectPlanView>(
                covered,
                nameof(DaemonClient.PlanContentUpdateAsync),
                new PlanContentUpdateCall(query),
                new EffectPlanReply(plan),
                client => client.PlanContentUpdateAsync(query),
                plan);
        }

        // Accounts.
        {
            var query = new AccountsQuery(IncludeBindings: true, ConsumerId: "consumer-1");
            var state = Raw<AccountsState>() with
            {
                CatalogGeneration = "gen-accounts",
                StateRevision = 4,
            };
            await ReplyCaseAsync<AccountsReply, AccountsState>(
                covered,
                nameof(DaemonClient.QueryAccountsAsync),
                new QueryAccountsCall(query),
                new AccountsReply(state),
                client => client.QueryAccountsAsync(query),
                state);
        }
        {
            var page = new Page<AccountBinding>(
                [new AccountBinding("consumer-1", "account-1")],
                "next-6",
                "gen-1",
                17,
                "epoch-1");
            await ReplyCaseAsync<AccountBindingsPageReply, Page<AccountBinding>>(
                covered,
                nameof(DaemonClient.QueryAccountBindingsAsync),
                new QueryAccountBindingsCall("consumer-1", pageRequest),
                new AccountBindingsPageReply(page),
                client => client.QueryAccountBindingsAsync("consumer-1", pageRequest),
                page);
        }
        {
            var binding = new AccountBinding("consumer-1", "account-1");
            await ReplyCaseAsync<AccountBindingReply, AccountBinding>(
                covered,
                nameof(DaemonClient.SetAccountBindingAsync),
                new SetAccountBindingCall("consumer-1", "account-1", writeConsent),
                new AccountBindingReply(binding),
                client => client.SetAccountBindingAsync(
                    "consumer-1", "account-1", writeConsent),
                binding);
        }

        // Operations and settings.
        {
            var query = new OperationsQuery(
                OperationStatus.Running, "game-A", "mod-A", IncludeFinished: false, pageRequest);
            var page = new Page<OperationSummary>(
                [ClientTestData.Summary("op-1")], "next-7", "gen-1", 18, "epoch-1");
            await ReplyCaseAsync<OperationsPageReply, Page<OperationSummary>>(
                covered,
                nameof(DaemonClient.QueryOperationsAsync),
                new QueryOperationsCall(query),
                new OperationsPageReply(page),
                client => client.QueryOperationsAsync(query),
                page);
        }
        {
            var summary = ClientTestData.Summary("op-1");
            await ReplyCaseAsync<OperationSummaryReply, OperationSummary?>(
                covered,
                nameof(DaemonClient.GetOperationAsync),
                new GetOperationCall("op-1"),
                new OperationSummaryReply(summary),
                client => client.GetOperationAsync("op-1"),
                summary);
        }
        {
            var result = new CancelResult(false, ApiErrorCodes.OperationFinished, "terminal");
            await ReplyCaseAsync<CancelReply, CancelResult>(
                covered,
                nameof(DaemonClient.CancelOperationAsync),
                new CancelOperationCall("op-1"),
                new CancelReply(result),
                client => client.CancelOperationAsync("op-1"),
                result);
        }
        {
            var answer = new PromptAnswer("prompt-1", Confirmed: true, Text: "yes", SelectedIndex: 1);
            var result = new PromptAnswerResult(true);
            await ReplyCaseAsync<PromptAnswerReply, PromptAnswerResult>(
                covered,
                nameof(DaemonClient.AnswerPromptAsync),
                new AnswerPromptCall("op-1", answer),
                new PromptAnswerReply(result),
                client => client.AnswerPromptAsync("op-1", answer),
                result);
        }
        {
            var settings = Raw<SettingsSnapshot>();
            await ReplyCaseAsync<SettingsReply, SettingsSnapshot>(
                covered,
                nameof(DaemonClient.GetSettingsAsync),
                new GetSettingsCall(),
                new SettingsReply(settings),
                client => client.GetSettingsAsync(),
                settings);
        }
        {
            var setting = ClientTestData.Setting("key-A", "value-A");
            await ReplyCaseAsync<SettingReply, SettingView>(
                covered,
                nameof(DaemonClient.GetSettingAsync),
                new GetSettingCall("key-A"),
                new SettingReply(setting),
                client => client.GetSettingAsync("key-A"),
                setting);
        }
        {
            var setting = ClientTestData.Setting("key-A", "value-B");
            await ReplyCaseAsync<SettingReply, SettingView>(
                covered,
                nameof(DaemonClient.SetSettingAsync),
                new SetSettingCall("key-A", "value-B", writeConsent),
                new SettingReply(setting),
                client => client.SetSettingAsync("key-A", "value-B", writeConsent),
                setting);
        }
        {
            var identity = new LocalIdentity("id-1", "Name", ClientTestData.At, ClientTestData.At);
            await ReplyCaseAsync<LocalIdentityReply, LocalIdentity?>(
                covered,
                nameof(DaemonClient.GetLocalIdentityAsync),
                new GetLocalIdentityCall(),
                new LocalIdentityReply(identity),
                client => client.GetLocalIdentityAsync(),
                identity);
        }
        {
            var identity = new LocalIdentity("id-1", "New Name", ClientTestData.At, ClientTestData.At);
            await ReplyCaseAsync<LocalIdentityReply, LocalIdentity>(
                covered,
                nameof(DaemonClient.RenameLocalIdentityAsync),
                new RenameLocalIdentityCall("New Name", writeConsent),
                new LocalIdentityReply(identity),
                client => client.RenameLocalIdentityAsync("New Name", writeConsent),
                identity);
        }

        // Modules.
        {
            var query = new ModulesQuery(IncludeHealth: false, Page: new PageRequest(25, "cursor-1"));
            var page = ClientTestData.ModulesPage(includeHealth: false, nextCursor: "cursor-2");
            await ReplyCaseAsync<ModulesReply, ModulesPage>(
                covered,
                nameof(DaemonClient.QueryModulesAsync),
                new QueryModulesCall(query),
                new ModulesReply(page),
                client => client.QueryModulesAsync(query),
                page);
        }
        {
            var detail = ClientTestData.ModuleDetail();
            await ReplyCaseAsync<ModuleDetailReply, ModuleDetail>(
                covered,
                nameof(DaemonClient.GetModuleAsync),
                new GetModuleCall("external-sample"),
                new ModuleDetailReply(detail),
                client => client.GetModuleAsync("external-sample"),
                detail);
        }
        {
            var query = new ModuleRegistryQuery(Refresh: true, Page: new PageRequest(25, "cursor-1"));
            var page = ClientTestData.ModuleRegistryPage(nextCursor: "cursor-2");
            await ReplyCaseAsync<ModuleRegistryReply, ModuleRegistryPage>(
                covered,
                nameof(DaemonClient.QueryModuleRegistryAsync),
                new QueryModuleRegistryCall(query),
                new ModuleRegistryReply(page),
                client => client.QueryModuleRegistryAsync(query),
                page);
        }
        {
            var snapshot = ClientTestData.ApplicationInstallTriggers(fromCache: true);
            await ReplyCaseAsync<ApplicationInstallTriggersReply, ApplicationInstallTriggerSnapshot>(
                covered,
                nameof(DaemonClient.QueryApplicationInstallTriggersAsync),
                new QueryApplicationInstallTriggersCall(true),
                new ApplicationInstallTriggersReply(snapshot),
                client => client.QueryApplicationInstallTriggersAsync(refresh: true),
                snapshot);
        }
        {
            var request = new ModuleInstallRequest(
                "external-sample",
                Version: "2.0.0",
                Range: ">=1.0.0");
            var plan = new ModuleInstallPlanView(
                "module-plan:0123456789abcdef",
                "plan-hash",
                true,
                [
                    new Effect(EffectKind.Network, "module:external-sample/registry"),
                    new Effect(EffectKind.Write, "module:external-sample/store"),
                    new Effect(EffectKind.Execute, "module:external-sample/activation"),
                ],
                [EffectKind.Write, EffectKind.Network, EffectKind.Execute],
                [],
                "external-sample",
                "2.0.0",
                new string('a', 64),
                OfficialAddon: true,
                AlreadyInstalled: false,
                InstalledVersion: "1.0.0",
                Warnings: ["warning"]);
            await ReplyCaseAsync<ModuleInstallPlanReply, ModuleInstallPlanView>(
                covered,
                nameof(DaemonClient.PlanModuleInstallAsync),
                new PlanModuleInstallCall(request),
                new ModuleInstallPlanReply(plan),
                client => client.PlanModuleInstallAsync(request),
                plan);
        }
        {
            var plan = UnsandboxedPlan("grant");
            await ReplyCaseAsync<ModuleUnsandboxedPlanReply, ModuleUnsandboxedPlanView>(
                covered,
                nameof(DaemonClient.PlanModuleUnsandboxedGrantAsync),
                new PlanModuleUnsandboxedGrantCall("external-sample"),
                new ModuleUnsandboxedPlanReply(plan),
                client => client.PlanModuleUnsandboxedGrantAsync("external-sample"),
                plan);
        }
        {
            var plan = UnsandboxedPlan("revoke");
            await ReplyCaseAsync<ModuleUnsandboxedPlanReply, ModuleUnsandboxedPlanView>(
                covered,
                nameof(DaemonClient.PlanModuleUnsandboxedRevokeAsync),
                new PlanModuleUnsandboxedRevokeCall("external-sample"),
                new ModuleUnsandboxedPlanReply(plan),
                client => client.PlanModuleUnsandboxedRevokeAsync("external-sample"),
                plan);
        }
    }

    private static async Task RunStartMappingsAsync(List<string> covered)
    {
        var consent = new ConsentGrant("plan-1", "hash-1");
        var singleStepLoginConsent = new ConsentGrant(
            Granted: [EffectKind.Write, EffectKind.Network, EffectKind.Secret]);

        var selectCommand = new TargetSelectCommand("game-A", "target-1", consent);
        await StartCaseAsync<GameTarget>(
            covered,
            nameof(DaemonClient.SelectTargetAsync),
            new SelectTargetCall(selectCommand, "key-select"),
            client => client.SelectTargetAsync(selectCommand, "key-select"));

        var createTarget = new GameTargetCreateCommand(
            "game-A",
            "New Target",
            GameTargetKind.Instance,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["option"] = "value" },
            consent);
        await StartCaseAsync<GameTarget>(
            covered,
            nameof(DaemonClient.CreateTargetAsync),
            new CreateTargetCall(createTarget, "key-create-target"),
            client => client.CreateTargetAsync(createTarget, "key-create-target"));

        var deleteTarget = new GameTargetDeleteCommand("game-A", "target-1", consent);
        await StartCaseAsync<GameTarget>(
            covered,
            nameof(DaemonClient.DeleteTargetAsync),
            new DeleteTargetCall(deleteTarget, "key-delete-target"),
            client => client.DeleteTargetAsync(deleteTarget, "key-delete-target"));

        var createCheckpoint = new CheckpointCreateCommand(
            "game-A", "target-1", "before change", consent);
        await StartCaseAsync<GameTargetCheckpoint>(
            covered,
            nameof(DaemonClient.CreateCheckpointAsync),
            new CreateCheckpointCall(createCheckpoint, "key-create-checkpoint"),
            client => client.CreateCheckpointAsync(createCheckpoint, "key-create-checkpoint"));

        var restoreCheckpoint = new CheckpointRestoreCommand("checkpoint-1", consent);
        await StartCaseAsync<GameTargetCheckpointRestore>(
            covered,
            nameof(DaemonClient.RestoreCheckpointAsync),
            new RestoreCheckpointCall(restoreCheckpoint, "key-restore-checkpoint"),
            client => client.RestoreCheckpointAsync(restoreCheckpoint, "key-restore-checkpoint"));

        var launchCommand = new LaunchCommand("game-A", "target-1", Detach: true);
        await StartCaseAsync<LaunchOutcome>(
            covered,
            nameof(DaemonClient.LaunchAsync),
            new LaunchCall(launchCommand, consent, "key-launch"),
            client => client.LaunchAsync(launchCommand, consent, "key-launch"));

        var applyContent = new ContentApplyCommand("inst-1", [], consent, "game-A");
        await StartCaseAsync<ContentApplyOutcome>(
            covered,
            nameof(DaemonClient.ApplyContentAsync),
            new ApplyContentCall(applyContent, "key-apply-content"),
            client => client.ApplyContentAsync(applyContent, "key-apply-content"));

        var applyDeployment = new DeploymentApplyCommand("inst-1", consent, "game-A");
        await StartCaseAsync<ContentDeploymentResult>(
            covered,
            nameof(DaemonClient.ApplyDeploymentAsync),
            new ApplyDeploymentCall(applyDeployment, "key-apply-deployment"),
            client => client.ApplyDeploymentAsync(applyDeployment, "key-apply-deployment"));

        var ingestDeployment = new DeploymentIngestCommand("inst-1", consent, "game-A");
        await StartCaseAsync<ContentDeploymentIngestResult>(
            covered,
            nameof(DaemonClient.IngestDeploymentAsync),
            new IngestDeploymentCall(ingestDeployment, "key-ingest-deployment"),
            client => client.IngestDeploymentAsync(ingestDeployment, "key-ingest-deployment"));

        var purgeDeployment = new DeploymentPurgeCommand(
            "inst-1", consent, "game-A", Force: true);
        await StartCaseAsync<ContentDeploymentResult>(
            covered,
            nameof(DaemonClient.PurgeDeploymentAsync),
            new PurgeDeploymentCall(purgeDeployment, "key-purge-deployment"),
            client => client.PurgeDeploymentAsync(purgeDeployment, "key-purge-deployment"));

        var applyPack = new PackApplyCommand(
            "game-A", "inst-1", "pack-1", consent, Generation: "gen-2", AllowNetwork: false);
        await StartCaseAsync<ContentPackResult>(
            covered,
            nameof(DaemonClient.ApplyPackAsync),
            new ApplyPackCall(applyPack, "key-apply-pack"),
            client => client.ApplyPackAsync(applyPack, "key-apply-pack"));

        var pinPack = new PackPinCommand("game-A", "inst-1", "pack-1", Pinned: true, consent);
        await StartCaseAsync<ContentPackResult>(
            covered,
            nameof(DaemonClient.PinPackAsync),
            new PinPackCall(pinPack, "key-pin-pack"),
            client => client.PinPackAsync(pinPack, "key-pin-pack"));

        var rollbackPack = new PackRollbackCommand(
            "game-A", "inst-1", "pack-1", consent, Generation: "gen-3");
        await StartCaseAsync<ContentPackResult>(
            covered,
            nameof(DaemonClient.RollbackPackAsync),
            new RollbackPackCall(rollbackPack, "key-rollback-pack"),
            client => client.RollbackPackAsync(rollbackPack, "key-rollback-pack"));

        var checkContentUpdate = new ContentUpdateCheckCommand("game-A", "inst-1", consent);
        await StartCaseAsync<ContentUpdateCheckOutcome>(
            covered,
            nameof(DaemonClient.CheckContentUpdateAsync),
            new CheckContentUpdateCall(checkContentUpdate, "key-check-content-update"),
            client => client.CheckContentUpdateAsync(
                checkContentUpdate, "key-check-content-update"));

        var applyContentUpdate = new ContentUpdateApplyCommand("game-A", "inst-1", consent);
        await StartCaseAsync<ContentUpdateResult>(
            covered,
            nameof(DaemonClient.ApplyContentUpdateAsync),
            new ApplyContentUpdateCall(applyContentUpdate, "key-apply-content-update"),
            client => client.ApplyContentUpdateAsync(
                applyContentUpdate, "key-apply-content-update"));

        var startLogin = new AccountLoginCommand("offline", "Name", "user@example");
        await StartCaseAsync<AccountLoginOutcome>(
            covered,
            nameof(DaemonClient.StartLoginAsync),
            new StartLoginCall(startLogin, singleStepLoginConsent, "key-start-login"),
            client => client.StartLoginAsync(
                startLogin, singleStepLoginConsent, "key-start-login"));

        await StartCaseAsync<AccountRefreshOutcome>(
            covered,
            nameof(DaemonClient.RefreshAccountAsync),
            new RefreshAccountCall("account-1", singleStepLoginConsent, "key-refresh-account"),
            client => client.RefreshAccountAsync(
                "account-1", singleStepLoginConsent, "key-refresh-account"));

        await StartCaseAsync<AccountRemoveOutcome>(
            covered,
            nameof(DaemonClient.RemoveAccountAsync),
            new RemoveAccountCall("account-1", consent, "key-remove-account"),
            client => client.RemoveAccountAsync("account-1", consent, "key-remove-account"));

        var installModule = new ModuleInstallRequest("external-sample", Version: "2.0.0");
        var installConsent = new ConsentGrant(
            "module-plan", "module-hash", [EffectKind.Write, EffectKind.Network, EffectKind.Execute]);
        await StartCaseAsync<ModuleInstallOutcome>(
            covered,
            nameof(DaemonClient.InstallModuleAsync),
            new InstallModuleCall(installModule, installConsent, "key-install-module"),
            client => client.InstallModuleAsync(installModule, installConsent, "key-install-module"));

        var surfaceInstall = ProtocolTestData.SurfaceInstall();
        await StartCaseAsync<bool>(
            covered,
            nameof(DaemonClient.InstallSurfacePackageAsync),
            new InstallSurfacePackageCall(surfaceInstall, consent, "key-install-surface"),
            client => client.InstallSurfacePackageAsync(
                surfaceInstall, consent, "key-install-surface"));

        var surfaceForm = ProtocolTestData.SurfaceForm();
        await StartCaseAsync<bool>(
            covered,
            nameof(DaemonClient.SubmitSurfaceFormAsync),
            new SubmitSurfaceFormCall(surfaceForm, consent, "key-submit-surface-form"),
            client => client.SubmitSurfaceFormAsync(
                surfaceForm, consent, "key-submit-surface-form"));

        var unsandboxedConsent = new ConsentGrant(
            "module-plan", "module-hash", [EffectKind.Write, EffectKind.Execute]);
        await StartCaseAsync<ModuleUnsandboxedOutcome>(
            covered,
            nameof(DaemonClient.GrantModuleUnsandboxedAsync),
            new GrantModuleUnsandboxedCall("external-sample", unsandboxedConsent, "key-grant-module"),
            client => client.GrantModuleUnsandboxedAsync(
                "external-sample", unsandboxedConsent, "key-grant-module"));
        await StartCaseAsync<ModuleUnsandboxedOutcome>(
            covered,
            nameof(DaemonClient.RevokeModuleUnsandboxedAsync),
            new RevokeModuleUnsandboxedCall("external-sample", unsandboxedConsent, "key-revoke-module"),
            client => client.RevokeModuleUnsandboxedAsync(
                "external-sample", unsandboxedConsent, "key-revoke-module"));
    }

    private static ModuleUnsandboxedPlanView UnsandboxedPlan(string action) =>
        new(
            $"module.unsandboxed.{action}:0123456789abcdef",
            "plan-hash",
            true,
            [
                new Effect(EffectKind.Write, "module:external-sample/unsandboxed-grant"),
                new Effect(EffectKind.Execute, "module:external-sample/activation"),
            ],
            [EffectKind.Write, EffectKind.Execute],
            [],
            action,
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
            "profile:/tmp/rook-profile",
            "official-guest",
            "publisher-registry",
            "guest",
            "none",
            null,
            null,
            null,
            null,
            ["trusted code"],
            ["warning"]);

    private static async Task RunSpecialMappingsAsync(List<string> covered)
    {
        // Typed outcome read.
        {
            covered.Add(nameof(DaemonClient.GetOperationOutcomeAsync));
            await using var daemon = new TestDaemon();
            var contract = OperationResultContracts.For(typeof(int));
            var expectedCall = new GetOperationOutcomeCall("op-outcome", contract);
            DaemonCall? received = null;
            daemon.CallHandler = async (connection, call, correlation, ct) =>
            {
                received = call;
                await connection.SendReplyAsync(
                    correlation,
                    ClientTestData.OutcomeReply<int>(
                        "op-outcome",
                        OperationStatus.Succeeded,
                        new Int32Value(77),
                        contract),
                    ct);
            };
            await using var client = daemon.CreateClient();
            var outcome = await client.GetOperationOutcomeAsync<int>("op-outcome")
                .WaitAsync(Timeout);
            AssertSameCall(received, expectedCall);
            outcome.Should().NotBeNull();
            outcome!.OperationId.Should().Be("op-outcome");
            outcome.Status.Should().Be(OperationStatus.Succeeded);
            outcome.Value.Should().Be(77);
        }

        // Operation event stream open.
        {
            covered.Add(nameof(DaemonClient.WatchOperationAsync));
            await using var daemon = new TestDaemon();
            DaemonCall? received = null;
            daemon.CallHandler = async (connection, call, correlation, ct) =>
            {
                received = call;
                var stream = connection.NextStreamId();
                await connection.OpenStreamAsync(correlation, stream, ct);
                await connection.SendOperationEventAsync(
                    stream,
                    new OperationLogEvent(
                        "op-watch", 5, ClientTestData.At, "info", "line"),
                    ct);
                await connection.SendStreamEndAsync(stream, ct);
            };
            await using var client = daemon.CreateClient();
            using var cts = new CancellationTokenSource(Timeout);
            var events = new List<OperationEvent>();
            await foreach (var evt in client.WatchOperationAsync("op-watch", 4, cts.Token))
                events.Add(evt);
            AssertSameCall(received, new WatchOperationCall("op-watch", 4));
            var delivered = events.Should().ContainSingle().Subject;
            delivered.Should().BeOfType<OperationLogEvent>();
            delivered.Sequence.Should().Be(5);
        }

        // State event stream open with filter.
        {
            covered.Add(nameof(DaemonClient.WatchStateAsync));
            await using var daemon = new TestDaemon();
            var cursor = new StateCursor(3, "catalog-1", "epoch-1");
            var filter = new StateQuery(["settings"], "game-A", "inst-1");
            DaemonCall? received = null;
            daemon.CallHandler = async (connection, call, correlation, ct) =>
            {
                received = call;
                var stream = connection.NextStreamId();
                await connection.OpenStreamAsync(correlation, stream, ct);
                await connection.SendStateEventAsync(
                    stream,
                    new DomainChangedEvent(4, ClientTestData.At, "settings")
                    {
                        DaemonEpoch = "epoch-1",
                    },
                    ct);
                await connection.SendStreamEndAsync(stream, ct);
            };
            await using var client = daemon.CreateClient();
            using var cts = new CancellationTokenSource(Timeout);
            var events = new List<StateEvent>();
            await foreach (var evt in client.WatchStateAsync(cursor, filter, cts.Token))
                events.Add(evt);
            AssertSameCall(received, new WatchStateCall(cursor, filter));
            var delivered = events.Should().ContainSingle().Subject;
            delivered.Revision.Should().Be(4);
            delivered.Should().BeOfType<DomainChangedEvent>();
        }
    }

    private static async Task ReplyCaseAsync<TReply, TResult>(
        List<string> covered,
        string methodName,
        DaemonCall expectedCall,
        TReply reply,
        Func<DaemonClient, Task<TResult>> invoke,
        TResult expected)
        where TReply : DaemonReply
    {
        covered.Add(methodName);
        await using var daemon = new TestDaemon();
        DaemonCall? received = null;
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            received = call;
            await connection.SendReplyAsync(correlation, reply, ct);
        };
        await using var client = daemon.CreateClient();

        var result = await invoke(client).WaitAsync(Timeout);

        AssertSameCall(received, expectedCall, string.Format("{0} must send its mapped call", methodName));
        if (expected is null || typeof(TResult).IsValueType || expected is string)
            result.Should().Be(expected, "{0} must project the reply", methodName);
        else
            result.Should().BeEquivalentTo(expected, "{0} must project the reply", methodName);
    }

    private static async Task StartCaseAsync<T>(
        List<string> covered,
        string methodName,
        DaemonCall expectedCall,
        Func<DaemonClient, Task<OperationHandle<T>>> invoke)
    {
        covered.Add(methodName);
        await using var daemon = new TestDaemon();
        DaemonCall? received = null;
        var operationId = "op-" + methodName;
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            received = call;
            await connection.SendReplyAsync(
                correlation,
                new OperationStartedReply(
                    operationId,
                    AlreadyRunning: true,
                    ClientTestData.Summary(operationId)),
                ct);
        };
        await using var client = daemon.CreateClient();

        var handle = await invoke(client).WaitAsync(Timeout);

        AssertSameCall(received, expectedCall, string.Format("{0} must send its mapped call", methodName));
        handle.OperationId.Should().Be(operationId);
        handle.AlreadyRunning.Should().BeTrue();
        daemon.Calls.Should().NotContain(
            call => call is GetOperationOutcomeCall,
            "{0} must not eagerly issue an outcome read",
            methodName);
    }

    private static void AssertSameCall(DaemonCall? received, DaemonCall expected, string? because = null)
    {
        received.Should().NotBeNull(because);
        received!.GetType().Should().Be(expected.GetType(), because);
        JsonSerializer.Serialize(received, DaemonProtocolJsonContext.Default.DaemonCall)
            .Should().Be(
                JsonSerializer.Serialize(expected, DaemonProtocolJsonContext.Default.DaemonCall),
                because);
    }

    private static T Raw<T>()
        where T : class =>
        (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static ContentProfile Profile() =>
        new("game-A", "inst-1", "Profile", GameVersion: null, [], new ContentPolicy());

    private static ContentPackage Package() =>
        new("pkg-1", "Package One", "mod", "1.0.0", "modifold", "Package summary");
}
