using System.Text.Json;
using FluentAssertions;
using Re.Application.Api;
using Re.Application.Product;
using Re.Application.ContentUpdates;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Tests.Api;

public sealed class ContentApiTests
{
    private static ConsentGrant WriteGrant => new(Granted: [EffectKind.Write]);

    private static (ApiFakeGame Game, ApplicationRuntime Runtime, ApiFakeSettingsPort Settings) Create(
        Action<ApiFakeGame>? configure = null,
        Action<ApplicationApiDependencies>? configureDependencies = null)
    {
        var game = new ApiFakeGame(ApiFixtures.Status());
        configure?.Invoke(game);
        var registry = new GameStatusRegistry();
        registry.Add(game);
        var settings = new ApiFakeSettingsPort();
        var dependencies = new ApplicationApiDependencies
        {
            Games = registry,
            Targets = new GameTargetRegistry(registry),
            ContentPacks = new ContentPackWorkflow(registry),
            ContentUpdates = new ContentUpdateWorkflow(registry, settings),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
            Time = new FixedTimeProvider(ApiFixtures.Start),
        };
        configureDependencies?.Invoke(dependencies);
        var runtime = ApplicationRuntime.Create(dependencies);
        return (game, runtime, settings);
    }

    [Fact]
    public async Task Profiles_filter_disabled_entries_and_page_with_bound_cursors()
    {
        var (_, runtime, _) = Create();
        var all = await runtime.Api.QueryContentProfilesAsync(
            new ContentProfilesQuery(GameId: "eco:test"));
        all.Items.Should().ContainSingle();
        all.Items[0].Entries.Should().HaveCount(2);

        var enabled = await runtime.Api.QueryContentProfilesAsync(
            new ContentProfilesQuery(IncludeDisabled: false));
        enabled.Items[0].Entries.Should().ContainSingle(entry => entry.Id == "mod:a");

        var first = await runtime.Api.QueryContentProfilesAsync(
            new ContentProfilesQuery(Kind: ContentKinds.Mod, Page: new PageRequest(1)));
        first.Items.Should().ContainSingle();
        first.NextCursor.Should().BeNull();

        var profile = await runtime.Api.GetContentProfileAsync("eco:test", "main");
        profile.Edit.Enabled.Should().BeTrue();
    }

    [Fact]
    public async Task Content_errors_map_stable_domain_codes()
    {
        var (_, runtime, _) = Create();
        var noGame = () => runtime.Api.GetContentProfileAsync("eco:missing", "main");
        (await noGame.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ContentErrorCodes.NoGame);

        var noInstance = () => runtime.Api.GetContentProfileAsync("eco:test", "missing");
        (await noInstance.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ContentErrorCodes.NoInstance);
    }

    [Fact]
    public async Task Search_pages_by_provider_page_and_returns_stale_cursor_with_current_generation()
    {
        var (_, runtime, _) = Create();
        var query = new ContentSearchQuery(
            "a", GameId: "eco:test", InstanceId: "main", Page: new PageRequest(1));
        var first = await runtime.Api.SearchContentAsync(query);
        first.Items.Should().ContainSingle();
        first.NextCursor.Should().NotBeNull();

        var second = await runtime.Api.SearchContentAsync(query with
        {
            Page = new PageRequest(1, first.NextCursor),
        });
        second.Items.Should().ContainSingle();
        second.Items[0].Id.Should().NotBe(first.Items[0].Id);

        runtime.NotifyCatalogChanged("gen-2", "d2", "permissive", "4");
        var stale = () => runtime.Api.SearchContentAsync(query with
        {
            Page = new PageRequest(1, first.NextCursor),
        });
        var error = (await stale.Should().ThrowAsync<ApiException>()).Which.Error;
        error.Code.Should().Be(ApiErrorCodes.StaleCursor);
        error.Details!["generation"].Should().Be("gen-2");
    }

    [Fact]
    public async Task Content_plan_and_apply_require_matching_plan_and_grants()
    {
        var (game, runtime, _) = Create();
        var command = new ContentPlanCommand(
            "main",
            [new ContentSelection("catalog:mod-a")],
            GameId: "eco:test");
        var plan = await runtime.Api.PlanContentAsync(command);
        plan.CanApply.Should().BeTrue();
        plan.RequiredGrants.Should().BeEquivalentTo([EffectKind.Write, EffectKind.Network]);
        plan.Packages.Should().ContainSingle();

        var missing = () => runtime.Api.ApplyContentAsync(new ContentApplyCommand(
            "main", [new ContentSelection("catalog:mod-a")], new ConsentGrant(), GameId: "eco:test"));
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var mismatch = () => runtime.Api.ApplyContentAsync(new ContentApplyCommand(
            "main",
            [new ContentSelection("catalog:mod-a")],
            new ConsentGrant(plan.PlanId, "wrong", [EffectKind.Write, EffectKind.Network]),
            GameId: "eco:test"));
        (await mismatch.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        var missingGrant = () => runtime.Api.ApplyContentAsync(new ContentApplyCommand(
            "main",
            [new ContentSelection("catalog:mod-a")],
            new ConsentGrant(plan.PlanId, plan.PlanHash, [EffectKind.Write]),
            GameId: "eco:test"));
        (await missingGrant.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var handle = await runtime.Api.ApplyContentAsync(new ContentApplyCommand(
            "main",
            [new ContentSelection("catalog:mod-a")],
            new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants),
            GameId: "eco:test"));
        var outcome = await handle.WaitAsync();
        outcome.IsSuccess.Should().BeTrue();
        outcome.Value!.Applied.Should().BeTrue();
        outcome.Value.Packages.Should().ContainSingle();
        game.ApplyRequests.Should().ContainSingle();
        game.ApplyRequests[0]!.Confirmed.Should().BeTrue();
        game.ApplyRequests[0]!.AllowDownload.Should().BeTrue();
        var json = JsonSerializer.Serialize(outcome.Value, ApplicationApiJsonContext.Default.ContentApplyOutcome);
        json.Should().NotContain("next").And.NotContain("command");
    }

    [Fact]
    public async Task A_conflicting_content_plan_is_a_normal_result_and_not_applicable_to_apply()
    {
        var (game, runtime, _) = Create(fake =>
            fake.Resolution = new ContentResolution(false, [])
            {
                Conflicts = [new ContentConflict("catalog:mod-a", "missing", "missing dependency")],
            });
        var command = new ContentPlanCommand(
            "main",
            [new ContentSelection("catalog:mod-a")],
            GameId: "eco:test");
        var plan = await runtime.Api.PlanContentAsync(command);
        plan.CanApply.Should().BeFalse();
        plan.Diagnostics.Should().Contain(diagnostic => diagnostic.Code == "content.conflict");

        var action = () => runtime.Api.ApplyContentAsync(new ContentApplyCommand(
            "main",
            [new ContentSelection("catalog:mod-a")],
            new ConsentGrant(plan.PlanId, plan.PlanHash, [EffectKind.Write, EffectKind.Network]),
            GameId: "eco:test"));
        (await action.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
    }

    [Fact]
    public async Task Content_edits_are_single_step_mutations_with_write_grants()
    {
        var (game, runtime, _) = Create();
        var missing = () => runtime.Api.SetContentEnabledAsync(new ContentToggleCommand(
            "main", ["mod:b"], true, new ConsentGrant(), "eco:test"));
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var planGrant = () => runtime.Api.SetContentEnabledAsync(new ContentToggleCommand(
            "main", ["mod:b"], true, new ConsentGrant("p", "h", [EffectKind.Write]), "eco:test"));
        (await planGrant.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        var enable = new ConsentGrant(Granted: [EffectKind.Write]);
        var toggled = await runtime.Api.SetContentEnabledAsync(
            new ContentToggleCommand("main", ["mod:b"], true, enable, "eco:test"));
        toggled.Entries.Single(entry => entry.Id == "mod:b").Enabled.Should().BeTrue();
        game.ToggleRequests.Should().ContainSingle(request => request!.Confirmed);

        var ordered = await runtime.Api.ReorderContentAsync(
            new ContentOrderCommand("main", ["mod:b", "mod:a"], enable, "eco:test"));
        ordered.Entries[0].Id.Should().Be("mod:b");

        var sorted = await runtime.Api.SortContentAsync(
            new ContentSortCommand("main", enable, "eco:test"));
        sorted.InstanceId.Should().Be("main");

        game.Edits = new ContentEditView(Enabled: false, Order: false, Sort: false);
        var unsupported = () => runtime.Api.SetContentEnabledAsync(
            new ContentToggleCommand("main", ["mod:b"], true, enable, "eco:test"));
        (await unsupported.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ContentErrorCodes.EditUnsupported);
    }

    [Fact]
    public async Task Deployment_state_plan_apply_verify_track_the_domain_plan_hash()
    {
        var (game, runtime, _) = Create();
        var state = await runtime.Api.GetDeploymentStateAsync(
            new DeploymentQuery("main", GameId: "eco:test"));
        state.Revision.Should().Be("rev-1");

        var plan = await runtime.Api.PlanDeploymentAsync(
            new DeploymentQuery("main", GameId: "eco:test"));
        plan.CanApply.Should().BeTrue();
        plan.RequiredGrants.Should().Contain(EffectKind.Write);
        plan.PlanHash.Should().NotBeNullOrWhiteSpace();

        var missing = () => runtime.Api.ApplyDeploymentAsync(
            new DeploymentApplyCommand("main", new ConsentGrant(), GameId: "eco:test"));
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var mismatch = () => runtime.Api.ApplyDeploymentAsync(new DeploymentApplyCommand(
            "main", new ConsentGrant(plan.PlanId, "other", plan.RequiredGrants), GameId: "eco:test"));
        (await mismatch.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        var handle = await runtime.Api.ApplyDeploymentAsync(new DeploymentApplyCommand(
            "main",
            new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants),
            GameId: "eco:test"));
        var applied = await handle.WaitAsync();
        applied.IsSuccess.Should().BeTrue();
        applied.Value!.Linked.Should().Be(1);
        game.DeploymentRequests.Should().ContainSingle();
        game.DeploymentRequests[0]!.ExpectedPlanHash.Should().Be("plan-hash");

        var verified = await runtime.Api.VerifyDeploymentAsync(
            new DeploymentQuery("main", GameId: "eco:test"));
        verified.Ok.Should().BeTrue();

        game.DeploymentState = game.DeploymentState with
        {
            Files =
            [
                new ContentFileState(
                    new ContentFileTarget("content", "mods/a.jar"),
                    "mod:a",
                    ContentDeploymentStates.Modified,
                    "sha",
                    "sha"),
            ],
        };
        var drift = await runtime.Api.VerifyDeploymentAsync(
            new DeploymentQuery("main", GameId: "eco:test"));
        drift.Ok.Should().BeFalse("drift is a normal typed result");
        drift.Modified.Should().Be(1);
    }

    [Fact]
    public async Task Deployment_ingest_and_purge_validate_grants()
    {
        var (game, runtime, _) = Create();
        var ingestMissing = () => runtime.Api.IngestDeploymentAsync(
            new DeploymentIngestCommand("main", new ConsentGrant(), GameId: "eco:test"));
        (await ingestMissing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var ingest = await runtime.Api.IngestDeploymentAsync(new DeploymentIngestCommand(
            "main",
            new ConsentGrant(Granted: [EffectKind.Write]),
            GameId: "eco:test",
            Targets:
            [
                new ContentDeploymentIngestTarget(
                    new ContentFileTarget("content", "mods/a.jar"), "mod:a"),
            ]));
        var ingestOutcome = await ingest.WaitAsync();
        ingestOutcome.IsSuccess.Should().BeTrue(ingestOutcome.Error?.Message);
        ingestOutcome.Value!.Adopted.Should().Be(1);
        game.IngestRequests.Should().ContainSingle(request =>
            request.Confirmed
            && request.InstanceId == "main"
            && request.Targets!.Count == 1
            && request.Targets[0].EntryId == "mod:a");

        var purgePlan = await runtime.Api.PlanDeploymentPurgeAsync(
            new DeploymentPurgePlanQuery("main", GameId: "eco:test"));
        purgePlan.RequiredGrants.Should().Contain(EffectKind.Delete);
        purgePlan.Effects.Should().Contain(effect =>
            effect.Detail == "force=false");
        var purge = await runtime.Api.PurgeDeploymentAsync(new DeploymentPurgeCommand(
            "main",
            new ConsentGrant(purgePlan.PlanId, purgePlan.PlanHash, purgePlan.RequiredGrants),
            GameId: "eco:test"));
        (await purge.WaitAsync()).IsSuccess.Should().BeTrue();
        game.PurgeRequests.Should().ContainSingle(request =>
            request.Confirmed && request.InstanceId == "main" && !request.Force);
    }

    [Fact]
    public async Task Purge_force_is_bound_to_the_plan_and_a_force_false_grant_cannot_purge_force()
    {
        var (game, runtime, _) = Create();
        var plan = await runtime.Api.PlanDeploymentPurgeAsync(
            new DeploymentPurgePlanQuery("main", GameId: "eco:test"));
        var grant = new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants);
        var forcePlan = await runtime.Api.PlanDeploymentPurgeAsync(
            new DeploymentPurgePlanQuery("main", GameId: "eco:test", Force: true));
        forcePlan.PlanHash.Should().NotBe(plan.PlanHash);
        forcePlan.PlanId.Should().NotBe(plan.PlanId);
        forcePlan.Effects.Should().Contain(effect => effect.Detail == "force=true");

        var mismatch = () => runtime.Api.PurgeDeploymentAsync(
            new DeploymentPurgeCommand("main", grant, GameId: "eco:test", Force: true));
        (await mismatch.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        var handle = await runtime.Api.PurgeDeploymentAsync(new DeploymentPurgeCommand(
            "main",
            new ConsentGrant(forcePlan.PlanId, forcePlan.PlanHash, forcePlan.RequiredGrants),
            GameId: "eco:test",
            Force: true));
        (await handle.WaitAsync()).IsSuccess.Should().BeTrue();
        game.PurgeRequests.Should().ContainSingle(request => request.Confirmed && request.Force);
    }

    [Fact]
    public async Task Packs_list_check_plan_apply_pin_and_rollback_through_the_workflow()
    {
        var (game, runtime, _) = Create();
        var generations = await runtime.Api.QueryPackGenerationsAsync(
            new PackQuery(GameId: "eco:test"));
        generations.Items.Should().HaveCount(2);

        var check = await runtime.Api.CheckPackAsync(
            new PackCheckQuery("eco:test", "main", "pack-a"));
        check.Available.Should().BeTrue();

        var applyPlan = await runtime.Api.PlanPackApplyAsync(
            new PackApplyPlanQuery("eco:test", "main", "pack-a", Generation: "g2"));
        applyPlan.CanApply.Should().BeTrue();
        applyPlan.RequiredGrants.Should().Contain([EffectKind.Write, EffectKind.Network]);

        var missing = () => runtime.Api.ApplyPackAsync(
            new PackApplyCommand("eco:test", "main", "pack-a", new ConsentGrant()));
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var applied = await runtime.Api.ApplyPackAsync(new PackApplyCommand(
            "eco:test", "main", "pack-a",
            new ConsentGrant(applyPlan.PlanId, applyPlan.PlanHash, applyPlan.RequiredGrants),
            Generation: "g2"));
        (await applied.WaitAsync()).Value!.ToVersion.Should().Be("2.0");
        game.PackApplyRequests.Should().ContainSingle(request =>
            request!.Confirmed
            && request.PackId == "pack-a"
            && request.Generation == "g2"
            && request.AllowNetwork);
        game.PackCheckCalls.Should().BeGreaterThan(0);

        var pinMissing = () => runtime.Api.PinPackAsync(
            new PackPinCommand("eco:test", "main", "pack-a", true, new ConsentGrant()));
        (await pinMissing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        var pin = await runtime.Api.PinPackAsync(new PackPinCommand(
            "eco:test", "main", "pack-a", true, new ConsentGrant(Granted: [EffectKind.Write])));
        (await pin.WaitAsync()).IsSuccess.Should().BeTrue();
        game.PinRequests.Should().ContainSingle(request => request.Pinned && request.PackId == "pack-a");

        var rollbackPlan = await runtime.Api.PlanPackRollbackAsync(
            new PackRollbackPlanQuery("eco:test", "main", "pack-a"));
        var rollback = await runtime.Api.RollbackPackAsync(new PackRollbackCommand(
            "eco:test", "main", "pack-a",
            new ConsentGrant(rollbackPlan.PlanId, rollbackPlan.PlanHash, rollbackPlan.RequiredGrants)));
        (await rollback.WaitAsync()).IsSuccess.Should().BeTrue();
        game.RollbackRequests.Should().ContainSingle(request => request.PackId == "pack-a");
    }

    [Fact]
    public async Task Content_update_policy_requires_planless_write_consent_without_side_effects()
    {
        var (_, runtime, settings) = Create();
        var before = runtime.State.Snapshot();
        var policy = new ContentUpdatePolicy(ContentUpdateModes.Always);

        var missing = () => runtime.Api.SetContentUpdatePolicyAsync(
            new ContentUpdatePolicyCommand("eco:test", policy, new ConsentGrant()));
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var incomplete = () => runtime.Api.SetContentUpdatePolicyAsync(
            new ContentUpdatePolicyCommand(
                "eco:test", policy, new ConsentGrant(Granted: [EffectKind.Delete])));
        (await incomplete.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var stale = () => runtime.Api.SetContentUpdatePolicyAsync(
            new ContentUpdatePolicyCommand(
                "eco:test",
                policy,
                new ConsentGrant("stale-plan", "stale-hash", [EffectKind.Write])));
        (await stale.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        settings.WriteCalls.Should().Be(0);
        runtime.State.Snapshot().Should().Be(before);
        (await runtime.Dependencies.ContentUpdates!.GetPolicyAsync("eco:test"))
            .Should().Be(ContentUpdatePolicy.Default);

        var stored = await runtime.Api.SetContentUpdatePolicyAsync(
            new ContentUpdatePolicyCommand("eco:test", policy, WriteGrant));
        stored.Mode.Should().Be(ContentUpdateModes.Always);
        settings.WriteCalls.Should().Be(1);
        (await runtime.Dependencies.ContentUpdates!.GetPolicyAsync("eco:test"))
            .Should().Be(policy);
    }

    [Fact]
    public async Task Content_updates_query_plan_is_read_only_and_check_needs_network_consent()
    {
        var (game, runtime, settings) = Create();

        var initialRows = await runtime.Api.QueryContentUpdatesAsync(
            new ContentUpdatesQuery(GameId: "eco:test"));
        initialRows.Items.Should().ContainSingle(row => !row.Available);
        var initialPlan = await runtime.Api.PlanContentUpdateAsync(
            new ContentUpdatePlanQuery("eco:test", "main"));
        initialPlan.CanApply.Should().BeFalse();
        initialPlan.Diagnostics.Should().Contain(item => item.Code == "content.update.check-required");
        game.UpdateCheckCalls.Should().Be(0, "query and plan must not call the provider");
        settings.WriteCalls.Should().Be(0, "query and plan must not write durable state");

        var policy = await runtime.Api.SetContentUpdatePolicyAsync(
            new ContentUpdatePolicyCommand(
                "eco:test", new ContentUpdatePolicy(ContentUpdateModes.Always), WriteGrant));
        policy.Mode.Should().Be(ContentUpdateModes.Always);

        var checkPlan = await runtime.Api.PlanContentUpdateCheckAsync(
            new ContentUpdateCheckQuery("eco:test", "main"));
        checkPlan.RequiredGrants.Should().BeEquivalentTo([EffectKind.Network, EffectKind.Write]);
        var missingCheckConsent = () => runtime.Api.CheckContentUpdateAsync(
            new ContentUpdateCheckCommand("eco:test", "main", new ConsentGrant()));
        (await missingCheckConsent.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var writesBefore = settings.WriteCalls;
        var checkHandle = await runtime.Api.CheckContentUpdateAsync(new ContentUpdateCheckCommand(
            "eco:test", "main",
            new ConsentGrant(checkPlan.PlanId, checkPlan.PlanHash, checkPlan.RequiredGrants)));
        var checkedOutcome = await checkHandle.WaitAsync();
        checkedOutcome.IsSuccess.Should().BeTrue(checkedOutcome.Error?.Message);
        checkedOutcome.Value!.Updates.Should().ContainSingle(row => row.Available);
        checkedOutcome.Value.DaemonEpoch.Should().Be(
            runtime.State.Snapshot().DaemonEpoch);
        game.UpdateCheckCalls.Should().Be(1);
        settings.WriteCalls.Should().BeGreaterThan(writesBefore);

        var rows = await runtime.Api.QueryContentUpdatesAsync(
            new ContentUpdatesQuery(GameId: "eco:test", InstanceId: "main"));
        rows.Items.Should().ContainSingle(row => row.Available);

        var plan = await runtime.Api.PlanContentUpdateAsync(
            new ContentUpdatePlanQuery("eco:test", "main"));
        plan.CanApply.Should().BeTrue();
        plan.RequiredGrants.Should().BeEquivalentTo([EffectKind.Write, EffectKind.Network]);
        plan.Effects.Should().Contain(effect => effect.Kind == EffectKind.Network);
        game.UpdateCheckCalls.Should().Be(1, "cached plan must not re-check");

        var missing = () => runtime.Api.ApplyContentUpdateAsync(
            new ContentUpdateApplyCommand("eco:test", "main", new ConsentGrant()));
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var noNetwork = () => runtime.Api.ApplyContentUpdateAsync(new ContentUpdateApplyCommand(
            "eco:test",
            "main",
            new ConsentGrant(plan.PlanId, plan.PlanHash, [EffectKind.Write])));
        (await noNetwork.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var handle = await runtime.Api.ApplyContentUpdateAsync(new ContentUpdateApplyCommand(
            "eco:test", "main",
            new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants)));
        var outcome = await handle.WaitAsync();
        outcome.IsSuccess.Should().BeTrue(outcome.Error?.Message);
        outcome.Value!.Updated.Should().BeTrue();
        game.UpdateApplyRequests.Should().ContainSingle(request =>
            request.GameId == "eco:test" && request.InstanceId == "main" && request.Confirmed);
    }

    [Fact]
    public async Task Content_update_capability_missing_maps_to_a_typed_error()
    {
        var game = new ApiFakeGame(ApiFixtures.Status());
        var registry = new GameStatusRegistry();
        registry.Add(game);
        var runtime = ApplicationRuntime.Create(new ApplicationApiDependencies
        {
            Games = registry,
            Targets = new GameTargetRegistry(registry),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
        });

        var action = () => runtime.Api.QueryContentUpdatesAsync(new ContentUpdatesQuery());
        (await action.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
    }

    [Fact]
    public async Task Long_running_apply_does_not_hold_the_planner_lock_and_same_request_dedupes()
    {
        var (game, runtime, _) = Create();
        var command = new ContentPlanCommand(
            "main", [new ContentSelection("catalog:mod-a")], GameId: "eco:test");
        var plan = await runtime.Api.PlanContentAsync(command);
        var grant = new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants);
        var apply = new ContentApplyCommand(
            "main", [new ContentSelection("catalog:mod-a")], grant, GameId: "eco:test");
        game.ApplyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        game.ApplyRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = await runtime.Api.ApplyContentAsync(apply, idempotencyKey: "apply-long");
        await game.ApplyStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var same = await runtime.Api.ApplyContentAsync(apply, idempotencyKey: "apply-long")
            .WaitAsync(TimeSpan.FromSeconds(2));
        same.AlreadyRunning.Should().BeTrue();
        same.OperationId.Should().Be(first.OperationId);

        var targetPlan = await runtime.Api.PlanTargetSwitchAsync("eco:test", "alt");
        var select = await runtime.Api.SelectTargetAsync(new TargetSelectCommand(
                "eco:test", "alt",
                new ConsentGrant(targetPlan.PlanId, targetPlan.PlanHash, targetPlan.RequiredGrants)))
            .WaitAsync(TimeSpan.FromSeconds(2));
        var selected = await select.WaitAsync().WaitAsync(TimeSpan.FromSeconds(2));
        selected.IsSuccess.Should().BeTrue(selected.Error?.Message);
        selected.Value!.Id.Should().Be("alt");

        game.ApplyRelease.SetResult();
        var outcome = await first.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.IsSuccess.Should().BeTrue(outcome.Error?.Message);
        game.ApplyRequests.Should().ContainSingle(request =>
            request!.InstanceId == "main" && request.AllowDownload && request.Confirmed);
    }

    [Fact]
    public async Task Apply_replans_under_lock_and_refuses_a_stale_consent_grant()
    {
        var (game, runtime, _) = Create();
        var command = new ContentPlanCommand(
            "main", [new ContentSelection("catalog:mod-a")], GameId: "eco:test");
        var plan = await runtime.Api.PlanContentAsync(command);
        await runtime.Api.SetContentEnabledAsync(new ContentToggleCommand(
            "main", ["mod:b"], true, new ConsentGrant(Granted: [EffectKind.Write]), "eco:test"));
        var stale = () => runtime.Api.ApplyContentAsync(new ContentApplyCommand(
            "main",
            [new ContentSelection("catalog:mod-a")],
            new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants),
            GameId: "eco:test"));
        (await stale.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
        game.ApplyRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Failed_checkpoint_restore_reports_recovery_required_and_redacts_evidence()
    {
        var checkpoints = new ApiFakeCheckpoints
        {
            RestoreFailure = new InvalidOperationException("restore failed password=restore-secret"),
        };
        var (game, runtime, _) = Create(
            fake => fake.FailApply = true,
            deps => deps.Checkpoints = checkpoints);
        var plan = await runtime.Api.PlanContentAsync(new ContentPlanCommand(
            "main", [new ContentSelection("catalog:mod-a")], GameId: "eco:test"));
        var handle = await runtime.Api.ApplyContentAsync(new ContentApplyCommand(
            "main",
            [new ContentSelection("catalog:mod-a")],
            new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants),
            GameId: "eco:test"));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        checkpoints.Creates.Should().Be(1);
        checkpoints.Restores.Should().Be(1);
        outcome.Status.Should().Be(OperationStatus.RecoveryRequired);
        outcome.Error.Should().NotBeNull();
        outcome.Diagnostics.Should().Contain(item =>
            item.Code == "content.apply.checkpoint-restore-failed");
        var typeInfo = ApplicationApiJsonContext.Default.GetTypeInfo(
            typeof(OperationOutcome<ContentApplyOutcome>));
        typeInfo.Should().NotBeNull();
        var json = JsonSerializer.Serialize(outcome, typeInfo!);
        json.Should().NotContain("restore-secret");
    }

    [Fact]
    public async Task Cancelling_apply_attempts_checkpoint_restore_and_reports_when_restore_fails()
    {
        var checkpoints = new ApiFakeCheckpoints();
        var (game, runtime, _) = Create(
            fake =>
            {
                fake.ApplyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                fake.ApplyRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            },
            deps => deps.Checkpoints = checkpoints);
        var command = new ContentPlanCommand(
            "main", [new ContentSelection("catalog:mod-a")], GameId: "eco:test");
        var plan = await runtime.Api.PlanContentAsync(command);
        var grant = new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants);
        var apply = new ContentApplyCommand(
            "main", [new ContentSelection("catalog:mod-a")], grant, GameId: "eco:test");

        var handle = await runtime.Api.ApplyContentAsync(apply);
        await game.ApplyStarted!.Task.WaitAsync(TimeSpan.FromSeconds(5));
        (await runtime.Api.CancelOperationAsync(handle.OperationId)).Accepted.Should().BeTrue();
        var canceled = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        canceled.Status.Should().Be(OperationStatus.Canceled);
        checkpoints.Creates.Should().Be(1);
        checkpoints.Restores.Should().Be(1);

        game.ApplyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        game.ApplyRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var repeatCommand = new ContentPlanCommand(
            "main", [new ContentSelection("catalog:mod-b")], GameId: "eco:test");
        var planAgain = await runtime.Api.PlanContentAsync(repeatCommand);
        var handleAgain = await runtime.Api.ApplyContentAsync(new ContentApplyCommand(
            "main",
            [new ContentSelection("catalog:mod-b")],
            new ConsentGrant(planAgain.PlanId, planAgain.PlanHash, planAgain.RequiredGrants),
            GameId: "eco:test"));
        await game.ApplyStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        checkpoints.RestoreFailure = new InvalidOperationException("restore broke");
        await runtime.Api.CancelOperationAsync(handleAgain.OperationId);
        var recovery = await handleAgain.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        recovery.Status.Should().Be(OperationStatus.RecoveryRequired);
        recovery.Diagnostics.Should().Contain(item =>
            item.Code == "content.apply.checkpoint-restore-failed");
        checkpoints.Restores.Should().Be(2);
    }

    [Fact]
    public async Task Deployment_apply_binds_consent_to_the_locked_domain_plan_hash()
    {
        var (game, runtime, _) = Create();
        var plan = await runtime.Api.PlanDeploymentAsync(
            new DeploymentQuery("main", GameId: "eco:test"));
        game.AfterDeploymentPlan = call =>
        {
            if (call == 3)
                game.DeploymentPlan = game.DeploymentPlan with { PlanHash = "plan-hash-2" };
        };

        var handle = await runtime.Api.ApplyDeploymentAsync(new DeploymentApplyCommand(
            "main",
            new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants),
            GameId: "eco:test"));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        outcome.IsSuccess.Should().BeFalse();
        outcome.Error!.Code.Should().Be(ContentDeploymentErrorCodes.PlanMismatch);
        game.DeploymentPlanCalls.Should().Be(3, "apply must not re-plan after consent validation");
        game.DeploymentRequests.Should().ContainSingle();
        game.DeploymentRequests[0]!.ExpectedPlanHash.Should().Be("plan-hash");
        game.DeploymentMutationCount.Should().Be(0);
    }

    [Fact]
    public async Task Content_profiles_snapshot_revision_is_captured_before_reading()
    {
        var first = new ApiFakeGame(ApiFixtures.Status("eco:one", "One"));
        var second = new ApiFakeGame(ApiFixtures.Status("eco:two", "Two"));
        var registry = new GameStatusRegistry();
        registry.Add(first);
        registry.Add(second);
        var runtime = ApplicationRuntime.Create(new ApplicationApiDependencies
        {
            Games = registry,
            Targets = new GameTargetRegistry(registry),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
            Time = new FixedTimeProvider(ApiFixtures.Start),
        });
        var mutated = false;
        first.OnListProfilesReturned = () =>
        {
            if (mutated)
                return;
            mutated = true;
            runtime.State.PublishDomain("content", gameId: "eco:one");
        };

        var page = await runtime.Api.QueryContentProfilesAsync(
            new ContentProfilesQuery(Page: new PageRequest(1)));

        page.StateRevision.Should().Be(0, "the snapshot was taken before the domain read");
        page.Items.Should().ContainSingle(profile => profile.GameId == "eco:one");
        page.NextCursor.Should().NotBeNull();
        var stale = () => runtime.Api.QueryContentProfilesAsync(
            new ContentProfilesQuery(Page: new PageRequest(1, page.NextCursor)));
        var error = (await stale.Should().ThrowAsync<ApiException>()).Which.Error;
        error.Code.Should().Be(ApiErrorCodes.StaleCursor);
        error.Details!["stateRevision"].Should().Be("1");
    }

    [Fact]
    public async Task Apply_content_publishes_implicit_checkpoint_events_on_success_and_failure()
    {
        var checkpoints = new ApiFakeCheckpoints();
        var (game, runtime, _) = Create(configureDependencies: deps => deps.Checkpoints = checkpoints);
        var plan = await runtime.Api.PlanContentAsync(new ContentPlanCommand(
            "main", [new ContentSelection("catalog:mod-a")], GameId: "eco:test"));
        var handle = await runtime.Api.ApplyContentAsync(new ContentApplyCommand(
            "main",
            [new ContentSelection("catalog:mod-a")],
            new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants),
            GameId: "eco:test"));
        (await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess.Should().BeTrue();
        checkpoints.Creates.Should().Be(1);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var events = await ApiFixtures.CollectUntilAsync(
            runtime.Api.WatchStateAsync(new StateCursor(0, "gen-1", runtime.State.DaemonEpoch), null, cts.Token),
            state => state.Revision >= 2);
        events.OfType<DomainChangedEvent>().Should().Contain(domain =>
            domain.Domain == "checkpoints"
            && domain.TargetId == "main"
            && domain.OperationId == handle.OperationId);
        events.OfType<DomainChangedEvent>().Should().Contain(domain => domain.Domain == "content");

        var failCheckpoints = new ApiFakeCheckpoints();
        var (failGame, failRuntime, _) = Create(
            fake => fake.FailApply = true,
            deps => deps.Checkpoints = failCheckpoints);
        var failPlan = await failRuntime.Api.PlanContentAsync(new ContentPlanCommand(
            "main", [new ContentSelection("catalog:mod-a")], GameId: "eco:test"));
        var failHandle = await failRuntime.Api.ApplyContentAsync(new ContentApplyCommand(
            "main",
            [new ContentSelection("catalog:mod-a")],
            new ConsentGrant(failPlan.PlanId, failPlan.PlanHash, failPlan.RequiredGrants),
            GameId: "eco:test"));
        var failed = await failHandle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        failed.IsSuccess.Should().BeFalse();
        failCheckpoints.Creates.Should().Be(1);
        failCheckpoints.Restores.Should().Be(1);
        var failEvents = await ApiFixtures.CollectUntilAsync(
            failRuntime.Api.WatchStateAsync(new StateCursor(0, "gen-1", failRuntime.State.DaemonEpoch), null, cts.Token),
            state => state.Revision >= 1);
        failEvents.OfType<DomainChangedEvent>().Should().ContainSingle(domain =>
            domain.Domain == "checkpoints"
            && domain.OperationId == failHandle.OperationId);
    }

    [Fact]
    public async Task Select_target_publishes_implicit_checkpoint_events_on_success_and_failure()
    {
        static GameStatus StatusWithBackupAlt()
        {
            var status = ApiFixtures.Status();
            var alt = status.Targets[1] with
            {
                Capabilities = [GameTargetCapabilities.Backup],
            };
            return status with { Targets = [status.Targets[0], alt] };
        }

        var checkpoints = new ApiFakeCheckpoints();
        var successGame = new ApiFakeGame(StatusWithBackupAlt());
        var successRuntime = ApiFixtures.Runtime(
            [successGame], configure: deps => deps.Checkpoints = checkpoints);
        var plan = await successRuntime.Api.PlanTargetSwitchAsync("eco:test", "alt");
        var selected = await successRuntime.Api.SelectTargetAsync(new TargetSelectCommand(
            "eco:test", "alt",
            new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants)));
        (await selected.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess.Should().BeTrue();
        checkpoints.Creates.Should().Be(1);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var events = await ApiFixtures.CollectUntilAsync(
            successRuntime.Api.WatchStateAsync(new StateCursor(0, "gen-1", successRuntime.State.DaemonEpoch), null, cts.Token),
            state => state.Revision >= 2);
        events.OfType<DomainChangedEvent>().Should().Contain(domain =>
            domain.Domain == "checkpoints" && domain.TargetId == "alt");
        events.OfType<DomainChangedEvent>().Should().Contain(domain => domain.Domain == "targets");

        var failCheckpoints = new ApiFakeCheckpoints();
        var failGame = new ApiFakeGame(StatusWithBackupAlt()) { FailSelect = true };
        var failRuntime = ApiFixtures.Runtime(
            [failGame], configure: deps => deps.Checkpoints = failCheckpoints);
        var failPlan = await failRuntime.Api.PlanTargetSwitchAsync("eco:test", "alt");
        var failed = await failRuntime.Api.SelectTargetAsync(new TargetSelectCommand(
            "eco:test", "alt",
            new ConsentGrant(failPlan.PlanId, failPlan.PlanHash, failPlan.RequiredGrants)));
        var failedOutcome = await failed.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        failedOutcome.IsSuccess.Should().BeFalse();
        failCheckpoints.Creates.Should().Be(1);
        var failEvents = await ApiFixtures.CollectUntilAsync(
            failRuntime.Api.WatchStateAsync(new StateCursor(0, "gen-1", failRuntime.State.DaemonEpoch), null, cts.Token),
            state => state.Revision >= 1);
        failEvents.OfType<DomainChangedEvent>().Should().ContainSingle(domain =>
            domain.Domain == "checkpoints"
            && domain.TargetId == "alt"
            && domain.OperationId == failed.OperationId);
    }

    [Fact]
    public async Task Pack_check_and_plan_conflicts_redact_secret_messages()
    {
        var (game, runtime, _) = Create(fake =>
        {
            fake.PackCheck = new ContentPackCheck(
                "eco:test",
                "main",
                "pack-a",
                "1.0",
                "2.0",
                true,
                false,
                "summary password=\"pack summary secret\"",
                ["change token: change-secret"]);
            fake.Resolution = new ContentResolution(false, [])
            {
                Conflicts =
                [
                    new ContentConflict(
                        "catalog:mod-a", "missing", "missing token: conflict-secret"),
                ],
            };
        });

        var check = await runtime.Api.CheckPackAsync(
            new PackCheckQuery("eco:test", "main", "pack-a"));
        var checkJson = JsonSerializer.Serialize(
            check, ApplicationApiJsonContext.Default.ContentPackCheck);
        checkJson.Should().NotContain("pack summary secret")
            .And.NotContain("change-secret");

        var plan = await runtime.Api.PlanContentAsync(new ContentPlanCommand(
            "main", [new ContentSelection("catalog:mod-a")], GameId: "eco:test"));
        plan.Conflicts.Should().ContainSingle();
        plan.Conflicts[0].Message.Should().NotContain("conflict-secret");
        plan.Diagnostics.Should().NotContain(item =>
            item.Message.Contains("conflict-secret", StringComparison.Ordinal));

        game.DeploymentPlan = game.DeploymentPlan with
        {
            Conflicts =
            [
                new ContentFileConflict(
                    new ContentFileTarget("content", "mods/a.jar"),
                    ["mod:a"],
                    "duplicate",
                    "duplicate token: deployment-secret"),
            ],
        };
        var deployment = await runtime.Api.PlanDeploymentAsync(
            new DeploymentQuery("main", GameId: "eco:test"));
        deployment.Conflicts.Should().ContainSingle();
        deployment.Conflicts[0].Message.Should().NotContain("deployment-secret");
        deployment.Diagnostics.Should().NotContain(item =>
            item.Message.Contains("deployment-secret", StringComparison.Ordinal));
    }

}
