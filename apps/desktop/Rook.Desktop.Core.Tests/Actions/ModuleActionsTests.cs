using FluentAssertions;
using Re.Application;
using Re.Product.Api;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Actions;

public sealed class ModuleActionsTests
{
    private static ModuleInstallPlanView Plan() =>
        new(
            "module.install:0123456789abcdef",
            "module-plan-hash",
            true,
            [
                new Effect(EffectKind.Network, "module:external-sample/registry"),
                new Effect(EffectKind.Write, "module:external-sample/store"),
                new Effect(EffectKind.Execute, "module:external-sample/activation"),
            ],
            [EffectKind.Write, EffectKind.Network, EffectKind.Execute],
            [],
            "external-sample",
            "1.0.0",
            new string('a', 64),
            OfficialAddon: true,
            AlreadyInstalled: false,
            InstalledVersion: null,
            Warnings: ["registry warning"]);

    private static ModuleInstallOutcome Outcome() =>
        new(
            "external-sample",
            "1.0.0",
            null,
            Installed: true,
            Changed: true,
            Activated: true,
            RestartRequired: false,
            OfficialAddon: true,
            CatalogGeneration: "gen-2",
            ReloadDiagnostics:
            [
                new ApiDiagnostic(
                    "module.install.reload-completed",
                    ApiSeverity.Info,
                    "Catalog generation 'gen-2' was published."),
            ],
            Warnings: ["installed warning"]);

    [Fact]
    public async Task Module_install_plan_review_apply_and_terminal_outcome_lifecycle()
    {
        var api = new ScriptedApplicationApi();
        var request = new ModuleInstallRequest("external-sample", Version: "1.0.0");
        var plan = Plan();
        var outcome = Outcome();
        var feed = new OperationFeed();
        ModuleInstallRequest? plannedRequest = null;
        ModuleInstallRequest? installedRequest = null;
        ConsentGrant? capturedGrant = null;
        string? capturedKey = null;
        api.PlanModuleInstall = (value, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            plannedRequest = value;
            return Task.FromResult(plan);
        };
        api.InstallModule = (value, grant, key, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            installedRequest = value;
            capturedGrant = grant;
            capturedKey = key;
            return Task.FromResult(ActionTestSupport.Handle<ModuleInstallOutcome>(
                "op-module-install",
                (after, token) => feed.Watch("op-module-install", after, token)));
        };
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Install module", "module.install"));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<ModuleInstallOutcome>(
                id,
                OperationStatus.Succeeded,
                outcome,
                null,
                []));

        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new ModuleActionsViewModel(
            api, new PlanConsentCoordinator(), board);
        using var action = actions.CreateInstall(request);

        action.Phase.Should().Be(DesktopActionPhase.Idle);
        action.CanPlan.Should().BeTrue();
        var review = await action.PlanAsync();
        review.Should().NotBeNull();
        review!.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        plannedRequest.Should().Be(request);
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.Plan.Should().BeSameAs(plan);
        action.Effects.Should().Contain(effect => effect.Kind == EffectKind.Execute);
        action.RequiredGrants.Should().Equal(
            EffectKind.Write, EffectKind.Network, EffectKind.Execute);

        var rejected = await action.ApplyAsync(new PlanApproval(true, [EffectKind.Write]));
        rejected.Should().BeNull();
        capturedGrant.Should().BeNull();
        action.Error!.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);

        var session = await action.ApplyAsync(PlanApproval.Confirm(plan));
        session.Should().NotBeNull();
        installedRequest.Should().Be(request);
        capturedKey.Should().Be(action.IdempotencyKey);
        capturedGrant.Should().NotBeNull();
        capturedGrant!.PlanId.Should().Be(plan.PlanId);
        capturedGrant.PlanHash.Should().Be(plan.PlanHash);
        capturedGrant.Granted.Should().Equal(
            EffectKind.Write, EffectKind.Network, EffectKind.Execute);
        action.Phase.Should().Be(DesktopActionPhase.Running);
        action.OperationId.Should().Be("op-module-install");

        feed.Emit(new OperationFinishedEvent(
            "op-module-install",
            1,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "installed",
            null,
            null,
            []));
        await action.Completion.TimeoutAsync();

        action.Phase.Should().Be(DesktopActionPhase.Succeeded);
        action.Error.Should().BeNull();
        action.Outcome.Should().NotBeNull();
        action.Outcome!.Status.Should().Be(OperationStatus.Succeeded);
        action.Outcome.Value.Should().BeEquivalentTo(outcome);
        action.Outcome.Value!.Activated.Should().BeTrue();
        action.Outcome.Value.CatalogGeneration.Should().Be("gen-2");
    }

    [Fact]
    public async Task Module_install_returns_typed_capability_refusal_when_api_capability_is_absent()
    {
        var api = new ScriptedApplicationApi();
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new ModuleActionsViewModel(
            api, new PlanConsentCoordinator(), board);
        using var action = actions.CreateInstall(new ModuleInstallRequest("external-sample"));

        var review = await action.PlanAsync();

        review.Should().BeNull();
        action.Phase.Should().Be(DesktopActionPhase.Failed);
        action.Error.Should().NotBeNull();
        action.Error!.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        action.Error.Details["capability"].Should().Be("modules");
        action.CanApply.Should().BeFalse();
    }

    private static ModuleUnsandboxedPlanView UnsandboxedPlan(
        string action = "grant",
        string? planId = null,
        string planHash = "unsandboxed-plan-hash-1",
        bool canApply = true,
        string? refusalCode = null,
        string? refusalMessage = null,
        IReadOnlyList<ApiDiagnostic>? diagnostics = null,
        string grantState = "none",
        string? grantId = null) =>
        new(
            planId ?? $"module.unsandboxed.{action}:0123456789abcdef",
            planHash,
            canApply,
            [
                new Effect(EffectKind.Write, "module:module-a/unsandboxed-grant"),
                new Effect(EffectKind.Execute, "module:module-a/activation"),
            ],
            [EffectKind.Write, EffectKind.Execute],
            diagnostics ?? [],
            action,
            "module-a",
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
            grantState,
            grantId,
            grantId is null ? null : new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
            refusalCode,
            refusalMessage,
            ["Unsandboxed execution runs with the launcher user's full rights."],
            ["preview warning"]);

    private static ModuleUnsandboxedOutcome UnsandboxedOutcome(
        string action = "grant",
        bool granted = true,
        bool revoked = false,
        bool changed = true,
        bool activated = true,
        bool restartRequired = false,
        string state = "active",
        string? grantId = "grant-1",
        IReadOnlyList<ApiDiagnostic>? reloadDiagnostics = null) =>
        new(
            action,
            "module-a",
            "1.2.3",
            granted,
            revoked,
            grantId,
            state,
            changed,
            activated,
            restartRequired,
            "gen-2",
            reloadDiagnostics ?? [],
            ["preview warning"]);

    [Fact]
    public async Task Unsandboxed_grant_requires_exact_hash_and_grants_and_binds_the_reviewed_plan()
    {
        var api = new ScriptedApplicationApi();
        var plan = UnsandboxedPlan();
        var outcome = UnsandboxedOutcome();
        var feed = new OperationFeed();
        var grantCalls = 0;
        ConsentGrant? capturedGrant = null;
        string? capturedKey = null;
        api.PlanModuleUnsandboxedGrant = (moduleId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            moduleId.Should().Be("module-a");
            return Task.FromResult(plan);
        };
        api.GrantModuleUnsandboxed = (moduleId, grant, key, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            moduleId.Should().Be("module-a");
            grantCalls++;
            capturedGrant = grant;
            capturedKey = key;
            return Task.FromResult(ActionTestSupport.Handle<ModuleUnsandboxedOutcome>(
                "op-unsandboxed-grant",
                (after, token) => feed.Watch("op-unsandboxed-grant", after, token)));
        };
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Grant unsandboxed execution", "module.unsandboxed.grant"));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<ModuleUnsandboxedOutcome>(
                id,
                OperationStatus.Succeeded,
                outcome,
                null,
                []));

        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new ModuleActionsViewModel(
            api, new PlanConsentCoordinator(), board);
        using var action = actions.CreateUnsandboxedGrant("module-a");

        action.RequiresPlanHashAcknowledgement.Should().BeTrue();
        var review = await action.PlanAsync();
        review.Should().NotBeNull();
        review!.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        review.RequiresPlanHashAcknowledgement.Should().BeTrue();
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.Plan.Should().BeSameAs(plan);
        action.RequiredGrants.Should().Equal(EffectKind.Write, EffectKind.Execute);
        action.Effects.Select(effect => effect.Kind).Should().BeEquivalentTo(
            [EffectKind.Write, EffectKind.Execute]);
        action.PlanDiagnostics.Should().BeEmpty();

        var partial = await action.ApplyAsync(
            new PlanApproval(true, [EffectKind.Write], plan.PlanHash));
        partial.Should().BeNull();
        action.Error!.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        action.Error.Details!["missing"].Should().Be("execute");
        grantCalls.Should().Be(0);
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);

        var missingHash = await action.ApplyAsync(
            new PlanApproval(true, [EffectKind.Write, EffectKind.Execute]));
        missingHash.Should().BeNull();
        action.Error!.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        action.Error.Details!["required"].Should().Be("plan-hash-acknowledgement");
        grantCalls.Should().Be(0);

        var wrongHash = await action.ApplyAsync(
            new PlanApproval(true, [EffectKind.Write, EffectKind.Execute], "stale-plan-hash"));
        wrongHash.Should().BeNull();
        action.Error!.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        action.Error.Details!["planHash"].Should().Be(plan.PlanHash);
        grantCalls.Should().Be(0);

        var session = await action.ApplyAsync(
            new PlanApproval(true, [EffectKind.Write, EffectKind.Execute], plan.PlanHash));
        session.Should().NotBeNull();
        grantCalls.Should().Be(1);
        capturedKey.Should().Be(action.IdempotencyKey);
        capturedGrant.Should().NotBeNull();
        capturedGrant!.PlanId.Should().Be(plan.PlanId);
        capturedGrant.PlanHash.Should().Be(plan.PlanHash);
        capturedGrant.Granted.Should().Equal(EffectKind.Write, EffectKind.Execute);
        action.Phase.Should().Be(DesktopActionPhase.Running);
        action.OperationId.Should().Be("op-unsandboxed-grant");

        var secondApply = await action.ApplyAsync(PlanApproval.Confirm(plan));
        secondApply.Should().BeNull();
        grantCalls.Should().Be(1);
        action.Error!.Code.Should().Be(DesktopErrorCodes.PlanAlreadyApplied);

        feed.Emit(new OperationFinishedEvent(
            "op-unsandboxed-grant",
            1,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "granted",
            null,
            null,
            []));
        await action.Completion.TimeoutAsync();

        action.Phase.Should().Be(DesktopActionPhase.Succeeded);
        action.Outcome!.Value.Should().NotBeNull();
        action.Outcome.Value!.Granted.Should().BeTrue();
        action.Outcome.Value.State.Should().Be("active");
        action.Outcome.Value.GrantId.Should().Be("grant-1");
        action.Outcome.Value.Activated.Should().BeTrue();
    }

    [Fact]
    public async Task Unsandboxed_revoke_plan_apply_and_reload_failure_preserves_durable_outcome()
    {
        var api = new ScriptedApplicationApi();
        var plan = UnsandboxedPlan(
            action: "revoke",
            planHash: "unsandboxed-revoke-hash-1",
            grantState: "active",
            grantId: "grant-1");
        var outcome = UnsandboxedOutcome(
            action: "revoke",
            granted: false,
            revoked: true,
            changed: true,
            activated: false,
            restartRequired: true,
            state: "revoked",
            grantId: "grant-1",
            reloadDiagnostics:
            [
                new ApiDiagnostic(
                    ModuleErrorCodes.UnsandboxedReloadFailed,
                    ApiSeverity.Error,
                    "The unsandboxed grant was revoked durably, but the generation reload failed; the previous generation stays current until restart."),
            ]);
        var error = new ApiError(
            ModuleErrorCodes.UnsandboxedReloadFailed,
            "The unsandboxed grant was revoked durably, but the generation reload failed; the previous generation stays current until restart.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["moduleId"] = "module-a",
                ["revoked"] = "true",
                ["restartRequired"] = "true",
            },
            outcome.ReloadDiagnostics);
        var feed = new OperationFeed();
        ConsentGrant? capturedGrant = null;
        api.PlanModuleUnsandboxedRevoke = (moduleId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            moduleId.Should().Be("module-a");
            return Task.FromResult(plan);
        };
        api.RevokeModuleUnsandboxed = (moduleId, grant, key, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            moduleId.Should().Be("module-a");
            capturedGrant = grant;
            return Task.FromResult(ActionTestSupport.Handle<ModuleUnsandboxedOutcome>(
                "op-unsandboxed-revoke",
                (after, token) => feed.Watch("op-unsandboxed-revoke", after, token)));
        };
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Revoke unsandboxed execution", "module.unsandboxed.revoke"));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<ModuleUnsandboxedOutcome>(
                id,
                OperationStatus.Failed,
                outcome,
                error,
                outcome.ReloadDiagnostics));

        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new ModuleActionsViewModel(
            api, new PlanConsentCoordinator(), board);
        using var action = actions.CreateUnsandboxedRevoke("module-a");

        var review = await action.PlanAsync();
        review!.Plan.Action.Should().Be("revoke");
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.RequiredGrants.Should().Equal(EffectKind.Write, EffectKind.Execute);

        var session = await action.ApplyAsync(
            new PlanApproval(true, [EffectKind.Write, EffectKind.Execute], plan.PlanHash));
        session.Should().NotBeNull();
        capturedGrant!.PlanId.Should().Be(plan.PlanId);
        capturedGrant.PlanHash.Should().Be(plan.PlanHash);
        capturedGrant.Granted.Should().Equal(EffectKind.Write, EffectKind.Execute);
        action.Phase.Should().Be(DesktopActionPhase.Running);

        feed.Emit(new OperationFinishedEvent(
            "op-unsandboxed-revoke",
            1,
            ActionTestSupport.At,
            OperationStatus.Failed,
            "reload failed",
            error,
            null,
            outcome.ReloadDiagnostics));
        await action.Completion.TimeoutAsync();

        action.Phase.Should().Be(DesktopActionPhase.Failed);
        action.Error!.Code.Should().Be(ModuleErrorCodes.UnsandboxedReloadFailed);
        action.Outcome.Should().NotBeNull();
        action.Outcome!.Status.Should().Be(OperationStatus.Failed);
        action.Outcome.Value.Should().NotBeNull();
        action.Outcome.Value!.Revoked.Should().BeTrue();
        action.Outcome.Value.Granted.Should().BeFalse();
        action.Outcome.Value.State.Should().Be("revoked");
        action.Outcome.Value.RestartRequired.Should().BeTrue();
        action.Outcome.Value.Activated.Should().BeFalse();
        action.Outcome.Value.ReloadDiagnostics.Should().ContainSingle(item =>
            item.Code == ModuleErrorCodes.UnsandboxedReloadFailed);
        action.Diagnostics.Should().Contain(item =>
            item.Code == ModuleErrorCodes.UnsandboxedReloadFailed);
    }

    [Fact]
    public async Task Unsandboxed_cannot_apply_plan_is_blocked_with_refusal_diagnostics()
    {
        var api = new ScriptedApplicationApi();
        var diagnostic = new ApiDiagnostic(
            ModuleErrorCodes.UnsandboxedRefused,
            ApiSeverity.Error,
            "force-guest ignores grants");
        var plan = UnsandboxedPlan(
            canApply: false,
            refusalCode: ModuleErrorCodes.UnsandboxedForceGuest,
            refusalMessage: "force-guest ignores grants",
            diagnostics: [diagnostic]);
        var applyCalls = 0;
        api.PlanModuleUnsandboxedGrant = (_, _) => Task.FromResult(plan);
        api.GrantModuleUnsandboxed = (_, _, _, _) =>
        {
            applyCalls++;
            throw new InvalidOperationException("Apply must not be called.");
        };
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new ModuleActionsViewModel(
            api, new PlanConsentCoordinator(), board);
        using var action = actions.CreateUnsandboxedGrant("module-a");

        var review = await action.PlanAsync();

        review!.Phase.Should().Be(PlanConsentPhase.CannotApply);
        action.Phase.Should().Be(DesktopActionPhase.Blocked);
        action.CanApply.Should().BeFalse();
        action.IsBlocked.Should().BeTrue();
        action.PlanDiagnostics.Should().ContainSingle().Which.Should().Be(diagnostic);
        action.Plan!.RefusalCode.Should().Be(ModuleErrorCodes.UnsandboxedForceGuest);
        action.Plan.RefusalMessage.Should().Be("force-guest ignores grants");

        var result = await action.ApplyAsync(
            new PlanApproval(true, [EffectKind.Write, EffectKind.Execute], plan.PlanHash));
        result.Should().BeNull();
        applyCalls.Should().Be(0);
        action.Error!.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        action.Error.Diagnostics.Should().ContainSingle().Which.Code.Should().Be(diagnostic.Code);
        action.Phase.Should().Be(DesktopActionPhase.Blocked);
    }

    [Fact]
    public async Task Unsandboxed_state_change_marks_plan_stale_and_replan_binds_fresh_hash()
    {
        var api = new ScriptedApplicationApi();
        var planOne = UnsandboxedPlan(
            planId: "module.unsandboxed.grant:plan-1",
            planHash: "hash-1");
        var planTwo = UnsandboxedPlan(
            planId: "module.unsandboxed.grant:plan-2",
            planHash: "hash-2");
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
            capturedGrant = grant;
            return Task.FromResult(ActionTestSupport.Handle<ModuleUnsandboxedOutcome>(
                "op-replanned",
                (after, ct) => new OperationFeed().Watch("op-replanned", after, ct)));
        };
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Grant unsandboxed execution", "module.unsandboxed.grant"));
        api.WatchOperation = (id, after, ct) => new OperationFeed().Watch(id, after, ct);

        await using var rig = await StateRig.CreateAsync(api);
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new ModuleActionsViewModel(
            api, new PlanConsentCoordinator(rig.State), board);
        using var action = actions.CreateUnsandboxedGrant("module-a");

        await action.PlanAsync();
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        await rig.EmitAndWaitAsync(Stamps.Domain(1, "modules"));
        await AsyncWait.UntilAsync(() => action.IsStale);

        action.Phase.Should().Be(DesktopActionPhase.Stale);
        action.CanApply.Should().BeFalse();
        action.StaleReason.Should().Be("state.changed");
        var stale = await action.ApplyAsync(PlanApproval.Confirm(planOne));
        stale.Should().BeNull();
        grantCalls.Should().Be(0);
        action.Error!.Code.Should().Be(DesktopErrorCodes.PlanStale);

        var replanned = await action.PlanAsync();
        replanned.Should().NotBeNull();
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.Plan.Should().BeSameAs(planTwo);

        var oldHash = await action.ApplyAsync(
            new PlanApproval(true, [EffectKind.Write, EffectKind.Execute], planOne.PlanHash));
        oldHash.Should().BeNull();
        grantCalls.Should().Be(0);
        action.Error!.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        action.Error.Details!["planHash"].Should().Be("hash-2");

        var session = await action.ApplyAsync(
            new PlanApproval(true, [EffectKind.Write, EffectKind.Execute], planTwo.PlanHash));
        session.Should().NotBeNull();
        grantCalls.Should().Be(1);
        capturedGrant!.PlanId.Should().Be("module.unsandboxed.grant:plan-2");
        capturedGrant.PlanHash.Should().Be("hash-2");
    }

    [Fact]
    public async Task Unsandboxed_host_plan_mismatch_marks_stale_without_retry()
    {
        var api = new ScriptedApplicationApi();
        var plan = UnsandboxedPlan();
        var grantCalls = 0;
        api.PlanModuleUnsandboxedGrant = (_, _) => Task.FromResult(plan);
        api.GrantModuleUnsandboxed = (_, _, _, _) =>
        {
            grantCalls++;
            throw new ApiException(new ApiError(
                ApiErrorCodes.ConsentPlanMismatch,
                "The unsandboxed plan changed before mutation; re-plan and re-consent."));
        };

        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new ModuleActionsViewModel(
            api, new PlanConsentCoordinator(), board);
        using var action = actions.CreateUnsandboxedGrant("module-a");
        var review = await action.PlanAsync();

        var result = await action.ApplyAsync(PlanApproval.Confirm(review!.Plan));

        result.Should().BeNull();
        grantCalls.Should().Be(1);
        action.Phase.Should().Be(DesktopActionPhase.Stale);
        action.Error!.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
        action.CanApply.Should().BeFalse();
        action.CanPlan.Should().BeTrue();

        var retry = await action.ApplyAsync(PlanApproval.Confirm(review.Plan));
        retry.Should().BeNull();
        grantCalls.Should().Be(1);
        action.Error!.Code.Should().Be(DesktopErrorCodes.PlanStale);
    }

    [Fact]
    public async Task Unsandboxed_plan_returns_typed_capability_refusal_when_capability_is_absent()
    {
        var api = new ScriptedApplicationApi();
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new ModuleActionsViewModel(
            api, new PlanConsentCoordinator(), board);
        using var action = actions.CreateUnsandboxedGrant("module-a");

        var review = await action.PlanAsync();

        review.Should().BeNull();
        action.Phase.Should().Be(DesktopActionPhase.Failed);
        action.Error!.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        action.Error.Details["capability"].Should().Be("modules");
        action.CanApply.Should().BeFalse();
        action.CanPlan.Should().BeTrue();
    }
}
