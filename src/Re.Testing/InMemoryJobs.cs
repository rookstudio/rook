using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;

namespace Re.Testing;

/// <summary>In-memory <see cref="IJobs"/>: runs work inline. <see cref="IJobContext"/> is a stub
/// with a fresh id, a null logger, a no-op reporter and self-returning children.</summary>
public sealed class InMemoryJobs : IJobs
{
    /// <summary>Runs <paramref name="work"/> inline with a stub job context.</summary>
    public Task<T> RunAsync<T>(
        string title,
        Func<IJobContext, CancellationToken, Task<T>> work,
        CancellationToken ct = default)
        => work(new JobContextStub(), ct);

    private sealed class JobContextStub : IJobContext
    {
        public JobId Id { get; } = new JobId(Guid.NewGuid().ToString("N"));

        public ILogger Log { get; } = NullLogger.Instance;

        public void Report(JobProgress progress)
        {
            // No-op: in-memory jobs have no progress sink.
        }

        public IJobContext Child(string title, double weight = 1.0) => this;
    }
}