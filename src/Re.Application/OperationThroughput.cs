namespace Re.Application;

/// <summary>A derived speed and time-remaining estimate for a running operation, surface-neutral so a
/// CLI or a future GUI renders the same numbers. A null <see cref="Remaining"/> means the estimate is
/// not yet meaningful — too few samples, no measured elapsed time, or an unknown total.</summary>
/// <param name="BytesPerSecond">Smoothed byte rate over the observed window, or zero when unknown.</param>
/// <param name="Remaining">Estimated time to completion, or null when it cannot be projected.</param>
public sealed record OperationThroughput(double BytesPerSecond, TimeSpan? Remaining);

/// <summary>Turns a series of timestamped progress samples into a smoothed byte rate and a
/// time-remaining projection. It is deliberately platform- and surface-neutral: it consumes plain
/// (timestamp, completed bytes, total bytes) samples so both a CLI progress line and a future GUI can
/// share one estimate, and it never reads a clock itself — the caller supplies each sample's time so
/// the estimator stays deterministic under test.</summary>
public sealed class ThroughputEstimator
{
    private readonly TimeSpan _window;
    private readonly Queue<Sample> _samples = new();

    /// <summary>Creates an estimator that smooths the rate over the most recent <paramref name="window"/>.</summary>
    /// <param name="window">How far back samples contribute to the rate; older ones are dropped. A
    /// few seconds keeps the rate responsive without letting one slow moment dominate.</param>
    public ThroughputEstimator(TimeSpan? window = null)
    {
        var span = window ?? TimeSpan.FromSeconds(5);
        if (span <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(window), "The window must be positive.");
        _window = span;
    }

    /// <summary>Records one progress sample and returns the current estimate. Bytes are treated as
    /// monotonic: a report that regresses is clamped to the last high-water mark, matching the
    /// monotonic progress the reporter emits.</summary>
    /// <param name="at">When this sample was observed.</param>
    /// <param name="completedBytes">Bytes completed so far.</param>
    /// <param name="totalBytes">Total bytes planned, or zero when unknown.</param>
    public OperationThroughput Observe(DateTimeOffset at, long completedBytes, long totalBytes)
    {
        var bounded = Math.Max(0, completedBytes);
        if (totalBytes > 0)
            bounded = Math.Min(bounded, totalBytes);
        if (_samples.Count > 0)
            bounded = Math.Max(bounded, _samples.Last().CompletedBytes);

        _samples.Enqueue(new Sample(at, bounded));
        while (_samples.Count > 2 && at - _samples.Peek().At > _window)
            _samples.Dequeue();

        var oldest = _samples.Peek();
        var elapsed = at - oldest.At;
        if (_samples.Count < 2 || elapsed <= TimeSpan.Zero)
            return new OperationThroughput(0, null);

        var moved = bounded - oldest.CompletedBytes;
        var rate = moved / elapsed.TotalSeconds;
        if (rate <= 0 || totalBytes <= 0)
            return new OperationThroughput(Math.Max(0, rate), null);

        var remainingBytes = totalBytes - bounded;
        var remaining = TimeSpan.FromSeconds(remainingBytes / rate);
        return new OperationThroughput(rate, remaining);
    }

    private readonly record struct Sample(DateTimeOffset At, long CompletedBytes);
}
