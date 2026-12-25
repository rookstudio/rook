using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Client;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;

namespace Re.Daemon.Tests.Protocol;

public sealed class SurfaceFormProtocolTests
{
    [Fact]
    public void Surface_form_calls_roundtrip_with_stable_discriminators_and_inputs()
    {
        var request = ProtocolTestData.SurfaceForm();
        var plan = new PlanSurfaceFormCall(request);
        var planJson = JsonSerializer.SerializeToUtf8Bytes(
            plan, DaemonProtocolJsonContext.Default.DaemonCall);
        var planText = Encoding.UTF8.GetString(planJson);
        planText.Should().Contain("\"type\":\"plan-surface-form\"");
        planText.Should().Contain("\"values\":{");
        var decodedPlan = JsonSerializer.Deserialize(
            planJson, DaemonProtocolJsonContext.Default.DaemonCall);
        decodedPlan.Should().BeOfType<PlanSurfaceFormCall>()
            .Which.Request.Should().BeEquivalentTo(request);

        var consent = new ConsentGrant("plan-1", "hash-1", [EffectKind.Write]);
        var submit = new SubmitSurfaceFormCall(request, consent, "idem-form-1");
        var submitJson = JsonSerializer.SerializeToUtf8Bytes(
            submit, DaemonProtocolJsonContext.Default.DaemonCall);
        var submitText = Encoding.UTF8.GetString(submitJson);
        submitText.Should().Contain("\"type\":\"submit-surface-form\"");
        submitText.Should().Contain("\"idempotencyKey\":\"idem-form-1\"");
        var decodedSubmit = JsonSerializer.Deserialize(
            submitJson, DaemonProtocolJsonContext.Default.DaemonCall);
        var decoded = decodedSubmit.Should().BeOfType<SubmitSurfaceFormCall>().Which;
        decoded.Request.Should().BeEquivalentTo(request);
        decoded.Consent.Should().BeEquivalentTo(consent);
        decoded.IdempotencyKey.Should().Be("idem-form-1");
    }

    [Fact]
    public void Surface_form_calls_require_their_payloads()
    {
        Action missingPlan = () => JsonSerializer.Deserialize(
            """{"type":"plan-surface-form"}""",
            DaemonProtocolJsonContext.Default.DaemonCall);
        missingPlan.Should().Throw<JsonException>();

        Action missingSubmit = () => JsonSerializer.Deserialize(
            """{"type":"submit-surface-form","request":{"surfaceId":"library.catalog","itemId":"item:form","revision":"rev-1","values":{}}}""",
            DaemonProtocolJsonContext.Default.DaemonCall);
        missingSubmit.Should().Throw<JsonException>();
    }

    [Fact]
    public void Guard_accepts_zero_field_actions_and_maximum_bounds()
    {
        var empty = new SurfaceFormRequest(
            "library.catalog",
            "item:form",
            "rev-1",
            new Dictionary<string, string>(StringComparer.Ordinal));
        SurfaceFormRequestGuard.Validate(empty).Should().BeNull();
        SurfaceFormRequestGuard.EnsureValid(empty);

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < SurfaceFormRequestGuard.MaxFields; index++)
            values[$"field.{index}"] = new string('v', SurfaceFormRequestGuard.MaxValueLength);
        var maximum = new SurfaceFormRequest(
            "library.catalog",
            "item:form",
            new string('r', SurfaceFormRequestGuard.MaxRevisionLength),
            values);
        SurfaceFormRequestGuard.Validate(maximum).Should().BeNull();
    }

    [Fact]
    public void Guard_rejects_out_of_bounds_requests_without_echoing_inputs()
    {
        const string secret = "password=hunter2";
        var tooMany = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index <= SurfaceFormRequestGuard.MaxFields; index++)
            tooMany[$"field{index}"] = secret;
        var longValue = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["difficulty"] = new string('x', SurfaceFormRequestGuard.MaxValueLength + 1),
        };

        (SurfaceFormRequest Request, string Reason)[] cases =
        [
            (new SurfaceFormRequest("library", "item:form", "rev-1", EmptyValues()), "surface-id"),
            (new SurfaceFormRequest("library.catalog", "item..form", "rev-1", EmptyValues()), "item-id"),
            (new SurfaceFormRequest("library.catalog", "item:form", "", EmptyValues()), "revision"),
            (new SurfaceFormRequest(
                "library.catalog", "item:form", new string('r', 129), EmptyValues()), "revision"),
            (new SurfaceFormRequest(
                "library.catalog", "item:form", "rev 1", EmptyValues()), "revision"),
            (new SurfaceFormRequest("library.catalog", "item:form", "rev-1", null!), "values"),
            (new SurfaceFormRequest("library.catalog", "item:form", "rev-1", tooMany),
                "field-count"),
            (new SurfaceFormRequest(
                "library.catalog", "item:form", "rev-1",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["bad\nfield"] = "value",
                }), "field-name"),
            (new SurfaceFormRequest(
                "library.catalog", "item:form", "rev-1",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["difficulty"] = secret + "\nsecond line",
                }), "field-value"),
            (new SurfaceFormRequest(
                "library.catalog", "item:form", "rev-1",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["difficulty"] = "   ",
                }), "field-value"),
            (new SurfaceFormRequest("library.catalog", "item:form", "rev-1", longValue),
                "field-value"),
        ];

        foreach (var (request, reason) in cases)
        {
            SurfaceFormRequestGuard.Validate(request).Should().Be(reason);
            var error = CaptureInvalid(request);
            error.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
            error.Error.Details.Should().ContainKey("reason").WhoseValue.Should().Be(reason);
            error.Message.Should().NotContain(secret).And.NotContain("hunter2");
            error.Error.Details!.Values.Should().OnlyContain(value =>
                !value.Contains(secret, StringComparison.Ordinal)
                && !value.Contains('x'));
        }
    }

    [Fact]
    public async Task Invalid_surface_form_request_is_refused_before_any_frame_is_sent()
    {
        await using var daemon = new TestDaemon();
        await using var client = daemon.CreateClient();
        ISurfaceFormApi formApi = client;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index <= SurfaceFormRequestGuard.MaxFields; index++)
            values[$"field{index}"] = "token=raw-secret";
        var request = new SurfaceFormRequest(
            "library.catalog", "item:form", "rev-1", values);

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => formApi.PlanSurfaceFormAsync(request).WaitAsync(TimeSpan.FromSeconds(5)));

        error.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
        error.Error.Details.Should().ContainKey("reason").WhoseValue.Should().Be("field-count");
        error.Message.Should().NotContain("raw-secret");

        var submitError = await ClientTestData.CaptureApiExceptionAsync(
            () => formApi.SubmitSurfaceFormAsync(
                request,
                new ConsentGrant(Granted: [EffectKind.Write]),
                "idem-invalid-form").WaitAsync(TimeSpan.FromSeconds(5)));
        submitError.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
        submitError.Error.Details.Should().ContainKey("reason").WhoseValue.Should().Be("field-count");
        submitError.Message.Should().NotContain("raw-secret");
        daemon.Calls.Should().BeEmpty();
    }

    [Fact]
    public void Surface_redaction_masks_form_display_fields_but_preserves_safe_tokens()
    {
        var surface = new ModuleSurface(
            "library.catalog",
            "Catalog",
            [
                new SurfaceSection(
                    "shelf",
                    "Shelf",
                    [
                        new SurfaceItem("item:form", "Settings")
                        {
                            Form = new SurfaceForm(
                                [
                                    new SettingField(
                                        "difficulty",
                                        "enum",
                                        "Difficulty password=label-secret",
                                        "normal token=default-secret",
                                        ["safe", "choice secret=choice-secret"],
                                        ReadOnly: false),
                                ],
                                Submit: "Apply Bearer submit-secret",
                                Revision: "rev-form-1",
                                Effects: ["write"]),
                        },
                    ]),
            ]);

        var form = ApiRedaction.Redact(surface).Sections[0].Items[0].Form;
        form.Should().NotBeNull();
        form!.Revision.Should().Be("rev-form-1");
        form.Effects.Should().Equal("write");
        form.Submit.Should().NotContain("submit-secret").And.Contain("***");
        var field = form.Fields[0];
        field.Name.Should().Be("difficulty");
        field.Type.Should().Be("enum");
        field.ReadOnly.Should().BeFalse();
        field.Label.Should().NotContain("label-secret").And.Contain("***");
        field.Default.Should().NotContain("default-secret").And.Contain("***");
        field.Choices![0].Should().Be("safe");
        field.Choices[1].Should().NotContain("choice-secret").And.Contain("***");
    }

    private static Dictionary<string, string> EmptyValues() =>
        new(StringComparer.Ordinal);

    private static ApiException CaptureInvalid(SurfaceFormRequest request)
    {
        try
        {
            SurfaceFormRequestGuard.EnsureValid(request);
        }
        catch (ApiException exception)
        {
            return exception;
        }
        throw new InvalidOperationException("The surface form request was accepted.");
    }
}
