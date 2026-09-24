using FluentAssertions;
using Re.Application;
using Re.Application.Operations;

namespace Re.Application.Tests;

public sealed class OperationSessionHostTests
{
    [Fact]
    public async Task Attach_after_completion_replays_the_whole_history_and_ends()
    {
        var host = new OperationSessionHost();
        var ticket = host.Submit("op", "Install", async (progress, ct) =>
        {
            progress.Report(Running("op", 0.25, "prepare"));
            progress.Report(Running("op", 0.75, "reconcile"));
            await Task.Yield();
            return new OperationTerminal(OperationStatus.Succeeded);
        });
        await ticket.Completion;

        var seen = await Collect(host.Attach("op", CancellationToken.None));

        seen.Select(snapshot => snapshot.Stage).Should().Equal("prepare", "reconcile", "reconcile");
        seen[^1].Status.Should().Be(OperationStatus.Succeeded);
        seen[^1].Fraction.Should().Be(1);
    }

    [Fact]
    public async Task Attach_midflight_replays_history_then_tails_the_live_remainder()
    {
        var release = new TaskCompletionSource();
        var reachedFirst = new TaskCompletionSource();
        var host = new OperationSessionHost();
        host.Submit("op", "Install", async (progress, ct) =>
        {
            progress.Report(Running("op", 0.25, "prepare"));
            reachedFirst.SetResult();
            await release.Task;
            progress.Report(Running("op", 0.75, "reconcile"));
            return new OperationTerminal(OperationStatus.Succeeded);
        });

        await reachedFirst.Task;
        var seen = new List<OperationProgress>();
        var gotFirst = new TaskCompletionSource();
        var consumer = Task.Run(async () =>
        {
            await foreach (var snapshot in host.Attach("op", CancellationToken.None))
            {
                seen.Add(snapshot);
                if (seen.Count == 1)
                    gotFirst.SetResult();
            }
        });

        await gotFirst.Task;   // the live channel is subscribed before the remainder is reported
        release.SetResult();
        await consumer;

        seen.Select(snapshot => snapshot.Stage).Should().Equal("prepare", "reconcile", "reconcile");
        seen[^1].Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task Cancel_drives_the_operation_to_a_canceled_terminal()
    {
        var host = new OperationSessionHost();
        var ticket = host.Submit("op", "Install", async (progress, ct) =>
        {
            progress.Report(Running("op", 0.1, "prepare"));
            await Task.Delay(Timeout.Infinite, ct);
            return new OperationTerminal(OperationStatus.Succeeded);
        });

        host.Cancel("op").Should().BeTrue();
        var terminal = await ticket.Completion;

        terminal.Status.Should().Be(OperationStatus.Canceled);
        var seen = await Collect(host.Attach("op", CancellationToken.None));
        seen[^1].Status.Should().Be(OperationStatus.Canceled);
    }

    [Fact]
    public async Task Duplicate_submit_returns_the_running_operation_without_restarting_it()
    {
        var starts = 0;
        var release = new TaskCompletionSource();
        var host = new OperationSessionHost();
        var first = host.Submit("op", "Install", async (progress, ct) =>
        {
            Interlocked.Increment(ref starts);
            await release.Task;
            return new OperationTerminal(OperationStatus.Succeeded);
        });
        var second = host.Submit("op", "Install", (progress, ct) =>
            Task.FromResult(new OperationTerminal(OperationStatus.Failed)));

        first.AlreadyRunning.Should().BeFalse();
        second.AlreadyRunning.Should().BeTrue();
        release.SetResult();
        (await first.Completion).Status.Should().Be(OperationStatus.Succeeded);
        starts.Should().Be(1);
    }

    [Fact]
    public async Task List_reports_every_hosted_operation()
    {
        var host = new OperationSessionHost();
        var ticket = host.Submit("op", "Install one", (progress, ct) =>
            Task.FromResult(new OperationTerminal(OperationStatus.Succeeded)));
        await ticket.Completion;

        var listed = host.List();

        listed.Should().ContainSingle();
        listed[0].OperationId.Should().Be("op");
        listed[0].Title.Should().Be("Install one");
        listed[0].Status.Should().Be(OperationStatus.Succeeded);
        listed[0].CompletedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task History_is_bounded_so_a_long_operation_cannot_grow_without_limit()
    {
        var host = new OperationSessionHost(historyLimit: 4);
        var ticket = host.Submit("op", "Install", async (progress, ct) =>
        {
            for (var index = 0; index < 20; index++)
                progress.Report(Running("op", index / 20.0, $"step-{index}"));
            await Task.Yield();
            return new OperationTerminal(OperationStatus.Succeeded);
        });
        await ticket.Completion;

        var seen = await Collect(host.Attach("op", CancellationToken.None));

        seen.Count.Should().BeLessThanOrEqualTo(4);
        seen[^1].Status.Should().Be(OperationStatus.Succeeded);
    }

    private static OperationProgress Running(string id, double fraction, string stage) =>
        new(id, OperationStatus.Running, stage, stage, fraction, 0, 0, 0, 0);

    private static async Task<List<OperationProgress>> Collect(
        IAsyncEnumerable<OperationProgress> stream)
    {
        var seen = new List<OperationProgress>();
        await foreach (var snapshot in stream)
            seen.Add(snapshot);
        return seen;
    }
}
