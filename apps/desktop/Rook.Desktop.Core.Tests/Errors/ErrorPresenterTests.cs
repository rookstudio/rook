using System.Text.Json;
using FluentAssertions;
using Re.Accounts;
using Re.Application;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Session;

namespace Rook.Desktop.Core.Tests.Errors;

public sealed class ErrorPresenterTests
{
    [Fact]
    public void Registry_failure_explains_why_retry_alone_cannot_load_the_catalog()
    {
        var error = new ApiError(ModuleErrorCodes.RegistryUnavailable, "Registry unavailable",
            new Dictionary<string, string> { ["reason"] = "Index requires a newer host." });
        var presented = ErrorPresenter.Present(error);
        presented.Hint.Should().Be("Index requires a newer host.");
        presented.SuggestedActions.Should().ContainSingle();
    }

    [Theory]
    [InlineData(DaemonErrorCodes.Unavailable, new[] { PresentedActionKinds.Retry, PresentedActionKinds.StartDaemon })]
    [InlineData(DaemonErrorCodes.ProtocolMismatch, new[] { PresentedActionKinds.RestartDaemon, PresentedActionKinds.OpenStatus })]
    [InlineData(DaemonErrorCodes.RestartRequired, new[] { PresentedActionKinds.RestartDaemon, PresentedActionKinds.OpenStatus })]
    [InlineData(DaemonErrorCodes.ApiIncompatible, new[] { PresentedActionKinds.RestartDaemon, PresentedActionKinds.OpenStatus })]
    [InlineData(DaemonErrorCodes.ModuleContractMismatch, new[] { PresentedActionKinds.RestartDaemon, PresentedActionKinds.OpenStatus })]
    [InlineData(DaemonErrorCodes.ReloadRequired, new[] { PresentedActionKinds.RefreshState })]
    [InlineData(ApiErrorCodes.StaleCursor, new[] { PresentedActionKinds.ResetPagination })]
    [InlineData(ApiErrorCodes.InvalidCursor, new[] { PresentedActionKinds.ResetPagination })]
    [InlineData(ApiErrorCodes.ConsentRequired, new[] { PresentedActionKinds.ReviewPlan })]
    [InlineData(ApiErrorCodes.ConsentPlanMismatch, new[] { PresentedActionKinds.ReviewPlan })]
    [InlineData(ApiErrorCodes.PlanNotApplicable, new[] { PresentedActionKinds.ReviewPlan })]
    [InlineData(ApiErrorCodes.OperationResyncRequired, new[] { PresentedActionKinds.ReattachOperation })]
    [InlineData(ApiErrorCodes.PromptStale, new[] { PresentedActionKinds.DismissPrompt })]
    [InlineData(ApiErrorCodes.PromptNotFound, new[] { PresentedActionKinds.DismissPrompt })]
    [InlineData(ApiErrorCodes.OperationFinished, new[] { PresentedActionKinds.RefreshState })]
    [InlineData(ApiErrorCodes.CapabilityUnavailable, new[] { PresentedActionKinds.OpenDiagnostics })]
    [InlineData(ApiErrorCodes.DaemonBusy, new[] { PresentedActionKinds.WaitForOperations })]
    [InlineData(ModuleErrorCodes.CatalogUnavailable, new[] { PresentedActionKinds.Retry })]
    [InlineData(ModuleErrorCodes.RegistryUnavailable, new[] { PresentedActionKinds.Retry })]
    [InlineData(ModuleErrorCodes.NotFound, new[] { PresentedActionKinds.RefreshState })]
    [InlineData(ModuleErrorCodes.DuplicateId, new[] { PresentedActionKinds.RefreshState })]
    [InlineData(DesktopErrorCodes.OperationPendingPromptsTruncated, new[] { PresentedActionKinds.RefreshState })]
    [InlineData(DesktopErrorCodes.ResyncAcknowledgementFailed, new[] { PresentedActionKinds.Retry })]
    public void Code_table_maps_suggested_actions_without_message_text(string code, string[] expected)
    {
        var presented = ErrorPresenter.Present(new ApiError(code, "opaque message"));
        presented.Code.Should().Be(code);
        presented.SuggestedActions.Select(action => action.Kind).Should().Equal(expected);
    }

    [Theory]
    [InlineData(DesktopErrorCodes.OperationPendingPromptsTruncated, PresentedActionKinds.RefreshState)]
    [InlineData(DesktopErrorCodes.ResyncAcknowledgementFailed, PresentedActionKinds.Retry)]
    public void Continuity_error_codes_present_warning_severity_and_expected_action(
        string code,
        string expectedAction)
    {
        var presented = ErrorPresenter.Present(new ApiError(code, "opaque message"));

        presented.Severity.Should().Be(ApiSeverity.Warning);
        presented.SuggestedActions.Select(action => action.Kind).Should().Equal(expectedAction);
    }

    [Fact]
    public void Actions_depend_only_on_code_and_structured_details_not_message()
    {
        var first = ErrorPresenter.Present(new ApiError(
            ApiErrorCodes.OperationResyncRequired,
            "start retry restart daemon now",
            new Dictionary<string, string> { ["operationId"] = "op-1" }));
        var second = ErrorPresenter.Present(new ApiError(
            ApiErrorCodes.OperationResyncRequired,
            "nothing to see",
            new Dictionary<string, string> { ["operationId"] = "op-1" }));

        first.SuggestedActions.Should().BeEquivalentTo(second.SuggestedActions);
        first.SuggestedActions.Should().ContainSingle()
            .Which.OperationId.Should().Be("op-1");
    }

    [Fact]
    public void Presented_error_redacts_details_diagnostics_and_next_action_parameters()
    {
        var error = new ApiError(
            ApiErrorCodes.Failed,
            "password=message-secret",
            new Dictionary<string, string>
            {
                ["password"] = "detail-secret",
                ["safe"] = "visible",
            },
            [
                new ApiDiagnostic(
                    "diag",
                    ApiSeverity.Warning,
                    "Bearer token-value and token=diag-secret",
                    Hint: "password=hint-secret",
                    Details: new Dictionary<string, string>
                    {
                        ["apiKey"] = "key-secret",
                    },
                    Actions:
                    [
                        new NextAction(
                            "retry",
                            "subject",
                            "op-2",
                            new Dictionary<string, string>
                            {
                                ["authorization"] = "Bearer param-secret",
                            }),
                    ]),
            ]);
        var presented = ErrorPresenter.Present(error);

        presented.Message.Should().NotContain("message-secret");
        presented.Details["password"].Should().Be("***");
        presented.Details["safe"].Should().Be("visible");
        presented.Diagnostics.Should().ContainSingle();
        var diagnostic = presented.Diagnostics[0];
        diagnostic.Message.Should().NotContain("token-value").And.NotContain("diag-secret");
        diagnostic.Hint.Should().NotContain("hint-secret");
        diagnostic.Details["apiKey"].Should().Be("***");
        diagnostic.Actions.Should().ContainSingle();
        diagnostic.Actions[0].Parameters!["authorization"].Should().Be("***");
        var allText = string.Join(
            "|",
            presented.Message,
            presented.Hint ?? string.Empty,
            string.Join("|", presented.Details.Values),
            string.Join("|", diagnostic.Details.Values),
            string.Join("|", diagnostic.Actions.SelectMany(action => action.Parameters?.Values ?? [])));
        allText.Should().NotContain("secret")
            .And.NotContain("token-value");
        presented.SuggestedActions.Should().Contain(action => action.Kind == PresentedActionKinds.Retry);
    }

    [Fact]
    public void Exception_presentation_maps_typed_refusal_cancellation_and_fallback_without_stack()
    {
        var typed = ErrorPresenter.Present(new ApiException(
            new ApiError("test.conflict", "conflict")));
        typed.Code.Should().Be("test.conflict");

        var canceled = ErrorPresenter.Present(new OperationCanceledException());
        canceled.Code.Should().Be(DaemonErrorCodes.Cancelled);
        canceled.Severity.Should().Be(ApiSeverity.Warning);

        var fallback = ErrorPresenter.Present(new InvalidOperationException("password=fallback-secret"));
        fallback.Code.Should().Be(ApiErrorCodes.Failed);
        fallback.Severity.Should().Be(ApiSeverity.Error);
        fallback.Message.Should().NotContain("fallback-secret");
        fallback.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ApiErrorCodes.PromptStale)]
    [InlineData(ApiErrorCodes.PromptNotFound)]
    public void Prompt_gone_errors_offer_structured_dismiss_with_operation_and_prompt_ids(string code)
    {
        var presented = ErrorPresenter.Present(new ApiError(
            code,
            "already answered password=prompt-message-secret",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["operationId"] = "op-1",
                ["promptId"] = "op-1:p1",
                ["secretAnswer"] = "prompt-detail-secret",
            }));

        var dismiss = presented.SuggestedActions.Should().ContainSingle(action =>
            action.Kind == PresentedActionKinds.DismissPrompt).Subject;
        dismiss.OperationId.Should().Be("op-1");
        dismiss.Parameters.Should().ContainSingle();
        dismiss.Parameters!["promptId"].Should().Be("op-1:p1");
        JsonSerializer.Serialize(presented).Should()
            .NotContain("prompt-message-secret")
            .And.NotContain("prompt-detail-secret");
    }

    [Fact]
    public void Finished_operation_with_prompt_context_offers_refresh_and_structured_dismiss()
    {
        var presented = ErrorPresenter.Present(new ApiError(
            ApiErrorCodes.OperationFinished,
            "ended password=finished-message-secret",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["operationId"] = "op-1",
                ["promptId"] = "op-1:p2",
                ["secretAnswer"] = "finished-detail-secret",
            }));

        var refresh = presented.SuggestedActions.Should().ContainSingle(action =>
            action.Kind == PresentedActionKinds.RefreshState).Subject;
        refresh.OperationId.Should().Be("op-1");
        var dismiss = presented.SuggestedActions.Should().ContainSingle(action =>
            action.Kind == PresentedActionKinds.DismissPrompt).Subject;
        dismiss.OperationId.Should().Be("op-1");
        dismiss.Parameters!["promptId"].Should().Be("op-1:p2");
        JsonSerializer.Serialize(presented).Should()
            .NotContain("finished-message-secret")
            .And.NotContain("finished-detail-secret");
    }

    [Fact]
    public void Diagnostics_view_groups_by_severity_and_can_show_presented_error()
    {
        var view = new DiagnosticsViewModel();
        var changes = 0;
        view.Changed += () => changes++;
        view.SetDiagnostics(
        [
            new ApiDiagnostic("i1", ApiSeverity.Info, "info"),
            new ApiDiagnostic("w1", ApiSeverity.Warning, "warn"),
            new ApiDiagnostic("i2", ApiSeverity.Info, "info 2"),
            new ApiDiagnostic("e1", ApiSeverity.Error, "error"),
        ]);
        view.Items.Should().HaveCount(4);
        view.Errors.Should().ContainSingle().Which.Code.Should().Be("e1");
        view.Warnings.Should().ContainSingle().Which.Code.Should().Be("w1");
        view.Info.Should().HaveCount(2);
        view.IsEmpty.Should().BeFalse();
        view.HasIssues.Should().BeTrue();
        changes.Should().Be(1);

        view.SetError(new PresentedError(
            ApiErrorCodes.Failed,
            "failed",
            null,
            new Dictionary<string, string>(),
            [],
            [],
            ApiSeverity.Error));
        view.Items.Should().ContainSingle().Which.Code.Should().Be(ApiErrorCodes.Failed);
        view.Clear();
        view.IsEmpty.Should().BeTrue();
        view.Items.Should().BeEmpty();
    }

    [Fact]
    public void Status_presentation_maps_domain_tokens_to_semantic_tones()
    {
        StatusPresentation.FromSeverity(ApiSeverity.Info).Should().Be(StatusTone.Neutral);
        StatusPresentation.FromSeverity(ApiSeverity.Warning).Should().Be(StatusTone.Warning);
        StatusPresentation.FromSeverity(ApiSeverity.Error).Should().Be(StatusTone.Error);

        StatusPresentation.FromOperationStatus(OperationStatus.Succeeded).Should().Be(StatusTone.Positive);
        StatusPresentation.FromOperationStatus(OperationStatus.Failed).Should().Be(StatusTone.Error);
        StatusPresentation.FromOperationStatus(OperationStatus.Canceled).Should().Be(StatusTone.Warning);
        StatusPresentation.FromOperationStatus(OperationStatus.Running).Should().Be(StatusTone.Neutral);

        StatusPresentation.FromInstallState(LauncherGameInstallState.Installed).Should().Be(StatusTone.Positive);
        StatusPresentation.FromInstallState(LauncherGameInstallState.UpdatePending).Should().Be(StatusTone.Warning);
        StatusPresentation.FromInstallState(LauncherGameInstallState.FilesCorrupt).Should().Be(StatusTone.Error);
        StatusPresentation.FromInstallState(LauncherGameInstallState.NotInstalled).Should().Be(StatusTone.Neutral);

        StatusPresentation.FromAccountHealth(AccountHealthStates.Fresh).Should().Be(StatusTone.Positive);
        StatusPresentation.FromAccountHealth(AccountHealthStates.Expired).Should().Be(StatusTone.Error);
        StatusPresentation.FromAccountHealth(AccountHealthStates.Expiring).Should().Be(StatusTone.Warning);

        StatusPresentation.FromDaemonConnection(DaemonConnectionState.Ready).Should().Be(StatusTone.Positive);
        StatusPresentation.FromDaemonConnection(DaemonConnectionState.Unavailable).Should().Be(StatusTone.Error);
        StatusPresentation.FromDaemonConnection(DaemonConnectionState.RestartRequired).Should().Be(StatusTone.Warning);
    }
}
