using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Application;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Client;
using Re.LauncherHost;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Server;

public sealed class PromptAndCancelTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task Prompt_answers_validate_and_secret_text_never_enters_events_or_storage()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();
        const string Secret = "s3cr3t-prompt-answer-value";

        var observed = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var generation = fixture.Server!.Launcher.Generations.Current;
        var handle = await generation.StartOperationAsync<string>(
            "prompt-op-key",
            "prompt-op-fp",
            "Prompt operation",
            "test.prompt",
            async (context, ct) =>
            {
                var confirm = await context.PromptAsync(
                    new OperationPrompt("confirm", PromptKind.Confirm, "Proceed?"), ct);
                var secret = await context.PromptAsync(
                    new OperationPrompt("secret", PromptKind.Secret, "Enter secret"), ct);
                observed.TrySetResult($"{confirm.Confirmed}|{secret.Text}");
                context.Log("info", "answered");
                return HostedOperationOutcome<string>.Success("ok");
            });
        var operationId = handle.OperationId;

        using var watchCts = new CancellationTokenSource(Timeout);
        var events = new List<OperationEvent>();
        await using var enumerator = client.WatchOperationAsync(operationId, 0, watchCts.Token)
            .GetAsyncEnumerator(watchCts.Token);

        async Task<OperationPromptEvent> WaitForPromptAsync()
        {
            while (await enumerator.MoveNextAsync().ConfigureAwait(false))
            {
                var evt = enumerator.Current;
                events.Add(evt);
                if (evt is OperationPromptEvent prompt)
                    return prompt;
            }
            throw new InvalidOperationException("The prompt event was not delivered.");
        }

        async Task DrainAsync()
        {
            while (await enumerator.MoveNextAsync().ConfigureAwait(false))
                events.Add(enumerator.Current);
        }

        var confirmPrompt = await WaitForPromptAsync();
        confirmPrompt.Prompt.Kind.Should().Be(PromptKind.Confirm);
        confirmPrompt.Prompt.RequiresAnswer.Should().BeTrue();
        var promptId = confirmPrompt.Prompt.PromptId;
        promptId.Should().StartWith(operationId + ":");

        var missing = await ClientTestData.CaptureApiExceptionAsync(
            () => client.AnswerPromptAsync(operationId, new PromptAnswer("not-a-prompt", Confirmed: true))
                .WaitAsync(Timeout));
        missing.Error.Code.Should().Be(ApiErrorCodes.PromptNotFound);

        var invalid = await ClientTestData.CaptureApiExceptionAsync(
            () => client.AnswerPromptAsync(operationId, new PromptAnswer(promptId))
                .WaitAsync(Timeout));
        invalid.Error.Code.Should().Be(ApiErrorCodes.PromptInvalidAnswer);

        var accepted = await client.AnswerPromptAsync(
            operationId, new PromptAnswer(promptId, Confirmed: true)).WaitAsync(Timeout);
        accepted.Accepted.Should().BeTrue();

        var stale = await ClientTestData.CaptureApiExceptionAsync(
            () => client.AnswerPromptAsync(
                operationId, new PromptAnswer(promptId, Confirmed: true)).WaitAsync(Timeout));
        stale.Error.Code.Should().Be(ApiErrorCodes.PromptStale);

        var secretPrompt = await WaitForPromptAsync();
        secretPrompt.Prompt.Kind.Should().Be(PromptKind.Secret);
        secretPrompt.Prompt.DefaultText.Should().BeNull();
        var secretPromptId = secretPrompt.Prompt.PromptId;
        var secretAnswer = await client.AnswerPromptAsync(
            operationId, new PromptAnswer(secretPromptId, Text: Secret)).WaitAsync(Timeout);
        secretAnswer.Accepted.Should().BeTrue();

        await DrainAsync();
        var outcome = await handle.WaitAsync().WaitAsync(Timeout);
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value.Should().Be("ok");
        (await observed.Task.WaitAsync(Timeout)).Should().Be($"True|{Secret}");

        var finishedAnswer = await ClientTestData.CaptureApiExceptionAsync(
            () => client.AnswerPromptAsync(
                operationId, new PromptAnswer(secretPromptId, Text: Secret)).WaitAsync(Timeout));
        finishedAnswer.Error.Code.Should().Be(ApiErrorCodes.OperationFinished);

        events.Should().Contain(evt => evt is OperationFinishedEvent);
        foreach (var evt in events)
        {
            var serialized = Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(
                new OperationStreamEvent(evt),
                DaemonProtocolJsonContext.Default.DaemonStreamEvent));
            serialized.Should().NotContain(Secret);
        }
        var stored = await fixture.Server!.Launcher.OperationStore
            .LoadEventsAsync(operationId, 0, CancellationToken.None);
        foreach (var evt in stored)
        {
            var serialized = Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(
                new OperationStreamEvent(evt),
                DaemonProtocolJsonContext.Default.DaemonStreamEvent));
            serialized.Should().NotContain(Secret);
        }
        var storedRecord = await fixture.Server.Launcher.OperationStore
            .LoadAsync(operationId, CancellationToken.None);
        storedRecord.Should().NotBeNull();
        storedRecord!.ResultPayload.Should().NotContain(Secret);
        storedRecord.Error.Should().BeNull();
    }

    [Fact]
    public async Task Cancel_is_cooperative_reports_finished_on_repeat_and_missing_as_not_found()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generation = fixture.Server!.Launcher.Generations.Current;
        var handle = await generation.StartOperationAsync<GameTarget>(
            "cancel-op-key",
            "cancel-op-fp",
            "Cancelable operation",
            "test.cancel",
            async (context, ct) =>
            {
                entered.TrySetResult();
                context.Log("info", "waiting for cancellation");
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ct);
                return HostedOperationOutcome<GameTarget>.Success(ServerFixtureGame.Target());
            });
        await entered.Task.WaitAsync(Timeout);
        await WaitUntilAsync(() =>
        {
            var required = client.GetOperationAsync(handle.OperationId).WaitAsync(Timeout)
                .GetAwaiter().GetResult();
            return required is
            {
                Status: OperationStatus.Pending or OperationStatus.Running,
            };
        }, Timeout);

        var cancel = await client.CancelOperationAsync(handle.OperationId).WaitAsync(Timeout);
        cancel.Accepted.Should().BeTrue();
        var outcome = await handle.WaitAsync().WaitAsync(Timeout);
        outcome.Status.Should().Be(OperationStatus.Canceled);

        var repeat = await client.CancelOperationAsync(handle.OperationId).WaitAsync(Timeout);
        repeat.Accepted.Should().BeFalse();
        repeat.Code.Should().Be(ApiErrorCodes.OperationFinished);

        var missing = await ClientTestData.CaptureApiExceptionAsync(
            () => client.CancelOperationAsync("op_missing").WaitAsync(Timeout));
        missing.Error.Code.Should().Be(ApiErrorCodes.OperationNotFound);

        // Cancellation of a prompt wait surfaces through the same terminal path and clears the
        // pending prompt so a late answer reports operation.finished.
        var promptEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var promptHandle = await generation.StartOperationAsync<GameTarget>(
            "cancel-prompt-key",
            "cancel-prompt-fp",
            "Cancelable prompt",
            "test.cancel-prompt",
            async (context, ct) =>
            {
                promptEntered.TrySetResult();
                _ = await context.PromptAsync(
                    new OperationPrompt("confirm", PromptKind.Confirm, "Proceed?"), ct);
                return HostedOperationOutcome<GameTarget>.Success(ServerFixtureGame.Target());
            });
        await promptEntered.Task.WaitAsync(Timeout);
        await WaitForPromptAsync(client, promptHandle.OperationId);
        var promptCancel = await client.CancelOperationAsync(promptHandle.OperationId)
            .WaitAsync(Timeout);
        promptCancel.Accepted.Should().BeTrue();
        var promptOutcome = await promptHandle.WaitAsync().WaitAsync(Timeout);
        promptOutcome.Status.Should().Be(OperationStatus.Canceled);
    }

    [Fact]
    public async Task Disconnect_neither_cancels_an_operation_nor_clears_its_prompt()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generation = fixture.Server!.Launcher.Generations.Current;
        var handle = await generation.StartOperationAsync<GameTarget>(
            "disconnect-op-key",
            "disconnect-op-fp",
            "Disconnect operation",
            "test.disconnect",
            async (context, ct) =>
            {
                entered.TrySetResult();
                _ = await context.PromptAsync(
                    new OperationPrompt("confirm", PromptKind.Confirm, "Still here?"), ct);
                context.Log("info", "resumed");
                return HostedOperationOutcome<GameTarget>.Success(ServerFixtureGame.Target());
            });
        await entered.Task.WaitAsync(Timeout);

        var watcher = fixture.CreateClient();
        var prompt = await WaitForPromptAsync(watcher, handle.OperationId);
        var promptId = prompt.Prompt.PromptId;
        await watcher.DisposeAsync();

        (await fixture.Server!.Launcher.Core.Operations
                .GetOperationAsync(handle.OperationId, CancellationToken.None))!
            .Status.Should().BeOneOf(OperationStatus.Pending, OperationStatus.Running);

        await using var other = fixture.CreateClient();
        var answered = await other.AnswerPromptAsync(
            handle.OperationId, new PromptAnswer(promptId, Confirmed: true)).WaitAsync(Timeout);
        answered.Accepted.Should().BeTrue();
        var outcome = await handle.WaitAsync().WaitAsync(Timeout);
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        (await other.GetStatusAsync().WaitAsync(Timeout)).Snapshot!.ActiveOperations
            .Should().Be(0);
    }

    [Fact]
    public async Task Client_timeout_and_call_cancellation_abandon_only_the_wait()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Game.InspectRelease = release;
        await using var client = fixture.CreateClient(options => options with
        {
            CallTimeout = TimeSpan.FromMilliseconds(200),
        });

        var timeoutError = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetGameAsync(ServerFixtureGame.GameIdValue).WaitAsync(Timeout));
        timeoutError.Error.Code.Should().Be(DaemonErrorCodes.Cancelled);
        timeoutError.Error.Details!["timeoutMs"].Should().Be("200");

        release.TrySetResult();
        var settings = await client.GetSettingsAsync().WaitAsync(Timeout);
        settings.Settings.Should().NotBeEmpty();

        // A caller token canceled while waiting on a live outcome stops only that wait; the
        // operation continues and its canonical outcome is readable afterwards.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = await fixture.Server!.Launcher.Generations.Current.StartOperationAsync<GameTarget>(
            "timeout-outcome-key",
            "timeout-outcome-fp",
            "Outcome wait timeout",
            "test.outcome-wait",
            async (_, ct) =>
            {
                await gate.Task.WaitAsync(ct).ConfigureAwait(false);
                return HostedOperationOutcome<GameTarget>.Success(ServerFixtureGame.Target());
            });
        using var waitCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        Func<Task> wait = () => client
            .GetOperationOutcomeAsync<GameTarget>(operation.OperationId, waitCts.Token)
            .WaitAsync(Timeout);
        await wait.Should().ThrowAsync<OperationCanceledException>();

        (await client.GetOperationAsync(operation.OperationId).WaitAsync(Timeout))!
            .Status.Should().BeOneOf(OperationStatus.Pending, OperationStatus.Running);
        gate.TrySetResult();
        var outcome = await client.GetOperationOutcomeAsync<GameTarget>(operation.OperationId)
            .WaitAsync(Timeout);
        outcome.Should().NotBeNull();
        outcome!.Status.Should().Be(OperationStatus.Succeeded);
    }

    private static async Task<OperationPromptEvent> WaitForPromptAsync(
        DaemonClient client, string operationId)
    {
        using var cts = new CancellationTokenSource(Timeout);
        await foreach (var evt in client.WatchOperationAsync(operationId, 0, cts.Token))
        {
            if (evt is OperationPromptEvent prompt)
                return prompt;
        }
        throw new InvalidOperationException("The prompt event was not delivered.");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The condition was not reached in time.");
            await Task.Delay(10);
        }
    }
}
