using Re.Abi;

namespace Re.Platform.Local.Jobs;

/// <summary>Lifecycle state of a locally tracked job.</summary>
public enum LocalJobState
{
    /// <summary>The work delegate is executing.</summary>
    Running,
    /// <summary>The work delegate returned successfully.</summary>
    Succeeded,
    /// <summary>The work delegate observed cancellation.</summary>
    Canceled,
    /// <summary>The work delegate threw an exception.</summary>
    Failed,
}

/// <summary>Normalized progress retained independently of logger output.</summary>
public sealed record LocalJobProgress(
    string? Stage,
    double Fraction,
    long Done,
    long Total,
    DateTimeOffset RecordedAt);

/// <summary>Immutable view of a locally tracked job.</summary>
public sealed record LocalJobSnapshot(
    JobId Id,
    string Title,
    LocalJobState State,
    LocalJobProgress Progress,
    IReadOnlyList<LocalJobProgress> History,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    string? FailureType);
