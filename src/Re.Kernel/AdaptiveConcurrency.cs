using System.Diagnostics;

namespace Re.Kernel;

/// <summary>Bounded, deterministic concurrency tuning between barriers. It never changes the
/// current batch's worker count; a slow batch lowers the target for the next one, and a fast batch
/// raises it back toward the conservative cap. Absence of this policy leaves the fixed
/// <see cref="BarrierPolicy.MaxConcurrency"/> behavior unchanged.</summary>
public sealed class AdaptiveBarrierPolicy
{
    private readonly int _minimum;
    private readonly int _maximum;
    private readonly TimeSpan _slowThreshold;
    private readonly TimeSpan _fastThreshold;
    private int _target;

    /// <summary>Creates a policy with a conservative target range.</summary>
    public AdaptiveBarrierPolicy(
        int maximum,
        int minimum = 1,
        TimeSpan? slowThreshold = null,
        TimeSpan? fastThreshold = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximum, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(minimum, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minimum, maximum);
        _maximum = maximum;
        _minimum = minimum;
        _slowThreshold = slowThreshold ?? TimeSpan.FromSeconds(2);
        _fastThreshold = fastThreshold ?? TimeSpan.FromMilliseconds(150);
        _target = maximum;
    }

    /// <summary>The worker target for the next barrier.</summary>
    public int Target => Volatile.Read(ref _target);

    /// <summary>Hints are only trustworthy when the step actually took time to execute.</summary>
    public void Observe(TimeSpan elapsed)
    {
        if (elapsed >= _slowThreshold)
        {
            var next = Math.Max(_minimum, Target - 1);
            Interlocked.Exchange(ref _target, next);
        }
        else if (elapsed <= _fastThreshold)
        {
            var next = Math.Min(_maximum, Target + 1);
            Interlocked.Exchange(ref _target, next);
        }
    }

    /// <summary>Measures an operation without changing the policy when it returns null.</summary>
    public static TimeSpan Measure(long startedTimestamp) =>
        Stopwatch.GetElapsedTime(startedTimestamp);
}
