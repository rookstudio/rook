namespace Re.Application;

/// <summary>An immutable description of work before any effect is performed.</summary>
public sealed record OperationPlan
{
    private readonly IReadOnlyList<OperationStage> _stages;

    /// <summary>Creates a plan with a stable operation id and ordered stages.</summary>
    public OperationPlan(string operationId, IEnumerable<OperationStage> stages)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(stages);

        var copy = stages.ToArray();
        if (copy.Length == 0)
            throw new ArgumentException("An operation plan must contain at least one stage.", nameof(stages));
        if (copy.Select(stage => stage.Key).Distinct(StringComparer.Ordinal).Count() != copy.Length)
            throw new ArgumentException("Operation stage keys must be unique.", nameof(stages));

        OperationId = operationId;
        _stages = Array.AsReadOnly(copy);
        TotalFiles = Sum(copy, static stage => stage.TotalFiles, "file");
        TotalBytes = Sum(copy, static stage => stage.TotalBytes, "byte");
    }

    /// <summary>Stable id shared by planning, execution, recovery, and result surfaces.</summary>
    public string OperationId { get; }

    /// <summary>Stages in deterministic execution order.</summary>
    public IReadOnlyList<OperationStage> Stages => _stages;

    /// <summary>Total planned files across all stages.</summary>
    public long TotalFiles { get; }

    /// <summary>Total planned bytes across all stages.</summary>
    public long TotalBytes { get; }

    private static long Sum(
        IEnumerable<OperationStage> stages,
        Func<OperationStage, long> select,
        string unit)
    {
        try
        {
            return stages.Aggregate(0L, (total, stage) => checked(total + select(stage)));
        }
        catch (OverflowException exception)
        {
            throw new ArgumentException($"Planned {unit} total exceeds Int64 capacity.", exception);
        }
    }
}

/// <summary>One weighted, observable stage in an operation plan.</summary>
public sealed record OperationStage
{
    /// <summary>Creates a planned stage.</summary>
    public OperationStage(string key, string title, double weight, long totalFiles, long totalBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (!double.IsFinite(weight) || weight <= 0)
            throw new ArgumentOutOfRangeException(nameof(weight), "Weight must be finite and positive.");
        ArgumentOutOfRangeException.ThrowIfNegative(totalFiles);
        ArgumentOutOfRangeException.ThrowIfNegative(totalBytes);

        Key = key;
        Title = title;
        Weight = weight;
        TotalFiles = totalFiles;
        TotalBytes = totalBytes;
    }

    /// <summary>Stable key used by progress reports.</summary>
    public string Key { get; }

    /// <summary>Human-readable, surface-neutral stage title.</summary>
    public string Title { get; }

    /// <summary>Relative contribution to overall progress.</summary>
    public double Weight { get; }

    /// <summary>Known file count, or zero when not applicable.</summary>
    public long TotalFiles { get; }

    /// <summary>Known byte count, or zero when not applicable.</summary>
    public long TotalBytes { get; }
}
