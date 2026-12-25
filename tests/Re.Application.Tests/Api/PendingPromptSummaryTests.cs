using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Application.Api;
using Re.Application.Operations;
using Re.Product.Api;

namespace Re.Application.Tests.Api;

public sealed class PendingPromptSummaryTests
{
    [Fact]
    public async Task Summary_exposes_pending_prompt_after_history_trim_and_clears_after_answer()
    {
        var state = new StateHub("gen-1", "digest-1", "permissive", "4");
        var coordinator = new OperationCoordinator(state, historyLimit: 4);
        var promptRegistered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await coordinator.StartAsync(
            "prompt-summary-trim",
            "prompt-summary-trim",
            "Trimmed prompt",
            "test",
            async (context, ct) =>
            {
                var prompt = context.PromptAsync(
                    new OperationPrompt(
                        string.Empty, PromptKind.Confirm, "Proceed?", RequiresAnswer: true), ct);
                for (var index = 1; index <= 12; index++)
                    context.Log("info", $"line-{index}");
                promptRegistered.TrySetResult();
                var answer = await prompt.WaitAsync(ct);
                return OperationRunResult<string>.Success(answer.Confirmed?.ToString() ?? "none");
            });
        await promptRegistered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var summary = await coordinator.GetOperationAsync(handle.OperationId);
        summary.Should().NotBeNull();
        summary!.PendingPrompts.Should().ContainSingle();
        summary.PendingPromptsTruncated.Should().BeFalse();
        var promptId = summary.PendingPrompts![0].PromptId;
        promptId.Should().StartWith(handle.OperationId + ":");

        var page = await coordinator.QueryOperationsAsync(new OperationsQuery());
        page.Items.Should().ContainSingle(item =>
            item.OperationId == handle.OperationId
            && item.PendingPrompts != null
            && item.PendingPrompts.Count == 1
            && item.PendingPrompts[0].PromptId == promptId);

        // The prompt event is no longer retained, so replay from zero must report resync; the
        // summary still carries the live pending descriptor from coordinator state.
        await using (var watcher = coordinator
                         .WatchOperationAsync(handle.OperationId, 0)
                         .GetAsyncEnumerator())
        {
            var replay = async () => await watcher.MoveNextAsync().AsTask();
            var error = (await replay.Should().ThrowAsync<ApiException>()).Which.Error;
            error.Code.Should().Be(ApiErrorCodes.OperationResyncRequired);
        }

        var accepted = await coordinator.AnswerPromptAsync(
            handle.OperationId, new PromptAnswer(promptId, Confirmed: true));
        accepted.Accepted.Should().BeTrue();
        var afterAnswer = await coordinator.GetOperationAsync(handle.OperationId);
        afterAnswer!.PendingPrompts.Should().NotBeNull().And.BeEmpty();

        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value.Should().Be("True");
    }

    [Fact]
    public async Task Reconnecting_does_not_offer_consent_to_a_partial_package_scope()
    {
        var coordinator = new OperationCoordinator(new StateHub("gen-1", "digest-1", "permissive", "4"));
        var handle = await coordinator.StartAsync("module.install", "install", "Install", "test",
            async (context, ct) =>
            {
                var scope = "Files\n" + new string('a', OperationCoordinator.MaxPendingPromptLineUtf8Bytes) + "\nwrite";
                var answer = await context.PromptAsync(new OperationPrompt(
                    string.Empty, PromptKind.Confirm, "Allow access?", Lines: [scope]) { IsModuleAccess = true }, ct);
                return OperationRunResult<bool>.Success(answer.Confirmed == true);
            });
        var summary = await WaitForSummaryAsync(coordinator, handle.OperationId, item => item.PendingPromptsTruncated);
        summary.PendingPrompts.Should().BeEmpty();
        await coordinator.CancelOperationAsync(handle.OperationId);
        (await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).Status.Should().Be(OperationStatus.Canceled);
    }

    [Fact]
    public async Task Summary_pending_prompts_are_redacted_and_bounded()
    {
        var state = new StateHub("gen-1", "digest-1", "permissive", "4");
        var coordinator = new OperationCoordinator(state);
        var handle = await coordinator.StartAsync(
            "prompt-summary-bounds",
            "prompt-summary-bounds",
            "Bounded prompt",
            "test",
            async (context, ct) =>
            {
                var secret = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty,
                        PromptKind.Secret,
                        "Enter secret",
                        DefaultText: "secret-default-leak"), ct);
                var options = Enumerable.Range(0, 60)
                    .Select(index => new PromptOption(
                        new string('v', 300) + index, new string('l', 700) + index))
                    .ToArray();
                var lines = Enumerable.Range(0, 40)
                    .Select(index => new string('z', 2000) + index)
                    .ToArray();
                var selected = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty,
                        PromptKind.Select,
                        $"Use {secret.Text} " + new string('x', 2000),
                        Options: options,
                        DefaultIndex: 40,
                        Lines: lines), ct);
                return OperationRunResult<string>.Success(
                    $"{secret.Text}|{selected.SelectedIndex}");
            });
        const string SecretAnswer = "super-secret-prompt-value";

        var first = await WaitForSummaryAsync(
            coordinator, handle.OperationId, item => item.PendingPrompts is { Count: > 0 });
        first.PendingPrompts!.Should().ContainSingle();
        var secretPrompt = first.PendingPrompts![0];
        secretPrompt.Kind.Should().Be(PromptKind.Secret);
        secretPrompt.DefaultText.Should().BeNull();
        var firstJson = JsonSerializer.Serialize(
            first, ApplicationApiJsonContext.Default.OperationSummary);
        firstJson.Should().NotContain("secret-default-leak");

        await coordinator.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(secretPrompt.PromptId, Text: SecretAnswer));

        var second = await WaitForSummaryAsync(
            coordinator,
            handle.OperationId,
            item => item.PendingPrompts is { Count: > 0 }
                && item.PendingPrompts[0].PromptId != secretPrompt.PromptId);
        var bounded = second.PendingPrompts!.Should().ContainSingle().Subject;
        second.PendingPromptsTruncated.Should().BeTrue();
        bounded.Label.Should().NotContain(SecretAnswer);
        bounded.Label.Length.Should().BeLessThanOrEqualTo(
            OperationCoordinator.MaxPendingPromptLabelUtf8Bytes);
        if (bounded.Options is not null)
        {
            bounded.Options.Should().OnlyContain(option =>
                option.Value.Length <= OperationCoordinator.MaxPendingPromptOptionValueUtf8Bytes
                && option.Label.Length <= OperationCoordinator.MaxPendingPromptOptionLabelUtf8Bytes);
        }
        if (bounded.Lines is not null)
        {
            bounded.Lines.Should().OnlyContain(line =>
                line.Length <= OperationCoordinator.MaxPendingPromptLineUtf8Bytes);
        }
        bounded.DefaultIndex.Should().BeNull();
        var secondJson = JsonSerializer.SerializeToUtf8Bytes(
            second, ApplicationApiJsonContext.Default.OperationSummary);
        Encoding.UTF8.GetString(secondJson).Should().NotContain(SecretAnswer);
        secondJson.Length.Should().BeLessThanOrEqualTo(
            OperationCoordinator.MaxPendingPromptSummaryJsonBytes + 4096);

        await coordinator.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(bounded.PromptId, SelectedIndex: 1));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Value.Should().Be("***|1");
        (await coordinator.GetOperationAsync(handle.OperationId))!.PendingPrompts
            .Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public async Task Summary_pending_prompt_list_is_bounded_and_cancellation_clears_it()
    {
        var state = new StateHub("gen-1", "digest-1", "permissive", "4");
        var coordinator = new OperationCoordinator(state);
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await coordinator.StartAsync(
            "prompt-summary-many",
            "prompt-summary-many",
            "Many prompts",
            "test",
            async (context, ct) =>
            {
                entered.TrySetResult();
                await Task.WhenAll(Enumerable.Range(0, 24).Select(index =>
                    context.PromptAsync(
                        new OperationPrompt(
                            string.Empty,
                            PromptKind.Text,
                            $"Prompt {index:D2}",
                            RequiresAnswer: true), ct)));
                return OperationRunResult<int>.Success(1);
            });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var summary = await WaitForSummaryAsync(
            coordinator,
            handle.OperationId,
            item => item.PendingPrompts is { Count: OperationCoordinator.MaxPendingPromptsInSummary });
        summary.PendingPrompts.Should().HaveCount(
            OperationCoordinator.MaxPendingPromptsInSummary);
        summary.PendingPromptsTruncated.Should().BeTrue();
        summary.PendingPrompts!.Select(prompt => prompt.Label).Should().Equal(
            Enumerable.Range(0, OperationCoordinator.MaxPendingPromptsInSummary)
                .Select(index => $"Prompt {index:D2}"));

        var canceled = await coordinator.CancelOperationAsync(handle.OperationId);
        canceled.Accepted.Should().BeTrue();
        var immediate = await coordinator.GetOperationAsync(handle.OperationId);
        immediate!.PendingPrompts.Should().NotBeNull().And.BeEmpty();
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Canceled);
        var terminal = await coordinator.GetOperationAsync(handle.OperationId);
        terminal!.PendingPrompts.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public async Task Restart_recovery_clears_pending_prompts_and_rejects_answers()
    {
        var store = new InMemoryOperationStore();
        var firstState = new StateHub(
            "gen-1", "digest-1", "permissive", "4", daemonEpoch: "epoch-a");
        var first = new OperationCoordinator(firstState, store);
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await first.StartAsync(
            "prompt-summary-restart",
            "prompt-summary-restart",
            "Restart prompt",
            "test",
            async (context, ct) =>
            {
                entered.TrySetResult();
                var answer = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty, PromptKind.Confirm, "Proceed?", RequiresAnswer: true), ct);
                return OperationRunResult<int>.Success(answer.Confirmed == true ? 1 : 0);
            });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var live = await WaitForSummaryAsync(
            first, handle.OperationId, item => item.PendingPrompts is { Count: 1 });
        var promptId = live.PendingPrompts![0].PromptId;

        var secondState = new StateHub(
            "gen-1", "digest-1", "permissive", "4", daemonEpoch: "epoch-b");
        var recovered = new OperationCoordinator(secondState, store);
        await recovered.RecoverAsync();
        var summary = await recovered.GetOperationAsync(handle.OperationId);
        summary.Should().NotBeNull();
        summary!.Status.Should().Be(OperationStatus.RecoveryRequired);
        summary.PendingPrompts.Should().NotBeNull().And.BeEmpty();
        var lateAnswer = () => recovered.AnswerPromptAsync(
            handle.OperationId, new PromptAnswer(promptId, Confirmed: true));
        (await lateAnswer.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationFinished);
    }

    [Fact]
    public async Task Pending_prompt_summary_json_budget_handles_escaped_characters()
    {
        var state = new StateHub("gen-1", "digest-1", "permissive", "4");
        var coordinator = new OperationCoordinator(state);
        var reserved = new string('\u0001', 1024);
        var unicode = "\"é中😀\u0002";
        var handle = await coordinator.StartAsync(
            "prompt-summary-escaped",
            "prompt-summary-escaped",
            "Escaped prompt",
            "test",
            async (context, ct) =>
            {
                var options = Enumerable.Range(0, 40)
                    .Select(index => new PromptOption(
                        reserved + unicode + index, reserved + unicode))
                    .ToArray();
                var lines = Enumerable.Range(0, 24)
                    .Select(index => reserved + unicode + index)
                    .ToArray();
                var answer = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty,
                        PromptKind.Select,
                        reserved + unicode,
                        DefaultText: reserved + unicode,
                        Options: options,
                        DefaultIndex: 30,
                        Lines: lines,
                        RequiresAnswer: true),
                    ct);
                return OperationRunResult<int>.Success(answer.SelectedIndex ?? -1);
            });
        var summary = await WaitForSummaryAsync(
            coordinator,
            handle.OperationId,
            item => item.PendingPrompts is { Count: > 0 });
        summary.PendingPromptsTruncated.Should().BeTrue();
        summary.PendingPrompts.Should().ContainSingle();
        var prompt = summary.PendingPrompts![0];
        if (prompt.Options is not null)
        {
            prompt.Options.Should().OnlyContain(option =>
                option.Value.Length <= OperationCoordinator.MaxPendingPromptOptionValueUtf8Bytes
                && option.Label.Length <= OperationCoordinator.MaxPendingPromptOptionLabelUtf8Bytes);
        }
        if (prompt.Lines is not null)
        {
            prompt.Lines.Should().OnlyContain(line =>
                line.Length <= OperationCoordinator.MaxPendingPromptLineUtf8Bytes);
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            summary, ApplicationApiJsonContext.Default.OperationSummary);
        bytes.Length.Should().BeLessThanOrEqualTo(
            OperationCoordinator.MaxPendingPromptSummaryJsonBytes + 4096);
        Encoding.UTF8.GetString(bytes).Should().NotContain("\u0001");

        await coordinator.CancelOperationAsync(handle.OperationId);
        (await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).Status
            .Should().Be(OperationStatus.Canceled);
    }

    [Fact]
    public async Task Pending_prompt_page_budget_is_shared_across_summaries()
    {
        const int OperationCount = 64;
        var state = new StateHub("gen-1", "digest-1", "permissive", "4");
        var coordinator = new OperationCoordinator(state);
        var ready = new TaskCompletionSource[OperationCount];
        var handles = new List<OperationHandle<int>>(OperationCount);
        for (var index = 0; index < OperationCount; index++)
        {
            var current = index;
            ready[current] = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var handle = await coordinator.StartAsync(
                $"prompt-page-{current:D2}",
                $"prompt-page-{current:D2}",
                $"Prompt page {current:D2}",
                "test",
                async (context, ct) =>
                {
                    var prompt = context.PromptAsync(
                        new OperationPrompt(
                            string.Empty,
                            PromptKind.Text,
                            new string('\u0001', 1024),
                            DefaultText: "\"é中😀\u0002" + new string('\u0003', 1024),
                            RequiresAnswer: true),
                        ct);
                    ready[current].TrySetResult();
                    var answer = await prompt.WaitAsync(ct);
                    return OperationRunResult<int>.Success(answer.Text?.Length ?? 0);
                });
            handles.Add(handle);
        }
        await Task.WhenAll(ready.Select(item => item.Task))
            .WaitAsync(TimeSpan.FromSeconds(10));
        await WaitForSummaryAsync(
            coordinator,
            handles[0].OperationId,
            item => item.PendingPrompts is { Count: > 0 });

        var page = await coordinator.QueryOperationsAsync(
            new OperationsQuery(Page: new PageRequest(OperationCount)));
        page.Items.Should().HaveCount(OperationCount);
        page.Items.Should().OnlyContain(item =>
            item.PendingPrompts != null && item.PendingPrompts.Count == 1);
        page.Items.Should().Contain(item => item.PendingPromptsTruncated);
        var pageBytes = JsonSerializer.SerializeToUtf8Bytes(
            page, ApplicationApiJsonContext.Default.PageOperationSummary);
        pageBytes.Length.Should().BeLessThanOrEqualTo(
            OperationCoordinator.MaxOperationsPagePendingPromptJsonBytes + 64 * 1024);

        foreach (var handle in handles)
            (await coordinator.CancelOperationAsync(handle.OperationId)).Accepted
                .Should().BeTrue();
        await Task.WhenAll(handles.Select(handle =>
            handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))));
    }

    private static async Task<OperationSummary> WaitForSummaryAsync(
        OperationCoordinator coordinator,
        string operationId,
        Func<OperationSummary, bool> predicate)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (true)
        {
            var summary = await coordinator.GetOperationAsync(operationId);
            if (summary is not null && predicate(summary))
                return summary;
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The expected operation summary state was not observed.");
            await Task.Delay(10);
        }
    }
}
