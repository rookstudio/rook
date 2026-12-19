using System.Runtime.CompilerServices;
using System.Text.Json;
using FluentAssertions;
using Re.Application;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Operations;

public sealed class PendingPromptContinuityTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

    private static OperationBoardOptions FastOptions(int maxLive = 8) => new()
    {
        MaxLiveSessions = maxLive,
        MaxRetainedSessions = 32,
        ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
        ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
        MaxReconnectAttempts = 2,
        OutcomeReadTimeout = TimeSpan.FromSeconds(2),
    };

    private static OperationSummary Summary(
        string id,
        string title = "Login",
        string kind = "account.login",
        OperationStatus status = OperationStatus.Running,
        long lastSequence = 0,
        IReadOnlyList<OperationPrompt>? pendingPrompts = null,
        bool pendingPromptsTruncated = false) =>
        new(
            id,
            title,
            kind,
            status,
            0d,
            null,
            At,
            null,
            lastSequence)
        {
            PendingPrompts = pendingPrompts,
            PendingPromptsTruncated = pendingPromptsTruncated,
        };

    private static OperationPrompt Confirm(string id, string label = "Proceed?") =>
        new(id, PromptKind.Confirm, label, RequiresAnswer: true);

    private static OperationPrompt Secret(string id, string label = "API key") =>
        new(
            id,
            PromptKind.Secret,
            label,
            DefaultText: "secret-default-must-not-leak",
            RequiresAnswer: true);

    private static OperationPrompt Text(string id, string label = "Username") =>
        new(id, PromptKind.Text, label, RequiresAnswer: true);

    [Fact]
    public async Task Start_summary_pending_prompts_seed_queue_dedupe_and_redact_secret_defaults()
    {
        var feed = new OperationFeed();
        var answers = new List<PromptAnswer>();
        var summary = Summary(
            "op-start",
            lastSequence: 3,
            pendingPrompts: [Confirm("op-start:p1"), Secret("op-start:p2")]);
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (_, _) => Task.FromResult<OperationSummary?>(summary),
            AnswerPrompt = (_, answer, _) =>
            {
                answers.Add(answer);
                return Task.FromResult(new PromptAnswerResult(true));
            },
        };
        await using var board = new OperationBoard(api, FastOptions());
        var handle = new OperationHandle<int>(
            "op-start",
            alreadyRunning: true,
            _ => throw new InvalidOperationException("WaitAsync must stay lazy."),
            (after, ct) => feed.Watch("op-start", after, ct));

        var session = await board.TrackAsync(handle);

        await AsyncWait.UntilAsync(() => board.PromptQueue.Count == 2);
        session.Title.Should().Be("Login");
        session.PendingPrompts.Should().HaveCount(2);
        session.PendingPromptsTruncated.Should().BeFalse();
        session.PendingPrompts.Single(prompt => prompt.PromptId == "op-start:p2")
            .DefaultText.Should().BeNull("secret prompt defaults are never retained");
        board.PromptQueue.Items.Single(item => item.Prompt.PromptId == "op-start:p2")
            .Prompt.DefaultText.Should().BeNull();
        JsonSerializer.Serialize(session.State).Should().NotContain("secret-default-must-not-leak");
        JsonSerializer.Serialize(board.PromptQueue.Items).Should().NotContain("secret-default-must-not-leak");
        await AsyncWait.UntilAsync(() => feed.WatchStarts.Count == 1);

        // Replaying the same prompt events must not duplicate queued entries.
        feed.Emit(new OperationPromptEvent(
            "op-start", 1, At, new OperationPrompt("op-start:p1", PromptKind.Confirm, "Proceed?")));
        feed.Emit(new OperationPromptEvent(
            "op-start", 2, At, new OperationPrompt("op-start:p2", PromptKind.Secret, "API key")));
        feed.Emit(new OperationLogEvent("op-start", 3, At, "info", "replayed"));
        await AsyncWait.UntilAsync(() => session.Logs.Any(entry => entry.Message == "replayed"));
        board.PromptQueue.Items.Select(item => item.Prompt.PromptId)
            .Should().Equal("op-start:p1", "op-start:p2");

        await board.AnswerPromptAsync(
            "op-start",
            "op-start:p1",
            new PromptAnswer("op-start:p1", Confirmed: true));
        board.PromptQueue.Items.Select(item => item.Prompt.PromptId)
            .Should().Equal("op-start:p2");
        await board.AnswerPromptAsync(
            "op-start",
            "op-start:p2",
            new PromptAnswer("op-start:p2", Text: "very-secret-answer"));
        board.PromptQueue.Count.Should().Be(0);
        session.PendingPrompts.Should().BeEmpty();
        answers.Should().HaveCount(2);
        answers[1].Text.Should().Be("very-secret-answer");
        var serialized = JsonSerializer.Serialize(session.State);
        serialized.Should().NotContain("very-secret-answer")
            .And.NotContain("secret-default-must-not-leak");
    }

    [Fact]
    public async Task Trimmed_history_restores_summary_prompts_and_exposes_truncation_until_complete_refresh()
    {
        var feed = new OperationFeed();
        var watchCalls = 0;
        var releaseSecondWatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var summary = Summary(
            "op-trim",
            lastSequence: 10,
            pendingPrompts: [Confirm("op-trim:pA"), Secret("op-trim:pB", "API")],
            pendingPromptsTruncated: true);
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) =>
            {
                var call = Interlocked.Increment(ref watchCalls);
                if (call == 1)
                {
                    return OperationFeed.Failing(
                        new ApiError(ApiErrorCodes.OperationResyncRequired, "history trimmed"),
                        ct);
                }
                if (call == 2)
                    return WaitThenEmptyAsync(releaseSecondWatch.Task, ct);
                return feed.Watch(id, after, ct);
            },
            GetOperation = (_, _) => Task.FromResult<OperationSummary?>(summary),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var session = await board.AttachExistingAsync(summary);

        await AsyncWait.UntilAsync(() =>
            watchCalls >= 2
            && board.PromptQueue.Count == 2
            && session.PendingPromptsTruncated);
        board.PromptQueue.Items.Select(item => item.Prompt.PromptId)
            .Should().Equal("op-trim:pA", "op-trim:pB");
        session.HistoryTruncated.Should().BeTrue();
        session.Diagnostics.Should().Contain(item =>
            item.Code == DesktopErrorCodes.OperationPendingPromptsTruncated);
        session.Diagnostics.Should().Contain(item =>
            item.Code == DesktopErrorCodes.OperationHistoryTruncated);

        summary = Summary(
            "op-trim",
            lastSequence: 10,
            pendingPrompts: [Secret("op-trim:pB", "API key")],
            pendingPromptsTruncated: false);
        releaseSecondWatch.TrySetResult();

        await AsyncWait.UntilAsync(() =>
            !session.PendingPromptsTruncated
            && board.PromptQueue.Count == 1
            && watchCalls >= 3);
        board.PromptQueue.Items.Select(item => item.Prompt.PromptId)
            .Should().Equal("op-trim:pB");
        board.PromptQueue.Current!.Prompt.Label.Should().Be(
            "API key",
            "the complete summary refreshes the previously clipped descriptor in place");
        session.PendingPrompts.Select(prompt => prompt.PromptId)
            .Should().Equal("op-trim:pB");
        session.Diagnostics.Should().NotContain(item =>
            item.Code == DesktopErrorCodes.OperationPendingPromptsTruncated);
        session.Diagnostics.Should().Contain(item =>
            item.Code == DesktopErrorCodes.OperationHistoryTruncated);

        // A replay of the retained prompt must not duplicate the already restored prompt.
        feed.Emit(new OperationPromptEvent(
            "op-trim", 11, At, new OperationPrompt("op-trim:pB", PromptKind.Secret, "API key")));
        await AsyncWait.UntilAsync(() => session.State.LastSequence == 11);
        board.PromptQueue.Items.Select(item => item.Prompt.PromptId)
            .Should().Equal("op-trim:pB");
    }

    [Fact]
    public async Task Query_page_summaries_reconcile_existing_sessions_without_duplicate_prompts()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var summary1 = Summary(
            "op-q1",
            title: "First",
            pendingPrompts: [Confirm("op-q1:p1")]);
        var summary2 = Summary(
            "op-q2",
            title: "Second",
            pendingPrompts: [Confirm("op-q2:p2")],
            pendingPromptsTruncated: true);
        var page = new Page<OperationSummary>(
            [summary1, summary2],
            null,
            "gen-1",
            0,
            "epoch-1");

        var attached = await board.AttachExistingAsync(page);

        await AsyncWait.UntilAsync(() => board.PromptQueue.Count == 2);
        attached.Should().HaveCount(2);
        board.GetSession("op-q2")!.PendingPromptsTruncated.Should().BeTrue();
        board.GetSession("op-q2")!.Diagnostics.Should().Contain(item =>
            item.Code == DesktopErrorCodes.OperationPendingPromptsTruncated);

        var summary1Answered = Summary(
            "op-q1",
            title: "First",
            pendingPrompts: []);
        var summary2Complete = Summary(
            "op-q2",
            title: "Second",
            pendingPrompts: [Confirm("op-q2:p2"), Confirm("op-q2:p3")]);
        var secondPage = new Page<OperationSummary>(
            [summary1Answered, summary2Complete],
            null,
            "gen-1",
            0,
            "epoch-1");
        var reattached = await board.AttachExistingAsync(secondPage);

        reattached[0].Should().BeSameAs(attached[0]);
        reattached[1].Should().BeSameAs(attached[1]);
        await AsyncWait.UntilAsync(() =>
            board.PromptQueue.Count == 2
            && !board.GetSession("op-q2")!.PendingPromptsTruncated);
        board.PromptQueue.Items.Select(item => item.Prompt.PromptId)
            .Should().Equal("op-q2:p2", "op-q2:p3");
        board.GetSession("op-q1")!.PendingPrompts.Should().BeEmpty();
        board.GetSession("op-q2")!.Diagnostics.Should().NotContain(item =>
            item.Code == DesktopErrorCodes.OperationPendingPromptsTruncated);
    }

    [Fact]
    public async Task Cancel_accepted_clears_pending_prompts_and_removed_operation_fault_clears_queue()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            CancelOperation = (_, _) => Task.FromResult(new CancelResult(true)),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var summary = Summary(
            "op-cancel",
            pendingPrompts: [Confirm("op-cancel:p1"), Secret("op-cancel:p2")]);
        var session = await board.AttachExistingAsync(summary);
        await AsyncWait.UntilAsync(() => board.PromptQueue.Count == 2);

        var result = await board.CancelAsync("op-cancel");

        result.Accepted.Should().BeTrue();
        session.PendingPrompts.Should().BeEmpty(
            "the host clears pending prompts as soon as cancellation is accepted");
        session.PendingPromptsTruncated.Should().BeFalse();
        board.PromptQueue.Count.Should().Be(0);
        session.Finished.Should().BeFalse("the terminal event has not arrived yet");

        var removedApi = new ScriptedApplicationApi
        {
            WatchOperation = (_, _, ct) => OperationFeed.Failing(
                new ApiError(ApiErrorCodes.OperationNotFound, "removed"),
                ct),
            GetOperation = (_, _) => Task.FromResult<OperationSummary?>(null),
        };
        await using var removedBoard = new OperationBoard(removedApi, FastOptions());
        var removedSummary = Summary(
            "op-removed",
            pendingPrompts: [Confirm("op-removed:p1")],
            pendingPromptsTruncated: true);
        var removed = await removedBoard.AttachExistingAsync(removedSummary);

        await AsyncWait.UntilAsync(() => removed.IsFaulted);
        removed.PendingPrompts.Should().BeEmpty();
        removed.PendingPromptsTruncated.Should().BeFalse();
        removed.Diagnostics.Should().NotContain(item =>
            item.Code == DesktopErrorCodes.OperationPendingPromptsTruncated);
        removedBoard.PromptQueue.Count.Should().Be(0);
        removed.FaultError!.Code.Should().Be(ApiErrorCodes.OperationNotFound);
    }

    [Fact]
    public async Task Shell_prompt_queue_stays_visible_across_routes_and_shows_truncation_state()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
        };
        await using var board = new OperationBoard(api, FastOptions());
        using var navigation = new NavigationCoordinator();
        var session = new DaemonSessionCoordinator(api, new FakeDaemonControl());
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator());
        var summary = Summary(
            "op-shell",
            title: "Shell prompt",
            pendingPrompts: [Confirm("op-shell:p1")],
            pendingPromptsTruncated: true);
        await board.AttachExistingAsync(summary);
        await AsyncWait.UntilAsync(() => shell.PromptQueue.Count == 1);

        shell.NavigateTo(new OperationsRoute());
        shell.NavigateTo(new SettingsRoute());
        shell.NavigateTo(new OverviewRoute());

        shell.PromptQueue.Count.Should().Be(1);
        shell.PromptQueue.Current!.OperationId.Should().Be("op-shell");
        shell.Operations.GetSession("op-shell")!.PendingPromptsTruncated.Should().BeTrue();
        shell.Diagnostics.IsEmpty.Should().BeTrue(
            "a truncated prompt summary is a typed session state, not a navigation error");
    }

    [Fact]
    public async Task In_process_query_summaries_restore_prompts_and_reconcile_answers_for_second_board()
    {
        var fixture = InProcessRuntimeFixture.Create();
        var api = fixture.Runtime.Api;
        await using var board1 = new OperationBoard(api, FastOptions());
        await using var board2 = new OperationBoard(api, FastOptions());

        var login = await board1.StartAsync<AccountLoginOutcome>(
            (key, ct) => api.StartLoginAsync(
                new AccountLoginCommand(InProcessRuntimeFixture.ProviderId),
                new ConsentGrant(Granted:
                [
                    EffectKind.Write,
                    EffectKind.Network,
                    EffectKind.Secret,
                ]),
                key,
                ct));
        await AsyncWait.UntilAsync(
            () => board1.PromptQueue.Current is { Prompt.Kind: PromptKind.Text },
            because: "the login provider asks for a username first");
        var textPrompt = board1.PromptQueue.Current!;
        var textSummary = await WaitForSummaryAsync(
            api,
            login.OperationId,
            item => item.PendingPrompts is { Count: > 0 }
                && item.PendingPrompts.Any(prompt => prompt.Kind == PromptKind.Text));
        textSummary.PendingPromptsTruncated.Should().BeFalse();
        var runningPage = await api.QueryOperationsAsync(new OperationsQuery());
        runningPage.Items.Should().Contain(item =>
            item.OperationId == login.OperationId
            && item.PendingPrompts != null
            && item.PendingPrompts.Count > 0
            && item.PendingPrompts.Any(prompt => prompt.PromptId == textPrompt.Prompt.PromptId));

        await board2.AttachExistingAsync(runningPage);
        await AsyncWait.UntilAsync(() =>
            board2.PromptQueue.Items.Any(item =>
                item.OperationId == login.OperationId
                && item.Prompt.PromptId == textPrompt.Prompt.PromptId));
        board2.PromptQueue.Items
            .Where(item => item.OperationId == login.OperationId)
            .Should().ContainSingle();

        await board1.AnswerPromptAsync(
            login.OperationId,
            textPrompt.Prompt.PromptId,
            new PromptAnswer(textPrompt.Prompt.PromptId, Text: "alice"));
        await AsyncWait.UntilAsync(
            () => board1.PromptQueue.Current is { Prompt.Kind: PromptKind.Secret },
            because: "the provider asks for the secret key after the username");
        var secretSummary = await WaitForSummaryAsync(
            api,
            login.OperationId,
            item => item.PendingPrompts is { Count: > 0 }
                && item.PendingPrompts.Any(prompt => prompt.Kind == PromptKind.Secret));
        secretSummary.PendingPrompts!.Should().NotContain(prompt =>
            prompt.PromptId == textPrompt.Prompt.PromptId);

        var updatedPage = await api.QueryOperationsAsync(new OperationsQuery());
        await board2.AttachExistingAsync(updatedPage);
        await AsyncWait.UntilAsync(() =>
        {
            var items = board2.PromptQueue.Items
                .Where(item => item.OperationId == login.OperationId)
                .ToArray();
            return items.Length == 1 && items[0].Prompt.Kind == PromptKind.Secret;
        });
        var secretPrompt = board2.PromptQueue.Items
            .Single(item => item.OperationId == login.OperationId).Prompt;
        secretPrompt.DefaultText.Should().BeNull();

        await board2.AnswerPromptAsync(
            login.OperationId,
            secretPrompt.PromptId,
            new PromptAnswer(secretPrompt.PromptId, Text: "secret-login-value"));
        var terminal = await login.WaitForTerminalAsync().TimeoutAsync();
        terminal.Status.Should().Be(OperationStatus.Succeeded);
        var board2Session = board2.GetSession(login.OperationId)!;
        var board2Terminal = await board2Session.WaitForTerminalAsync().TimeoutAsync();
        board2Terminal.Finished.Should().BeTrue();

        board1.PromptQueue.Items.Where(item => item.OperationId == login.OperationId)
            .Should().BeEmpty();
        board2.PromptQueue.Items.Where(item => item.OperationId == login.OperationId)
            .Should().BeEmpty();
        var serialized = JsonSerializer.Serialize(login.State)
            + JsonSerializer.Serialize(board2Session.State)
            + JsonSerializer.Serialize(board2.PromptQueue.Items);
        serialized.Should().NotContain("alice")
            .And.NotContain("secret-login-value");
    }

    [Fact]
    public async Task Stale_summary_does_not_overwrite_newer_live_pending_prompts()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var session = await board.AttachExistingAsync(Summary("op-stale", lastSequence: 0));
        await AsyncWait.UntilAsync(() => feed.WatchStarts.Count == 1);
        feed.Emit(new OperationPromptEvent(
            "op-stale",
            1,
            At,
            Confirm("op-stale:pNew", "New prompt?")));
        feed.Emit(new OperationLogEvent("op-stale", 2, At, "info", "live-log"));
        await AsyncWait.UntilAsync(() =>
            session.State.LastSequence == 2
            && board.PromptQueue.Items.Any(item => item.Prompt.PromptId == "op-stale:pNew"));

        var staleSummary = Summary(
            "op-stale",
            lastSequence: 1,
            pendingPrompts: [Confirm("op-stale:pOld", "Old prompt?")],
            pendingPromptsTruncated: true);
        await board.AttachExistingAsync(staleSummary);

        session.PendingPrompts.Select(prompt => prompt.PromptId)
            .Should().Equal("op-stale:pNew");
        session.PendingPromptsTruncated.Should().BeFalse(
            "a delayed summary cannot mark newer live state truncated");
        session.Diagnostics.Should().NotContain(item =>
            item.Code == DesktopErrorCodes.OperationPendingPromptsTruncated);
        board.PromptQueue.Items.Select(item => item.Prompt.PromptId)
            .Should().Equal("op-stale:pNew");

        var staleComplete = Summary("op-stale", lastSequence: 1, pendingPrompts: []);
        var staleApplied = OperationEventReducer.ApplySummary(
            session.State,
            staleComplete,
            historyTruncated: false);
        staleApplied.LastSequence.Should().Be(2);
        staleApplied.PendingPrompts.Select(prompt => prompt.PromptId)
            .Should().Equal("op-stale:pNew");
        var stalePromptOnly = OperationEventReducer.ApplyPendingPrompts(
            session.State,
            staleComplete);
        stalePromptOnly.Should().BeSameAs(session.State);
    }

    [Fact]
    public async Task Fresh_attach_after_answered_prompt_replays_logs_without_resurrecting_prompts()
    {
        var feed = new OperationFeed();
        feed.Emit(new OperationPromptEvent(
            "op-replay",
            1,
            At,
            Confirm("op-replay:answered", "Already answered?")));
        feed.Emit(new OperationLogEvent("op-replay", 2, At, "info", "log-2"));
        feed.Emit(new OperationPromptEvent(
            "op-replay",
            3,
            At,
            Text("op-replay:pending", "Still pending")));
        feed.Emit(new OperationLogEvent("op-replay", 4, At, "info", "log-4"));
        feed.Emit(new OperationLogEvent("op-replay", 5, At, "info", "log-5"));
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var summary = Summary(
            "op-replay",
            lastSequence: 5,
            pendingPrompts: [Text("op-replay:pending", "Still pending")]);

        var session = await board.AttachExistingAsync(summary);

        await AsyncWait.UntilAsync(() => session.State.LastSequence == 5);
        feed.WatchStarts.Should().Contain(0, "the fresh board replays retained logs/events");
        session.Logs.Select(entry => entry.Message)
            .Should().Equal("log-2", "log-4", "log-5");
        session.PendingPrompts.Select(prompt => prompt.PromptId)
            .Should().Equal("op-replay:pending");
        session.State.PendingPromptsCompleteThrough.Should().Be(5);
        board.PromptQueue.Items.Select(item => item.Prompt.PromptId)
            .Should().Equal("op-replay:pending");
        board.PromptQueue.Items.Should().NotContain(item =>
            item.Prompt.PromptId == "op-replay:answered");
    }

    [Fact]
    public async Task Fresh_attach_ignores_delayed_older_summary_and_preserves_active_prompt()
    {
        var feed = new OperationFeed();
        feed.Emit(new OperationPromptEvent(
            "op-delayed", 1, At, Confirm("op-delayed:old-1", "Old 1?")));
        feed.Emit(new OperationLogEvent("op-delayed", 2, At, "info", "log-2"));
        feed.Emit(new OperationPromptEvent(
            "op-delayed", 3, At, Confirm("op-delayed:old-3", "Old 3?")));
        feed.Emit(new OperationLogEvent("op-delayed", 4, At, "info", "log-4"));
        feed.Emit(new OperationPromptEvent(
            "op-delayed", 5, At, Text("op-delayed:active", "Active prompt")));
        var watchGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) =>
                WaitThenWatchAsync(feed, id, after, watchGate.Task, ct),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var freshSummary = Summary(
            "op-delayed",
            lastSequence: 5,
            pendingPrompts: [Text("op-delayed:active", "Active prompt")]);
        var session = await board.AttachExistingAsync(freshSummary);
        board.PromptQueue.Items.Select(item => item.Prompt.PromptId)
            .Should().Equal("op-delayed:active");

        var delayedSummary = Summary(
            "op-delayed",
            lastSequence: 3,
            pendingPrompts:
            [
                Confirm("op-delayed:old-1", "Old 1?"),
                Confirm("op-delayed:old-3", "Old 3?"),
            ],
            pendingPromptsTruncated: true);
        await board.AttachExistingAsync(delayedSummary);

        session.PendingPrompts.Select(prompt => prompt.PromptId)
            .Should().Equal("op-delayed:active");
        session.PendingPromptsTruncated.Should().BeFalse(
            "a delayed truncated summary behind the complete baseline must be ignored");
        board.PromptQueue.Items.Select(item => item.Prompt.PromptId)
            .Should().Equal("op-delayed:active");
        var staleState = OperationEventReducer.ApplySummary(
            session.State,
            delayedSummary,
            historyTruncated: false);
        staleState.PendingPrompts.Select(prompt => prompt.PromptId)
            .Should().Equal("op-delayed:active");
        staleState.PendingPromptsTruncated.Should().BeFalse();
        OperationEventReducer.ApplyPendingPrompts(session.State, delayedSummary)
            .Should().BeSameAs(session.State);

        watchGate.TrySetResult();
        await AsyncWait.UntilAsync(() => session.State.LastSequence == 5);
        session.Logs.Select(entry => entry.Message)
            .Should().Equal("log-2", "log-4");
        session.PendingPrompts.Select(prompt => prompt.PromptId)
            .Should().Equal("op-delayed:active");
        session.State.PendingPromptsCompleteThrough.Should().Be(5);
        board.PromptQueue.Items.Select(item => item.Prompt.PromptId)
            .Should().Equal("op-delayed:active");
        board.PromptQueue.Items.Should().NotContain(item =>
            item.Prompt.PromptId == "op-delayed:old-1"
            || item.Prompt.PromptId == "op-delayed:old-3");
    }

    [Fact]
    public async Task Stale_summary_refresh_returns_unchanged_state_and_reopens_watch_from_zero()
    {
        var feed = new OperationFeed();
        var staleSummary = new OperationSummary(
            "op-refresh",
            "Stale",
            "stale.kind",
            OperationStatus.Running,
            0.75,
            "stale-stage",
            At,
            null,
            3,
            ResultContract: new OperationResultContract("stale-contract"),
            ErrorCode: "stale.error",
            Error: new ApiError("stale.error", "stale error"),
            Diagnostics: [new ApiDiagnostic("stale.diag", ApiSeverity.Warning, "stale diagnostic")])
        {
            PendingPrompts = [Confirm("op-refresh:old", "Old?")],
            PendingPromptsTruncated = true,
        };
        var freshSummary = new OperationSummary(
            "op-refresh",
            "Fresh",
            "fresh.kind",
            OperationStatus.Running,
            0.25,
            "fresh-stage",
            At,
            null,
            5,
            ResultContract: new OperationResultContract("ok"),
            IdempotencyKey: "act-refresh")
        {
            PendingPrompts = [Confirm("op-refresh:active", "Active?")],
        };
        var staleAttempt = OperationEventReducer.ApplySummary(
            OperationEventReducer.ApplyPendingPrompts(
                OperationEventReducer.Initial("op-refresh"),
                freshSummary),
            staleSummary,
            historyTruncated: true,
            diagnostic: new ApiDiagnostic(
                DesktopErrorCodes.OperationHistoryTruncated,
                ApiSeverity.Warning,
                "stale history marker"));
        staleAttempt.LastSequence.Should().Be(0);
        staleAttempt.Status.Should().BeNull();
        staleAttempt.Fraction.Should().Be(0);
        staleAttempt.Stage.Should().BeNull();
        staleAttempt.Error.Should().BeNull();
        staleAttempt.ResultContract.Should().BeNull();
        staleAttempt.HistoryTruncated.Should().BeFalse();
        staleAttempt.PendingPromptsTruncated.Should().BeFalse();
        staleAttempt.Diagnostics.Should().BeEmpty();
        staleAttempt.PendingPrompts.Select(prompt => prompt.PromptId)
            .Should().Equal("op-refresh:active");
        staleAttempt.PendingPromptsCompleteThrough.Should().Be(5);

        var watchCalls = 0;
        var afters = new List<long>();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) =>
            {
                var call = Interlocked.Increment(ref watchCalls);
                lock (afters)
                    afters.Add(after);
                return call == 1
                    ? WaitThenEmptyAsync(Task.CompletedTask, ct)
                    : feed.Watch(id, after, ct);
            },
            GetOperation = (_, _) => Task.FromResult<OperationSummary?>(staleSummary),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var session = await board.AttachExistingAsync(freshSummary);

        await AsyncWait.UntilAsync(() =>
        {
            lock (afters)
                return afters.Count >= 2;
        });
        lock (afters)
            afters.Should().Equal(0L, 0L);
        watchCalls.Should().Be(2);
        session.State.LastSequence.Should().Be(0);
        session.State.Status.Should().BeNull();
        session.State.Fraction.Should().Be(0);
        session.State.Stage.Should().BeNull();
        session.State.Error.Should().BeNull();
        session.State.ResultContract.Should().BeNull();
        session.State.HistoryTruncated.Should().BeFalse();
        session.State.Diagnostics.Should().BeEmpty();
        session.State.PendingPromptsCompleteThrough.Should().Be(5);
        session.PendingPrompts.Select(prompt => prompt.PromptId)
            .Should().Equal("op-refresh:active");
        session.PendingPromptsTruncated.Should().BeFalse();
        board.PromptQueue.Items.Select(item => item.Prompt.PromptId)
            .Should().Equal("op-refresh:active");
    }

    [Fact]
    public void Reducer_merges_truncated_summary_prompts_and_complete_summary_replaces_and_clears_marker()
    {
        var state = OperationEventReducer.Initial("op-r");
        (state, _) = OperationEventReducer.Reduce(
            state,
            new OperationPromptEvent("op-r", 1, At, Confirm("op-r:p1")));
        var truncated = Summary(
            "op-r",
            lastSequence: 2,
            pendingPrompts: [Secret("op-r:p2")],
            pendingPromptsTruncated: true);

        var merged = OperationEventReducer.ApplySummary(state, truncated, historyTruncated: false);

        merged.PendingPrompts.Select(prompt => prompt.PromptId)
            .Should().Equal("op-r:p1", "op-r:p2");
        merged.PendingPrompts.Single(prompt => prompt.PromptId == "op-r:p2")
            .DefaultText.Should().BeNull();
        merged.PendingPromptsTruncated.Should().BeTrue();
        merged.Diagnostics.Should().Contain(item =>
            item.Code == DesktopErrorCodes.OperationPendingPromptsTruncated);

        var complete = Summary(
            "op-r",
            lastSequence: 2,
            pendingPrompts: [Confirm("op-r:p3")]);
        var replaced = OperationEventReducer.ApplySummary(merged, complete, historyTruncated: false);

        replaced.PendingPrompts.Select(prompt => prompt.PromptId)
            .Should().Equal("op-r:p3");
        replaced.PendingPromptsTruncated.Should().BeFalse();
        replaced.Diagnostics.Should().NotContain(item =>
            item.Code == DesktopErrorCodes.OperationPendingPromptsTruncated);
    }

    private static async Task<OperationSummary> WaitForSummaryAsync(
        IApplicationApi api,
        string operationId,
        Func<OperationSummary, bool> predicate)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var summary = await api.GetOperationAsync(operationId).ConfigureAwait(false);
            if (summary is not null && predicate(summary))
                return summary;
            await Task.Delay(10).ConfigureAwait(false);
        }
        throw new TimeoutException("The operation summary did not reach the expected pending prompt state.");
    }

    private static async IAsyncEnumerable<OperationEvent> WaitThenEmptyAsync(
        Task release,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await release.WaitAsync(ct).ConfigureAwait(false);
        yield break;
    }

    private static async IAsyncEnumerable<OperationEvent> WaitThenWatchAsync(
        OperationFeed feed,
        string operationId,
        long afterSequence,
        Task gate,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        await foreach (var evt in feed.Watch(operationId, afterSequence, ct).ConfigureAwait(false))
            yield return evt;
    }
}
