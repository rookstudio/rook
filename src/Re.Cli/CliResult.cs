using Re.Product.Api;

namespace Re.Cli;

/// <summary>How a CLI command ended: success, a domain failure, or a command-line usage problem.
/// Usage problems are produced by Respect before a handler runs; the third value exists so one
/// exit-code map covers every outcome.</summary>
internal enum CliOutcome
{
    Success,
    Failure,
    UsageError,
}

/// <summary>The single result boundary between command handlers and the CLI adapter. Data is the
/// typed payload a machine surface reads, diagnostics and errors use the canonical
/// <see cref="ApiDiagnostic"/>/<see cref="ApiError"/> records, and next actions are typed rather
/// than prose or argv.</summary>
internal interface ICliResult
{
    CliOutcome Outcome { get; }

    object? Data { get; }

    /// <summary>The declared payload type a machine serializer uses to pick source-generated
    /// JSON metadata without inspecting the runtime object at the call site.</summary>
    Type? DataType { get; }

    IReadOnlyList<ApiDiagnostic> Diagnostics { get; }

    IReadOnlyList<NextAction> NextActions { get; }

    ApiError? Error { get; }
}

/// <summary>A typed CLI result carrying a payload of <typeparamref name="T"/>.</summary>
internal sealed record CliResult<T>(
    CliOutcome Outcome,
    T? Data,
    IReadOnlyList<ApiDiagnostic> Diagnostics,
    IReadOnlyList<NextAction> NextActions,
    ApiError? Error = null) : ICliResult
{
    object? ICliResult.Data => Data;

    /// <inheritdoc />
    public Type? DataType => typeof(T);

    /// <summary>A successful result carrying the typed payload and any typed follow-ups.</summary>
    public static CliResult<T> Success(
        T data,
        IReadOnlyList<NextAction>? nextActions = null,
        IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(
            CliOutcome.Success,
            data,
            diagnostics ?? Array.Empty<ApiDiagnostic>(),
            nextActions ?? Array.Empty<NextAction>());

    /// <summary>A failed result carrying its payload and one structured refusal.</summary>
    public static CliResult<T> Failure(
        T? data,
        ApiError error,
        IReadOnlyList<NextAction>? nextActions = null) =>
        new(
            CliOutcome.Failure,
            data,
            Array.Empty<ApiDiagnostic>(),
            nextActions ?? Array.Empty<NextAction>(),
            error);
}

/// <summary>A CLI result over an untyped payload.</summary>
internal sealed record CliResult(
    CliOutcome Outcome,
    object? Data,
    IReadOnlyList<ApiDiagnostic> Diagnostics,
    IReadOnlyList<NextAction> NextActions,
    ApiError? Error = null,
    Type? DataType = null) : ICliResult
{
    /// <summary>A successful result carrying a typed payload.</summary>
    public static CliResult Success<T>(
        T data,
        IReadOnlyList<NextAction>? nextActions = null,
        IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(
            CliOutcome.Success,
            data,
            diagnostics ?? Array.Empty<ApiDiagnostic>(),
            nextActions ?? Array.Empty<NextAction>(),
            DataType: typeof(T));

    /// <summary>A failed result carrying a typed payload and one structured refusal.</summary>
    public static CliResult Failure<T>(
        T data,
        ApiError error,
        IReadOnlyList<NextAction>? nextActions = null) =>
        new(
            CliOutcome.Failure,
            data,
            Array.Empty<ApiDiagnostic>(),
            nextActions ?? Array.Empty<NextAction>(),
            error,
            typeof(T));

    /// <summary>A successful result over an untyped payload.</summary>
    public static CliResult Success(
        object? data,
        IReadOnlyList<NextAction>? nextActions = null,
        IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(
            CliOutcome.Success,
            data,
            diagnostics ?? Array.Empty<ApiDiagnostic>(),
            nextActions ?? Array.Empty<NextAction>());

    /// <summary>A failed result over an untyped payload.</summary>
    public static CliResult Failure(
        object? data,
        ApiError error,
        IReadOnlyList<NextAction>? nextActions = null) =>
        new(
            CliOutcome.Failure,
            data,
            Array.Empty<ApiDiagnostic>(),
            nextActions ?? Array.Empty<NextAction>(),
            error);
}
