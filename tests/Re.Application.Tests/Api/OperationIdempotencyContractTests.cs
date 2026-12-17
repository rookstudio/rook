using FluentAssertions;
using Re.Application.Api;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Tests.Api;

public sealed class OperationIdempotencyContractTests
{
    private static (ApiFakeGame Game, ApplicationRuntime Runtime) ContentRuntime()
    {
        var game = new ApiFakeGame(ApiFixtures.Status());
        var registry = new GameStatusRegistry();
        registry.Add(game);
        var runtime = ApplicationRuntime.Create(new ApplicationApiDependencies
        {
            Games = registry,
            Targets = new GameTargetRegistry(registry),
            Settings = new ApiFakeSettings(),
            LocalIdentities = new ApiFakeLocalIdentities(),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
            Time = new FixedTimeProvider(ApiFixtures.Start),
        });
        return (game, runtime);
    }

    private static async Task<(ContentPlanView Plan, ContentApplyCommand Command)> PlanContentAsync(
        ApplicationRuntime runtime,
        bool extraGrant = false,
        IReadOnlyList<EffectKind>? granted = null)
    {
        var plan = await runtime.Api.PlanContentAsync(new ContentPlanCommand(
            "main",
            [new ContentSelection("catalog:mod-a")],
            GameId: "eco:test"));
        var grants = (granted
            ?? (extraGrant
                ? plan.RequiredGrants.Append(EffectKind.Read).ToArray()
                : plan.RequiredGrants)).ToArray();
        return (plan, new ContentApplyCommand(
            "main",
            [new ContentSelection("catalog:mod-a")],
            new ConsentGrant(plan.PlanId, plan.PlanHash, grants),
            GameId: "eco:test"));
    }

    [Fact]
    public void Request_fingerprint_binds_kind_plan_consent_state_and_catalog_identity()
    {
        var state = new StateSnapshot("gen-1", 3, "epoch-1", "digest-1");
        var baseline = EffectPlanner.RequestFingerprint(
            "content.apply",
            "input-a",
            state,
            "plan-hash-a",
            [EffectKind.Write, EffectKind.Network]);

        EffectPlanner.RequestFingerprint(
                "content.apply",
                "input-a",
                state,
                "plan-hash-a",
                [EffectKind.Network, EffectKind.Write])
            .Should().Be(baseline, "the consent effect set is normalized before hashing");

        EffectPlanner.RequestFingerprint(
                "content.apply.other", "input-a", state, "plan-hash-a",
                [EffectKind.Write, EffectKind.Network])
            .Should().NotBe(baseline, "kind is bound into the fingerprint");
        EffectPlanner.RequestFingerprint(
                "content.apply", "input-b", state, "plan-hash-a",
                [EffectKind.Write, EffectKind.Network])
            .Should().NotBe(baseline, "normalized inputs are bound");
        EffectPlanner.RequestFingerprint(
                "content.apply", "input-a", state, "plan-hash-b",
                [EffectKind.Write, EffectKind.Network])
            .Should().NotBe(baseline, "plan hash is bound");
        EffectPlanner.RequestFingerprint(
                "content.apply", "input-a", state, "plan-hash-a",
                [EffectKind.Write, EffectKind.Network, EffectKind.Read])
            .Should().NotBe(baseline, "the consent effect set is bound");
        EffectPlanner.RequestFingerprint(
                "content.apply", "input-a", state with { Revision = 4 }, "plan-hash-a",
                [EffectKind.Write, EffectKind.Network])
            .Should().NotBe(baseline, "state revision is bound");
        EffectPlanner.RequestFingerprint(
                "content.apply", "input-a", state with { CatalogGeneration = "gen-2" }, "plan-hash-a",
                [EffectKind.Write, EffectKind.Network])
            .Should().NotBe(baseline, "catalog generation is bound");
        EffectPlanner.RequestFingerprint(
                "content.apply", "input-a", state with { CatalogDigest = "digest-2" }, "plan-hash-a",
                [EffectKind.Write, EffectKind.Network])
            .Should().NotBe(baseline, "catalog identity digest is bound");
    }

    [Fact]
    public async Task Coordinator_matches_kind_as_part_of_the_idempotency_binding()
    {
        var state = new StateHub(
            "gen-1", "digest-1", "permissive", "4",
            new FixedTimeProvider(ApiFixtures.Start));
        var coordinator = new OperationCoordinator(state);
        var first = await coordinator.StartAsync(
            "key-kind",
            "fp-kind",
            "Kind bound",
            "kind.one",
            (context, ct) => Task.FromResult(OperationRunResult<int>.Success(1)));
        (await first.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).Value.Should().Be(1);

        var conflict = () => coordinator.StartAsync(
            "key-kind",
            "fp-kind",
            "Kind bound",
            "kind.two",
            (context, ct) => Task.FromResult(OperationRunResult<int>.Success(2)));
        (await conflict.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);

        var retry = await coordinator.StartAsync(
            "key-kind",
            "fp-kind",
            "Kind bound",
            "kind.one",
            (context, ct) => Task.FromResult(OperationRunResult<int>.Success(99)));
        retry.AlreadyRunning.Should().BeTrue();
        retry.OperationId.Should().Be(first.OperationId);
        (await retry.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).Value.Should().Be(1);
    }

    [Fact]
    public async Task Apply_content_repeats_after_terminal_without_key_and_conflicts_when_key_reused_after_state_change()
    {
        var (game, runtime) = ContentRuntime();
        var (planOne, commandOne) = await PlanContentAsync(runtime);
        var first = await runtime.Api.ApplyContentAsync(commandOne);
        (await first.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess.Should().BeTrue();
        game.ApplyRequests.Should().HaveCount(1);

        // Same logical action with unchanged API inputs (a fresh consent is required because the
        // first apply moved the state revision and therefore the plan hash).
        var (planTwo, commandTwo) = await PlanContentAsync(runtime);
        planTwo.PlanHash.Should().NotBe(planOne.PlanHash);
        var repeated = await runtime.Api.ApplyContentAsync(commandTwo);
        repeated.OperationId.Should().NotBe(first.OperationId);
        repeated.AlreadyRunning.Should().BeFalse();
        (await repeated.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess.Should().BeTrue();
        game.ApplyRequests.Should().HaveCount(2);

        var (_, commandThree) = await PlanContentAsync(runtime);
        var explicitFirst = await runtime.Api.ApplyContentAsync(
            commandThree, idempotencyKey: "key-apply-state");
        (await explicitFirst.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess.Should().BeTrue();
        var (_, commandFour) = await PlanContentAsync(runtime);
        var conflict = () => runtime.Api.ApplyContentAsync(
            commandFour, idempotencyKey: "key-apply-state");
        (await conflict.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);
    }

    [Fact]
    public async Task Changed_consent_effect_set_with_same_key_conflicts_while_operation_is_live()
    {
        var (game, runtime) = ContentRuntime();
        game.ApplyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        game.ApplyRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (plan, command) = await PlanContentAsync(runtime);
        var first = await runtime.Api.ApplyContentAsync(command, idempotencyKey: "key-consent");
        await game.ApplyStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var extraConsent = new ContentApplyCommand(
            "main",
            [new ContentSelection("catalog:mod-a")],
            new ConsentGrant(
                plan.PlanId,
                plan.PlanHash,
                plan.RequiredGrants.Append(EffectKind.Read).ToArray()),
            GameId: "eco:test");
        var conflict = () => runtime.Api.ApplyContentAsync(
            extraConsent, idempotencyKey: "key-consent");
        (await conflict.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);

        var same = await runtime.Api.ApplyContentAsync(command, idempotencyKey: "key-consent");
        same.AlreadyRunning.Should().BeTrue();
        same.OperationId.Should().Be(first.OperationId);
        game.ApplyRelease.SetResult();
        (await first.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess.Should().BeTrue();
        game.ApplyRequests.Should().ContainSingle();
    }
}
