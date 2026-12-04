namespace Re.Application;

/// <summary>Lifecycle state exposed consistently to CLI and future GUI surfaces.</summary>
public enum OperationStatus
{
    /// <summary>No effects have started.</summary>
    Pending,
    /// <summary>The operation is performing or reconciling effects.</summary>
    Running,
    /// <summary>All required work completed.</summary>
    Succeeded,
    /// <summary>The operation ended with a typed failure.</summary>
    Failed,
    /// <summary>Cancellation was observed and cleanup completed.</summary>
    Canceled,
    /// <summary>Durable state requires an explicit recovery decision.</summary>
    RecoveryRequired,
}

/// <summary>Severity of an operation diagnostic.</summary>
public enum OperationDiagnosticSeverity
{
    /// <summary>Additional context that does not require action.</summary>
    Information,
    /// <summary>A degraded or recoverable condition.</summary>
    Warning,
    /// <summary>A condition that prevents successful completion.</summary>
    Error,
}

/// <summary>A bounded, structured diagnostic safe for every product surface.</summary>
public sealed record OperationDiagnostic(
    OperationDiagnosticSeverity Severity,
    string Code,
    string Message,
    string? Item = null,
    bool Recoverable = false);

/// <summary>An immutable operation progress snapshot.</summary>
public sealed record OperationProgress(
    string OperationId,
    OperationStatus Status,
    string? StageKey,
    string? Stage,
    double Fraction,
    long CompletedFiles,
    long TotalFiles,
    long CompletedBytes,
    long TotalBytes,
    string? CurrentItem = null,
    string? Summary = null);

/// <summary>A game-neutral progress snapshot for module work that is not a kernel operation.
/// Files and bytes are optional: an engine download fills them, a server probe may only know
/// items. The platform adapter maps this onto its operation view.</summary>
public sealed record GameProgress(
    string StageKey,
    string? Stage,
    double Fraction,
    long CompletedItems = 0,
    long TotalItems = 0,
    long CompletedBytes = 0,
    long TotalBytes = 0,
    string? CurrentItem = null,
    string? Summary = null);

/// <summary>Typed terminal result of an application operation.</summary>
public sealed record OperationResult<T>
{
    private readonly IReadOnlyList<OperationDiagnostic> _diagnostics;

    private OperationResult(
        string operationId,
        OperationStatus status,
        T? value,
        IEnumerable<OperationDiagnostic> diagnostics)
    {
        OperationId = operationId;
        Status = status;
        Value = value;
        _diagnostics = Array.AsReadOnly(diagnostics.ToArray());
    }

    /// <summary>Stable operation id.</summary>
    public string OperationId { get; }

    /// <summary>Terminal status.</summary>
    public OperationStatus Status { get; }

    /// <summary>Produced domain result when work reached a reportable outcome, including failure.</summary>
    public T? Value { get; }

    /// <summary>Bounded diagnostics accumulated by the operation.</summary>
    public IReadOnlyList<OperationDiagnostic> Diagnostics => _diagnostics;

    /// <summary>Whether the operation completed successfully.</summary>
    public bool IsSuccess => Status == OperationStatus.Succeeded;

    /// <summary>Creates a successful result.</summary>
    public static OperationResult<T> Success(
        string operationId,
        T value,
        IEnumerable<OperationDiagnostic>? diagnostics = null) =>
        Create(operationId, OperationStatus.Succeeded, value, diagnostics);

    /// <summary>Creates a failed or recovery-required result.</summary>
    public static OperationResult<T> Failure(
        string operationId,
        IEnumerable<OperationDiagnostic> diagnostics,
        bool recoveryRequired = false) =>
        Create(
            operationId,
            recoveryRequired ? OperationStatus.RecoveryRequired : OperationStatus.Failed,
            default,
            diagnostics);

    /// <summary>Creates a failure retaining its typed domain result without claiming success.</summary>
    public static OperationResult<T> Failure(
        string operationId,
        T? value,
        IEnumerable<OperationDiagnostic> diagnostics,
        bool recoveryRequired = false) =>
        Create(
            operationId,
            recoveryRequired ? OperationStatus.RecoveryRequired : OperationStatus.Failed,
            value,
            diagnostics);

    /// <summary>Creates a result after cancellation and cleanup.</summary>
    public static OperationResult<T> Canceled(
        string operationId,
        IEnumerable<OperationDiagnostic>? diagnostics = null) =>
        Create(operationId, OperationStatus.Canceled, default, diagnostics);

    private static OperationResult<T> Create(
        string operationId,
        OperationStatus status,
        T? value,
        IEnumerable<OperationDiagnostic>? diagnostics)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        return new OperationResult<T>(operationId, status, value, diagnostics ?? []);
    }
}
