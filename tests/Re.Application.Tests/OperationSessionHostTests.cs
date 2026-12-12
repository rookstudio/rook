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
    public async Task Detaching_an_attach_view_never_cancels_the_operation()
    {
        var release = new TaskCompletionSource();
        var host = new OperationSessionHost();
        var ticket = host.Submit("op", "Install", async (progress, ct) =>
        {
            progress.Report(Running("op", 0.1, "prepare"));
            await release.Task;
            return new OperationTerminal(OperationStatus.Succeeded);
        });
        using var detach = new CancellationTokenSource();
        await foreach (var _ in host.Attach("op", detach.Token))
            break;
        detach.Cancel();
        release.SetResult();

        (await ticket.Completion).Status.Should().Be(OperationStatus.Succeeded);
        host.Cancel("op").Should().BeTrue("the operation exists even though the view detached");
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
    public async Task A_finished_operation_id_can_be_submitted_again()
    {
        var starts = 0;
        var host = new OperationSessionHost();
        var first = host.Submit("op", "Install", (progress, ct) =>
        {
            Interlocked.Increment(ref starts);
            return Task.FromResult(new OperationTerminal(OperationStatus.Succeeded));
        });
        await first.Completion;

        var second = host.Submit("op", "Install", (progress, ct) =>
        {
            Interlocked.Increment(ref starts);
            return Task.FromResult(new OperationTerminal(OperationStatus.Succeeded));
        });
        await second.Completion;

        second.AlreadyRunning.Should().BeFalse();
        starts.Should().Be(2);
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

    [Fact]
    public async Task A_stalled_attach_reader_keeps_only_the_newest_bounded_snapshots()
    {
        const int limit = 8;
        var session = new OperationSession(
            "op", "Install", historyLimit: 16, subscriberLimit: limit);
        var attached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Start(async (progress, ct) =>
        {
            progress.Report(Running("op", 0.0, "history-1"));
            progress.Report(Running("op", 0.1, "history-2"));
            attached.SetResult();
            await release.Task;
            for (var index = 0; index < 100; index++)
                progress.Report(Running("op", 0.2, $"step-{index}"));
            return new OperationTerminal(OperationStatus.Succeeded);
        });
        await attached.Task;

        await using var watcher = session.AttachSequenced(CancellationToken.None)
            .GetAsyncEnumerator();
        (await watcher.MoveNextAsync()).Should().BeTrue();
        var seen = new List<OperationSession.SequencedProgress> { watcher.Current };
        seen[0].Sequence.Should().Be(1, "the first replay snapshot registers the live subscription");

        // The reader stalls here while 100 snapshots and the synthesized terminal pile up.
        release.SetResult();
        await session.Ticket(alreadyRunning: false).Completion;

        session.QueuedCount.Should().Be(limit,
            "a stalled attach reader must retain a bounded number of snapshots");

        while (await watcher.MoveNextAsync())
            seen.Add(watcher.Current);

        seen.Should().HaveCount(limit + 2);
        seen.Take(2).Select(entry => entry.Sequence).Should().Equal(1, 2);
        seen.Skip(2).Select(entry => entry.Sequence).Should()
            .Equal(Enumerable.Range(103 - limit + 1, limit).Select(sequence => (long)sequence));
        seen[^1].Sequence.Should().Be(103);
        seen[^1].Progress.Status.Should().Be(OperationStatus.Succeeded);
        seen.Zip(seen.Skip(1), (earlier, later) => later.Sequence - earlier.Sequence)
            .Should().Contain(gap => gap > 1,
                "dropped snapshots must leave a sequence gap the attach reader can detect");
    }

    [Fact]
    public async Task A_started_operation_is_recorded_in_flight_then_removed_when_it_ends()
    {
        var ledger = new RecordingLedger();
        var host = new OperationSessionHost(ledger: ledger);
        var ticket = host.Submit("op", "Install", (progress, ct) =>
            Task.FromResult(new OperationTerminal(OperationStatus.Succeeded)));
        await ticket.Completion;

        // The row is written before the work and deleted at its terminal, so a clean run leaves the
        // in-flight set empty — only a crash between the two would leave a row behind.
        await AssertEventuallyAsync(() => ledger.Ended.Contains("op"));
        ledger.Started.Should().Contain("op");
        (await ledger.LoadInflightAsync(CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task Seed_lists_and_attaches_a_recovered_operation_as_a_terminal_snapshot()
    {
        var host = new OperationSessionHost();
        host.Seed(new OperationSessionSnapshot(
            "op", "Install", OperationStatus.RecoveryRequired, 0, "interrupted",
            DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow));

        var listed = host.List();
        var seen = await Collect(host.Attach("op", CancellationToken.None));

        listed.Should().ContainSingle().Which.Status.Should().Be(OperationStatus.RecoveryRequired);
        seen.Should().ContainSingle();
        seen[0].Status.Should().Be(OperationStatus.RecoveryRequired);
        seen[0].Stage.Should().Be("interrupted");
    }

    [Fact]
    public void A_live_submit_wins_over_a_seed_for_the_same_id()
    {
        var host = new OperationSessionHost();
        var release = new TaskCompletionSource();
        host.Submit("op", "Install", async (progress, ct) =>
        {
            await release.Task;
            return new OperationTerminal(OperationStatus.Succeeded);
        });

        host.Seed(new OperationSessionSnapshot(
            "op", "Install", OperationStatus.RecoveryRequired, 0, "interrupted",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));

        host.List().Should().ContainSingle().Which.Status.Should().NotBe(OperationStatus.RecoveryRequired);
        release.SetResult();
    }

    private static OperationProgress Running(string id, double fraction, string stage) =>
        new(id, OperationStatus.Running, stage, stage, fraction, 0, 0, 0, 0);

    private static async Task AssertEventuallyAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100 && !condition(); attempt++)
            await Task.Delay(10);
        condition().Should().BeTrue();
    }

    private sealed class RecordingLedger : IOperationLedger
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, OperationLedgerEntry> _inflight = new(StringComparer.Ordinal);

        public List<string> Started { get; } = [];
        public List<string> Ended { get; } = [];

        public Task RecordStartedAsync(
            string operationId, string title, DateTimeOffset startedAt, CancellationToken ct)
        {
            lock (_gate)
            {
                Started.Add(operationId);
                _inflight[operationId] = new OperationLedgerEntry(operationId, title, startedAt);
            }
            return Task.CompletedTask;
        }

        public Task RecordEndedAsync(string operationId, CancellationToken ct)
        {
            lock (_gate)
            {
                Ended.Add(operationId);
                _inflight.Remove(operationId);
            }
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<OperationLedgerEntry>> LoadInflightAsync(CancellationToken ct)
        {
            lock (_gate)
                return Task.FromResult<IReadOnlyList<OperationLedgerEntry>>(_inflight.Values.ToArray());
        }
    }

    private static async Task<List<OperationProgress>> Collect(
        IAsyncEnumerable<OperationProgress> stream)
    {
        var seen = new List<OperationProgress>();
        await foreach (var snapshot in stream)
            seen.Add(snapshot);
        return seen;
    }
}
