using Microsoft.Extensions.Logging;

namespace Re.Abi;

/// <summary>Background jobs. One progress model feeds spinners, <c>--json</c> and a future GUI;
/// plugins never print.</summary>
public interface IJobs
{
    /// <summary>Runs <paramref name="work"/> as a tracked job titled <paramref name="title"/>.</summary>
    Task<T> RunAsync<T>(
        string title,
        Func<IJobContext, CancellationToken, Task<T>> work,
        CancellationToken ct = default);
}

/// <summary>Context handed to a job's work function.</summary>
public interface IJobContext
{
    /// <summary>Stable job id.</summary>
    JobId Id { get; }

    /// <summary>Logger bound to the job.</summary>
    ILogger Log { get; }

    /// <summary>Reports a progress snapshot.</summary>
    void Report(JobProgress progress);

    /// <summary>Opens a weighted child context.</summary>
    IJobContext Child(string title, double weight = 1.0);
}

/// <summary>Progress snapshot. All fields optional; report only what changed.</summary>
public sealed record JobProgress(
    string? Stage = null, double? Fraction = null, long? Done = null, long? Total = null);