using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Client;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Protocol;

public sealed class SurfaceExchangeProtocolTests
{
    [Fact]
    public void Surface_exchange_calls_roundtrip_with_stable_discriminators_and_inputs()
    {
        var request = ProtocolTestData.SurfaceExchange();
        var direct = new ExchangeSurfaceCall(request);
        var directJson = JsonSerializer.SerializeToUtf8Bytes(
            direct, DaemonProtocolJsonContext.Default.DaemonCall);
        var directText = Encoding.UTF8.GetString(directJson);
        directText.Should().Contain("\"type\":\"exchange-surface\"");
        directText.Should().Contain("\"options\":{");
        var decodedDirect = JsonSerializer.Deserialize(
            directJson, DaemonProtocolJsonContext.Default.DaemonCall);
        decodedDirect.Should().BeOfType<ExchangeSurfaceCall>()
            .Which.Request.Should().BeEquivalentTo(request);

        var plan = new PlanSurfaceExchangeCall(request);
        var planJson = JsonSerializer.SerializeToUtf8Bytes(
            plan, DaemonProtocolJsonContext.Default.DaemonCall);
        var planText = Encoding.UTF8.GetString(planJson);
        planText.Should().Contain("\"type\":\"plan-surface-exchange\"");
        var decodedPlan = JsonSerializer.Deserialize(
            planJson, DaemonProtocolJsonContext.Default.DaemonCall);
        decodedPlan.Should().BeOfType<PlanSurfaceExchangeCall>()
            .Which.Request.Should().BeEquivalentTo(request);

        var consent = new ConsentGrant("plan-1", "hash-1", [EffectKind.Write]);
        var submit = new SubmitSurfaceExchangeCall(request, consent);
        var submitJson = JsonSerializer.SerializeToUtf8Bytes(
            submit, DaemonProtocolJsonContext.Default.DaemonCall);
        var submitText = Encoding.UTF8.GetString(submitJson);
        submitText.Should().Contain("\"type\":\"submit-surface-exchange\"");
        submitText.Should().NotContain("idempotencyKey");
        var decodedSubmit = JsonSerializer.Deserialize(
            submitJson, DaemonProtocolJsonContext.Default.DaemonCall);
        var decoded = decodedSubmit.Should().BeOfType<SubmitSurfaceExchangeCall>().Which;
        decoded.Request.Should().BeEquivalentTo(request);
        decoded.Consent.Should().BeEquivalentTo(consent);
    }

    [Fact]
    public void Surface_exchange_result_reply_roundtrips_direct_sensitive_payloads()
    {
        var result = new SurfaceExchangeResult(
            "RLSHARE1:ephemeral-output",
            [
                new SurfaceSection(
                    "exchange.section",
                    "Rows",
                    [new SurfaceItem("exchange.item", "Row", "Direct", "eco:test")]),
            ],
            "rev-exchange-2");
        var reply = new SurfaceExchangeReply(result);
        var json = JsonSerializer.SerializeToUtf8Bytes(
            reply, DaemonProtocolJsonContext.Default.DaemonReply);
        var text = Encoding.UTF8.GetString(json);
        text.Should().Contain("\"type\":\"surface-exchange\"");
        text.Should().Contain("RLSHARE1:ephemeral-output");
        var decoded = JsonSerializer.Deserialize(
            json, DaemonProtocolJsonContext.Default.DaemonReply);
        decoded.Should().BeOfType<SurfaceExchangeReply>()
            .Which.Result.Should().BeEquivalentTo(result);
    }

    [Fact]
    public void Surface_exchange_calls_require_their_payloads()
    {
        foreach (var discriminator in new[]
                 {
                     "exchange-surface",
                     "plan-surface-exchange",
                     "submit-surface-exchange",
                 })
        {
            Action missing = () => JsonSerializer.Deserialize(
                "{\"type\":\"" + discriminator + "\"}",
                DaemonProtocolJsonContext.Default.DaemonCall);
            missing.Should().Throw<JsonException>();
        }

        Action missingConsent = () => JsonSerializer.Deserialize(
            """{"type":"submit-surface-exchange","request":{"surfaceId":"library.catalog","action":"inspect"}}""",
            DaemonProtocolJsonContext.Default.DaemonCall);
        missingConsent.Should().Throw<JsonException>();
    }

    [Fact]
    public void Guard_accepts_boundary_requests_and_empty_optional_fields()
    {
        var minimal = new SurfaceExchangeRequest("library.catalog", "inspect");
        SurfaceExchangeRequestGuard.Validate(minimal).Should().BeNull();
        SurfaceExchangeRequestGuard.EnsureValid(minimal);

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < SurfaceExchangeRequestGuard.MaxOptions; index++)
        {
            options[$"option-{index}"] =
                new string('v', SurfaceExchangeRequestGuard.MaxOptionValueLength);
        }
        var maximum = new SurfaceExchangeRequest(
            "library.catalog",
            new string('a', SurfaceExchangeRequestGuard.MaxActionLength),
            ItemId: "item:form",
            Input: new string('x', SurfaceExchangeRequestGuard.MaxInputLength),
            Options: options,
            Revision: new string('r', SurfaceExchangeRequestGuard.MaxRevisionLength));
        SurfaceExchangeRequestGuard.Validate(maximum).Should().BeNull();
    }

    [Fact]
    public void Guard_rejects_out_of_bounds_requests_without_echoing_inputs()
    {
        const string secret = "token=raw-exchange-secret";
        var tooManyOptions = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index <= SurfaceExchangeRequestGuard.MaxOptions; index++)
            tooManyOptions[$"option{index}"] = secret;

        SurfaceExchangeRequestGuard.Validate(new SurfaceExchangeRequest(
            "library.catalog", "inspect", Input: secret + " extra")).Should().BeNull();

        (SurfaceExchangeRequest Request, string Reason)[] cases =
        [
            (new SurfaceExchangeRequest("library", "inspect"), "surface-id"),
            (new SurfaceExchangeRequest("library.catalog", ""), "action"),
            (new SurfaceExchangeRequest("library.catalog", "bad action"), "action"),
            (new SurfaceExchangeRequest(
                "library.catalog", "inspect", ItemId: "item..form"), "item-id"),
            (new SurfaceExchangeRequest(
                "library.catalog", "inspect", Revision: "rev 1"), "revision"),
            (new SurfaceExchangeRequest(
                "library.catalog",
                "inspect",
                Input: new string('\u3042', SurfaceExchangeRequestGuard.MaxInputLength)),
                "input"),
            (new SurfaceExchangeRequest(
                "library.catalog", "inspect", Options: tooManyOptions), "option-count"),
            (new SurfaceExchangeRequest(
                "library.catalog",
                "inspect",
                Options: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["bad key"] = secret,
                }),
                "option-name"),
            (new SurfaceExchangeRequest(
                "library.catalog",
                "inspect",
                Options: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["mode"] = secret + "\nsecond line",
                }),
                "option-value"),
            (new SurfaceExchangeRequest(
                "library.catalog",
                "inspect",
                Options: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["mode"] = new string('x', SurfaceExchangeRequestGuard.MaxOptionValueLength + 1),
                }),
                "option-value"),
        ];

        foreach (var (request, reason) in cases)
        {
            var actual = SurfaceExchangeRequestGuard.Validate(request);
            actual.Should().Be(reason);
            var error = CaptureInvalid(request);
            error.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
            error.Error.Details.Should().ContainKey("reason").WhoseValue.Should().Be(reason);
            error.Message.Should().NotContain(secret);
            error.Error.Details!.Values.Should().OnlyContain(value =>
                !value.Contains(secret, StringComparison.Ordinal)
                && !value.Contains('x'));
        }
    }

    [Fact]
    public async Task Invalid_surface_exchange_request_is_refused_before_any_frame_is_sent()
    {
        await using var daemon = new TestDaemon();
        await using var client = daemon.CreateClient();
        ISurfaceExchangeApi exchangeApi = client;
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index <= SurfaceExchangeRequestGuard.MaxOptions; index++)
            options[$"option{index}"] = "token=raw-secret";
        var request = new SurfaceExchangeRequest(
            "library.catalog", "inspect", Options: options);

        var directError = await ClientTestData.CaptureApiExceptionAsync(
            () => exchangeApi.ExchangeSurfaceAsync(request).WaitAsync(TimeSpan.FromSeconds(5)));
        directError.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
        directError.Error.Details.Should().ContainKey("reason").WhoseValue.Should().Be("option-count");
        directError.Message.Should().NotContain("raw-secret");

        var planError = await ClientTestData.CaptureApiExceptionAsync(
            () => exchangeApi.PlanSurfaceExchangeAsync(request).WaitAsync(TimeSpan.FromSeconds(5)));
        planError.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);

        var submitError = await ClientTestData.CaptureApiExceptionAsync(
            () => exchangeApi.SubmitSurfaceExchangeAsync(
                request,
                new ConsentGrant(Granted: [EffectKind.Write])).WaitAsync(TimeSpan.FromSeconds(5)));
        submitError.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
        submitError.Message.Should().NotContain("raw-secret");
        daemon.Calls.Should().BeEmpty();
    }

    private static ApiException CaptureInvalid(SurfaceExchangeRequest request)
    {
        try
        {
            SurfaceExchangeRequestGuard.EnsureValid(request);
        }
        catch (ApiException exception)
        {
            return exception;
        }
        throw new InvalidOperationException("The surface exchange request was accepted.");
    }
}
