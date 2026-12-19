using System.Text.Json;
using FluentAssertions;
using Re.Accounts;
using Re.Application;
using Re.Application.Api;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Diagnostics;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Actions;

public sealed class InProcessEffectfulJourneyTests
{
    private static async Task<ApplicationStateCoordinator> StartStateAsync(ApplicationRuntime runtime)
    {
        var snapshot = runtime.State.Snapshot();
        var state = new ApplicationStateCoordinator(
            runtime.Api,
            control: null,
            options: new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 1,
            },
            initialCursor: new StateCursor(
                snapshot.Revision,
                snapshot.CatalogGeneration,
                snapshot.DaemonEpoch));
        await state.StartAsync();
        return state;
    }

    private static async Task<OperationOutcome<TResult>> CompleteSucceededAsync<TResult>(
        OperationActionViewModel<TResult> action)
    {
        var session = action.Operation;
        session.Should().NotBeNull();
        await session!.WaitForTerminalAsync().TimeoutAsync();
        await action.Completion.TimeoutAsync();
        action.Phase.Should().Be(
            DesktopActionPhase.Succeeded,
            $"error={action.Error?.Code}:{action.Error?.Message}; status={action.OperationStatus}; "
            + $"sessionStatus={session.Status}; faulted={session.IsFaulted}; "
            + $"fault={session.FaultError?.Code}:{session.FaultError?.Message}; "
            + $"operationError={action.OperationError?.Code}:{action.OperationError?.Message}; "
            + $"diagnostics={string.Join(",", action.Diagnostics.Select(item => item.Code))}");
        action.Error.Should().BeNull();
        action.Outcome.Should().NotBeNull();
        action.Outcome!.Status.Should().Be(OperationStatus.Succeeded);
        return action.Outcome;
    }

    [Fact]
    public async Task In_process_target_create_select_delete_and_checkpoints_through_action_surfaces()
    {
        var fixture = InProcessEffectfulFixture.Create();
        var api = fixture.Runtime.Api;
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new GameActionsViewModel(api, new PlanConsentCoordinator(), board);

        using var select = actions.CreateTargetSelect(InProcessEffectfulFixture.GameId, "alt");
        var selectReview = await select.PlanAsync();
        selectReview!.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        select.RequiredGrants.Should().Contain(EffectKind.Write);
        (await select.ApplyAsync(PlanApproval.Confirm(selectReview.Plan))).Should().NotBeNull();
        var selected = await CompleteSucceededAsync(select);
        selected.Value!.Id.Should().Be("alt");
        fixture.Game.LifecycleCalls.Should().Contain("select:alt");

        using var create = actions.CreateTargetCreate(InProcessEffectfulFixture.GameId, "Created");
        (await create.ApproveAsync(PlanApproval.Confirm(create.RequiredGrants))).Should().NotBeNull();
        var created = await CompleteSucceededAsync(create);
        created.Value!.Name.Should().Be("Created");
        fixture.Game.LifecycleCalls.Should().Contain("create:Created");

        using var delete = actions.CreateTargetDelete(InProcessEffectfulFixture.GameId, "alt");
        (await delete.ApproveAsync(PlanApproval.Confirm(delete.RequiredGrants))).Should().NotBeNull();
        var deleted = await CompleteSucceededAsync(delete);
        deleted.Value!.Id.Should().Be("alt");
        fixture.Game.LifecycleCalls.Should().Contain("delete:alt");

        using var checkpoint = actions.CreateCheckpointCreate(
            InProcessEffectfulFixture.GameId,
            "main",
            "before change");
        (await checkpoint.ApproveAsync(PlanApproval.Confirm(checkpoint.RequiredGrants)))
            .Should().NotBeNull();
        var captured = await CompleteSucceededAsync(checkpoint);
        captured.Value!.Id.Should().Be("cp-1");
        fixture.Checkpoints.Creates.Should().Be(1);

        using var restore = actions.CreateCheckpointRestore("cp-1");
        (await restore.ApproveAsync(PlanApproval.Confirm(restore.RequiredGrants))).Should().NotBeNull();
        var restored = await CompleteSucceededAsync(restore);
        restored.Value!.CheckpointId.Should().Be("cp-1");
        fixture.Checkpoints.Restores.Should().Be(1);
        board.PromptQueue.Count.Should().Be(0);
    }

    [Fact]
    public async Task In_process_state_change_marks_target_plan_stale_and_replan_recovers()
    {
        var fixture = InProcessEffectfulFixture.Create();
        var api = fixture.Runtime.Api;
        await using var state = await StartStateAsync(fixture.Runtime);
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new GameActionsViewModel(api, new PlanConsentCoordinator(state), board);
        using var select = actions.CreateTargetSelect(InProcessEffectfulFixture.GameId, "alt");

        var review = await select.PlanAsync();
        review!.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        select.Phase.Should().Be(DesktopActionPhase.NeedsConsent);

        await api.SetSettingAsync(
            ProductSettingKeys.UpdateChannel,
            "beta",
            new ConsentGrant(Granted: [EffectKind.Write]));
        await AsyncWait.UntilAsync(
            () => select.IsStale,
            because: "the host settings mutation must publish a state event that revokes the plan");
        select.Error!.Code.Should().Be(DesktopErrorCodes.PlanStale);
        select.StaleReason.Should().Be("state.changed");

        var stale = await select.ApplyAsync(PlanApproval.Confirm(review.Plan));
        stale.Should().BeNull();
        fixture.Game.LifecycleCalls.Should().NotContain("select:alt");

        var replanned = await select.PlanAsync();
        replanned!.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        select.Error.Should().BeNull();
        var session = await select.ApplyAsync(PlanApproval.Confirm(replanned.Plan));
        session.Should().NotBeNull();
        var outcome = await CompleteSucceededAsync(select);
        outcome.Value!.Id.Should().Be("alt");
        fixture.Game.LifecycleCalls.Should().Contain("select:alt");
    }

    [Fact]
    public async Task In_process_content_apply_edit_deployment_pack_and_update_journeys()
    {
        var fixture = InProcessEffectfulFixture.Create();
        var api = fixture.Runtime.Api;
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new ContentActionsViewModel(api, new PlanConsentCoordinator(), board);
        const string gameId = InProcessEffectfulFixture.GameId;

        using var apply = actions.CreateApplyContent(new ContentPlanCommand(
            "main",
            [new ContentSelection("catalog:mod:a")],
            GameId: gameId));
        var applyReview = await apply.PlanAsync();
        applyReview!.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        apply.RequiredGrants.Should().BeEquivalentTo([EffectKind.Write, EffectKind.Network]);
        (await apply.ApplyAsync(PlanApproval.Confirm(applyReview.Plan))).Should().NotBeNull();
        var applied = await CompleteSucceededAsync(apply);
        applied.Value!.Applied.Should().BeTrue();
        fixture.Game.ApplyRequests.Should().ContainSingle().Which.Confirmed.Should().BeTrue();
        fixture.Game.ApplyRequests[0].AllowDownload.Should().BeTrue();

        using var toggle = actions.CreateToggleContent("main", ["mod:b"], true, gameId);
        var toggled = await toggle.ApproveAsync(PlanApproval.Confirm(toggle.RequiredGrants));
        toggled.Should().NotBeNull();
        toggle.Phase.Should().Be(DesktopActionPhase.Succeeded);
        toggled!.Entries.Single(entry => entry.Id == "mod:b").Enabled.Should().BeTrue();
        fixture.Game.ToggleRequests.Should().ContainSingle().Which.Confirmed.Should().BeTrue();

        using var reorder = actions.CreateReorderContent("main", ["mod:b", "mod:a"], gameId);
        var reordered = await reorder.ApproveAsync(PlanApproval.Confirm(reorder.RequiredGrants));
        reordered.Should().NotBeNull();
        reorder.Phase.Should().Be(DesktopActionPhase.Succeeded);
        reordered!.Entries[0].Id.Should().Be("mod:b");
        fixture.Game.OrderRequests.Should().ContainSingle().Which.Confirmed.Should().BeTrue();

        using var sort = actions.CreateSortContent("main", gameId);
        var sorted = await sort.ApproveAsync(PlanApproval.Confirm(sort.RequiredGrants));
        sorted.Should().NotBeNull();
        sort.Phase.Should().Be(DesktopActionPhase.Succeeded);
        fixture.Game.SortRequests.Should().ContainSingle().Which.Confirmed.Should().BeTrue();

        using var deploy = actions.CreateApplyDeployment(new DeploymentQuery("main", GameId: gameId));
        var deployReview = await deploy.PlanAsync();
        deployReview!.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        (await deploy.ApplyAsync(PlanApproval.Confirm(deployReview.Plan))).Should().NotBeNull();
        var deployed = await CompleteSucceededAsync(deploy);
        deployed.Value!.Applied.Should().BeTrue();
        fixture.Game.DeploymentRequests.Should().ContainSingle();
        fixture.Game.DeploymentRequests[0].Confirmed.Should().BeTrue();
        fixture.Game.DeploymentRequests[0].ExpectedPlanHash.Should().Be("deploy-plan-hash");

        using var ingest = actions.CreateIngestDeployment(
            "main",
            gameId,
            [new ContentDeploymentIngestTarget(new ContentFileTarget("content", "mods/a.jar"), "mod:a")]);
        (await ingest.ApproveAsync(PlanApproval.Confirm(ingest.RequiredGrants))).Should().NotBeNull();
        var ingested = await CompleteSucceededAsync(ingest);
        ingested.Value!.Applied.Should().BeTrue();
        fixture.Game.IngestRequests.Should().ContainSingle().Which.Confirmed.Should().BeTrue();

        using var purge = actions.CreatePurgeDeployment(new DeploymentPurgePlanQuery(
            "main",
            GameId: gameId,
            Force: true));
        var purgeReview = await purge.PlanAsync();
        purgeReview!.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        purge.RequiredGrants.Should().BeEquivalentTo([EffectKind.Delete, EffectKind.Write]);
        (await purge.ApplyAsync(PlanApproval.Confirm(purgeReview.Plan))).Should().NotBeNull();
        var purged = await CompleteSucceededAsync(purge);
        purged.Value!.Applied.Should().BeTrue();
        fixture.Game.PurgeRequests.Should().ContainSingle();
        fixture.Game.PurgeRequests[0].Confirmed.Should().BeTrue();
        fixture.Game.PurgeRequests[0].Force.Should().BeTrue();

        using var packApply = actions.CreateApplyPack(new PackApplyPlanQuery(
            gameId,
            "main",
            InProcessEffectfulFixture.PackId));
        var packReview = await packApply.PlanAsync();
        packReview!.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        (await packApply.ApplyAsync(PlanApproval.Confirm(packReview.Plan))).Should().NotBeNull();
        var packApplied = await CompleteSucceededAsync(packApply);
        packApplied.Value!.Succeeded.Should().BeTrue();
        fixture.Game.PackApplyRequests.Should().ContainSingle().Which.Confirmed.Should().BeTrue();

        using var pin = actions.CreatePinPack(
            gameId,
            "main",
            InProcessEffectfulFixture.PackId,
            pinned: true);
        (await pin.ApproveAsync(PlanApproval.Confirm(pin.RequiredGrants))).Should().NotBeNull();
        var pinned = await CompleteSucceededAsync(pin);
        pinned.Value!.PackId.Should().Be(InProcessEffectfulFixture.PackId);
        fixture.Game.PackPinRequests.Should().ContainSingle();
        fixture.Game.PackPinRequests[0].Pinned.Should().BeTrue();
        fixture.Game.PackPinRequests[0].Confirmed.Should().BeTrue();

        using var rollback = actions.CreateRollbackPack(new PackRollbackPlanQuery(
            gameId,
            "main",
            InProcessEffectfulFixture.PackId,
            "g1"));
        var rollbackReview = await rollback.PlanAsync();
        rollbackReview!.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        (await rollback.ApplyAsync(PlanApproval.Confirm(rollbackReview.Plan))).Should().NotBeNull();
        var rolledBack = await CompleteSucceededAsync(rollback);
        rolledBack.Value!.Succeeded.Should().BeTrue();
        fixture.Game.PackRollbackRequests.Should().ContainSingle()
            .Which.Confirmed.Should().BeTrue();

        using var check = actions.CreateCheckContentUpdate(new ContentUpdateCheckQuery(gameId, "main"));
        var checkReview = await check.PlanAsync();
        checkReview!.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        check.RequiredGrants.Should().BeEquivalentTo([EffectKind.Write, EffectKind.Network]);
        (await check.ApplyAsync(PlanApproval.Confirm(checkReview.Plan))).Should().NotBeNull();
        var checkedUpdates = await CompleteSucceededAsync(check);
        checkedUpdates.Value!.Updates.Should().ContainSingle();
        fixture.Game.UpdateCheckCalls.Should().Be(1);

        using var update = actions.CreateApplyContentUpdate(new ContentUpdatePlanQuery(gameId, "main"));
        var updateReview = await update.PlanAsync();
        updateReview!.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        (await update.ApplyAsync(PlanApproval.Confirm(updateReview.Plan))).Should().NotBeNull();
        var updated = await CompleteSucceededAsync(update);
        updated.Value!.Updated.Should().BeTrue();
        fixture.Game.UpdateApplyRequests.Should().ContainSingle().Which.Confirmed.Should().BeTrue();

        var policy = new ContentUpdatePolicy(ContentUpdateModes.OnLaunch);
        using var policyAction = actions.CreateSetContentUpdatePolicy(gameId, policy);
        var policyResult = await policyAction.ApproveAsync(
            PlanApproval.Confirm(policyAction.RequiredGrants));
        policyResult.Should().NotBeNull();
        policyAction.Phase.Should().Be(DesktopActionPhase.Succeeded);
        policyResult!.Mode.Should().Be(ContentUpdateModes.OnLaunch);

        board.PromptQueue.Count.Should().Be(0);
    }

    [Fact]
    public async Task In_process_account_login_prompts_bind_refresh_and_remove()
    {
        var fixture = InProcessEffectfulFixture.Create();
        var api = fixture.Runtime.Api;
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new AccountActionsViewModel(api, board);
        using var login = actions.CreateLogin(
            new AccountLoginCommand(InProcessEffectfulFixture.ProviderId));
        (await login.ApproveAsync(PlanApproval.Confirm(login.RequiredGrants))).Should().NotBeNull();
        login.Phase.Should().Be(DesktopActionPhase.Running);

        await AsyncWait.UntilAsync(
            () => board.PromptQueue.Current is { Prompt.Kind: PromptKind.Text },
            because: "provider sign-in should ask for a username");
        var textPrompt = board.PromptQueue.Current!;
        await board.AnswerPromptAsync(
            login.OperationId!,
            textPrompt.Prompt.PromptId,
            new PromptAnswer(textPrompt.Prompt.PromptId, Text: "alice"));

        await AsyncWait.UntilAsync(
            () => board.PromptQueue.Current is { Prompt.Kind: PromptKind.Secret },
            because: "provider sign-in should ask for the API key");
        var secretPrompt = board.PromptQueue.Current!;
        secretPrompt.Prompt.DefaultText.Should().BeNull();
        var firstSecretPromptId = secretPrompt.Prompt.PromptId;
        var firstSecret = "very-secret-login-value-9f3a";
        var secondSecret = "second-secret-confirm-2b7c";
        await board.AnswerPromptAsync(
            login.OperationId!,
            secretPrompt.Prompt.PromptId,
            new PromptAnswer(secretPrompt.Prompt.PromptId, Text: firstSecret));

        await AsyncWait.UntilAsync(
            () => board.PromptQueue.Current is { Prompt.Kind: PromptKind.Secret } current
                && !string.Equals(current.Prompt.PromptId, firstSecretPromptId, StringComparison.Ordinal),
            because: "provider sign-in should ask to confirm the API key");
        var confirmPrompt = board.PromptQueue.Current!;
        confirmPrompt.Prompt.Label.Should().Be("Confirm API key");
        confirmPrompt.Prompt.DefaultText.Should().BeNull();
        AssertSecretAbsent(
            firstSecret,
            login.Operation!.State,
            login.Operation.Logs,
            board.PromptQueue.Items);
        JsonSerializer.Serialize(board.PromptQueue.Items).Should().Contain("Confirm API key");
        await board.AnswerPromptAsync(
            login.OperationId!,
            confirmPrompt.Prompt.PromptId,
            new PromptAnswer(confirmPrompt.Prompt.PromptId, Text: secondSecret));

        var loginOutcome = await CompleteSucceededAsync(login);
        loginOutcome.Value!.Account.Username.Should().Be("alice");
        loginOutcome.Value.Account.Provider.Should().Be(InProcessEffectfulFixture.ProviderId);
        var accountId = loginOutcome.Value.Account.Id;
        board.PromptQueue.Count.Should().Be(0);
        login.PendingPrompts.Should().BeEmpty();
        login.Operation.Status.Should().Be(OperationStatus.Succeeded);
        login.OperationId.Should().NotBeNullOrWhiteSpace();
        JsonSerializer.Serialize(login.Operation.State).Should().Contain(login.OperationId!);
        JsonSerializer.Serialize(login.Outcome).Should().Contain("alice");
        AssertSecretAbsent(
            firstSecret,
            login.Operation.State,
            login.Operation.Logs,
            login.Operation.Diagnostics,
            login.Operation.TypedOutcome,
            login.Outcome,
            login.Diagnostics,
            login.State,
            board.PromptQueue.Items);
        AssertSecretAbsent(
            secondSecret,
            login.Operation.State,
            login.Operation.Logs,
            login.Operation.Diagnostics,
            login.Operation.TypedOutcome,
            login.Outcome,
            login.Diagnostics,
            login.State,
            board.PromptQueue.Items);

        using var bind = actions.CreateBind("default", accountId);
        var binding = await bind.ApproveAsync(PlanApproval.Confirm(bind.RequiredGrants));
        binding.Should().Be(new AccountBinding("default", accountId));
        bind.Phase.Should().Be(DesktopActionPhase.Succeeded);

        using var refresh = actions.CreateRefresh(accountId);
        (await refresh.ApproveAsync(PlanApproval.Confirm(refresh.RequiredGrants))).Should().NotBeNull();
        var refreshed = await CompleteSucceededAsync(refresh);
        refreshed.Value!.Account.Id.Should().Be(accountId);

        using var remove = actions.CreateRemove(accountId);
        (await remove.ApproveAsync(PlanApproval.Confirm(remove.RequiredGrants))).Should().NotBeNull();
        var removed = await CompleteSucceededAsync(remove);
        removed.Value!.AccountId.Should().Be(accountId);
        removed.Value.Removed.Should().BeTrue();
        (await api.QueryAccountsAsync()).Accounts.Should().BeEmpty();
    }

    [Fact]
    public async Task In_process_login_cancel_clears_prompts_and_keeps_secret_redacted()
    {
        var fixture = InProcessEffectfulFixture.Create();
        var api = fixture.Runtime.Api;
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new AccountActionsViewModel(api, board);
        using var login = actions.CreateLogin(
            new AccountLoginCommand(InProcessEffectfulFixture.ProviderId));
        (await login.ApproveAsync(PlanApproval.Confirm(login.RequiredGrants))).Should().NotBeNull();

        await AsyncWait.UntilAsync(
            () => board.PromptQueue.Current is { Prompt.Kind: PromptKind.Text });
        var textPrompt = board.PromptQueue.Current!;
        await board.AnswerPromptAsync(
            login.OperationId!,
            textPrompt.Prompt.PromptId,
            new PromptAnswer(textPrompt.Prompt.PromptId, Text: "alice"));
        await AsyncWait.UntilAsync(
            () => board.PromptQueue.Current is { Prompt.Kind: PromptKind.Secret });
        var secretPrompt = board.PromptQueue.Current!;
        secretPrompt.Prompt.DefaultText.Should().BeNull();
        var firstSecretPromptId = secretPrompt.Prompt.PromptId;
        var secretMarker = "secret-cancel-marker-77aa";
        await board.AnswerPromptAsync(
            login.OperationId!,
            secretPrompt.Prompt.PromptId,
            new PromptAnswer(secretPrompt.Prompt.PromptId, Text: secretMarker));

        await AsyncWait.UntilAsync(
            () => board.PromptQueue.Current is { Prompt.Kind: PromptKind.Secret } current
                && !string.Equals(current.Prompt.PromptId, firstSecretPromptId, StringComparison.Ordinal),
            because: "the provider should wait for the confirmation secret before cancellation");
        var confirmPrompt = board.PromptQueue.Current!;
        confirmPrompt.Prompt.Label.Should().Be("Confirm API key");
        confirmPrompt.Prompt.DefaultText.Should().BeNull();
        login.Phase.Should().Be(DesktopActionPhase.Running);
        JsonSerializer.Serialize(board.PromptQueue.Items).Should().Contain("Confirm API key");
        AssertSecretAbsent(
            secretMarker,
            login.Operation!.State,
            login.Operation.Logs,
            board.PromptQueue.Items);

        var cancel = await login.CancelOperationAsync();

        cancel.Should().NotBeNull();
        cancel!.Accepted.Should().BeTrue();
        login.LastCancelResult.Should().Be(cancel);
        await login.Operation!.WaitForTerminalAsync().TimeoutAsync();
        await login.Completion.TimeoutAsync();
        login.Phase.Should().Be(DesktopActionPhase.Canceled);
        login.OperationStatus.Should().Be(OperationStatus.Canceled);
        login.PendingPrompts.Should().BeEmpty();
        board.PromptQueue.Count.Should().Be(0);
        (await api.QueryAccountsAsync()).Accounts.Should().BeEmpty();
        login.OperationId.Should().NotBeNullOrWhiteSpace();
        AssertSecretAbsent(
            secretMarker,
            login.Operation.State,
            login.Operation.Logs,
            login.Operation.Diagnostics,
            login.Operation.TypedOutcome,
            login.Outcome,
            login.Diagnostics,
            login.State,
            board.PromptQueue.Items);
    }

    private static void AssertSecretAbsent(string marker, params object?[] values)
    {
        foreach (var value in values)
        {
            var json = value is null
                ? "null"
                : JsonSerializer.Serialize(value, value.GetType());
            json.Should().NotContain(marker);
        }
    }

    [Fact]
    public async Task In_process_settings_identity_and_doctor_refresh()
    {
        var fixture = InProcessEffectfulFixture.Create();
        var api = fixture.Runtime.Api;
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var settings = new SettingsActionsViewModel(api, board);

        using var update = settings.CreateUpdateSetting(ProductSettingKeys.UpdateChannel, "beta");
        update.RequiredGrants.Should().Equal(EffectKind.Write);
        update.HostEnforcesConsent.Should().BeTrue();
        var updated = await update.ApproveAsync(PlanApproval.Confirm(update.RequiredGrants));
        updated.Should().NotBeNull();
        updated!.Key.Should().Be(ProductSettingKeys.UpdateChannel);
        updated.Value.Should().Be("beta");
        updated.Source.Should().Be("store");
        update.Phase.Should().Be(DesktopActionPhase.Succeeded);
        (await api.GetSettingAsync(ProductSettingKeys.UpdateChannel)).Value.Should().Be("beta");

        using var rename = settings.CreateRenameIdentity("Alice");
        var renamed = await rename.ApproveAsync(PlanApproval.Confirm(rename.RequiredGrants));
        renamed.Should().NotBeNull();
        renamed!.Id.Should().Be("local-1");
        renamed.DisplayName.Should().Be("Alice");
        rename.Phase.Should().Be(DesktopActionPhase.Succeeded);
        (await api.GetLocalIdentityAsync())!.DisplayName.Should().Be("Alice");

        using var doctor = new DoctorViewModel(api);
        var report = await doctor.RefreshAsync();
        report.Should().NotBeNull();
        fixture.Doctor.InspectCalls.Should().Be(1);
        doctor.HasLoaded.Should().BeTrue();
        doctor.IsHealthy.Should().BeTrue();
        doctor.Error.Should().BeNull();
        doctor.Diagnostics.Items.Should().ContainSingle();
        var finding = doctor.Diagnostics.Items[0];
        finding.Code.Should().Be("product-state-ok");
        finding.Details["password"].Should().Be("***");
    }
}
