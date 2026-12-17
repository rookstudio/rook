using System.Text;
using FluentAssertions;
using Re.Application;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Operations;

namespace Rook.Desktop.Core.Tests.Operations;

public sealed class OperationReducerTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private static OperationProgress Progress(double fraction = 0.5) =>
        new("op-1", OperationStatus.Running, "stage", "Stage", fraction, 1, 2, 10, 20);

    [Fact]
    public void Reducer_validates_sequence_applies_events_and_tracks_terminal_state()
    {
        var state = OperationEventReducer.Initial("op-1");
        var (next, status) = OperationEventReducer.Reduce(
            state,
            new OperationProgressEvent("op-1", 1, At, Progress()));
        status.Should().Be(OperationApplyStatus.Applied);
        next.LastSequence.Should().Be(1);
        next.Status.Should().Be(OperationStatus.Running);
        next.Fraction.Should().Be(0.5);
        next.Stage.Should().Be("Stage");

        var (withLog, logStatus) = OperationEventReducer.Reduce(
            next,
            new OperationLogEvent("op-1", 2, At, "info", "hello"));
        logStatus.Should().Be(OperationApplyStatus.Applied);
        withLog.Logs.Should().ContainSingle().Which.Message.Should().Be("hello");

        var (withPrompt, promptStatus) = OperationEventReducer.Reduce(
            withLog,
            new OperationPromptEvent(
                "op-1",
                3,
                At,
                new OperationPrompt("p1", PromptKind.Confirm, "Proceed?", RequiresAnswer: true)));
        promptStatus.Should().Be(OperationApplyStatus.Applied);
        withPrompt.PendingPrompts.Should().ContainSingle()
            .Which.PromptId.Should().Be("p1");

        var (duplicate, duplicateStatus) = OperationEventReducer.Reduce(
            withPrompt,
            new OperationLogEvent("op-1", 2, At, "info", "duplicate"));
        duplicateStatus.Should().Be(OperationApplyStatus.Duplicate);
        duplicate.Should().BeSameAs(withPrompt);

        var (gap, gapStatus) = OperationEventReducer.Reduce(
            withPrompt,
            new OperationLogEvent("op-1", 5, At, "info", "gap"));
        gapStatus.Should().Be(OperationApplyStatus.ResyncRequired);
        gap.Should().BeSameAs(withPrompt);

        var (withInfo, infoStatus) = OperationEventReducer.Reduce(
            withPrompt,
            new OperationPromptEvent(
                "op-1",
                4,
                At,
                new OperationPrompt(
                    "p2",
                    PromptKind.OpenUrl,
                    "Open",
                    DefaultText: "https://example.invalid",
                    RequiresAnswer: true)));
        infoStatus.Should().Be(OperationApplyStatus.Applied);
        withInfo.PendingPrompts.Should().ContainSingle();
        withInfo.InformationalPrompts.Should().ContainSingle()
            .Which.RequiresAnswer.Should().BeFalse();

        var contract = new OperationResultContract("int");
        var (finished, finishedStatus) = OperationEventReducer.Reduce(
            withInfo,
            new OperationFinishedEvent(
                "op-1",
                5,
                At,
                OperationStatus.Succeeded,
                "done",
                null,
                contract,
                []));
        finishedStatus.Should().Be(OperationApplyStatus.Applied);
        finished.Finished.Should().BeTrue();
        finished.Status.Should().Be(OperationStatus.Succeeded);
        finished.PendingPrompts.Should().BeEmpty();
        finished.Summary.Should().Be("done");
        finished.ResultContract.Should().Be(contract);

        var (afterFinish, afterStatus) = OperationEventReducer.Reduce(
            finished,
            new OperationLogEvent("op-1", 6, At, "info", "late"));
        afterStatus.Should().Be(OperationApplyStatus.Duplicate);
        afterFinish.Should().BeSameAs(finished);
    }

    [Fact]
    public void Logs_diagnostics_and_prompts_are_bounded_redacted_and_secrets_never_enter_state()
    {
        var limits = new OperationLimits
        {
            MaxLogLines = 2,
            MaxLogBytes = 48,
            MaxDiagnostics = 2,
            MaxInformationalPrompts = 1,
        };
        var state = OperationEventReducer.Initial("op-1");
        OperationViewState next = state;
        for (long sequence = 1; sequence <= 4; sequence++)
        {
            var message = sequence == 1
                ? "password=alpha-secret"
                : sequence == 2
                    ? new string('x', 200)
                    : $"line-{sequence}";
            (next, var status) = OperationEventReducer.Reduce(
                next,
                new OperationLogEvent("op-1", sequence, At, "info", message),
                limits);
            status.Should().Be(OperationApplyStatus.Applied);
        }

        next.Logs.Count.Should().BeLessThanOrEqualTo(2);
        var totalBytes = next.Logs.Sum(entry =>
            Encoding.UTF8.GetByteCount(entry.Level) + Encoding.UTF8.GetByteCount(entry.Message));
        totalBytes.Should().BeLessThanOrEqualTo(48);
        string.Join("\n", next.Logs.Select(entry => entry.Message))
            .Should().NotContain("alpha-secret");

        (next, _) = OperationEventReducer.Reduce(
            next,
            new OperationPromptEvent(
                "op-1",
                5,
                At,
                new OperationPrompt(
                    "secret",
                    PromptKind.Secret,
                    "Token",
                    DefaultText: "never-show-this",
                    RequiresAnswer: true)),
            limits);
        next.PendingPrompts.Should().ContainSingle();
        next.PendingPrompts[0].DefaultText.Should().BeNull();

        (next, _) = OperationEventReducer.Reduce(
            next,
            new OperationPromptEvent(
                "op-1",
                6,
                At,
                new OperationPrompt("info-1", PromptKind.Show, "One", RequiresAnswer: false)),
            limits);
        (next, _) = OperationEventReducer.Reduce(
            next,
            new OperationPromptEvent(
                "op-1",
                7,
                At,
                new OperationPrompt("info-2", PromptKind.Show, "Two", RequiresAnswer: false)),
            limits);
        next.InformationalPrompts.Should().ContainSingle()
            .Which.PromptId.Should().Be("info-2");

        var diagnostics = Enumerable.Range(0, 4)
            .Select(index => new ApiDiagnostic(
                $"d{index}",
                ApiSeverity.Warning,
                index == 3 ? "token=diagnostic-secret" : $"message {index}"))
            .ToArray();
        (next, _) = OperationEventReducer.Reduce(
            next,
            new OperationFinishedEvent(
                "op-1",
                8,
                At,
                OperationStatus.Failed,
                "failed",
                new ApiError(ApiErrorCodes.Failed, "Bearer abcdef", new Dictionary<string, string> { ["password"] = "pw" }),
                null,
                diagnostics),
            limits);
        next.Diagnostics.Should().HaveCount(2);
        next.Diagnostics[^1].Message.Should().NotContain("diagnostic-secret");
        next.Error!.Message.Should().NotContain("abcdef");
        next.Error.Details!["password"].Should().Be("***");
        var serialized = System.Text.Json.JsonSerializer.Serialize(next);
        serialized.Should().NotContain("diagnostic-secret")
            .And.NotContain("never-show-this")
            .And.NotContain("abcdef")
            .And.NotContain("pw");
    }

    [Fact]
    public void ApplySummary_marks_truncated_history_and_terminal_summary_clears_prompts()
    {
        var state = OperationEventReducer.Initial("op-1");
        (state, _) = OperationEventReducer.Reduce(
            state,
            new OperationPromptEvent(
                "op-1",
                1,
                At,
                new OperationPrompt("p1", PromptKind.Confirm, "Proceed?", RequiresAnswer: true)));
        var truncatedDiagnostic = new ApiDiagnostic(
            DesktopErrorCodes.OperationHistoryTruncated,
            ApiSeverity.Warning,
            "trimmed");
        var liveSummary = new OperationSummary(
            "op-1",
            "Launch",
            "launch",
            OperationStatus.Running,
            0.5,
            "stage",
            At,
            null,
            10);
        var merged = OperationEventReducer.ApplySummary(
            state,
            liveSummary,
            historyTruncated: true,
            truncatedDiagnostic);
        merged.LastSequence.Should().Be(10);
        merged.Fraction.Should().Be(0.5);
        merged.Stage.Should().Be("stage");
        merged.HistoryTruncated.Should().BeTrue();
        merged.Diagnostics.Should().Contain(item =>
            item.Code == DesktopErrorCodes.OperationHistoryTruncated);
        merged.PendingPrompts.Should().ContainSingle();

        var terminalSummary = liveSummary with
        {
            Status = OperationStatus.Failed,
            Fraction = 0.75,
            LastSequence = 12,
            Error = new ApiError(ApiErrorCodes.Failed, "password=summary-secret"),
        };
        var terminal = OperationEventReducer.ApplySummary(
            merged,
            terminalSummary,
            historyTruncated: false);
        terminal.Finished.Should().BeTrue();
        terminal.LastSequence.Should().Be(12);
        terminal.PendingPrompts.Should().BeEmpty();
        terminal.Error!.Message.Should().NotContain("summary-secret");

        var withoutPrompt = OperationEventReducer.RemovePrompt(merged, "p1");
        withoutPrompt.PendingPrompts.Should().BeEmpty();
    }
}
