using FluentAssertions;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Client;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Server;

public sealed class SurfaceExchangeRoutingTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private static SurfaceExchangeRequest ReadRequest(string input = "hello") =>
        new(
            ServerFixtureSurfaceProvider.SurfaceId,
            ServerFixtureSurfaceProvider.ExchangeReadAction,
            ItemId: ServerFixtureSurfaceProvider.FormItemId,
            Input: input,
            Options: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["mode"] = "preview",
            },
            Revision: ServerFixtureSurfaceProvider.ExchangeInitialRevision);

    private static SurfaceExchangeRequest MutateRequest() =>
        new(
            ServerFixtureSurfaceProvider.SurfaceId,
            ServerFixtureSurfaceProvider.ExchangeMutateAction,
            ItemId: ServerFixtureSurfaceProvider.FormItemId,
            Input: "apply-input",
            Options: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["mode"] = "commit",
            },
            Revision: ServerFixtureSurfaceProvider.ExchangeInitialRevision);

    [Fact]
    public async Task Daemon_roundtrips_direct_read_sections_and_consented_mutation_without_persistence()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();
        ISurfaceExchangeApi exchange = client;

        var before = await client.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: false, IncludeStats: false)
            {
                IncludeSurfaces = true,
            }).WaitAsync(Timeout);
        before.Surfaces.SelectMany(surface => surface.Sections)
            .SelectMany(section => section.Items)
            .Should().NotContain(item => item.Id == "exchange.item");

        var direct = await exchange.ExchangeSurfaceAsync(ReadRequest()).WaitAsync(Timeout);
        direct.Output.Should().Be(
            $"inspected:hello:{ServerFixtureSurfaceProvider.ExchangeInitialRevision}");
        direct.Revision.Should().Be(ServerFixtureSurfaceProvider.ExchangeInitialRevision);
        fixture.SurfaceProvider.ExchangeCount.Should().Be(0);

        var sectionsRequest = ReadRequest() with
        {
            Action = ServerFixtureSurfaceProvider.ExchangeSectionsAction,
            Input = null,
            Options = null,
        };
        var sections = await exchange.ExchangeSurfaceAsync(sectionsRequest).WaitAsync(Timeout);
        sections.Output.Should().BeNull();
        sections.Sections.Should().NotBeNull();
        sections.Sections!.Should().ContainSingle()
            .Which.Items.Should().ContainSingle(item => item.Id == "exchange.item");

        var request = MutateRequest();
        var plan = await exchange.PlanSurfaceExchangeAsync(request).WaitAsync(Timeout);
        plan.PlanId.Should().StartWith("surface.exchange:");
        plan.CanApply.Should().BeTrue();
        plan.RequiredGrants.Should().BeEquivalentTo([EffectKind.Write]);
        plan.Effects.Should().ContainSingle(effect => effect.Kind == EffectKind.Write);
        plan.Effects.Select(effect => effect.Detail).Should().NotContain("apply-input");
        plan.Effects.Select(effect => effect.Detail).Should().NotContain("commit");
        fixture.SurfaceProvider.ExchangeCount.Should().Be(0);

        var consent = new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants);
        var result = await exchange.SubmitSurfaceExchangeAsync(request, consent).WaitAsync(Timeout);
        result.Output.Should().Be("mutated");
        result.Revision.Should().Be(ServerFixtureSurfaceProvider.ExchangeUpdatedRevision);
        fixture.SurfaceProvider.ExchangeCount.Should().Be(1);
        var submitted = fixture.SurfaceProvider.LastExchangeRequest;
        submitted.Should().NotBeNull();
        submitted!.SurfaceId.Should().Be(ServerFixtureSurfaceProvider.SurfaceId);
        submitted.Action.Should().Be(ServerFixtureSurfaceProvider.ExchangeMutateAction);
        submitted.ItemId.Should().Be(ServerFixtureSurfaceProvider.FormItemId);
        submitted.Input.Should().Be("apply-input");
        submitted.Options.Should().BeEquivalentTo(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["mode"] = "commit" });
        submitted.Revision.Should().Be(ServerFixtureSurfaceProvider.ExchangeInitialRevision);

        var operations = await client.QueryOperationsAsync(new OperationsQuery())
            .WaitAsync(Timeout);
        operations.Items.Should().BeEmpty("exchange results never create persisted operations");

        var after = await client.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: false, IncludeStats: false)
            {
                IncludeSurfaces = true,
            }).WaitAsync(Timeout);
        after.StateRevision.Should().BeGreaterThan(before.StateRevision);
        after.Surfaces.SelectMany(surface => surface.Sections)
            .SelectMany(section => section.Items)
            .Should().NotContain(item => item.Id == "exchange.item");
    }

    [Fact]
    public async Task Effective_exchange_requires_plan_consent_and_live_inputs()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();
        ISurfaceExchangeApi exchange = client;
        var request = MutateRequest();

        var refusedDirect = await ClientTestData.CaptureApiExceptionAsync(
            () => exchange.ExchangeSurfaceAsync(request).WaitAsync(Timeout));
        refusedDirect.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        refusedDirect.Error.Details.Should().ContainKey("required").WhoseValue
            .Should().Be("write");
        fixture.SurfaceProvider.ExchangeCount.Should().Be(0);

        var plan = await exchange.PlanSurfaceExchangeAsync(request).WaitAsync(Timeout);

        var missingConsent = await ClientTestData.CaptureApiExceptionAsync(
            () => exchange.SubmitSurfaceExchangeAsync(request, new ConsentGrant()).WaitAsync(Timeout));
        missingConsent.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var wrongHash = await ClientTestData.CaptureApiExceptionAsync(
            () => exchange.SubmitSurfaceExchangeAsync(
                request,
                new ConsentGrant(plan.PlanId, "wrong-hash", plan.RequiredGrants))
                .WaitAsync(Timeout));
        wrongHash.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        var missingGrant = await ClientTestData.CaptureApiExceptionAsync(
            () => exchange.SubmitSurfaceExchangeAsync(
                request,
                new ConsentGrant(plan.PlanId, plan.PlanHash))
                .WaitAsync(Timeout));
        missingGrant.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var changedInput = request with { Input = "changed-input" };
        var tampered = await ClientTestData.CaptureApiExceptionAsync(
            () => exchange.SubmitSurfaceExchangeAsync(
                changedInput,
                new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants))
                .WaitAsync(Timeout));
        tampered.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        fixture.SurfaceProvider.ExchangeCount.Should().Be(0);

        var unknownAction = await ClientTestData.CaptureApiExceptionAsync(
            () => exchange.PlanSurfaceExchangeAsync(request with { Action = "undeclared" })
                .WaitAsync(Timeout));
        unknownAction.Error.Code.Should().Be("surface.exchange-unsupported");

        var missingItem = await ClientTestData.CaptureApiExceptionAsync(
            () => exchange.PlanSurfaceExchangeAsync(
                request with { ItemId = "item:missing" }).WaitAsync(Timeout));
        missingItem.Error.Code.Should().Be("surface.item-not-found");

        var consented = await exchange.SubmitSurfaceExchangeAsync(
            request,
            new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants))
            .WaitAsync(Timeout);
        consented.Output.Should().Be("mutated");
        fixture.SurfaceProvider.ExchangeCount.Should().Be(1);
    }

    [Fact]
    public async Task Negotiated_minor_without_exchange_refuses_exchange_calls()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var token = RawDaemonClient.ReadToken(fixture.EndpointPaths);
        await using var legacy = await RawDaemonClient.ConnectAsync(
                fixture.EndpointPaths,
                RawDaemonClient.DefaultHello(
                    token, apiMinor: DaemonHandshake.SurfaceExchangeApiMinor - 1))
            .WaitAsync(Timeout);
        legacy.Hello.Should().NotBeNull();
        legacy.Hello!.NegotiatedApiMinor.Should()
            .Be(DaemonHandshake.SurfaceExchangeApiMinor - 1);

        var request = ReadRequest();
        var calls = new DaemonCall[]
        {
            new ExchangeSurfaceCall(request),
            new PlanSurfaceExchangeCall(request),
            new SubmitSurfaceExchangeCall(
                request, new ConsentGrant(Granted: [EffectKind.Write])),
        };
        for (var index = 0; index < calls.Length; index++)
        {
            var correlation = (uint)(71 + index);
            var call = calls[index];
            var error = await ClientTestData.CaptureApiExceptionAsync(
                () => legacy.CallAsync(correlation, call).WaitAsync(Timeout));
            error.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
            error.Error.Details.Should().ContainKey("capability").WhoseValue
                .Should().Be(nameof(DaemonCapabilities.SurfaceExchange));
        }
        fixture.SurfaceProvider.ExchangeCount.Should().Be(0);
    }

    [Fact]
    public async Task Daemon_exchange_guard_rejects_unbounded_input_without_echo()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var token = RawDaemonClient.ReadToken(fixture.EndpointPaths);
        await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths)
            .WaitAsync(Timeout);
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index <= SurfaceExchangeRequestGuard.MaxOptions; index++)
            options[$"option{index}"] = "password=raw-secret-value";
        var request = ReadRequest() with { Options = options };

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => raw.CallAsync(72, new ExchangeSurfaceCall(request)).WaitAsync(Timeout));
        error.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
        error.Error.Details.Should().ContainKey("reason").WhoseValue.Should().Be("option-count");
        error.Message.Should().NotContain("raw-secret-value");
        error.Error.Details!.Values.Should().OnlyContain(value =>
            !value.Contains("raw-secret-value", StringComparison.Ordinal));
        fixture.SurfaceProvider.ExchangeCount.Should().Be(0);
    }
}
