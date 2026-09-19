using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;

namespace Re.Application.Execution;

/// <summary>Operation-local progress and bounded diagnostics shared by application surfaces.</summary>
public sealed class OperationExecutionContext
{
    private readonly object _gate = new();
    private readonly OperationPlan _plan;
    private readonly OperationProgressReporter _reporter;
    private readonly int _diagnosticLimit;
    private readonly IProgress<OperationProgress>? _progress;
    private readonly List<OperationDiagnostic> _diagnostics = [];

    internal OperationExecutionContext(
        OperationPlan plan,
        IJobContext job,
        int diagnosticLimit,
        IProgress<OperationProgress>? progress)
    {
        _plan = plan;
        _diagnosticLimit = diagnosticLimit;
        _progress = progress;
        JobId = job.Id;
        Log = job.Log;
        _reporter = new OperationProgressReporter(plan, job);
    }

    /// <summary>The stable application operation id.</summary>
    public string OperationId => _plan.OperationId;

    /// <summary>The job id assigned by the host job service.</summary>
    public JobId JobId { get; }

    /// <summary>Logger bound to the underlying job.</summary>
    public ILogger Log { get; }

    /// <summary>The most recent immutable progress snapshot.</summary>
    public OperationProgress? CurrentProgress => _reporter.Current;

    /// <summary>Current bounded diagnostic snapshot.</summary>
    public IReadOnlyList<OperationDiagnostic> Diagnostics
    {
        get
        {
            lock (_gate)
                return _diagnostics.ToArray();
        }
    }

    /// <summary>Reports monotonic file and byte progress for one planned stage.</summary>
    public OperationProgress Report(
        string stageKey,
        long completedFiles = 0,
        long completedBytes = 0,
        string? currentItem = null)
    {
        var snapshot = _reporter.Report(
            stageKey,
            completedFiles,
            completedBytes,
            currentItem,
            OperationStatus.Running);
        _progress?.Report(snapshot);
        return snapshot;
    }

    /// <summary>Adds a typed diagnostic while retaining the configured bound.</summary>
    public void AddDiagnostic(OperationDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        var sanitized = new OperationDiagnostic(
            diagnostic.Severity,
            Sanitize(diagnostic.Code, 128, "operation.diagnostic"),
            Sanitize(diagnostic.Message, 512, "Operation diagnostic."),
            diagnostic.Item is null ? null : Sanitize(diagnostic.Item, 256, "item"),
            diagnostic.Recoverable);
        lock (_gate)
        {
            if (_diagnostics.Count == _diagnosticLimit)
                _diagnostics.RemoveAt(0);
            _diagnostics.Add(sanitized);
        }
    }

    private static string Sanitize(string? value, int limit, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        var sanitized = string.Concat(value.Where(character => !char.IsControl(character))).Trim();
        return sanitized.Length <= limit ? sanitized : sanitized[..limit];
    }

    internal void PublishTerminal(OperationStatus status)
    {
        if (status is OperationStatus.Pending or OperationStatus.Running)
            throw new ArgumentOutOfRangeException(nameof(status), "A terminal status is required.");

        var current = _reporter.Current;
        _progress?.Report(new OperationProgress(
            _plan.OperationId,
            status,
            current?.StageKey,
            current?.Stage,
            status == OperationStatus.Succeeded ? 1 : current?.Fraction ?? 0,
            current?.CompletedFiles ?? 0,
            _plan.TotalFiles,
            current?.CompletedBytes ?? 0,
            _plan.TotalBytes,
            current?.CurrentItem));
    }

    internal static OperationExecutionContext Detached(
        OperationPlan plan,
        int diagnosticLimit,
        IProgress<OperationProgress>? progress) =>
        new(plan, DetachedJobContext.Instance, diagnosticLimit, progress);

    private sealed class DetachedJobContext : IJobContext
    {
        public static readonly DetachedJobContext Instance = new();

        public JobId Id { get; } = new("detached");

        public ILogger Log { get; } = NullLogger.Instance;

        public void Report(JobProgress progress)
        {
        }

        public IJobContext Child(string title, double weight = 1.0) => this;
    }
}
