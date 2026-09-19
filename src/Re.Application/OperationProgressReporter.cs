using Re.Abi;

namespace Re.Application;

/// <summary>Converts operation progress into monotonic product and ABI job snapshots.</summary>
public sealed class OperationProgressReporter
{
    private readonly OperationPlan _plan;
    private readonly IJobContext _job;
    private readonly Dictionary<string, StageState> _states;
    private OperationProgress? _current;

    /// <summary>Creates a reporter and opens one weighted job child for each stage.</summary>
    public OperationProgressReporter(OperationPlan plan, IJobContext job)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(job);

        _plan = plan;
        _job = job;
        _states = plan.Stages.ToDictionary(
            stage => stage.Key,
            stage => new StageState(stage, job.Child(stage.Title, stage.Weight)),
            StringComparer.Ordinal);
    }

    /// <summary>The most recently emitted progress snapshot.</summary>
    public OperationProgress? Current => _current;

    /// <summary>Reports monotonic progress for one stage and returns the normalized snapshot.</summary>
    public OperationProgress Report(
        string stageKey,
        long completedFiles = 0,
        long completedBytes = 0,
        string? currentItem = null,
        OperationStatus status = OperationStatus.Running)
    {
        if (!_states.TryGetValue(stageKey, out var state))
            throw new ArgumentException($"Unknown operation stage '{stageKey}'.", nameof(stageKey));
        if (status is not OperationStatus.Running and not OperationStatus.Canceled)
            throw new ArgumentOutOfRangeException(nameof(status), "Progress can be running or canceled.");

        state.CompletedFiles = Normalize(completedFiles, state.CompletedFiles, state.Stage.TotalFiles);
        state.CompletedBytes = Normalize(completedBytes, state.CompletedBytes, state.Stage.TotalBytes);
        var stageFraction = Fraction(state);
        state.Fraction = Math.Max(state.Fraction, stageFraction);

        var (done, total) = state.Stage.TotalBytes > 0
            ? (state.CompletedBytes, state.Stage.TotalBytes)
            : (state.CompletedFiles, state.Stage.TotalFiles);
        state.Job.Report(new JobProgress(state.Stage.Title, state.Fraction, done, total));

        var completedFilesTotal = _states.Values.Sum(item => item.CompletedFiles);
        var completedBytesTotal = _states.Values.Sum(item => item.CompletedBytes);
        var weight = _plan.Stages.Sum(stage => stage.Weight);
        var fraction = _states.Values.Sum(item => item.Stage.Weight * item.Fraction) / weight;
        if (_current is not null)
            fraction = Math.Max(_current.Fraction, fraction);

        _current = new OperationProgress(
            _plan.OperationId,
            status,
            state.Stage.Key,
            state.Stage.Title,
            fraction,
            completedFilesTotal,
            _plan.TotalFiles,
            completedBytesTotal,
            _plan.TotalBytes,
            currentItem);
        _job.Report(new JobProgress(state.Stage.Title, fraction, completedBytesTotal, _plan.TotalBytes));
        return _current;
    }

    private static long Normalize(long reported, long previous, long total)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(reported);
        var bounded = total > 0 ? Math.Min(reported, total) : reported;
        return Math.Max(previous, bounded);
    }

    private static double Fraction(StageState state)
    {
        if (state.Stage.TotalBytes > 0)
            return (double)state.CompletedBytes / state.Stage.TotalBytes;
        if (state.Stage.TotalFiles > 0)
            return (double)state.CompletedFiles / state.Stage.TotalFiles;
        return 0;
    }

    private sealed class StageState(OperationStage stage, IJobContext job)
    {
        public OperationStage Stage { get; } = stage;
        public IJobContext Job { get; } = job;
        public long CompletedFiles { get; set; }
        public long CompletedBytes { get; set; }
        public double Fraction { get; set; }
    }
}
