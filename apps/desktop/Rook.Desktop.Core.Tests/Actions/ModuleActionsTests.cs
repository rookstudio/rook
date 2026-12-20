using FluentAssertions;
using Re.Application;
using Re.Product.Api;
using Rook.Desktop.Core.Actions;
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
}
