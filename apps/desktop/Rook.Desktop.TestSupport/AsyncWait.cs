using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Re.Product.Api;

namespace Rook.Desktop.App.Headless.Tests.Support;

internal static class AsyncWait
{
    public static async Task UntilAsync(
        Func<bool> condition,
        TimeSpan? timeout = null,
        string? because = null)
    {
        var deadline = Stopwatch.StartNew();
        var limit = timeout ?? TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (deadline.Elapsed > limit)
                throw new TimeoutException(because ?? "Condition was not met before the timeout.");
            await Task.Delay(5).ConfigureAwait(false);
        }
    }

    public static async Task<T> TimeoutAsync<T>(this Task<T> task, int seconds = 5) =>
        await task.WaitAsync(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);

    public static async Task TimeoutAsync(this Task task, int seconds = 5) =>
        await task.WaitAsync(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
}

internal sealed class StateFeed
{
    private readonly Channel<StateEvent> _channel = Channel.CreateUnbounded<StateEvent>();

    public IAsyncEnumerable<StateEvent> Watch(CancellationToken ct) =>
        _channel.Reader.ReadAllAsync(ct);

    public void Emit(StateEvent evt) => _channel.Writer.TryWrite(evt);

    public static async IAsyncEnumerable<StateEvent> Failing(
        ApiError error,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.Yield();
        if (!ct.IsCancellationRequested)
            throw new ApiException(error);
        yield break;
    }

    public static async IAsyncEnumerable<StateEvent> FailingThenWatch(
        ApiError error,
        StateFeed feed,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.Yield();
        if (!ct.IsCancellationRequested)
            throw new ApiException(error);
        await foreach (var evt in feed.Watch(ct).ConfigureAwait(false))
            yield return evt;
    }
}

internal static class Stamps
{
    public static DomainChangedEvent Domain(
        long revision,
        string domain,
        string epoch = "epoch-1",
        string? gameId = null,
        string? instanceId = null) =>
        new(revision, DateTimeOffset.UnixEpoch, domain, gameId, instanceId)
        {
            DaemonEpoch = epoch,
        };

    public static CatalogChangedEvent Catalog(
        long revision,
        string generation,
        string epoch = "epoch-1") =>
        new(
            revision,
            DateTimeOffset.UnixEpoch,
            generation,
            "digest",
            "permissive",
            "4",
            ["module"])
        {
            DaemonEpoch = epoch,
        };

    public static ResyncRequiredEvent Resync(
        long revision,
        string reason,
        string? generation = "gen-1",
        string? epoch = "epoch-1") =>
        new(revision, DateTimeOffset.UnixEpoch, reason)
        {
            CatalogGeneration = generation,
            DaemonEpoch = epoch,
        };
}
