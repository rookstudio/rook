using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Application;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.App.Views;
using Rook.Desktop.App.Views.Dialogs;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class ModulesUnsandboxedHeadlessTests
{
    private static readonly StateStamp Stamp = new("gen-1", 0, "epoch-1");

    private static ModuleInfo Module(string id = "sample-game", string version = "1.2.3") =>
        new(
            Id: id,
            Version: version,
            Kind: "extension",
            Distribution: "registry",
            Execution: "in-process",
            Origin: "user",
            Root: "/user/modules",
            Directory: "/user/modules/" + id,
            Entry: id + ".dll",
            Assembly: "Sample.Module.dll",
            Signed: true,
            Verification: "verified",
            Permissions: ["filesystem:read"],
            Settings: [],
            Capabilities: ["sample:status"],
            Games: [],
            Health: new ModuleHealthState(
                id,
                "loaded",
                [],
                new Dictionary<string, string>(StringComparer.Ordinal)));

    private static ModuleAuditSummary Audit() =>
        new(
            Healthy: true,
            Errors: [],
            Notes: [],
            Revocation: "none",
            TrustStore: "test",
            TrustStorePath: "/trust",
            TrustRecords: 0);

    private static ModuleUnsandboxedPlanView Plan(
        string action = "grant",
        string? planId = null,
        string planHash = "unsandboxed-plan-hash-1",
        bool canApply = true,
        string? refusalCode = null,
        string? refusalMessage = null,
        IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(
            planId ?? $"module.unsandboxed.{action}:plan-1",
            planHash,
            canApply,
            [
                new Effect(EffectKind.Write, "module:sample-game/unsandboxed-grant"),
                new Effect(EffectKind.Execute, "module:sample-game/activation"),
            ],
            [EffectKind.Write, EffectKind.Execute],
            diagnostics ?? [],
            action,
            "sample-game",
            "1.2.3",
            new string('a', 64),
            new string('b', 64),
            new string('c', 64),
            "Sample.Module.dll",
            "signed",
            "publisher-1",
            new string('d', 64),
            "linux-x64",
            "profile:/tmp/rook",
            "official-guest",
            "publisher-registry",
            "guest",
            action == "revoke" ? "active" : "none",
            action == "revoke" ? "grant-1" : null,
            action == "revoke"
                ? new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)
                : null,
            refusalCode,
            refusalMessage,
            ["Unsandboxed execution runs with the launcher user's full rights."],
            ["preview warning"]);

    private static ModuleUnsandboxedOutcome Outcome(
        string action = "grant",
        bool granted = true,
        bool revoked = false,
        bool restartRequired = false,
        string state = "active",
        IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(
            action,
            "sample-game",
            "1.2.3",
            granted,
            revoked,
            "grant-1",
            state,
            Changed: true,
            Activated: granted,
            restartRequired,
            CatalogGeneration: "gen-2",
            ReloadDiagnostics: diagnostics ?? [],
            Warnings: ["outcome warning"]);

    private static void ConfigureCatalog(ScriptedApplicationApi api)
    {
        api.QueryModules = (_, _) => Task.FromResult(new ModulesPage(
            [Module()],
            null,
            Stamp.CatalogGeneration,
            Stamp.Revision,
            Stamp.DaemonEpoch,
            "permissive",
            "/user/modules",
            [],
            Audit(),
            [],
            [],
            true,
            WorkspaceTestData.At));
        api.GetModule = (id, _) => Task.FromResult(new ModuleDetail(
            Module(id),
            "permissive",
            Audit(),
            [],
            true,
            Stamp.CatalogGeneration,
            Stamp.Revision)
        {
            DaemonEpoch = Stamp.DaemonEpoch,
        });
    }

    private static async Task<UiTestHost> OpenModulesAsync(
        ScriptedApplicationApi api,
        bool detailed = true)
    {
        var host = await UiTestHost.CreateAsync(api);
        if (detailed)
            await host.EnableDetailedReviewAsync();
        host.ViewModel.NavigateModulesCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastModulesActivation,
            () => host.ViewModel.IsModulesActive
                && host.ViewModel.Modules.HasLoadedInstalled
                && host.ViewModel.Modules.InstalledModules.Count == 1);
        await host.ViewModel.Modules.SelectModuleAsync("sample-game");
        await host.PumpUntilAsync(() => host.ViewModel.Modules.HasSelectedModule);
        return host;
    }

    private static async Task<ConsentDialogViewModel> OpenUnsandboxedDialogAsync(
        UiTestHost host,
        bool revoke = false)
    {
        if (revoke)
            host.ViewModel.Modules.RequestUnsandboxedRevokeCommand.Execute(null);
        else
            host.ViewModel.Modules.RequestUnsandboxedGrantCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        var dialog = host.ViewModel.ConsentDialog!;
        await dialog.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        await host.PumpUntilAsync(() => !dialog.IsBusy);
        return dialog;
    }

    private static IReadOnlyList<string> RenderedTexts(Control view) =>
        view.GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(block => block.Text ?? string.Empty)
            .Where(text => text.Length > 0)
            .ToArray();

    private static ConsentDialog FindConsentDialog(UiTestHost host)
    {
        host.Window.Should().NotBeNull();
        return host.Window!.GetVisualDescendants()
            .OfType<ConsentDialog>()
            .Single();
    }

    private static void ConfirmAll(ConsentDialogViewModel dialog)
    {
        foreach (var grant in dialog.Grants)
            grant.IsConfirmed = true;
        dialog.IsPlanHashAcknowledged = true;
    }

    [AvaloniaFact]
    public async Task Grant_plan_shows_all_fields_requires_hash_and_grants_applies_and_refreshes()
    {
        var api = new ScriptedApplicationApi();
        var plan = Plan();
        var outcome = Outcome();
        var feed = new OperationFeed();
        var queryReads = 0;
        api.QueryModules = (_, _) =>
        {
            queryReads++;
            return Task.FromResult(new ModulesPage(
                [Module()],
                null,
                Stamp.CatalogGeneration,
                Stamp.Revision,
                Stamp.DaemonEpoch,
                "permissive",
                "/user/modules",
                [],
                Audit(),
                [],
                [],
                true,
                WorkspaceTestData.At));
        };
        api.GetModule = (id, _) => Task.FromResult(new ModuleDetail(
            Module(id),
            "permissive",
            Audit(),
            [],
            true,
            Stamp.CatalogGeneration,
            Stamp.Revision)
        {
            DaemonEpoch = Stamp.DaemonEpoch,
        });
        var planCalls = 0;
        string? plannedModuleId = null;
        var grantCalls = 0;
        string? grantedModuleId = null;
        ConsentGrant? capturedGrant = null;
        string? capturedKey = null;
        api.PlanModuleUnsandboxedGrant = (moduleId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            planCalls++;
            plannedModuleId = moduleId;
            return Task.FromResult(plan);
        };
        api.GrantModuleUnsandboxed = (moduleId, grant, key, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            grantCalls++;
            grantedModuleId = moduleId;
            capturedGrant = grant;
            capturedKey = key;
            return Task.FromResult(Handle(
                "op-unsandboxed-grant",
                (after, token) => feed.Watch("op-unsandboxed-grant", after, token)));
        };
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            new OperationSummary(
                id,
                "Grant unsandboxed execution to sample-game",
                "module.unsandboxed.grant",
                OperationStatus.Running,
                0,
                null,
                WorkspaceTestData.At,
                null,
                0));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<ModuleUnsandboxedOutcome>(
                id,
                OperationStatus.Succeeded,
                outcome,
                null,
                []));

        await using var host = await OpenModulesAsync(api);
        try
        {
            var dialog = await OpenUnsandboxedDialogAsync(host);

            plannedModuleId.Should().Be("sample-game");
            planCalls.Should().Be(1);
            dialog.Title.Should().Be("Grant unsandboxed execution to sample-game");
            dialog.UnsandboxedPlan.Should().BeSameAs(plan);
            dialog.HasUnsandboxedPlan.Should().BeTrue();
            dialog.RequiresPlanHashAcknowledgement.Should().BeTrue();
            dialog.ShowPlanHashAcknowledgement.Should().BeTrue();
            dialog.PlanHashAcknowledgementText.Should().Contain(plan.PlanHash);
            dialog.PlanId.Should().Be(plan.PlanId);
            dialog.PlanHash.Should().Be(plan.PlanHash);
            dialog.Effects.Should().HaveCount(2);
            dialog.Grants.Select(item => item.KindToken).Should().Equal("write", "execute");
            dialog.Grants.Should().OnlyContain(item => !item.IsConfirmed);
            dialog.IsPlanHashAcknowledged.Should().BeFalse();
            dialog.CanApply.Should().BeFalse();
            dialog.ApplyCommand.CanExecute(null).Should().BeFalse();

            dialog.UnsandboxedFacts.Select(fact => fact.Label).Should().Contain(
            [
                "Action",
                "Module id",
                "Version",
                "Can apply",
                "Canonical descriptor digest",
                "Tree digest",
                "Package SHA-256",
                "Assembly",
                "Verification",
                "Signer id",
                "Signer SHA-256",
                "Platform RID",
                "Profile scope",
                "Placement policy",
                "Role",
                "Placement",
                "Grant state",
                "Grant id",
                "Grant expires at",
                "Refusal code",
                "Refusal message",
            ]);
            dialog.UnsandboxedFacts.Should().Contain(fact =>
                fact.Label == "Action" && fact.Value == "grant");
            dialog.UnsandboxedFacts.Should().Contain(fact =>
                fact.Label == "Canonical descriptor digest" && fact.Value == plan.CanonicalDescriptorDigest);
            dialog.UnsandboxedFacts.Should().Contain(fact =>
                fact.Label == "Tree digest" && fact.Value == plan.TreeDigest);
            dialog.UnsandboxedFacts.Should().Contain(fact =>
                fact.Label == "Package SHA-256" && fact.Value == plan.PackageSha256);
            dialog.UnsandboxedFacts.Should().Contain(fact =>
                fact.Label == "Signer SHA-256" && fact.Value == plan.SignerSha256);
            dialog.UnsandboxedRisks.Should().Equal(plan.Risks);
            dialog.UnsandboxedWarnings.Should().Equal(plan.Warnings);

            var consentView = FindConsentDialog(host);
            var consentTexts = RenderedTexts(consentView);
            consentTexts.Should().Contain(
            [
                plan.PlanId,
                plan.PlanHash,
                plan.CanonicalDescriptorDigest,
                plan.TreeDigest,
                plan.PackageSha256,
                plan.Assembly,
                plan.Verification,
                "publisher-1",
                plan.SignerSha256,
                "linux-x64",
                "profile:/tmp/rook",
                "official-guest",
                "publisher-registry",
                "guest",
                plan.Risks[0],
                plan.Warnings[0],
                "Explicit plan-hash acknowledgement",
            ]);
            consentTexts.Should().Contain(text => text.Contains(plan.PlanHash));

            dialog.Grants[0].IsConfirmed = true;
            dialog.CanApply.Should().BeFalse("partial confirmation must not enable apply");
            dialog.Grants[1].IsConfirmed = true;
            dialog.CanApply.Should().BeFalse("plan-hash acknowledgement is still required");
            dialog.IsPlanHashAcknowledged = true;
            dialog.CanApply.Should().BeTrue();
            dialog.ApplyCommand.CanExecute(null).Should().BeTrue();

            await dialog.ApplyAsync();
            await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);

            planCalls.Should().Be(1, "apply reuses the reviewed plan and never auto-replans");
            grantCalls.Should().Be(1);
            grantedModuleId.Should().Be("sample-game");
            capturedKey.Should().NotBeNullOrWhiteSpace();
            capturedGrant.Should().NotBeNull();
            capturedGrant!.PlanId.Should().Be(plan.PlanId);
            capturedGrant.PlanHash.Should().Be(plan.PlanHash);
            capturedGrant.Granted.Should().Equal(EffectKind.Write, EffectKind.Execute);

            var session = host.Shell.Operations.GetSession("op-unsandboxed-grant");
            session.Should().NotBeNull();
            host.ViewModel.OperationDock.Items.Should().Contain(item =>
                item.OperationId == "op-unsandboxed-grant");

            // A second confirmation cannot duplicate the operation already handed off.
            await dialog.ApplyCommand.ExecuteAsync(null);
            grantCalls.Should().Be(1);

            feed.Emit(new OperationFinishedEvent(
                "op-unsandboxed-grant",
                1,
                WorkspaceTestData.At,
                OperationStatus.Succeeded,
                "granted",
                null,
                null,
                []));
            await host.PumpUntilAsync(() =>
                host.ViewModel.Modules.HasLastUnsandboxedResult
                && queryReads >= 2);
            var result = host.ViewModel.Modules.LastUnsandboxedResult!;
            result.Action.Should().Be("grant");
            result.Granted.Should().BeTrue();
            result.Revoked.Should().BeFalse();
            result.State.Should().Be("active");
            result.RestartRequired.Should().BeFalse();
            host.ViewModel.Modules.LastUnsandboxedOutcomeText.Should().Contain("granted");
            host.ViewModel.Modules.LastUnsandboxedOutcomeText.Should().Contain("state active");
            var moduleView = host.Window!.GetVisualDescendants().OfType<ModulesView>().Single();
            await host.PumpAsync();
            RenderedTexts(moduleView).Should().Contain("Last unsandboxed module action");
            RenderedTexts(moduleView).Should().Contain(host.ViewModel.Modules.LastUnsandboxedOutcomeText);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Revoke_reload_failure_preserves_durable_tombstone_outcome_and_refreshes()
    {
        var api = new ScriptedApplicationApi();
        var plan = Plan(
            action: "revoke",
            planId: "module.unsandboxed.revoke:plan-1",
            planHash: "unsandboxed-revoke-hash-1");
        var reloadDiagnostic = new ApiDiagnostic(
            ModuleErrorCodes.UnsandboxedReloadFailed,
            ApiSeverity.Error,
            "The unsandboxed grant was revoked durably, but the generation reload failed; the previous generation stays current until restart.");
        var outcome = Outcome(
            action: "revoke",
            granted: false,
            revoked: true,
            restartRequired: true,
            state: "revoked",
            diagnostics: [reloadDiagnostic]);
        var error = new ApiError(
            ModuleErrorCodes.UnsandboxedReloadFailed,
            reloadDiagnostic.Message,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["moduleId"] = "sample-game",
                ["revoked"] = "true",
                ["restartRequired"] = "true",
            },
            [reloadDiagnostic]);
        var feed = new OperationFeed();
        var queryReads = 0;
        api.QueryModules = (_, _) =>
        {
            queryReads++;
            return Task.FromResult(new ModulesPage(
                [Module()],
                null,
                Stamp.CatalogGeneration,
                Stamp.Revision,
                Stamp.DaemonEpoch,
                "permissive",
                "/user/modules",
                [],
                Audit(),
                [],
                [],
                true,
                WorkspaceTestData.At));
        };
        api.GetModule = (id, _) => Task.FromResult(new ModuleDetail(
            Module(id),
            "permissive",
            Audit(),
            [],
            true,
            Stamp.CatalogGeneration,
            Stamp.Revision)
        {
            DaemonEpoch = Stamp.DaemonEpoch,
        });
        var planCalls = 0;
        var revokeCalls = 0;
        ConsentGrant? capturedGrant = null;
        api.PlanModuleUnsandboxedRevoke = (moduleId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            planCalls++;
            moduleId.Should().Be("sample-game");
            return Task.FromResult(plan);
        };
        api.RevokeModuleUnsandboxed = (moduleId, grant, key, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            revokeCalls++;
            moduleId.Should().Be("sample-game");
            capturedGrant = grant;
            return Task.FromResult(Handle(
                "op-unsandboxed-revoke",
                (after, token) => feed.Watch("op-unsandboxed-revoke", after, token)));
        };
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            new OperationSummary(
                id,
                "Revoke unsandboxed execution from sample-game",
                "module.unsandboxed.revoke",
                OperationStatus.Running,
                0,
                null,
                WorkspaceTestData.At,
                null,
                0));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<ModuleUnsandboxedOutcome>(
                id,
                OperationStatus.Failed,
                outcome,
                error,
                [reloadDiagnostic]));

        await using var host = await OpenModulesAsync(api);
        try
        {
            var dialog = await OpenUnsandboxedDialogAsync(host, revoke: true);

            planCalls.Should().Be(1);
            dialog.Title.Should().Be("Revoke unsandboxed grant from sample-game");
            dialog.UnsandboxedPlan.Should().BeSameAs(plan);
            dialog.UnsandboxedPlan!.Action.Should().Be("revoke");
            dialog.Grants.Select(item => item.KindToken).Should().Equal("write", "execute");
            dialog.CanApply.Should().BeFalse();
            ConfirmAll(dialog);
            dialog.CanApply.Should().BeTrue();

            await dialog.ApplyAsync();
            await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);

            revokeCalls.Should().Be(1);
            capturedGrant!.PlanId.Should().Be(plan.PlanId);
            capturedGrant.PlanHash.Should().Be(plan.PlanHash);
            capturedGrant.Granted.Should().Equal(EffectKind.Write, EffectKind.Execute);

            feed.Emit(new OperationFinishedEvent(
                "op-unsandboxed-revoke",
                1,
                WorkspaceTestData.At,
                OperationStatus.Failed,
                "reload failed",
                error,
                null,
                [reloadDiagnostic]));
            await host.PumpUntilAsync(() =>
                host.ViewModel.Modules.HasLastUnsandboxedResult
                && queryReads >= 2);

            var result = host.ViewModel.Modules.LastUnsandboxedResult!;
            result.IsRevoke.Should().BeTrue();
            result.Revoked.Should().BeTrue();
            result.Granted.Should().BeFalse();
            result.State.Should().Be("revoked");
            result.RestartRequired.Should().BeTrue();
            result.Activated.Should().BeFalse();
            result.ErrorCode.Should().Be(ModuleErrorCodes.UnsandboxedReloadFailed);
            result.ErrorMessage.Should().Contain("revoked durably");
            result.Summary.Should().Contain("revoked");
            result.Summary.Should().Contain("state revoked");
            result.Summary.Should().Contain("restart required");
            result.Summary.Should().Contain(ModuleErrorCodes.UnsandboxedReloadFailed);
            result.ReloadDiagnostics.Should().ContainSingle(item =>
                item.Code == ModuleErrorCodes.UnsandboxedReloadFailed);
            host.ViewModel.Modules.LastUnsandboxedOutcomeText.Should().Contain("revoked durably");

            var moduleView = host.Window!.GetVisualDescendants().OfType<ModulesView>().Single();
            await host.PumpAsync();
            var texts = RenderedTexts(moduleView);
            texts.Should().Contain("Last unsandboxed module action");
            texts.Should().Contain(host.ViewModel.Modules.LastUnsandboxedOutcomeText);
            host.ViewModel.OperationDock.Items.Should().Contain(item =>
                item.OperationId == "op-unsandboxed-revoke"
                && item.HasErrorText
                && item.ErrorText.Contains(ModuleErrorCodes.UnsandboxedReloadFailed));
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Cannot_apply_unsandboxed_plan_shows_refusal_diagnostics_and_keeps_apply_disabled()
    {
        var api = new ScriptedApplicationApi();
        var diagnostic = new ApiDiagnostic(
            ModuleErrorCodes.UnsandboxedRefused,
            ApiSeverity.Error,
            "force-guest ignores grants");
        var plan = Plan(
            canApply: false,
            refusalCode: ModuleErrorCodes.UnsandboxedForceGuest,
            refusalMessage: "force-guest ignores grants",
            diagnostics: [diagnostic]);
        ConfigureCatalog(api);
        var planCalls = 0;
        var grantCalls = 0;
        api.PlanModuleUnsandboxedGrant = (_, _) =>
        {
            planCalls++;
            return Task.FromResult(plan);
        };
        api.GrantModuleUnsandboxed = (_, _, _, _) =>
        {
            grantCalls++;
            throw new InvalidOperationException("Apply must not be called.");
        };

        await using var host = await OpenModulesAsync(api);
        try
        {
            var dialog = await OpenUnsandboxedDialogAsync(host);

            planCalls.Should().Be(1);
            dialog.PlanCannotApply.Should().BeTrue();
            dialog.IsBlocked.Should().BeTrue();
            dialog.IsStale.Should().BeFalse();
            dialog.CanApply.Should().BeFalse();
            dialog.Diagnostics.Should().ContainSingle().Which.Code.Should().Be(ModuleErrorCodes.UnsandboxedRefused);
            dialog.UnsandboxedFacts.Should().Contain(fact =>
                fact.Label == "Refusal code" && fact.Value == ModuleErrorCodes.UnsandboxedForceGuest);
            dialog.UnsandboxedFacts.Should().Contain(fact =>
                fact.Label == "Refusal message" && fact.Value == "force-guest ignores grants");
            dialog.UnsandboxedFacts.Should().Contain(fact =>
                fact.Label == "Can apply" && fact.Value == "no");
            ConfirmAll(dialog);
            dialog.CanApply.Should().BeFalse();
            dialog.ApplyCommand.CanExecute(null).Should().BeFalse();
            await dialog.ApplyAsync();
            await host.PumpAsync();
            grantCalls.Should().Be(0);
            dialog.CanApply.Should().BeFalse();

            var consentTexts = RenderedTexts(FindConsentDialog(host));
            consentTexts.Should().Contain(ModuleErrorCodes.UnsandboxedForceGuest);
            consentTexts.Should().Contain("force-guest ignores grants");
            consentTexts.Should().Contain(ModuleErrorCodes.UnsandboxedRefused);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Plan_mismatch_marks_dialog_stale_and_replan_requires_fresh_acknowledgement()
    {
        var api = new ScriptedApplicationApi();
        var planOne = Plan(
            planId: "module.unsandboxed.grant:plan-1",
            planHash: "hash-1");
        var planTwo = Plan(
            planId: "module.unsandboxed.grant:plan-2",
            planHash: "hash-2");
        ConfigureCatalog(api);
        var planCalls = 0;
        var grantCalls = 0;
        ConsentGrant? capturedGrant = null;
        api.PlanModuleUnsandboxedGrant = (_, _) =>
        {
            planCalls++;
            return Task.FromResult(planCalls == 1 ? planOne : planTwo);
        };
        api.GrantModuleUnsandboxed = (_, grant, _, _) =>
        {
            grantCalls++;
            if (grantCalls == 1)
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.ConsentPlanMismatch,
                    "The unsandboxed plan changed before mutation; re-plan and re-consent."));
            }
            capturedGrant = grant;
            return Task.FromResult(Handle(
                "op-replanned-grant",
                (after, ct) => new OperationFeed().Watch("op-replanned-grant", after, ct)));
        };

        await using var host = await OpenModulesAsync(api);
        try
        {
            var dialog = await OpenUnsandboxedDialogAsync(host);
            dialog.PlanId.Should().Be(planOne.PlanId);
            dialog.PlanHash.Should().Be("hash-1");
            ConfirmAll(dialog);
            dialog.CanApply.Should().BeTrue();

            await dialog.ApplyAsync();
            await host.PumpUntilAsync(() => dialog.IsStale && !dialog.CanApply);

            grantCalls.Should().Be(1, "a plan mismatch returns to planning without retrying apply");
            dialog.Error.Should().NotBeNull();
            dialog.Error!.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
            dialog.CanApply.Should().BeFalse();
            dialog.ApplyCommand.CanExecute(null).Should().BeFalse();

            await dialog.PlanAsync();
            await host.PumpUntilAsync(() =>
                dialog.PlanId == planTwo.PlanId
                && dialog.PlanHash == "hash-2"
                && dialog.NeedsConsent
                && !dialog.IsBusy
                && !dialog.IsStale);
            planCalls.Should().Be(2);
            dialog.IsPlanHashAcknowledged.Should().BeFalse();
            dialog.Grants.Should().OnlyContain(item => !item.IsConfirmed);
            dialog.CanApply.Should().BeFalse();
            ConfirmAll(dialog);
            dialog.CanApply.Should().BeTrue();
            await dialog.ApplyAsync();
            await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);

            grantCalls.Should().Be(2);
            capturedGrant!.PlanId.Should().Be(planTwo.PlanId);
            capturedGrant.PlanHash.Should().Be("hash-2");
            capturedGrant.Granted.Should().Equal(EffectKind.Write, EffectKind.Execute);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task State_change_marks_unsandboxed_dialog_stale_and_disables_apply()
    {
        var api = new ScriptedApplicationApi();
        var plan = Plan();
        ConfigureCatalog(api);
        var grantCalls = 0;
        api.PlanModuleUnsandboxedGrant = (_, _) => Task.FromResult(plan);
        api.GrantModuleUnsandboxed = (_, _, _, _) =>
        {
            grantCalls++;
            throw new InvalidOperationException("Stale Apply must not reach the host.");
        };

        await using var host = await OpenModulesAsync(api);
        try
        {
            var dialog = await OpenUnsandboxedDialogAsync(host);
            ConfirmAll(dialog);
            dialog.CanApply.Should().BeTrue();

            await host.EmitStateAndPumpAsync(new DomainChangedEvent(
                1,
                WorkspaceTestData.At,
                "modules",
                "sample-game")
            {
                DaemonEpoch = Stamp.DaemonEpoch,
            });
            await host.PumpUntilAsync(() =>
                dialog.IsStale
                && dialog.StaleReason == "state.changed"
                && !dialog.CanApply);
            dialog.ApplyCommand.CanExecute(null).Should().BeFalse();
            await dialog.ApplyAsync();
            await host.PumpAsync();
            grantCalls.Should().Be(0);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Missing_unsandboxed_capability_is_reported_and_apply_stays_disabled()
    {
        var api = new ScriptedApplicationApi();
        ConfigureCatalog(api);

        await using var host = await OpenModulesAsync(api);
        try
        {
            var dialog = await OpenUnsandboxedDialogAsync(host);

            dialog.Error.Should().NotBeNull();
            dialog.Error!.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
            dialog.Error.Message.Should().Contain("unsandboxed grants");
            dialog.UnsandboxedPlan.Should().BeNull();
            dialog.HasUnsandboxedPlan.Should().BeFalse();
            dialog.CanApply.Should().BeFalse();
            dialog.ApplyCommand.CanExecute(null).Should().BeFalse();
            var consentTexts = RenderedTexts(FindConsentDialog(host));
            consentTexts.Should().Contain(ApiErrorCodes.CapabilityUnavailable);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Simple_default_unsandboxed_grant_names_module_risk_permissions_and_requires_deliberate_confirm()
    {
        var api = new ScriptedApplicationApi();
        var plan = Plan();
        var outcome = Outcome();
        var feed = new OperationFeed();
        var grantCalls = 0;
        ConsentGrant? capturedGrant = null;
        ConfigureCatalog(api);
        api.PlanModuleUnsandboxedGrant = (moduleId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            moduleId.Should().Be("sample-game");
            return Task.FromResult(plan);
        };
        api.GrantModuleUnsandboxed = (moduleId, grant, key, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            grantCalls++;
            capturedGrant = grant;
            return Task.FromResult(Handle(
                "op-simple-unsandboxed",
                (after, token) => feed.Watch("op-simple-unsandboxed", after, token)));
        };
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            new OperationSummary(
                id,
                "Grant unsandboxed execution to sample-game",
                "module.unsandboxed.grant",
                OperationStatus.Running,
                0,
                null,
                WorkspaceTestData.At,
                null,
                0));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<ModuleUnsandboxedOutcome>(
                id,
                OperationStatus.Succeeded,
                outcome,
                null,
                []));

        await using var host = await OpenModulesAsync(api, detailed: false);
        try
        {
            var dialog = await OpenUnsandboxedDialogAsync(host);
            dialog.DetailedReview.Should().BeFalse();
            dialog.ShowSimpleConfirmation.Should().BeTrue();
            dialog.ShowSimpleError.Should().BeFalse();
            dialog.SimpleActionLabel.Should().Be("Allow full access");
            dialog.SimpleMessage.Should().Contain("sample-game")
                .And.Contain("full access")
                .And.Contain("change files and saved data")
                .And.Contain("run its code")
                .And.Contain(plan.Risks[0]);
            dialog.SimpleConfirmCommand.CanExecute(null).Should().BeTrue();
            grantCalls.Should().Be(0, "an unsandboxed grant is never direct");

            await dialog.SimpleConfirmCommand.ExecuteAsync();
            await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);
            grantCalls.Should().Be(1);
            capturedGrant.Should().NotBeNull();
            capturedGrant!.PlanId.Should().Be(plan.PlanId);
            capturedGrant.PlanHash.Should().Be(plan.PlanHash);
            capturedGrant.Granted!.OrderBy(kind => kind).Should().Equal(EffectKind.Write, EffectKind.Execute);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    private static OperationHandle<ModuleUnsandboxedOutcome> Handle(
        string operationId,
        Func<long, CancellationToken, IAsyncEnumerable<OperationEvent>> watch) =>
        new(
            operationId,
            alreadyRunning: false,
            _ => throw new InvalidOperationException("WaitAsync must stay lazy."),
            watch);
}
