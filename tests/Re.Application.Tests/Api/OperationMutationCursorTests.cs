using FluentAssertions;
using Re.Application.Api;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Tests.Api;

public sealed class OperationMutationCursorTests
{
    [Fact]
    public async Task Operation_page_cursors_invalidate_on_progress_log_prompt_and_answer_mutations()
    {
        var runtime = ApiFixtures.Runtime([new ApiFakeGame(ApiFixtures.Status())]);
        var contextReady =
            new TaskCompletionSource<OperationContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<OperationHandle<int>> StartStalledAsync(string key) =>
            await runtime.Operations.StartAsync(
                key,
                key,
                key,
                "test",
                async (context, ct) =>
                {
                    contextReady.TrySetResult(context);
                    await gate.Task.WaitAsync(ct).ConfigureAwait(false);
                    return OperationRunResult<int>.Success(1);
                },
                gameId: "eco:test");
        var first = await StartStalledAsync("op-cursor-1");
        var context = await contextReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = await StartStalledAsync("op-cursor-2");

        async Task<string> NextCursorAsync()
        {
            var page = await runtime.Api.QueryOperationsAsync(
                new OperationsQuery(Page: new PageRequest(1)));
            page.Items.Should().ContainSingle();
            page.NextCursor.Should().NotBeNull();
            return page.NextCursor!;
        }

        async Task AssertStaleAsync(string cursor)
        {
            var query = () => runtime.Api.QueryOperationsAsync(
                new OperationsQuery(Page: new PageRequest(1, cursor)));
            (await query.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(ApiErrorCodes.StaleCursor);
        }

        var cursor = await NextCursorAsync();
        context.ReportProgress(new OperationProgress(
            context.OperationId,
            OperationStatus.Running,
            "stage",
            "Stage",
            0.5,
            1,
            2,
            0,
            0));
        await AssertStaleAsync(cursor);
        (await runtime.Api.GetOperationAsync(context.OperationId))!.Fraction.Should().Be(0.5);

        cursor = await NextCursorAsync();
        context.Log("info", "mutation line");
        await AssertStaleAsync(cursor);
        (await runtime.Api.GetOperationAsync(context.OperationId))!.LastSequence
            .Should().BeGreaterThan(0);

        cursor = await NextCursorAsync();
        var promptTask = context.PromptAsync(new OperationPrompt(
            string.Empty, PromptKind.Confirm, "Proceed?", RequiresAnswer: true));
        var prompt = await WaitForPromptAsync(runtime.Api, context.OperationId);
        await AssertStaleAsync(cursor);

        cursor = await NextCursorAsync();
        await runtime.Api.AnswerPromptAsync(
            context.OperationId,
            new PromptAnswer(prompt.Prompt.PromptId, Confirmed: true));
        await AssertStaleAsync(cursor);
        (await promptTask.WaitAsync(TimeSpan.FromSeconds(5))).Confirmed.Should().BeTrue();

        gate.SetResult();
        await Task.WhenAll(first.WaitAsync(), second.WaitAsync())
            .WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static async Task<OperationPromptEvent> WaitForPromptAsync(
        IApplicationApi api, string operationId)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var watcher = api.WatchOperationAsync(operationId, 0, cts.Token)
            .GetAsyncEnumerator(cts.Token);
        while (await watcher.MoveNextAsync())
        {
            if (watcher.Current is OperationPromptEvent prompt)
                return prompt;
        }
        throw new InvalidOperationException("No prompt event was emitted.");
    }
}
