using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Library;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Library;

public sealed class LocalGameAdderTests
{
    private static EffectPlanView WritePlan(
        string planId = "surface.exchange:plan-1",
        string planHash = "hash-1") =>
        new(
            planId,
            planHash,
            true,
            [new Effect(EffectKind.Write, "surface:library.local.games/action:add", "add Local Game")],
            [EffectKind.Write],
            []);

    [Fact]
    public async Task Submits_planned_write_for_local_game_add_with_options()
    {
        var api = new ScriptedApplicationApi();
        SurfaceExchangeRequest? planned = null;
        SurfaceExchangeRequest? submitted = null;
        ConsentGrant? grant = null;
        var directCalls = 0;
        var plan = WritePlan();
        api.PlanSurfaceExchange = (request, _) =>
        {
            planned = request;
            return Task.FromResult(plan);
        };
        api.SubmitSurfaceExchange = (request, consent, _) =>
        {
            submitted = request;
            grant = consent;
            return Task.FromResult(new SurfaceExchangeResult("my-game"));
        };
        api.ExchangeSurface = (_, _) =>
        {
            directCalls++;
            return Task.FromResult(new SurfaceExchangeResult());
        };

        await LocalGameAdder.AddAsync(
            api,
            "  My Game  ",
            "  /opt/games/run.sh  ",
            "  wine  ",
            CancellationToken.None);

        planned.Should().NotBeNull();
        planned!.SurfaceId.Should().Be(LocalGameAdder.SurfaceId);
        planned.Action.Should().Be(LocalGameAdder.AddAction);
        planned.Options.Should().NotBeNull();
        planned.Options!["name"].Should().Be("My Game");
        planned.Options["executable"].Should().Be("/opt/games/run.sh");
        planned.Options["runner"].Should().Be("wine");
        planned.Options.Should().NotContainKey("id");
        planned.Input.Should().BeNull();
        directCalls.Should().Be(0);
        submitted.Should().BeSameAs(planned);
        grant.Should().NotBeNull();
        grant!.PlanId.Should().Be(plan.PlanId);
        grant.PlanHash.Should().Be(plan.PlanHash);
        grant.Granted.Should().Equal(EffectKind.Write);
    }

    [Fact]
    public async Task Omits_blank_runner_for_a_native_start()
    {
        var api = new ScriptedApplicationApi();
        SurfaceExchangeRequest? submitted = null;
        api.PlanSurfaceExchange = (_, _) => Task.FromResult(WritePlan());
        api.SubmitSurfaceExchange = (request, _, _) =>
        {
            submitted = request;
            return Task.FromResult(new SurfaceExchangeResult("game"));
        };

        await LocalGameAdder.AddAsync(api, "Game", "/bin/game", "   ", CancellationToken.None);

        submitted.Should().NotBeNull();
        submitted!.Options.Should().ContainKey("name").And.NotContainKey("runner");
    }

    [Fact]
    public async Task Refuses_a_plan_that_is_not_applicable_without_submitting()
    {
        var api = new ScriptedApplicationApi();
        var diagnostic = new ApiDiagnostic(
            "library.unavailable",
            ApiSeverity.Error,
            "Local library is unavailable.");
        var submitCalls = 0;
        api.PlanSurfaceExchange = (_, _) => Task.FromResult(new EffectPlanView(
            "plan",
            "hash",
            false,
            [],
            [EffectKind.Write],
            [diagnostic]));
        api.SubmitSurfaceExchange = (_, _, _) =>
        {
            submitCalls++;
            return Task.FromResult(new SurfaceExchangeResult());
        };

        var failure = await FluentActions.Awaiting(() => LocalGameAdder.AddAsync(
                api, "Game", "/bin/game", null, CancellationToken.None))
            .Should().ThrowAsync<ApiException>();

        failure.Which.Error.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        failure.Which.Error.Message.Should().Be("Local library is unavailable.");
        submitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Refuses_effects_that_need_a_reviewed_consent_dialog()
    {
        var api = new ScriptedApplicationApi();
        var submitCalls = 0;
        api.PlanSurfaceExchange = (_, _) => Task.FromResult(new EffectPlanView(
            "plan",
            "hash",
            true,
            [new Effect(EffectKind.Delete, "surface:library.local.games/action:add")],
            [EffectKind.Delete],
            []));
        api.SubmitSurfaceExchange = (_, _, _) =>
        {
            submitCalls++;
            return Task.FromResult(new SurfaceExchangeResult());
        };

        var failure = await FluentActions.Awaiting(() => LocalGameAdder.AddAsync(
                api, "Game", "/bin/game", null, CancellationToken.None))
            .Should().ThrowAsync<ApiException>();

        failure.Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        submitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Rejects_blank_name_or_executable_and_cancellation_before_calling_the_host()
    {
        var api = new ScriptedApplicationApi();
        var planCalls = 0;
        api.PlanSurfaceExchange = (_, _) =>
        {
            planCalls++;
            return Task.FromResult(WritePlan());
        };

        await FluentActions.Awaiting(() => LocalGameAdder.AddAsync(
                api, "  ", "/bin/game", null, CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => LocalGameAdder.AddAsync(
                api, "Game", "  ", null, CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await FluentActions.Awaiting(() => LocalGameAdder.AddAsync(
                api, "Game", "/bin/game", null, cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        planCalls.Should().Be(0);
    }
}
