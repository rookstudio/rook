using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;

namespace Re.Platform.Local.Jobs;

internal sealed class TrackedJob
{
    private const long AggregateTotal = 1_000_000;
    private readonly object _gate = new();
    private readonly Queue<LocalJobProgress> _history = new();
    private readonly int _historyLimit;
    private readonly Action<LocalJobSnapshot> _publish;
    private readonly Func<bool> _hasObservers;
    private readonly CancellationTokenSource _cancellation;
    private readonly ProgressNode _root;
    private LocalJobState _state = LocalJobState.Running;
    private LocalJobProgress _progress;
    private DateTimeOffset? _completedAt;
    private string? _failureType;
    private bool _cancellationAttached = true;

    public TrackedJob(
        JobId id,
        string title,
        int historyLimit,
        CancellationTokenSource cancellation,
        Action<LocalJobSnapshot> publish,
        Func<bool> hasObservers)
    {
        Id = id;
        Title = title;
        _historyLimit = historyLimit;
        _cancellation = cancellation;
        _publish = publish;
        _hasObservers = hasObservers;
        StartedAt = DateTimeOffset.UtcNow;
        _progress = new LocalJobProgress(null, 0, 0, 0, StartedAt);
        _root = new ProgressNode(this, title, 1);
        Context = new JobContext(this, _root);
    }

    public JobId Id { get; }
    public string Title { get; }
    public DateTimeOffset StartedAt { get; }
    public IJobContext Context { get; }

    public void PublishInitial()
    {
        if (_hasObservers())
            _publish(Snapshot());
    }

    public bool RequestCancellation()
    {
        lock (_gate)
        {
            if (_state != LocalJobState.Running || !_cancellationAttached)
                return false;
            _cancellation.Cancel();
            return true;
        }
    }

    public void DetachCancellation()
    {
        lock (_gate)
            _cancellationAttached = false;
    }

    public void Complete(LocalJobState state, string? failureType = null)
    {
        LocalJobSnapshot? snapshot = null;
        lock (_gate)
        {
            if (_state != LocalJobState.Running)
                return;

            _state = state;
            _failureType = failureType;
            _completedAt = DateTimeOffset.UtcNow;
            if (state == LocalJobState.Succeeded)
                RecordLocked(_progress with { Fraction = 1, Done = AggregateTotal, Total = AggregateTotal });
            if (_hasObservers())
                snapshot = SnapshotLocked();
        }
        if (snapshot is not null)
            _publish(snapshot);
    }

    public LocalJobSnapshot Snapshot()
    {
        lock (_gate)
            return SnapshotLocked();
    }

    public ProgressNode AddChild(ProgressNode parent, string title, double weight)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (!double.IsFinite(weight) || weight <= 0)
            throw new ArgumentOutOfRangeException(nameof(weight), "Child weight must be finite and positive.");

        LocalJobSnapshot? snapshot = null;
        ProgressNode child;
        lock (_gate)
        {
            child = new ProgressNode(this, title, weight);
            parent.Children.Add(child);
            RecalculateLocked(parent.Stage);
            if (_hasObservers())
                snapshot = SnapshotLocked();
        }
        if (snapshot is not null)
            _publish(snapshot);
        return child;
    }

    public void Report(ProgressNode node, JobProgress report)
    {
        ArgumentNullException.ThrowIfNull(report);
        LocalJobSnapshot? snapshot = null;
        lock (_gate)
        {
            if (_state != LocalJobState.Running)
                return;

            node.Stage = report.Stage ?? node.Stage;
            node.Fraction = Math.Max(node.Fraction, NormalizeFraction(report));
            var done = report.Done.HasValue ? Math.Max(0, report.Done.Value) : node.Done;
            var total = report.Total.HasValue ? Math.Max(0, report.Total.Value) : node.Total;
            if (total > 0)
                done = Math.Min(done, total);
            node.Total = Math.Max(node.Total, total);
            node.Done = Math.Max(node.Done, done);
            if (node.Total > 0)
                node.Done = Math.Min(node.Done, node.Total);
            RecalculateLocked(node.Stage);
            if (_hasObservers())
                snapshot = SnapshotLocked();
        }
        if (snapshot is not null)
            _publish(snapshot);
    }

    private void RecalculateLocked(string? stage)
    {
        var fraction = Math.Max(_progress.Fraction, _root.AggregateFraction());
        var total = _root.Children.Count > 0 ? AggregateTotal : _root.Total;
        var done = total > 0
            ? (long)Math.Floor(total * fraction)
            : 0;
        if (_root.Children.Count == 0 && _root.Total > 0)
            done = Math.Max(done, Math.Min(_root.Done, _root.Total));

        RecordLocked(new LocalJobProgress(
            stage ?? _progress.Stage,
            fraction,
            Math.Max(_progress.Done, done),
            Math.Max(_progress.Total, total),
            DateTimeOffset.UtcNow));
    }

    private void RecordLocked(LocalJobProgress progress)
    {
        _progress = progress;
        _history.Enqueue(progress);
        while (_history.Count > _historyLimit)
            _history.Dequeue();
    }

    private LocalJobSnapshot SnapshotLocked() => new(
        Id,
        Title,
        _state,
        _progress,
        _history.ToArray(),
        StartedAt,
        _completedAt,
        _failureType);

    private static double NormalizeFraction(JobProgress progress)
    {
        var fraction = progress.Fraction.HasValue && double.IsFinite(progress.Fraction.Value)
            ? Math.Clamp(progress.Fraction.Value, 0, 1)
            : 0;
        if (progress.Done.HasValue && progress.Total > 0)
        {
            var ratio = (double)Math.Max(0, progress.Done.Value) / progress.Total.Value;
            fraction = Math.Max(fraction, Math.Clamp(ratio, 0, 1));
        }
        return fraction;
    }

    internal sealed class ProgressNode(TrackedJob owner, string title, double weight)
    {
        public TrackedJob Owner { get; } = owner;
        public string Title { get; } = title;
        public double Weight { get; } = weight;
        public string? Stage { get; set; }
        public double Fraction { get; set; }
        public long Done { get; set; }
        public long Total { get; set; }
        public List<ProgressNode> Children { get; } = [];

        public double AggregateFraction()
        {
            if (Children.Count == 0)
                return Fraction;

            var weight = Children.Sum(child => child.Weight);
            return weight == 0
                ? Fraction
                : Children.Sum(child => child.Weight * child.AggregateFraction()) / weight;
        }
    }

    private sealed class JobContext(TrackedJob job, ProgressNode node) : IJobContext
    {
        public JobId Id => job.Id;
        public ILogger Log { get; } = NullLogger.Instance;

        public void Report(JobProgress progress) => job.Report(node, progress);

        public IJobContext Child(string title, double weight = 1) =>
            new JobContext(job, job.AddChild(node, title, weight));
    }
}
