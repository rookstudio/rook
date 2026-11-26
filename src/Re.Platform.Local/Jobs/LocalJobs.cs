using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;

namespace Re.Platform.Local.Jobs;

/// <summary>Runs work in the foreground while retaining observable, bounded job state.</summary>
public sealed class LocalJobs : IJobs
{
    private readonly ConcurrentDictionary<JobId, TrackedJob> _jobs = new();
    private readonly int _historyLimit;

    /// <summary>Creates a registry retaining at most <paramref name="historyLimit"/> reports per job.</summary>
    public LocalJobs(int historyLimit = 256)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(historyLimit, 1);
        _historyLimit = historyLimit;
    }

    /// <summary>Raised after a job snapshot changes. Observer failures do not affect work.</summary>
    public event EventHandler<LocalJobSnapshot>? SnapshotChanged;

    /// <summary>Returns all retained snapshots ordered by start time.</summary>
    public IReadOnlyList<LocalJobSnapshot> GetSnapshots() => _jobs.Values
        .Select(job => job.Snapshot())
        .OrderBy(snapshot => snapshot.StartedAt)
        .ThenBy(snapshot => snapshot.Id.Value, StringComparer.Ordinal)
        .ToArray();

    /// <summary>Looks up the current immutable snapshot of a job.</summary>
    public bool TryGetSnapshot(JobId id, out LocalJobSnapshot? snapshot)
    {
        if (_jobs.TryGetValue(id, out var job))
        {
            snapshot = job.Snapshot();
            return true;
        }

        snapshot = null;
        return false;
    }

    /// <summary>Requests cancellation of a running job.</summary>
    public bool Cancel(JobId id) =>
        _jobs.TryGetValue(id, out var job) && job.RequestCancellation();

    /// <inheritdoc />
    public async Task<T> RunAsync<T>(
        string title,
        Func<IJobContext, CancellationToken, Task<T>> work,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(work);

        var id = NewId();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var job = new TrackedJob(
            id,
            title,
            _historyLimit,
            cancellation,
            Publish,
            () => SnapshotChanged is not null);
        if (!_jobs.TryAdd(id, job))
            throw new InvalidOperationException($"Duplicate generated job id '{id.Value}'.");

        job.PublishInitial();
        try
        {
            var result = await work(job.Context, cancellation.Token).ConfigureAwait(false);
            job.Complete(LocalJobState.Succeeded);
            return result;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            job.Complete(LocalJobState.Canceled);
            throw;
        }
        catch (Exception exception)
        {
            job.Complete(LocalJobState.Failed, exception.GetType().FullName);
            throw;
        }
        finally
        {
            job.DetachCancellation();
        }
    }

    private static JobId NewId() => new(Guid.NewGuid().ToString("N"));

    private void Publish(LocalJobSnapshot snapshot)
    {
        var handlers = SnapshotChanged;
        if (handlers is null)
            return;

        foreach (EventHandler<LocalJobSnapshot> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, snapshot);
            }
            catch
            {
                // Observation must not alter job execution or terminal state.
            }
        }
    }
}
