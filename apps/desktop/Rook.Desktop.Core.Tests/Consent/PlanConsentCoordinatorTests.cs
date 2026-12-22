using System.Runtime.CompilerServices;
using System.Threading.Channels;
using FluentAssertions;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Consent;

public sealed class PlanConsentCoordinatorTests
{
    private sealed class StateRig : IAsyncDisposable
    {
        public required ScriptedApplicationApi Api { get; init; }
        public required StateFeed Feed { get; init; }
        public required ApplicationStateCoordinator Coordinator { get; init; }
        public Channel<StateStamp> Stamps { get; } = Channel.CreateUnbounded<StateStamp>();

        public static async Task<StateRig> CreateAsync()
        {
            var api = new ScriptedApplicationApi();
            var feed = new StateFeed();
            api.WatchState = (_, _, ct) => feed.Watch(ct);
            var coordinator = new ApplicationStateCoordinator(
                api,
                control: null,
                options: new ApplicationStateCoordinatorOptions
                {
                    ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                    ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                    MaxReconnectAttempts = 1,
                },
                initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
            var rig = new StateRig { Api = api, Feed = feed, Coordinator = coordinator };
            coordinator.StampChanged += stamp => rig.Stamps.Writer.TryWrite(stamp);
            await coordinator.StartAsync();
            return rig;
        }

        public async ValueTask DisposeAsync() => await Coordinator.DisposeAsync();
    }

    private static EffectPlanView Plan(
        bool canApply = true,
        IReadOnlyList<EffectKind>? required = null,
        IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(
            "launch:plan-1",
            "plan-hash-1",
            canApply,
            [
                new Effect(EffectKind.Write, "targets"),
                new Effect(EffectKind.Process, "game:eco:test"),
            ],
            required ?? [EffectKind.Write, EffectKind.Process],
            diagnostics ?? []);

    private static OperationHandle<int> Handle(string id = "op-1") =>
        new(
            id,
            false,
            _ => throw new InvalidOperationException("lazy"),
            (_, ct) => NoEvents(ct));

    private static async IAsyncEnumerable<OperationEvent> NoEvents(
        [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }

    [Fact]
    public async Task Apply_requires_explicit_exact_approval_and_constructs_grant_only_from_required_kinds()
    {
        await using var rig = await StateRig.CreateAsync();
        var coordinator = new PlanConsentCoordinator(rig.Coordinator);
        var plan = Plan();
        var review = await coordinator.ReviewAsync(_ => Task.FromResult(plan));

        review.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        review.CanApply.Should().BeTrue();
        review.RequiredGrants.Should().Equal(EffectKind.Write, EffectKind.Process);

        var applyCalls = 0;
        ConsentGrant? granted = null;
        string? keyUsed = null;
        Task<OperationHandle<int>> Apply(
            EffectPlanView reviewed,
            ConsentGrant grant,
            string key,
            CancellationToken ct)
        {
            applyCalls++;
            granted = grant;
            keyUsed = key;
            return Task.FromResult(Handle());
        }

        var unconfirmed = await FluentActions.Awaiting(() => coordinator.ApplyAsync(
                review, PlanApproval.NotApproved, Apply))
            .Should().ThrowAsync<ApiException>();
        unconfirmed.Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        applyCalls.Should().Be(0);

        var missing = await FluentActions.Awaiting(() => coordinator.ApplyAsync(
                review, new PlanApproval(true, [EffectKind.Write]), Apply))
            .Should().ThrowAsync<ApiException>();
        missing.Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        missing.Which.Error.Details!["missing"].Should().Be("process");
        applyCalls.Should().Be(0);

        // Extra UI flags must never become additional granted effects.
        var handle = await coordinator.ApplyAsync(
            review,
            new PlanApproval(
                true,
                [EffectKind.Process, EffectKind.Write, EffectKind.Network]),
            Apply);
        handle.OperationId.Should().Be("op-1");
        applyCalls.Should().Be(1);
        granted.Should().NotBeNull();
        granted!.PlanId.Should().Be(plan.PlanId);
        granted.PlanHash.Should().Be(plan.PlanHash);
        granted.Granted.Should().Equal(EffectKind.Write, EffectKind.Process);
        keyUsed.Should().Be(review.IdempotencyKey);
        review.Phase.Should().Be(PlanConsentPhase.Running);
        review.OperationId.Should().Be("op-1");
        review.CanApply.Should().BeFalse();

        var again = await FluentActions.Awaiting(() => coordinator.ApplyAsync(
                review, PlanApproval.Confirm(plan), Apply))
            .Should().ThrowAsync<ApiException>();
        again.Which.Error.Code.Should().Be(DesktopErrorCodes.PlanAlreadyApplied);
        applyCalls.Should().Be(1);
    }

    [Fact]
    public async Task CannotApply_plan_refuses_apply_even_with_confirmation_and_keeps_diagnostics()
    {
        await using var rig = await StateRig.CreateAsync();
        var coordinator = new PlanConsentCoordinator(rig.Coordinator);
        var diagnostic = new ApiDiagnostic(
            "game.conflict",
            ApiSeverity.Error,
            "two targets conflict");
        var plan = Plan(canApply: false, required: [EffectKind.Delete], diagnostics: [diagnostic]);
        var review = await coordinator.ReviewAsync(_ => Task.FromResult(plan));

        review.Phase.Should().Be(PlanConsentPhase.CannotApply);
        review.CanApply.Should().BeFalse();
        review.Diagnostics.Should().ContainSingle().Which.Should().Be(diagnostic);

        var applyCalls = 0;
        var failure = await FluentActions.Awaiting(() => coordinator.ApplyAsync(
                review,
                PlanApproval.Confirm(plan),
                (_, _, _, _) =>
                {
                    applyCalls++;
                    return Task.FromResult(Handle());
                }))
            .Should().ThrowAsync<ApiException>();
        failure.Which.Error.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        failure.Which.Error.Diagnostics.Should().ContainSingle().Which.Should().Be(diagnostic);
        applyCalls.Should().Be(0);
    }

    [Fact]
    public async Task State_change_marks_plan_stale_and_refuses_apply()
    {
        await using var rig = await StateRig.CreateAsync();
        var coordinator = new PlanConsentCoordinator(rig.Coordinator);
        var review = await coordinator.ReviewAsync(_ => Task.FromResult(Plan()));
        review.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);

        rig.Feed.Emit(Stamps.Domain(1, "targets", gameId: "eco:test"));
        await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        await AsyncWait.UntilAsync(() => review.Phase == PlanConsentPhase.Stale);

        review.IsStale.Should().BeTrue();
        review.StaleReason.Should().Be("state.changed");
        review.CanApply.Should().BeFalse();
        var applyCalls = 0;
        var stale = await FluentActions.Awaiting(() => coordinator.ApplyAsync(
                review,
                PlanApproval.Confirm(review.Plan),
                (_, _, _, _) =>
                {
                    applyCalls++;
                    return Task.FromResult(Handle());
                }))
            .Should().ThrowAsync<ApiException>();
        stale.Which.Error.Code.Should().Be(DesktopErrorCodes.PlanStale);
        applyCalls.Should().Be(0);
    }

    [Fact]
    public async Task Catalog_change_marks_plan_stale()
    {
        await using var rig = await StateRig.CreateAsync();
        var coordinator = new PlanConsentCoordinator(rig.Coordinator);
        var review = await coordinator.ReviewAsync(_ => Task.FromResult(Plan()));

        rig.Feed.Emit(Stamps.Catalog(1, "gen-2"));
        await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        await AsyncWait.UntilAsync(() => review.Phase == PlanConsentPhase.Stale);
        review.StaleReason.Should().Be("catalog.changed");
    }

    [Fact]
    public async Task State_change_during_planning_returns_review_already_stale()
    {
        await using var rig = await StateRig.CreateAsync();
        var coordinator = new PlanConsentCoordinator(rig.Coordinator);
        var review = await coordinator.ReviewAsync(async _ =>
        {
            rig.Feed.Emit(Stamps.Domain(1, "games"));
            await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
            return Plan();
        });

        review.Phase.Should().Be(PlanConsentPhase.Stale);
        review.StaleReason.Should().Be("state.changed");
        review.CanApply.Should().BeFalse();
    }

    [Theory]
    [InlineData(ApiErrorCodes.ConsentRequired)]
    [InlineData(ApiErrorCodes.ConsentPlanMismatch)]
    [InlineData(ApiErrorCodes.PlanNotApplicable)]
    public async Task Host_plan_refusal_marks_stale_and_never_retries_apply(string code)
    {
        await using var rig = await StateRig.CreateAsync();
        var coordinator = new PlanConsentCoordinator(rig.Coordinator);
        var review = await coordinator.ReviewAsync(_ => Task.FromResult(Plan()));
        var calls = 0;

        var failure = await FluentActions.Awaiting(() => coordinator.ApplyAsync(
                review,
                PlanApproval.Confirm(review.Plan),
                (_, _, _, _) =>
                {
                    calls++;
                    return Task.FromException<OperationHandle<int>>(
                        new ApiException(new ApiError(code, "host refused")));
                }))
            .Should().ThrowAsync<ApiException>();
        failure.Which.Error.Code.Should().Be(code);
        calls.Should().Be(1);
        review.Phase.Should().Be(PlanConsentPhase.Stale);
        review.StaleReason.Should().Be(code);
        review.Error!.Code.Should().Be(code);
        review.CanApply.Should().BeFalse();

        var retry = await FluentActions.Awaiting(() => coordinator.ApplyAsync(
                review,
                PlanApproval.Confirm(review.Plan),
                (_, _, _, _) =>
                {
                    calls++;
                    return Task.FromResult(Handle());
                }))
            .Should().ThrowAsync<ApiException>();
        retry.Which.Error.Code.Should().Be(DesktopErrorCodes.PlanStale);
        calls.Should().Be(1, "a plan/consent refusal returns to planning without retrying apply");
    }

    [Fact]
    public async Task Concurrent_apply_hands_the_plan_to_exactly_one_caller()
    {
        await using var rig = await StateRig.CreateAsync();
        var coordinator = new PlanConsentCoordinator(rig.Coordinator);
        var review = await coordinator.ReviewAsync(_ => Task.FromResult(Plan()));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        async Task<OperationHandle<int>> Apply(
            EffectPlanView reviewed,
            ConsentGrant grant,
            string key,
            CancellationToken ct)
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Handle();
        }

        Task<OperationHandle<int>> Invoke() => coordinator.ApplyAsync(
            review,
            PlanApproval.Confirm(review.Plan),
            Apply);

        var first = Task.Run(Invoke);
        var second = Task.Run(Invoke);
        await entered.Task.TimeoutAsync();
        var loser = await Task.WhenAny(first, second).TimeoutAsync();
        var failure = await FluentActions.Awaiting(() => loser).Should().ThrowAsync<ApiException>();
        failure.Which.Error.Code.Should().Be(DesktopErrorCodes.PlanAlreadyApplied);
        calls.Should().Be(1);

        release.TrySetResult();
        var winner = first == loser ? second : first;
        (await winner.TimeoutAsync()).OperationId.Should().Be("op-1");
        review.Phase.Should().Be(PlanConsentPhase.Running);
    }

    [Fact]
    public async Task State_change_during_apply_marks_review_stale_and_is_not_overwritten()
    {
        await using var rig = await StateRig.CreateAsync();
        var coordinator = new PlanConsentCoordinator(rig.Coordinator);
        var review = await coordinator.ReviewAsync(_ => Task.FromResult(Plan()));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var apply = coordinator.ApplyAsync(
            review,
            PlanApproval.Confirm(review.Plan),
            async (_, _, _, ct) =>
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(ct);
                return Handle();
            });

        await entered.Task.TimeoutAsync();
        review.Phase.Should().Be(PlanConsentPhase.Starting);
        rig.Feed.Emit(Stamps.Domain(1, "targets", gameId: "eco:test"));
        await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        await AsyncWait.UntilAsync(
            () => review.Phase == PlanConsentPhase.Stale,
            because: "a state event during Starting must mark the review stale");

        release.TrySetResult();
        (await apply.TimeoutAsync()).OperationId.Should().Be("op-1");
        review.Phase.Should().Be(PlanConsentPhase.Stale);
        review.StaleReason.Should().Be("state.changed");
        review.CanApply.Should().BeFalse();
        review.IsStale.Should().BeTrue();
    }

    [Fact]
    public async Task Cancellation_after_state_change_refuses_to_restore_ready_for_consent()
    {
        await using var rig = await StateRig.CreateAsync();
        var coordinator = new PlanConsentCoordinator(rig.Coordinator);
        var review = await coordinator.ReviewAsync(_ => Task.FromResult(Plan()));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<OperationHandle<int>> Apply(
            EffectPlanView plan,
            ConsentGrant grant,
            string key,
            CancellationToken ct)
        {
            entered.TrySetResult();
            rig.Feed.Emit(Stamps.Domain(1, "targets", gameId: "eco:test"));
            await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
            throw new OperationCanceledException("cancelled during apply");
        }

        var apply = coordinator.ApplyAsync(
            review,
            PlanApproval.Confirm(review.Plan),
            Apply);

        await entered.Task.TimeoutAsync();
        await FluentActions.Awaiting(() => apply).Should().ThrowAsync<OperationCanceledException>();
        review.Phase.Should().Be(PlanConsentPhase.Stale);
        review.StaleReason.Should().Be("state.changed");
        review.CanApply.Should().BeFalse();

        var retry = await FluentActions.Awaiting(() => coordinator.ApplyAsync(
                review,
                PlanApproval.Confirm(review.Plan),
                (_, _, _, _) => Task.FromResult(Handle())))
            .Should().ThrowAsync<ApiException>();
        retry.Which.Error.Code.Should().Be(DesktopErrorCodes.PlanStale);
    }

    [Fact]
    public async Task Cancellation_without_state_change_restores_ready_for_consent()
    {
        await using var rig = await StateRig.CreateAsync();
        var coordinator = new PlanConsentCoordinator(rig.Coordinator);
        var review = await coordinator.ReviewAsync(_ => Task.FromResult(Plan()));

        var apply = coordinator.ApplyAsync(
            review,
            PlanApproval.Confirm(review.Plan),
            (_, _, _, _) => Task.FromException<OperationHandle<int>>(
                new OperationCanceledException("cancelled before starting")));

        await FluentActions.Awaiting(() => apply).Should().ThrowAsync<OperationCanceledException>();
        review.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
        review.CanApply.Should().BeTrue();
    }

    [Fact]
    public async Task Plan_hash_acknowledgement_requires_the_exact_reviewed_hash_and_grants()
    {
        var coordinator = new PlanConsentCoordinator();
        var plan = Plan();
        var review = await coordinator.ReviewAsync(
            _ => Task.FromResult(plan),
            requirePlanHashAcknowledgement: true);
        review.RequiresPlanHashAcknowledgement.Should().BeTrue();
        review.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);

        var applyCalls = 0;
        ConsentGrant? capturedGrant = null;
        Task<OperationHandle<int>> Apply(
            EffectPlanView reviewed,
            ConsentGrant grant,
            string key,
            CancellationToken ct)
        {
            applyCalls++;
            capturedGrant = grant;
            return Task.FromResult(Handle());
        }

        var missingGrant = await FluentActions.Awaiting(() => coordinator.ApplyAsync(
                review,
                new PlanApproval(true, [EffectKind.Write], plan.PlanHash),
                Apply))
            .Should().ThrowAsync<ApiException>();
        missingGrant.Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        applyCalls.Should().Be(0);

        var missingHash = await FluentActions.Awaiting(() => coordinator.ApplyAsync(
                review,
                new PlanApproval(true, [EffectKind.Write, EffectKind.Process]),
                Apply))
            .Should().ThrowAsync<ApiException>();
        missingHash.Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        missingHash.Which.Error.Details!["required"].Should().Be("plan-hash-acknowledgement");
        applyCalls.Should().Be(0);

        var wrongHash = await FluentActions.Awaiting(() => coordinator.ApplyAsync(
                review,
                new PlanApproval(true, [EffectKind.Write, EffectKind.Process], "other-hash"),
                Apply))
            .Should().ThrowAsync<ApiException>();
        wrongHash.Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        applyCalls.Should().Be(0);

        var handle = await coordinator.ApplyAsync(
            review,
            new PlanApproval(true, [EffectKind.Write, EffectKind.Process], plan.PlanHash),
            Apply);
        handle.OperationId.Should().Be("op-1");
        applyCalls.Should().Be(1);
        capturedGrant!.PlanId.Should().Be(plan.PlanId);
        capturedGrant.PlanHash.Should().Be(plan.PlanHash);
        capturedGrant.Granted.Should().Equal(EffectKind.Write, EffectKind.Process);

        var again = await FluentActions.Awaiting(() => coordinator.ApplyAsync(
                review,
                new PlanApproval(true, [EffectKind.Write, EffectKind.Process], plan.PlanHash),
                Apply))
            .Should().ThrowAsync<ApiException>();
        again.Which.Error.Code.Should().Be(DesktopErrorCodes.PlanAlreadyApplied);
        applyCalls.Should().Be(1);
    }

    [Fact]
    public void Single_step_grant_requires_confirmation_and_contains_exactly_required_kinds()
    {
        var unconfirmed = FluentActions.Invoking(() => PlanConsentCoordinator.CreateSingleStepGrant(
                [EffectKind.Write, EffectKind.Delete],
                confirmed: false))
            .Should().Throw<ApiException>();
        unconfirmed.Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var grant = PlanConsentCoordinator.CreateSingleStepGrant(
            [EffectKind.Delete, EffectKind.Write, EffectKind.Delete],
            confirmed: true);
        grant.PlanId.Should().BeNull();
        grant.PlanHash.Should().BeNull();
        grant.Granted.Should().Equal(EffectKind.Write, EffectKind.Delete);
        FluentActions.Invoking(() => PlanConsentCoordinator.CreateSingleStepGrant([], true))
            .Should().Throw<ArgumentException>();
    }
}
