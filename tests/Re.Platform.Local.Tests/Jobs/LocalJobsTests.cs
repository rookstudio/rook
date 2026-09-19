using FluentAssertions;
using Re.Abi;
using Re.Platform.Local.Jobs;

namespace Re.Platform.Local.Tests.Jobs;

public sealed class LocalJobsTests
{
    [Fact]
    public async Task SuccessfulJobKeepsStableIdAndTerminalSnapshot()
    {
        var jobs = new LocalJobs();
        JobId observed = default;

        var result = await jobs.RunAsync("install", (context, _) =>
        {
            observed = context.Id;
            context.Child("files").Id.Should().Be(observed);
            context.Report(new JobProgress("download", 0.4, 4, 10));
            return Task.FromResult(42);
        });

        result.Should().Be(42);
        jobs.GetSnapshots().Should().ContainSingle();
        jobs.TryGetSnapshot(observed, out var snapshot).Should().BeTrue();
        snapshot.Should().NotBeNull();
        snapshot!.State.Should().Be(LocalJobState.Succeeded);
        snapshot.Progress.Fraction.Should().Be(1);
        snapshot.Progress.Done.Should().Be(snapshot.Progress.Total);
        snapshot.CompletedAt.Should().NotBeNull();
        snapshot.FailureType.Should().BeNull();
    }

    [Fact]
    public async Task WeightedChildrenAggregateAndProgressNeverRegresses()
    {
        var jobs = new LocalJobs();

        await jobs.RunAsync("install", (context, _) =>
        {
            var metadata = context.Child("metadata", 1);
            var files = context.Child("files", 3);
            metadata.Report(new JobProgress("metadata", Fraction: 1));
            files.Report(new JobProgress("files", Fraction: 0.5));
            files.Report(new JobProgress("stale", Fraction: 0.2));

            var running = jobs.GetSnapshots().Single();
            running.Progress.Fraction.Should().BeApproximately(0.625, 0.000001);
            running.Progress.Done.Should().Be(625_000);
            running.Progress.Total.Should().Be(1_000_000);
            running.History.Select(item => item.Fraction)
                .Should().BeInAscendingOrder();
            return Task.FromResult(0);
        });
    }

    [Fact]
    public async Task ConcurrentReportsProduceAConsistentBoundedHistory()
    {
        var jobs = new LocalJobs(historyLimit: 8);

        await jobs.RunAsync("parallel", async (context, _) =>
        {
            var workers = Enumerable.Range(0, 8)
                .Select(index => context.Child($"worker-{index}"))
                .ToArray();
            await Task.WhenAll(workers.Select(worker => Task.Run(() =>
            {
                for (var step = 0; step <= 100; step++)
                    worker.Report(new JobProgress(Fraction: step / 100d));
            })));
            return 0;
        });

        var snapshot = jobs.GetSnapshots().Single();
        snapshot.History.Should().HaveCount(8);
        snapshot.History.Select(item => item.Fraction)
            .Should().BeInAscendingOrder();
        snapshot.Progress.Fraction.Should().Be(1);
    }

    [Fact]
    public async Task CancelPropagatesAndRecordsCanceledState()
    {
        var jobs = new LocalJobs();
        var entered = new TaskCompletionSource<JobId>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var running = jobs.RunAsync<int>("wait", async (context, ct) =>
        {
            entered.SetResult(context.Id);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return 0;
        });
        var id = await entered.Task;

        jobs.Cancel(id).Should().BeTrue();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);

        jobs.GetSnapshots().Single().State.Should().Be(LocalJobState.Canceled);
        jobs.Cancel(id).Should().BeFalse();
    }

    [Fact]
    public async Task CallerCancellationPropagatesAndRecordsCanceledState()
    {
        var jobs = new LocalJobs();
        using var source = new CancellationTokenSource();
        source.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            jobs.RunAsync<int>("canceled", (_, ct) =>
                Task.FromCanceled<int>(ct), source.Token));

        jobs.GetSnapshots().Single().State.Should().Be(LocalJobState.Canceled);
    }

    [Fact]
    public async Task FailureIsRetainedWithoutItsMessage()
    {
        var jobs = new LocalJobs();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            jobs.RunAsync<int>("fail", (_, _) =>
                Task.FromException<int>(new InvalidOperationException("sensitive detail"))));

        exception.Message.Should().Be("sensitive detail");
        var snapshot = jobs.GetSnapshots().Single();
        snapshot.State.Should().Be(LocalJobState.Failed);
        snapshot.FailureType.Should().Be(typeof(InvalidOperationException).FullName);
        snapshot.ToString().Should().NotContain("sensitive detail");
    }

    [Fact]
    public async Task ObserverFailureDoesNotChangeWorkResult()
    {
        var jobs = new LocalJobs();
        jobs.SnapshotChanged += (_, _) => throw new InvalidOperationException("observer");

        (await jobs.RunAsync("safe", (_, _) => Task.FromResult(7))).Should().Be(7);
        jobs.GetSnapshots().Single().State.Should().Be(LocalJobState.Succeeded);
    }
}
