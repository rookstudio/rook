using FluentAssertions;
using Re.Accounts;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Actions;

public sealed class DomainActionSurfaceTests
{
    private static OperationHandle<T> IdleHandle<T>(string id) =>
        ActionTestSupport.Handle<T>(id, (_, ct) => ActionTestSupport.IdleEvents(ct));

    private static EffectPlanView Plan(string id, string hash, EffectKind[]? grants = null) =>
        new(
            id,
            hash,
            true,
            grants is null
                ? [new Effect(EffectKind.Write, "scope")]
                : grants.Select(kind => new Effect(kind, "scope")).ToArray(),
            grants ?? [EffectKind.Write],
            []);

    [Fact]
    public async Task Game_actions_wire_launch_select_create_delete_and_checkpoints()
    {
        var api = new ScriptedApplicationApi();
        ActionTestSupport.ConfigureIdleOperation(api);
        var command = new LaunchCommand("eco:test", "main");
        var launchPlan = WorkspaceTestData.LaunchPlan();
        var selectPlan = Plan("select-plan", "select-hash", [EffectKind.Write]);
        var options = new Dictionary<string, string>(StringComparer.Ordinal) { ["profile"] = "p" };
        LaunchCommand? previewCommand = null;
        LaunchCommand? launchCommand = null;
        ConsentGrant? launchGrant = null;
        string? launchKey = null;
        string? selectGame = null;
        string? selectTargetId = null;
        TargetSelectCommand? selectCommand = null;
        string? selectKey = null;
        GameTargetCreateCommand? createCommand = null;
        string? createKey = null;
        GameTargetDeleteCommand? deleteCommand = null;
        CheckpointCreateCommand? checkpointCreateCommand = null;
        CheckpointRestoreCommand? checkpointRestoreCommand = null;
        api.PreviewLaunch = (value, _) =>
        {
            previewCommand = value;
            return Task.FromResult(launchPlan);
        };
        api.Launch = (value, grant, key, _) =>
        {
            launchCommand = value;
            launchGrant = grant;
            launchKey = key;
            return Task.FromResult(IdleHandle<LaunchOutcome>("op-launch"));
        };
        api.PlanTargetSwitch = (game, target, _) =>
        {
            selectGame = game;
            selectTargetId = target;
            return Task.FromResult(selectPlan);
        };
        api.SelectTarget = (value, key, _) =>
        {
            selectCommand = value;
            selectKey = key;
            return Task.FromResult(IdleHandle<GameTarget>("op-select"));
        };
        api.CreateTarget = (value, key, _) =>
        {
            createCommand = value;
            createKey = key;
            return Task.FromResult(IdleHandle<GameTarget>("op-create"));
        };
        api.DeleteTarget = (value, _, _) =>
        {
            deleteCommand = value;
            return Task.FromResult(IdleHandle<GameTarget>("op-delete"));
        };
        api.CreateCheckpoint = (value, _, _) =>
        {
            checkpointCreateCommand = value;
            return Task.FromResult(IdleHandle<GameTargetCheckpoint>("op-checkpoint-create"));
        };
        api.RestoreCheckpoint = (value, _, _) =>
        {
            checkpointRestoreCommand = value;
            return Task.FromResult(IdleHandle<GameTargetCheckpointRestore>("op-checkpoint-restore"));
        };

        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var consent = new PlanConsentCoordinator();
        var actions = new GameActionsViewModel(api, consent, board);

        using var launch = actions.CreateLaunch(command);
        var launchReview = await launch.PlanAsync();
        launchReview!.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        previewCommand.Should().Be(command);
        launch.RequiredGrants.Should().Equal(EffectKind.Process);
        (await launch.ApplyAsync(PlanApproval.Confirm(launchReview.Plan))).Should().NotBeNull();
        launchCommand.Should().Be(command);
        launchKey.Should().Be(launch.IdempotencyKey);
        launchGrant!.PlanId.Should().Be(launchPlan.PlanId);
        launchGrant.PlanHash.Should().Be(launchPlan.PlanHash);
        launchGrant.Granted.Should().Equal(EffectKind.Process);
        launch.Phase.Should().Be(DesktopActionPhase.Running);

        using var select = actions.CreateTargetSelect("eco:test", "alt");
        var selectReview = await select.PlanAsync();
        selectGame.Should().Be("eco:test");
        selectTargetId.Should().Be("alt");
        (await select.ApplyAsync(PlanApproval.Confirm(selectReview!.Plan))).Should().NotBeNull();
        selectCommand!.GameId.Should().Be("eco:test");
        selectCommand.TargetId.Should().Be("alt");
        selectCommand.Consent.PlanId.Should().Be("select-plan");
        selectCommand.Consent.PlanHash.Should().Be("select-hash");
        selectCommand.Consent.Granted.Should().Equal(EffectKind.Write);
        selectKey.Should().Be(select.IdempotencyKey);

        using var create = actions.CreateTargetCreate("eco:test", "New Target", options: options);
        create.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        create.RequiredGrants.Should().Equal(EffectKind.Write);
        create.HostEnforcesConsent.Should().BeTrue();
        options["profile"] = "mutated";
        (await create.ApproveAsync(
            new PlanApproval(true, [EffectKind.Write, EffectKind.Network]))).Should().NotBeNull();
        createCommand!.GameId.Should().Be("eco:test");
        createCommand.Name.Should().Be("New Target");
        createCommand.Kind.Should().Be(GameTargetKind.Profile);
        var capturedOptions = createCommand.Options;
        capturedOptions.Should().NotBeNull();
        capturedOptions!["profile"].Should().Be("p");
        createCommand.Consent!.PlanId.Should().BeNull();
        createCommand.Consent.PlanHash.Should().BeNull();
        createCommand.Consent.Granted.Should().Equal(EffectKind.Write);
        createKey.Should().NotBeNullOrWhiteSpace();
        create.Phase.Should().Be(DesktopActionPhase.Running);

        using var delete = actions.CreateTargetDelete("eco:test", "alt");
        delete.RequiredGrants.Should().Equal(EffectKind.Delete);
        delete.HostEnforcesConsent.Should().BeTrue();
        (await delete.ApproveAsync(PlanApproval.Confirm(delete.RequiredGrants))).Should().NotBeNull();
        deleteCommand!.GameId.Should().Be("eco:test");
        deleteCommand.TargetId.Should().Be("alt");
        deleteCommand.Consent.Granted.Should().Equal(EffectKind.Delete);

        using var checkpointCreate = actions.CreateCheckpointCreate("eco:test", "main", "before mod");
        checkpointCreate.RequiredGrants.Should().Equal(EffectKind.Write);
        checkpointCreate.HostEnforcesConsent.Should().BeTrue();
        (await checkpointCreate.ApproveAsync(PlanApproval.Confirm(checkpointCreate.RequiredGrants)))
            .Should().NotBeNull();
        checkpointCreateCommand!.GameId.Should().Be("eco:test");
        checkpointCreateCommand.TargetId.Should().Be("main");
        checkpointCreateCommand.Reason.Should().Be("before mod");
        checkpointCreateCommand.Consent.Granted.Should().Equal(EffectKind.Write);

        using var checkpointRestore = actions.CreateCheckpointRestore("cp-1");
        checkpointRestore.RequiredGrants.Should().Equal(EffectKind.Write);
        (await checkpointRestore.ApproveAsync(PlanApproval.Confirm(checkpointRestore.RequiredGrants)))
            .Should().NotBeNull();
        checkpointRestoreCommand!.CheckpointId.Should().Be("cp-1");
        checkpointRestoreCommand.Consent.Granted.Should().Equal(EffectKind.Write);
    }

    [Fact]
    public async Task Content_plan_and_apply_actions_wire_commands_grants_and_keys()
    {
        var api = new ScriptedApplicationApi();
        ActionTestSupport.ConfigureIdleOperation(api);
        var selections = new List<ContentSelection> { new("catalog:mod-a") };
        var contentPlanCommand = new ContentPlanCommand("main", selections, GameId: "eco:test");
        var contentPlan = new ContentPlanView(
            "content-plan",
            "content-hash",
            true,
            [new Effect(EffectKind.Write, "content:main"), new Effect(EffectKind.Network, "catalog")],
            [EffectKind.Write, EffectKind.Network],
            [],
            "eco:test",
            "main",
            "Main",
            [new ContentPackage("mod:a", "Mod A", ContentKinds.Mod, "1.0", "catalog")],
            [],
            [],
            [new ContentSource("https", "https://example.invalid", "Test")]);
        IReadOnlyList<ContentSelection>? plannedSelections = null;
        ContentApplyCommand? applyCommand = null;
        string? applyKey = null;
        api.PlanContent = (value, _) =>
        {
            plannedSelections = value.Selections;
            return Task.FromResult(contentPlan);
        };
        api.ApplyContent = (value, key, _) =>
        {
            applyCommand = value;
            applyKey = key;
            return Task.FromResult(IdleHandle<ContentApplyOutcome>("op-content-apply"));
        };

        var deploymentQuery = new DeploymentQuery("main", GameId: "eco:test");
        var deploymentPlan = new ContentDeploymentPlanView(
            "deploy-plan",
            "deploy-hash",
            true,
            [new Effect(EffectKind.Write, "deployment:main")],
            [EffectKind.Write],
            [],
            "eco:test",
            "main",
            ContentDeploymentMethods.Auto,
            [],
            [],
            []);
        DeploymentQuery? plannedDeployment = null;
        DeploymentApplyCommand? applyDeploymentCommand = null;
        api.PlanDeployment = (value, _) =>
        {
            plannedDeployment = value;
            return Task.FromResult(deploymentPlan);
        };
        api.ApplyDeployment = (value, _, _) =>
        {
            applyDeploymentCommand = value;
            return Task.FromResult(IdleHandle<ContentDeploymentResult>("op-deploy"));
        };

        var purgeQuery = new DeploymentPurgePlanQuery("main", GameId: "eco:test", Force: true);
        var purgePlan = new EffectPlanView(
            "purge-plan",
            "purge-hash",
            true,
            [new Effect(EffectKind.Delete, "deployment:main", "force=true")],
            [EffectKind.Delete, EffectKind.Write],
            []);
        DeploymentPurgePlanQuery? plannedPurge = null;
        DeploymentPurgeCommand? purgeCommand = null;
        api.PlanDeploymentPurge = (value, _) =>
        {
            plannedPurge = value;
            return Task.FromResult(purgePlan);
        };
        api.PurgeDeployment = (value, _, _) =>
        {
            purgeCommand = value;
            return Task.FromResult(IdleHandle<ContentDeploymentResult>("op-purge"));
        };

        var packApplyQuery = new PackApplyPlanQuery("eco:test", "main", "pack-a", "g2", AllowNetwork: false);
        var packPlan = Plan("pack-plan", "pack-hash", [EffectKind.Write]);
        PackApplyPlanQuery? plannedPackApply = null;
        PackApplyCommand? packApplyCommand = null;
        api.PlanPackApply = (value, _) =>
        {
            plannedPackApply = value;
            return Task.FromResult(packPlan);
        };
        api.ApplyPack = (value, _, _) =>
        {
            packApplyCommand = value;
            return Task.FromResult(IdleHandle<ContentPackResult>("op-pack-apply"));
        };

        var packRollbackQuery = new PackRollbackPlanQuery("eco:test", "main", "pack-a", "g1");
        var rollbackPlan = Plan("rollback-plan", "rollback-hash", [EffectKind.Write]);
        PackRollbackPlanQuery? plannedRollback = null;
        PackRollbackCommand? rollbackCommand = null;
        api.PlanPackRollback = (value, _) =>
        {
            plannedRollback = value;
            return Task.FromResult(rollbackPlan);
        };
        api.RollbackPack = (value, _, _) =>
        {
            rollbackCommand = value;
            return Task.FromResult(IdleHandle<ContentPackResult>("op-pack-rollback"));
        };

        var checkQuery = new ContentUpdateCheckQuery("eco:test", "main");
        var checkPlan = Plan("check-plan", "check-hash", [EffectKind.Network, EffectKind.Write]);
        ContentUpdateCheckQuery? plannedCheck = null;
        ContentUpdateCheckCommand? checkCommand = null;
        api.PlanContentUpdateCheck = (value, _) =>
        {
            plannedCheck = value;
            return Task.FromResult(checkPlan);
        };
        api.CheckContentUpdate = (value, _, _) =>
        {
            checkCommand = value;
            return Task.FromResult(IdleHandle<ContentUpdateCheckOutcome>("op-check"));
        };

        var updateQuery = new ContentUpdatePlanQuery("eco:test", "main");
        var updatePlan = Plan("update-plan", "update-hash", [EffectKind.Write, EffectKind.Network]);
        ContentUpdatePlanQuery? plannedUpdate = null;
        ContentUpdateApplyCommand? updateCommand = null;
        api.PlanContentUpdate = (value, _) =>
        {
            plannedUpdate = value;
            return Task.FromResult(updatePlan);
        };
        api.ApplyContentUpdate = (value, _, _) =>
        {
            updateCommand = value;
            return Task.FromResult(IdleHandle<ContentUpdateResult>("op-update"));
        };

        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new ContentActionsViewModel(api, new PlanConsentCoordinator(), board);

        using var applyContent = actions.CreateApplyContent(contentPlanCommand);
        selections.Clear();
        var contentReview = await applyContent.PlanAsync();
        contentReview!.Plan.CanApply.Should().BeTrue();
        plannedSelections.Should().ContainSingle().Which.PackageId.Should().Be("catalog:mod-a");
        (await applyContent.ApplyAsync(PlanApproval.Confirm(contentReview.Plan))).Should().NotBeNull();
        applyCommand!.InstanceId.Should().Be("main");
        applyCommand.GameId.Should().Be("eco:test");
        applyCommand.Selections.Should().ContainSingle().Which.PackageId.Should().Be("catalog:mod-a");
        applyCommand.Policy.Should().Be(ContentVersionPolicies.LatestCompatible);
        applyCommand.Consent.PlanId.Should().Be("content-plan");
        applyCommand.Consent.PlanHash.Should().Be("content-hash");
        applyCommand.Consent.Granted.Should().Equal(EffectKind.Write, EffectKind.Network);
        applyKey.Should().Be(applyContent.IdempotencyKey);

        using var applyDeployment = actions.CreateApplyDeployment(deploymentQuery);
        var deploymentReview = await applyDeployment.PlanAsync();
        plannedDeployment.Should().Be(deploymentQuery);
        (await applyDeployment.ApplyAsync(PlanApproval.Confirm(deploymentReview!.Plan)))
            .Should().NotBeNull();
        applyDeploymentCommand!.InstanceId.Should().Be("main");
        applyDeploymentCommand.GameId.Should().Be("eco:test");
        applyDeploymentCommand.Method.Should().Be(ContentDeploymentMethods.Auto);
        applyDeploymentCommand.Consent.PlanId.Should().Be("deploy-plan");
        applyDeploymentCommand.Consent.Granted.Should().Equal(EffectKind.Write);

        using var purgeDeployment = actions.CreatePurgeDeployment(purgeQuery);
        var purgeReview = await purgeDeployment.PlanAsync();
        plannedPurge.Should().Be(purgeQuery);
        (await purgeDeployment.ApplyAsync(PlanApproval.Confirm(purgeReview!.Plan))).Should().NotBeNull();
        purgeCommand!.InstanceId.Should().Be("main");
        purgeCommand.GameId.Should().Be("eco:test");
        purgeCommand.Force.Should().BeTrue();
        purgeCommand.Consent.PlanId.Should().Be("purge-plan");
        purgeCommand.Consent.Granted.Should().Equal(EffectKind.Write, EffectKind.Delete);

        using var applyPack = actions.CreateApplyPack(packApplyQuery);
        var packReview = await applyPack.PlanAsync();
        plannedPackApply.Should().Be(packApplyQuery);
        (await applyPack.ApplyAsync(PlanApproval.Confirm(packReview!.Plan))).Should().NotBeNull();
        packApplyCommand!.GameId.Should().Be("eco:test");
        packApplyCommand.InstanceId.Should().Be("main");
        packApplyCommand.PackId.Should().Be("pack-a");
        packApplyCommand.Generation.Should().Be("g2");
        packApplyCommand.AllowNetwork.Should().BeFalse();
        packApplyCommand.Consent.PlanId.Should().Be("pack-plan");
        packApplyCommand.Consent.Granted.Should().Equal(EffectKind.Write);

        using var rollbackPack = actions.CreateRollbackPack(packRollbackQuery);
        var rollbackReview = await rollbackPack.PlanAsync();
        plannedRollback.Should().Be(packRollbackQuery);
        (await rollbackPack.ApplyAsync(PlanApproval.Confirm(rollbackReview!.Plan)))
            .Should().NotBeNull();
        rollbackCommand!.PackId.Should().Be("pack-a");
        rollbackCommand.Generation.Should().Be("g1");
        rollbackCommand.Consent.PlanId.Should().Be("rollback-plan");

        using var checkUpdate = actions.CreateCheckContentUpdate(checkQuery);
        var checkReview = await checkUpdate.PlanAsync();
        plannedCheck.Should().Be(checkQuery);
        (await checkUpdate.ApplyAsync(PlanApproval.Confirm(checkReview!.Plan))).Should().NotBeNull();
        checkCommand!.GameId.Should().Be("eco:test");
        checkCommand.InstanceId.Should().Be("main");
        checkCommand.Consent.PlanId.Should().Be("check-plan");
        checkCommand.Consent.Granted.Should().Equal(EffectKind.Write, EffectKind.Network);

        using var applyUpdate = actions.CreateApplyContentUpdate(updateQuery);
        var updateReview = await applyUpdate.PlanAsync();
        plannedUpdate.Should().Be(updateQuery);
        (await applyUpdate.ApplyAsync(PlanApproval.Confirm(updateReview!.Plan))).Should().NotBeNull();
        updateCommand!.GameId.Should().Be("eco:test");
        updateCommand.InstanceId.Should().Be("main");
        updateCommand.Consent.PlanId.Should().Be("update-plan");
    }

    [Fact]
    public async Task Content_edits_ingest_pin_and_policy_wire_exact_grants_and_snapshots()
    {
        var api = new ScriptedApplicationApi();
        ActionTestSupport.ConfigureIdleOperation(api);
        var profile = WorkspaceTestData.Profile("eco:test", "main");
        ContentToggleCommand? toggleCommand = null;
        ContentOrderCommand? orderCommand = null;
        ContentSortCommand? sortCommand = null;
        DeploymentIngestCommand? ingestCommand = null;
        PackPinCommand? pinCommand = null;
        ContentUpdatePolicyCommand? policyCommand = null;
        var targets = new List<ContentDeploymentIngestTarget>
        {
            new(new ContentFileTarget("content", "mods/a.jar"), "mod:a"),
        };
        api.SetContentEnabled = (value, _) =>
        {
            toggleCommand = value;
            return Task.FromResult(profile);
        };
        api.ReorderContent = (value, _) =>
        {
            orderCommand = value;
            return Task.FromResult(profile);
        };
        api.SortContent = (value, _) =>
        {
            sortCommand = value;
            return Task.FromResult(profile);
        };
        api.IngestDeployment = (value, _, _) =>
        {
            ingestCommand = value;
            return Task.FromResult(IdleHandle<ContentDeploymentIngestResult>("op-ingest"));
        };
        api.PinPack = (value, _, _) =>
        {
            pinCommand = value;
            return Task.FromResult(IdleHandle<ContentPackResult>("op-pin"));
        };
        api.SetContentUpdatePolicy = (value, _) =>
        {
            policyCommand = value;
            return Task.FromResult(value.Policy);
        };

        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new ContentActionsViewModel(api, new PlanConsentCoordinator(), board);

        var ids = new List<string> { "mod:b", "mod:a" };
        using var toggle = actions.CreateToggleContent("main", ids, enabled: true, gameId: "eco:test");
        toggle.RequiredGrants.Should().Equal(EffectKind.Write);
        toggle.HostEnforcesConsent.Should().BeTrue();
        toggle.NeedsConsent.Should().BeTrue();
        ids.Clear();
        (await toggle.ApproveAsync(PlanApproval.Confirm(toggle.RequiredGrants))).Should().Be(profile);
        toggle.Phase.Should().Be(DesktopActionPhase.Succeeded);
        toggleCommand!.InstanceId.Should().Be("main");
        toggleCommand.GameId.Should().Be("eco:test");
        toggleCommand.EntryIds.Should().Equal("mod:b", "mod:a");
        toggleCommand.Enabled.Should().BeTrue();
        toggleCommand.Consent.PlanId.Should().BeNull();
        toggleCommand.Consent.Granted.Should().Equal(EffectKind.Write);

        using var reorder = actions.CreateReorderContent("main", ["mod:a", "mod:b"], "eco:test");
        (await reorder.ApproveAsync(PlanApproval.Confirm(reorder.RequiredGrants))).Should().Be(profile);
        orderCommand!.EntryIds.Should().Equal("mod:a", "mod:b");
        orderCommand.Consent.Granted.Should().Equal(EffectKind.Write);

        using var sort = actions.CreateSortContent("main", "eco:test", force: true);
        (await sort.ApproveAsync(PlanApproval.Confirm(sort.RequiredGrants))).Should().Be(profile);
        sortCommand!.Force.Should().BeTrue();
        sortCommand.Consent.Granted.Should().Equal(EffectKind.Write);

        using var ingest = actions.CreateIngestDeployment("main", "eco:test", targets);
        targets.Clear();
        ingest.RequiredGrants.Should().Equal(EffectKind.Write);
        ingest.HostEnforcesConsent.Should().BeTrue();
        (await ingest.ApproveAsync(PlanApproval.Confirm(ingest.RequiredGrants))).Should().NotBeNull();
        ingestCommand!.InstanceId.Should().Be("main");
        ingestCommand.GameId.Should().Be("eco:test");
        ingestCommand.Targets.Should().ContainSingle()
            .Which.Target.RelativePath.Should().Be("mods/a.jar");
        ingestCommand.Consent.Granted.Should().Equal(EffectKind.Write);
        ingest.Phase.Should().Be(DesktopActionPhase.Running);

        using var pin = actions.CreatePinPack("eco:test", "main", "pack-a", pinned: true);
        pin.RequiredGrants.Should().Equal(EffectKind.Write);
        pin.HostEnforcesConsent.Should().BeTrue();
        (await pin.ApproveAsync(PlanApproval.Confirm(pin.RequiredGrants))).Should().NotBeNull();
        pinCommand!.PackId.Should().Be("pack-a");
        pinCommand.Pinned.Should().BeTrue();
        pinCommand.Consent.Granted.Should().Equal(EffectKind.Write);
        pin.Phase.Should().Be(DesktopActionPhase.Running);

        var policy = new ContentUpdatePolicy(ContentUpdateModes.OnLaunch);
        using var setPolicy = actions.CreateSetContentUpdatePolicy("eco:test", policy);
        setPolicy.RequiredGrants.Should().Equal(EffectKind.Write);
        setPolicy.HostEnforcesConsent.Should().BeTrue();
        policyCommand.Should().BeNull("policy must not be written before explicit approval");
        var result = await setPolicy.ApproveAsync(PlanApproval.Confirm(setPolicy.RequiredGrants));
        result.Should().Be(policy);
        setPolicy.Phase.Should().Be(DesktopActionPhase.Succeeded);
        policyCommand!.GameId.Should().Be("eco:test");
        policyCommand.Policy.Should().Be(policy);
        policyCommand.Consent.PlanId.Should().BeNull();
        policyCommand.Consent.PlanHash.Should().BeNull();
        policyCommand.Consent.Granted.Should().Equal(EffectKind.Write);
    }

    [Fact]
    public async Task Account_actions_wire_bind_login_refresh_and_remove()
    {
        var api = new ScriptedApplicationApi();
        ActionTestSupport.ConfigureIdleOperation(api);
        AccountBinding? bindingResult = null;
        string? bindConsumer = null;
        string? bindAccount = null;
        ConsentGrant? bindGrant = null;
        AccountLoginCommand? loginCommand = null;
        ConsentGrant? loginGrant = null;
        string? loginKey = null;
        string? refreshAccount = null;
        ConsentGrant? refreshGrant = null;
        string? refreshKey = null;
        string? removeAccount = null;
        ConsentGrant? removeGrant = null;
        string? removeKey = null;
        api.SetAccountBinding = (consumer, account, grant, _) =>
        {
            bindConsumer = consumer;
            bindAccount = account;
            bindGrant = grant;
            return Task.FromResult(new AccountBinding(consumer, account));
        };
        api.StartLogin = (command, grant, key, _) =>
        {
            loginCommand = command;
            loginGrant = grant;
            loginKey = key;
            return Task.FromResult(IdleHandle<AccountLoginOutcome>("op-login"));
        };
        api.RefreshAccount = (account, grant, key, _) =>
        {
            refreshAccount = account;
            refreshGrant = grant;
            refreshKey = key;
            return Task.FromResult(IdleHandle<AccountRefreshOutcome>("op-refresh"));
        };
        api.RemoveAccount = (account, grant, key, _) =>
        {
            removeAccount = account;
            removeGrant = grant;
            removeKey = key;
            return Task.FromResult(IdleHandle<AccountRemoveOutcome>("op-remove"));
        };

        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new AccountActionsViewModel(api, board);

        using var bind = actions.CreateBind("default", "acc-1");
        bind.RequiredGrants.Should().Equal(EffectKind.Write);
        bind.HostEnforcesConsent.Should().BeTrue();
        bindConsumer.Should().BeNull();
        bindingResult = await bind.ApproveAsync(PlanApproval.Confirm(bind.RequiredGrants));
        bindingResult.Should().NotBeNull();
        bindConsumer.Should().Be("default");
        bindAccount.Should().Be("acc-1");
        bindGrant!.PlanId.Should().BeNull();
        bindGrant.PlanHash.Should().BeNull();
        bindGrant.Granted.Should().Equal(EffectKind.Write);
        bind.Phase.Should().Be(DesktopActionPhase.Succeeded);

        var login = new AccountLoginCommand("prompt-provider", UsernameHint: "alice");
        using var loginAction = actions.CreateLogin(login);
        loginAction.RequiredGrants.Should().Equal(
            EffectKind.Write,
            EffectKind.Network,
            EffectKind.Secret);
        loginAction.HostEnforcesConsent.Should().BeTrue();
        loginKey.Should().BeNull();
        (await loginAction.ApproveAsync(PlanApproval.Confirm(loginAction.RequiredGrants)))
            .Should().NotBeNull();
        loginCommand.Should().Be(login);
        loginGrant!.PlanId.Should().BeNull();
        loginGrant.PlanHash.Should().BeNull();
        loginGrant.Granted.Should().Equal(EffectKind.Write, EffectKind.Network, EffectKind.Secret);
        loginKey.Should().NotBeNullOrWhiteSpace();
        loginAction.Phase.Should().Be(DesktopActionPhase.Running);
        loginAction.OperationId.Should().Be("op-login");

        using var refresh = actions.CreateRefresh("acc-1");
        refresh.RequiredGrants.Should().Equal(
            EffectKind.Write,
            EffectKind.Network,
            EffectKind.Secret);
        refresh.HostEnforcesConsent.Should().BeTrue();
        (await refresh.ApproveAsync(PlanApproval.Confirm(refresh.RequiredGrants)))
            .Should().NotBeNull();
        refreshAccount.Should().Be("acc-1");
        refreshGrant!.PlanId.Should().BeNull();
        refreshGrant.PlanHash.Should().BeNull();
        refreshGrant.Granted.Should().Equal(EffectKind.Write, EffectKind.Network, EffectKind.Secret);
        refreshKey.Should().NotBeNullOrWhiteSpace();
        refresh.Phase.Should().Be(DesktopActionPhase.Running);

        using var remove = actions.CreateRemove("acc-1");
        remove.RequiredGrants.Should().Equal(EffectKind.Delete);
        remove.HostEnforcesConsent.Should().BeTrue();
        (await remove.ApproveAsync(PlanApproval.Confirm(remove.RequiredGrants))).Should().NotBeNull();
        removeAccount.Should().Be("acc-1");
        removeGrant!.PlanId.Should().BeNull();
        removeGrant.PlanHash.Should().BeNull();
        removeGrant.Granted.Should().Equal(EffectKind.Delete);
        removeKey.Should().NotBeNullOrWhiteSpace();
        remove.Phase.Should().Be(DesktopActionPhase.Running);
    }

    [Fact]
    public async Task Settings_actions_require_explicit_local_approval_before_calling_host()
    {
        var api = new ScriptedApplicationApi();
        var setCalls = 0;
        var renameCalls = 0;
        string? keySeen = null;
        string? valueSeen = null;
        string? nameSeen = null;
        ConsentGrant? setGrant = null;
        ConsentGrant? renameGrant = null;
        var setting = new SettingView(
            ProductSettingKeys.UpdateChannel,
            "beta",
            "store",
            "stable",
            "Update channel",
            ["stable", "beta"],
            "enum");
        var identity = new LocalIdentity(
            "local-1",
            "Alice",
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch);
        api.SetSetting = (key, value, grant, _) =>
        {
            setCalls++;
            keySeen = key;
            valueSeen = value;
            setGrant = grant;
            return Task.FromResult(setting);
        };
        api.RenameLocalIdentity = (name, grant, _) =>
        {
            renameCalls++;
            nameSeen = name;
            renameGrant = grant;
            return Task.FromResult(identity);
        };

        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new SettingsActionsViewModel(api, board);

        using var update = actions.CreateUpdateSetting(
            ProductSettingKeys.UpdateChannel,
            "beta");
        update.RequiredGrants.Should().Equal(EffectKind.Write);
        update.HostEnforcesConsent.Should().BeTrue();
        setCalls.Should().Be(0);
        (await update.ApproveAsync(new PlanApproval(true, []))).Should().BeNull();
        setCalls.Should().Be(0);
        update.Error!.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        (await update.ApproveAsync(PlanApproval.Confirm(update.RequiredGrants))).Should().Be(setting);
        setCalls.Should().Be(1);
        keySeen.Should().Be(ProductSettingKeys.UpdateChannel);
        valueSeen.Should().Be("beta");
        setGrant!.PlanId.Should().BeNull();
        setGrant.PlanHash.Should().BeNull();
        setGrant.Granted.Should().Equal(EffectKind.Write);
        update.Phase.Should().Be(DesktopActionPhase.Succeeded);

        using var rename = actions.CreateRenameIdentity("Alice");
        rename.RequiredGrants.Should().Equal(EffectKind.Write);
        rename.HostEnforcesConsent.Should().BeTrue();
        renameCalls.Should().Be(0);
        (await rename.ApproveAsync(PlanApproval.Confirm(rename.RequiredGrants))).Should().Be(identity);
        renameCalls.Should().Be(1);
        nameSeen.Should().Be("Alice");
        renameGrant!.PlanId.Should().BeNull();
        renameGrant.PlanHash.Should().BeNull();
        renameGrant.Granted.Should().Equal(EffectKind.Write);
        rename.Phase.Should().Be(DesktopActionPhase.Succeeded);
    }
}
