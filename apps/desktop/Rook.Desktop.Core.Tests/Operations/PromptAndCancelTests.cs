using System.Text.Json;
using FluentAssertions;
using Re.Application;
using Re.Product.Api;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Operations;

public sealed class PromptAndCancelTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private static OperationBoardOptions FastOptions() => new()
    {
        ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
        ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
        MaxReconnectAttempts = 1,
        OutcomeReadTimeout = TimeSpan.FromSeconds(2),
    };

    private static OperationSummary Summary(string id) =>
        new(id, "Login", "account.login", OperationStatus.Running, 0d, null, At, null, 0);

    [Fact]
    public async Task All_prompt_kinds_flow_through_queue_and_answers_keep_secret_out_of_state()
    {
        var feed = new OperationFeed();
        var answers = new List<PromptAnswer>();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id)),
            AnswerPrompt = (id, answer, _) =>
            {
                answers.Add(answer);
                return Task.FromResult(new PromptAnswerResult(true));
            },
        };
        await using var board = new OperationBoard(api, FastOptions());
        var session = await board.AttachExistingAsync(Summary("op-p"));
        feed.Emit(new OperationPromptEvent(
            "op-p", 1, At,
            new OperationPrompt("op-p:p1", PromptKind.Confirm, "Proceed?", RequiresAnswer: true)));
        feed.Emit(new OperationPromptEvent(
            "op-p", 2, At,
            new OperationPrompt(
                "op-p:p2",
                PromptKind.Select,
                "Choose",
                Options: [new PromptOption("a", "A"), new PromptOption("b", "B")],
                DefaultIndex: 0,
                RequiresAnswer: true)));
        feed.Emit(new OperationPromptEvent(
            "op-p", 3, At,
            new OperationPrompt("op-p:p3", PromptKind.Text, "Username", RequiresAnswer: true)));
        feed.Emit(new OperationPromptEvent(
            "op-p", 4, At,
            new OperationPrompt(
                "op-p:p4",
                PromptKind.Secret,
                "API key",
                DefaultText: "must-be-cleared",
                RequiresAnswer: true)));
        feed.Emit(new OperationPromptEvent(
            "op-p", 5, At,
            new OperationPrompt("op-p:p5", PromptKind.Show, "Info", Lines: ["line"], RequiresAnswer: false)));
        feed.Emit(new OperationPromptEvent(
            "op-p", 6, At,
            new OperationPrompt(
                "op-p:p6",
                PromptKind.OpenUrl,
                "Browser",
                DefaultText: "https://example.invalid",
                RequiresAnswer: true)));

        await AsyncWait.UntilAsync(
            () => session.PendingPrompts.Count == 4 && session.InformationalPrompts.Count == 2,
            because: "all six prompts should be reduced into four pending and two informational");
        board.PromptQueue.Items.Select(item => item.Prompt.PromptId)
            .Should().Equal("op-p:p1", "op-p:p2", "op-p:p3", "op-p:p4");
        session.PendingPrompts.Single(prompt => prompt.PromptId == "op-p:p4")
            .DefaultText.Should().BeNull();
        session.InformationalPrompts.Single(prompt => prompt.PromptId == "op-p:p6")
            .RequiresAnswer.Should().BeFalse();

        await board.AnswerPromptAsync("op-p", "op-p:p1", new PromptAnswer("op-p:p1", Confirmed: true));
        await board.AnswerPromptAsync("op-p", "op-p:p2", new PromptAnswer("op-p:p2", SelectedIndex: 1));
        await board.AnswerPromptAsync("op-p", "op-p:p3", new PromptAnswer("op-p:p3", Text: "alice"));
        await board.AnswerPromptAsync(
            "op-p", "op-p:p4", new PromptAnswer("op-p:p4", Text: "very-secret-answer"));

        answers.Should().HaveCount(4);
        answers[0].PromptId.Should().Be("op-p:p1");
        answers[0].Confirmed.Should().BeTrue();
        answers[1].SelectedIndex.Should().Be(1);
        answers[2].Text.Should().Be("alice");
        answers[3].Text.Should().Be("very-secret-answer");
        board.PromptQueue.Count.Should().Be(0);
        session.PendingPrompts.Should().BeEmpty();
        var serialized = JsonSerializer.Serialize(session.State);
        serialized.Should().NotContain("very-secret-answer")
            .And.NotContain("must-be-cleared");
    }

    [Fact]
    public async Task Invalid_answer_keeps_prompt_and_stale_or_missing_prompt_is_removed_and_refreshed()
    {
        var feed = new OperationFeed();
        var refreshCalls = 0;
        var mode = "stale";
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) =>
            {
                Interlocked.Increment(ref refreshCalls);
                return Task.FromResult<OperationSummary?>(Summary(id));
            },
            AnswerPrompt = (_, answer, _) => mode switch
            {
                "stale" => throw new ApiException(new ApiError(
                    ApiErrorCodes.PromptStale,
                    "already answered password=stale-message-secret",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["secretAnswer"] = "stale-detail-secret",
                    })),
                "missing" => throw new ApiException(new ApiError(
                    ApiErrorCodes.PromptNotFound,
                    "missing password=missing-message-secret",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["secretAnswer"] = "missing-detail-secret",
                    })),
                _ => Task.FromResult(new PromptAnswerResult(true)),
            },
        };
        await using var board = new OperationBoard(api, FastOptions());
        var session = await board.AttachExistingAsync(Summary("op-q"));
        feed.Emit(new OperationPromptEvent(
            "op-q", 1, At,
            new OperationPrompt("op-q:p1", PromptKind.Text, "Username", RequiresAnswer: true)));
        await AsyncWait.UntilAsync(() => board.PromptQueue.Count == 1);

        var invalid = await FluentActions.Awaiting(() => board.AnswerPromptAsync(
                "op-q",
                "op-q:p1",
                new PromptAnswer("op-q:p1", Confirmed: true)))
            .Should().ThrowAsync<ApiException>();
        invalid.Which.Error.Code.Should().Be(ApiErrorCodes.PromptInvalidAnswer);
        board.PromptQueue.Count.Should().Be(1);
        session.PendingPrompts.Should().ContainSingle();

        var stale = await FluentActions.Awaiting(() => board.AnswerPromptAsync(
                "op-q",
                "op-q:p1",
                new PromptAnswer("op-q:p1", Text: "alice")))
            .Should().ThrowAsync<ApiException>();
        stale.Which.Error.Code.Should().Be(ApiErrorCodes.PromptStale);
        stale.Which.Error.Details!["operationId"].Should().Be("op-q");
        stale.Which.Error.Details!["promptId"].Should().Be("op-q:p1");
        var stalePresented = ErrorPresenter.Present(stale.Which);
        var staleDismiss = stalePresented.SuggestedActions.Should()
            .ContainSingle(action => action.Kind == PresentedActionKinds.DismissPrompt).Subject;
        staleDismiss.OperationId.Should().Be("op-q");
        staleDismiss.Parameters!["promptId"].Should().Be("op-q:p1");
        JsonSerializer.Serialize(stalePresented).Should()
            .NotContain("stale-message-secret")
            .And.NotContain("stale-detail-secret");
        board.PromptQueue.Count.Should().Be(0);
        session.PendingPrompts.Should().BeEmpty();
        refreshCalls.Should().Be(1);

        mode = "missing";
        var missing = await FluentActions.Awaiting(() => board.AnswerPromptAsync(
                "op-q",
                "op-q:not-there",
                new PromptAnswer("op-q:not-there", Text: "x")))
            .Should().ThrowAsync<ApiException>();
        missing.Which.Error.Code.Should().Be(ApiErrorCodes.PromptNotFound);
        missing.Which.Error.Details!["operationId"].Should().Be("op-q");
        missing.Which.Error.Details!["promptId"].Should().Be("op-q:not-there");
        var missingPresented = ErrorPresenter.Present(missing.Which);
        var missingDismiss = missingPresented.SuggestedActions.Should()
            .ContainSingle(action => action.Kind == PresentedActionKinds.DismissPrompt).Subject;
        missingDismiss.OperationId.Should().Be("op-q");
        missingDismiss.Parameters!["promptId"].Should().Be("op-q:not-there");
        JsonSerializer.Serialize(missingPresented).Should()
            .NotContain("missing-message-secret")
            .And.NotContain("missing-detail-secret");
        refreshCalls.Should().Be(2);
    }

    [Fact]
    public async Task Finished_prompt_error_offers_structured_dismiss_and_refresh_without_secret_leak()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id)),
            AnswerPrompt = (_, answer, _) => throw new ApiException(new ApiError(
                ApiErrorCodes.OperationFinished,
                "operation ended password=finished-message-secret",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["secretAnswer"] = "finished-detail-secret",
                })),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var session = await board.AttachExistingAsync(Summary("op-finished"));
        feed.Emit(new OperationPromptEvent(
            "op-finished",
            1,
            At,
            new OperationPrompt("op-finished:p9", PromptKind.Secret, "API key", RequiresAnswer: true)));
        await AsyncWait.UntilAsync(() => board.PromptQueue.Count == 1);

        var finished = await FluentActions.Awaiting(() => board.AnswerPromptAsync(
                "op-finished",
                "op-finished:p9",
                new PromptAnswer("op-finished:p9", Text: "very-secret-answer")))
            .Should().ThrowAsync<ApiException>();

        finished.Which.Error.Code.Should().Be(ApiErrorCodes.OperationFinished);
        finished.Which.Error.Details!["operationId"].Should().Be("op-finished");
        finished.Which.Error.Details!["promptId"].Should().Be("op-finished:p9");
        board.PromptQueue.Count.Should().Be(0);
        session.PendingPrompts.Should().BeEmpty();
        var presented = ErrorPresenter.Present(finished.Which);
        var refresh = presented.SuggestedActions.Should()
            .ContainSingle(action => action.Kind == PresentedActionKinds.RefreshState).Subject;
        refresh.OperationId.Should().Be("op-finished");
        var dismiss = presented.SuggestedActions.Should()
            .ContainSingle(action => action.Kind == PresentedActionKinds.DismissPrompt).Subject;
        dismiss.OperationId.Should().Be("op-finished");
        dismiss.Parameters!["promptId"].Should().Be("op-finished:p9");
        JsonSerializer.Serialize(presented).Should()
            .NotContain("finished-message-secret")
            .And.NotContain("finished-detail-secret")
            .And.NotContain("very-secret-answer");
    }

    [Fact]
    public async Task Cancel_is_explicit_cooperative_and_dispose_never_cancels_work()
    {
        var feed = new OperationFeed();
        var cancelCalls = 0;
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id)),
            CancelOperation = (id, _) =>
            {
                Interlocked.Increment(ref cancelCalls);
                return Task.FromResult(new CancelResult(true));
            },
        };
        var board = new OperationBoard(api, FastOptions());
        var session = await board.AttachExistingAsync(Summary("op-c"));
        feed.Emit(new OperationPromptEvent(
            "op-c", 1, At,
            new OperationPrompt("op-c:p1", PromptKind.Confirm, "Proceed?", RequiresAnswer: true)));
        await AsyncWait.UntilAsync(() => board.PromptQueue.Count == 1);

        var result = await board.CancelAsync("op-c");
        result.Accepted.Should().BeTrue();
        session.LastCancelResult.Should().BeSameAs(result);
        cancelCalls.Should().Be(1);
        session.Finished.Should().BeFalse("cancellation is cooperative until a terminal event arrives");

        feed.Emit(new OperationFinishedEvent(
            "op-c", 2, At, OperationStatus.Canceled, "cancelled", null, null, []));
        var final = await session.WaitForTerminalAsync().TimeoutAsync();
        final.Status.Should().Be(OperationStatus.Canceled);
        board.PromptQueue.Count.Should().Be(0);
        await board.DisposeAsync();
        cancelCalls.Should().Be(1, "disposing the board must not request cancellation");
    }
}
