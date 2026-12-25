using FluentAssertions;
using Re.Application;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Client;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Server;

public sealed class SurfaceFormRoutingTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private static SurfaceFormRequest InitialRequest() =>
        new(
            ServerFixtureSurfaceProvider.SurfaceId,
            ServerFixtureSurfaceProvider.FormItemId,
            ServerFixtureSurfaceProvider.FormInitialRevision,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["difficulty"] = "hard",
                ["seed"] = "world-42",
            });

    [Fact]
    public async Task Daemon_roundtrips_surface_form_plan_consent_submit_and_refresh()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();
        ISurfaceFormApi forms = client;
        var request = InitialRequest();

        var before = await client.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: false, IncludeStats: false)
            {
                IncludeSurfaces = true,
            }).WaitAsync(Timeout);
        var beforeItem = before.Surfaces
            .Should().ContainSingle(surface => surface.Id == ServerFixtureSurfaceProvider.SurfaceId)
            .Subject
            .Sections.SelectMany(section => section.Items)
            .Single(item => item.Id == ServerFixtureSurfaceProvider.FormItemId);
        beforeItem.Form.Should().NotBeNull();
        beforeItem.Form!.Revision.Should().Be(ServerFixtureSurfaceProvider.FormInitialRevision);

        var plan = await forms.PlanSurfaceFormAsync(request).WaitAsync(Timeout);
        plan.CanApply.Should().BeTrue();
        plan.RequiredGrants.Should().Contain(EffectKind.Write);
        plan.Effects.Should().Contain(effect => effect.Kind == EffectKind.Write);
        var consent = new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants);
        var handle = await forms.SubmitSurfaceFormAsync(
            request, consent, "idem-surface-form").WaitAsync(Timeout);
        var outcome = await handle.WaitAsync().WaitAsync(Timeout);
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value.Should().BeTrue();
        fixture.SurfaceProvider.FormSubmitCount.Should().Be(1);
        fixture.SurfaceProvider.LastFormRequest.Should().NotBeNull();
        fixture.SurfaceProvider.LastFormRequest!.Revision.Should()
            .Be(ServerFixtureSurfaceProvider.FormInitialRevision);
        fixture.SurfaceProvider.LastFormRequest.Values.Should().BeEquivalentTo(request.Values);

        var readOutcome = await client.GetOperationOutcomeAsync<bool>(handle.OperationId)
            .WaitAsync(Timeout);
        readOutcome.Should().NotBeNull();
        readOutcome!.Value.Should().BeTrue();

        var after = await client.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: false, IncludeStats: false)
            {
                IncludeSurfaces = true,
            }).WaitAsync(Timeout);
        after.StateRevision.Should().BeGreaterThan(before.StateRevision);
        var afterItem = after.Surfaces
            .Should().ContainSingle(surface => surface.Id == ServerFixtureSurfaceProvider.SurfaceId)
            .Subject
            .Sections.SelectMany(section => section.Items)
            .Single(item => item.Id == ServerFixtureSurfaceProvider.FormItemId);
        var form = afterItem.Form!;
        form.Revision.Should().Be(ServerFixtureSurfaceProvider.FormUpdatedRevision);
        form.Fields.Should().Contain(field =>
            field.Name == "difficulty" && field.Default == "hard");
        form.Fields.Should().Contain(field =>
            field.Name == "seed" && field.Default == "world-42");
    }

    [Fact]
    public async Task Negotiated_minor_without_form_refuses_surface_form_calls()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var token = RawDaemonClient.ReadToken(fixture.EndpointPaths);
        await using var legacy = await RawDaemonClient.ConnectAsync(
                fixture.EndpointPaths,
                RawDaemonClient.DefaultHello(
                    token, apiMinor: DaemonHandshake.SurfaceFormApiMinor - 1))
            .WaitAsync(Timeout);
        legacy.Hello.Should().NotBeNull();
        legacy.Hello!.NegotiatedApiMinor.Should()
            .Be(DaemonHandshake.SurfaceFormApiMinor - 1);

        var request = InitialRequest();
        var planError = await ClientTestData.CaptureApiExceptionAsync(
            () => legacy.CallAsync(51, new PlanSurfaceFormCall(request)).WaitAsync(Timeout));
        planError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        planError.Error.Details.Should().ContainKey("capability").WhoseValue
            .Should().Be(nameof(DaemonCapabilities.SurfaceForm));

        var submitError = await ClientTestData.CaptureApiExceptionAsync(
            () => legacy.CallAsync(
                52,
                new SubmitSurfaceFormCall(
                    request,
                    new ConsentGrant(Granted: [EffectKind.Write]),
                    "idem-legacy-form")).WaitAsync(Timeout));
        submitError.Error.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        fixture.SurfaceProvider.FormSubmitCount.Should().Be(0);
    }

    [Fact]
    public async Task Daemon_surface_form_protocol_guard_rejects_unbounded_input_without_echo()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var token = RawDaemonClient.ReadToken(fixture.EndpointPaths);
        await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths)
            .WaitAsync(Timeout);

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index <= SurfaceFormRequestGuard.MaxFields; index++)
            values[$"field{index}"] = "password=raw-secret-value";
        var request = new SurfaceFormRequest(
            ServerFixtureSurfaceProvider.SurfaceId,
            ServerFixtureSurfaceProvider.FormItemId,
            ServerFixtureSurfaceProvider.FormInitialRevision,
            values);

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => raw.CallAsync(61, new PlanSurfaceFormCall(request)).WaitAsync(Timeout));
        error.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
        error.Error.Details.Should().ContainKey("reason").WhoseValue.Should().Be("field-count");
        error.Message.Should().NotContain("raw-secret-value");
        error.Error.Details!.Values.Should().OnlyContain(value =>
            !value.Contains("raw-secret-value", StringComparison.Ordinal));
        fixture.SurfaceProvider.FormSubmitCount.Should().Be(0);
    }
}
