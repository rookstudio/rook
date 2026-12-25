using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Re.Application.Operations;
using Re.Product.Api;

namespace Re.Application.Api;

/// <summary>The typed result work selects for a hosted operation.</summary>
internal sealed record OperationRunResult<T>(
    OperationStatus Status,
    T? Value,
    ApiError? Error,
    IReadOnlyList<ApiDiagnostic> Diagnostics)
{
    public static OperationRunResult<T> Success(
        T value, IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(OperationStatus.Succeeded, value, null, diagnostics ?? []);

    public static OperationRunResult<T> Failure(
        ApiError error,
        T? value = default,
        IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(OperationStatus.Failed, value, error, diagnostics ?? error.Diagnostics ?? []);

    public static OperationRunResult<T> RecoveryRequired(
        ApiError error,
        T? value = default,
        IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(OperationStatus.RecoveryRequired, value, error, diagnostics ?? error.Diagnostics ?? []);

    public static OperationRunResult<T> Canceled(
        T? value = default,
        ApiError? error = null,
        IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(OperationStatus.Canceled, value, error, diagnostics ?? error?.Diagnostics ?? []);
}

/// <summary>Execution context for one hosted operation: progress, logs, prompts and cancellation.</summary>
public sealed class OperationContext
{
    private readonly OperationCoordinator _coordinator;
    private readonly OperationEntry _entry;

    internal OperationContext(OperationCoordinator coordinator, OperationEntry entry)
    {
        _coordinator = coordinator;
        _entry = entry;
    }

    /// <summary>The host-issued opaque operation id.</summary>
    public string OperationId => _entry.OperationId;

    /// <summary>The operation's cancellation token; cooperative cancellation is explicit only.</summary>
    public CancellationToken CancellationToken { get; internal set; }

    /// <summary>Reports one bounded progress snapshot to watchers and the operation summary.</summary>
    public void ReportProgress(OperationProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        _coordinator.ReportProgress(_entry, progress with
        {
            OperationId = _entry.OperationId,
            Status = OperationStatus.Running,
        });
    }

    /// <summary>Publishes one redacted log line.</summary>
    public void Log(string level, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(level);
        ArgumentNullException.ThrowIfNull(message);
        _coordinator.Log(_entry, level, ApiRedaction.RedactText(message));
    }

    /// <summary>Publishes an informational prompt that needs no answer.</summary>
    public Task ShowAsync(string label, IReadOnlyList<string>? lines = null, CancellationToken ct = default) =>
        PromptAsync(new OperationPrompt(
            string.Empty,
            PromptKind.Show,
            label,
            Lines: lines,
            RequiresAnswer: false), ct);

    /// <summary>Publishes a prompt and waits for a validated answer when one is required.</summary>
    public async Task<PromptAnswer> PromptAsync(
        OperationPrompt prompt,
        CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, CancellationToken);
        return await _coordinator.PromptAsync(_entry, prompt, linked.Token).ConfigureAwait(false);
    }
}

/// <summary>Internal entry state for one hosted operation.</summary>
internal sealed class OperationEntry
{
    public required string OperationId { get; init; }
    public required string IdempotencyKey { get; init; }
    public required string RequestFingerprint { get; init; }
    public required string Title { get; init; }
    public required string Kind { get; init; }
    public required OperationResultContract ResultContract { get; init; }
    public Type ResultType { get; set; } = typeof(object);
    public string? GameId { get; init; }
    public string? TargetId { get; init; }
    public string? ModuleId { get; init; }
    public string CatalogGeneration { get; init; } = string.Empty;
    public string CatalogDigest { get; init; } = string.Empty;
    public DateTimeOffset StartedAt { get; init; }
    public CancellationTokenSource Cancellation { get; } = new();
    public DateTimeOffset? CompletedAt { get; set; }
    public OperationStatus Status { get; set; } = OperationStatus.Pending;
    public double Fraction { get; set; }
    public string? Stage { get; set; }
    public long LastSequence { get; set; }
    public long PromptSequence { get; set; }
    public bool Finished { get; set; }
    public bool Completing { get; set; }
    public ApiError? Error { get; set; }
    public IReadOnlyList<ApiDiagnostic> Diagnostics { get; set; } = [];
    public string? ResultPayload { get; set; }
    public List<OperationEvent> History { get; } = [];
    public List<Channel<OperationEvent>> Subscribers { get; } = [];
    public Dictionary<string, PendingPrompt> PendingPrompts { get; } = new(StringComparer.Ordinal);
    public HashSet<string> AnsweredPrompts { get; } = new(StringComparer.Ordinal);

    /// <summary>Secret answers delivered to waiting continuations, kept only in host memory so
    /// stored/evented text can never echo them. Never persisted or serialized.</summary>
    public List<string> SecretAnswers { get; } = [];
    public TaskCompletionSource<OperationCompletion>? Completion { get; set; }
}

internal sealed record PendingPrompt(
    OperationPrompt Prompt,
    TaskCompletionSource<PromptAnswer> Answer,
    long Sequence);

internal sealed record OperationCompletion(
    OperationStatus Status,
    ApiError? Error,
    IReadOnlyList<ApiDiagnostic> Diagnostics,
    DateTimeOffset CompletedAt);

/// <summary>Hosts typed operations over the single <see cref="IOperationStore"/> truth: the start
/// record is written before work runs, events receive host-monotonic sequences, the terminal
/// state/result/diagnostics and terminal event commit atomically, idempotency and retention survive
/// restart, and interrupted in-flight operations are sealed as <c>RecoveryRequired</c> without
/// replay. Pending prompts, cancellations and subscribers remain host-local memory.</summary>
public sealed class OperationCoordinator : IOperationsApi
{
    /// <summary>Maximum UTF-8 bytes of one redacted operation log line.</summary>
    internal const int MaxLogLineUtf8Bytes = 16 * 1024;

    /// <summary>Maximum pending prompt descriptors included in one operation summary.</summary>
    internal const int MaxPendingPromptsInSummary = 16;

    /// <summary>Maximum JSON-encoded bytes of pending prompt descriptors in one single-operation
    /// summary (including the get, summary and operation-start replies).</summary>
    internal const int MaxPendingPromptSummaryJsonBytes = 32 * 1024;

    /// <summary>Maximum JSON-encoded bytes of pending prompt descriptors shared across all
    /// summaries in one operations page reply, keeping the complete page well inside the daemon
    /// call-frame budget even at the maximum page size.</summary>
    internal const int MaxOperationsPagePendingPromptJsonBytes = 256 * 1024;

    internal const int MaxPendingPromptIdUtf8Bytes = 256;
    internal const int MaxPendingPromptLabelUtf8Bytes = 1024;
    internal const int MaxPendingPromptDefaultTextUtf8Bytes = 4096;
    internal const int MaxPendingPromptLines = 16;
    internal const int MaxPendingPromptLineUtf8Bytes = 1024;
    internal const int MaxPendingPromptOptions = 32;
    internal const int MaxPendingPromptOptionValueUtf8Bytes = 256;
    internal const int MaxPendingPromptOptionLabelUtf8Bytes = 512;

    private const int DefaultRetention = 64;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly SemaphoreSlim _recoveryGate = new(1, 1);
    private readonly Dictionary<string, OperationEntry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _idempotency = new(StringComparer.Ordinal);
    private readonly StateHub _state;
    private readonly IOperationStore _store;
    private readonly TimeProvider _time;
    private readonly int _historyLimit;
    private readonly int _subscriberLimit;
    private readonly int _retention;
    private readonly Channel<PersistenceWork> _persistence;
    private readonly Task _persistenceLoop;
    private long _mutation;
    private bool _recovered;

    /// <summary>Creates a coordinator over the shared state hub and one operation store. The
    /// default in-memory store serves the CLI one-shot runtime; the daemon passes
    /// <see cref="StoreOperationStore"/>.</summary>
    public OperationCoordinator(
        StateHub state,
        IOperationStore? store = null,
        TimeProvider? time = null,
        int historyLimit = 256,
        int subscriberLimit = 128,
        int retention = DefaultRetention)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentOutOfRangeException.ThrowIfLessThan(historyLimit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(subscriberLimit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(retention, 1);
        _state = state;
        _store = store ?? new InMemoryOperationStore();
        _time = time ?? TimeProvider.System;
        _historyLimit = historyLimit;
        _subscriberLimit = subscriberLimit;
        _retention = retention;
        _persistence = Channel.CreateUnbounded<PersistenceWork>(
            new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false,
            });
        _persistenceLoop = Task.Run(ProcessPersistenceAsync);
    }

    /// <summary>Loads the durable store at runtime startup: interrupted in-flight operations are
    /// sealed <c>RecoveryRequired</c> with a terminal event and never replayed; retained terminal
    /// history is restored for exact replay and idempotent duplicates. Safe to call once; repeated
    /// calls are no-ops.</summary>
    public Task RecoverAsync(CancellationToken ct = default) =>
        RecoverCoreAsync(ct, recoveryDiagnostics: null);

    /// <summary>Startup recovery with host-provided kernel/module recovery diagnostics folded into
    /// every sealed interrupted operation row.</summary>
    internal Task RecoverAsync(
        CancellationToken ct,
        IReadOnlyList<ApiDiagnostic>? recoveryDiagnostics) =>
        RecoverCoreAsync(ct, recoveryDiagnostics);

    private async Task RecoverCoreAsync(
        CancellationToken ct,
        IReadOnlyList<ApiDiagnostic>? recoveryDiagnostics)
    {
        await _recoveryGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (_recovered)
                    return;
            }
            var recoveryNotes = ApiRedaction.RedactDiagnostics(recoveryDiagnostics ?? []);
            var inflight = await _store.LoadInflightAsync(ct).ConfigureAwait(false);
            var records = (await _store.QueryAsync(
                    new OperationsQuery(IncludeFinished: true), ct).ConfigureAwait(false))
                .ToDictionary(record => record.OperationId, StringComparer.Ordinal);
            foreach (var record in inflight)
            {
                var events = await _store.LoadEventsAsync(record.OperationId, 0, ct)
                    .ConfigureAwait(false);
                var history = events.ToList();
                var now = _time.GetUtcNow();
                var error = new ApiError(
                    ApiErrorCodes.OperationInterrupted,
                    "The operation was interrupted when the daemon stopped; it requires recovery "
                    + "and was not replayed.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["operationId"] = record.OperationId,
                    });
                var diagnostics = record.Diagnostics
                    .Append(new ApiDiagnostic(
                        ApiErrorCodes.OperationInterrupted,
                        ApiSeverity.Error,
                        error.Message,
                        Details: new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["operationId"] = record.OperationId,
                        }))
                    .Concat(recoveryNotes)
                    .ToArray();
                var sequence = record.LastSequence + 1;
                var terminal = new OperationFinishedEvent(
                    record.OperationId,
                    sequence,
                    now,
                    OperationStatus.RecoveryRequired,
                    error.Message,
                    error,
                    record.ResultContract,
                    diagnostics);
                history.Add(terminal);
                var sealedRecord = record with
                {
                    Status = OperationStatus.RecoveryRequired,
                    CompletedAt = now,
                    LastSequence = sequence,
                    Error = error,
                    Diagnostics = diagnostics,
                    ResultPayload = null,
                };
                await _store.CompleteAsync(
                    sealedRecord, history, terminal, _historyLimit, ct).ConfigureAwait(false);
                records[sealedRecord.OperationId] = sealedRecord;
            }

            var ordered = records.Values
                .OrderBy(record => record.StartedAt)
                .ThenBy(record => record.OperationId, StringComparer.Ordinal)
                .ToArray();
            foreach (var record in ordered)
            {
                var events = await _store.LoadEventsAsync(record.OperationId, 0, ct)
                    .ConfigureAwait(false);
                var entry = FromRecord(record, events);
                lock (_gate)
                {
                    if (!_entries.ContainsKey(entry.OperationId))
                    {
                        _entries[entry.OperationId] = entry;
                        _idempotency.TryAdd(entry.IdempotencyKey, entry.OperationId);
                    }
                }
                await _store.SaveIdempotencyAsync(
                    record.IdempotencyKey, record.OperationId, ct).ConfigureAwait(false);
            }
            lock (_gate)
            {
                TrimRetentionLocked();
                _recovered = true;
            }
            try
            {
                await _store.PruneAsync(_retention, _historyLimit, ct).ConfigureAwait(false);
            }
            catch
            {
                // Recovery/pruning is best effort: recovered terminal rows remain queryable and
                // a later prune or terminal completion can reclaim the retention budget.
            }
        }
        finally
        {
            _recoveryGate.Release();
        }
    }

    /// <summary>Starts one operation or returns the existing operation bound to the same
    /// idempotency key when its request fingerprint and result contract match. A different request
    /// or result type under the same key is refused with <c>operation.id-conflict</c>.</summary>
    internal async Task<OperationHandle<T>> StartAsync<T>(
        string idempotencyKey,
        string requestFingerprint,
        string title,
        string kind,
        Func<OperationContext, CancellationToken, Task<OperationRunResult<T>>> work,
        string? gameId = null,
        string? targetId = null,
        string? moduleId = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestFingerprint);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(work);
        if (!OperationResultContracts.TryGet(typeof(T), out var contract))
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.OperationResultUnsupported,
                "The terminal result type is not a registered operation result contract.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["resultType"] = typeof(T).Name,
                }));
        }
        await _startGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            OperationEntry? existing;
            lock (_gate)
            {
                existing = _idempotency.TryGetValue(idempotencyKey, out var existingId)
                    && _entries.TryGetValue(existingId, out var found)
                    ? found
                    : null;
            }
            if (existing is null)
            {
                var stored = await _store.FindIdempotentAsync(idempotencyKey, ct)
                    .ConfigureAwait(false);
                if (stored is not null)
                {
                    if (!Matches(stored, kind, requestFingerprint, contract))
                        throw Conflict(stored.OperationId, idempotencyKey);
                    if (!stored.IsTerminal)
                    {
                        throw new ApiException(new ApiError(
                            ApiErrorCodes.OperationIdConflict,
                            "The idempotency key belongs to an operation still in flight in the store.",
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["operationId"] = stored.OperationId,
                            }));
                    }
                    var events = await _store.LoadEventsAsync(stored.OperationId, 0, ct)
                        .ConfigureAwait(false);
                    existing = FromRecord(stored, events);
                    lock (_gate)
                    {
                        _entries[existing.OperationId] = existing;
                        _idempotency[existing.IdempotencyKey] = existing.OperationId;
                    }
                }
            }

            if (existing is not null)
            {
                if (!Matches(existing, kind, requestFingerprint, contract))
                    throw Conflict(existing.OperationId, idempotencyKey);
                return CreateHandle<T>(existing, alreadyRunning: true);
            }

            var now = _time.GetUtcNow();
            _ = _state.Snapshot();
            var (catalogGeneration, catalogDigest, _, _) = _state.Catalog();
            var operationId = OperationIds.New();
            var record = new OperationRecord
            {
                OperationId = operationId,
                IdempotencyKey = idempotencyKey,
                RequestFingerprint = requestFingerprint,
                Kind = kind,
                Title = ApiRedaction.RedactText(title),
                ResultContract = contract,
                Status = OperationStatus.Pending,
                StartedAt = now,
                GameId = gameId,
                TargetId = targetId,
                ModuleId = moduleId,
                CatalogGeneration = catalogGeneration,
                CatalogDigest = catalogDigest,
            };
            // Durable start row before any work touches the world.
            await _store.StartAsync(record, ct).ConfigureAwait(false);

            var entry = new OperationEntry
            {
                OperationId = operationId,
                IdempotencyKey = idempotencyKey,
                RequestFingerprint = requestFingerprint,
                Title = record.Title,
                Kind = kind,
                ResultContract = contract,
                ResultType = typeof(T),
                GameId = gameId,
                TargetId = targetId,
                ModuleId = moduleId,
                CatalogGeneration = catalogGeneration,
                CatalogDigest = catalogDigest,
                StartedAt = now,
                Status = OperationStatus.Pending,
                Completion = new TaskCompletionSource<OperationCompletion>(
                    TaskCreationOptions.RunContinuationsAsynchronously),
            };
            lock (_gate)
            {
                _entries[operationId] = entry;
                _idempotency[idempotencyKey] = operationId;
                _mutation++;
            }

            _ = Task.Run(async () =>
            {
                var token = entry.Cancellation.Token;
                var context = new OperationContext(this, entry) { CancellationToken = token };
                OperationRunResult<T> result;
                try
                {
                    result = await work(context, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    result = new OperationRunResult<T>(
                        OperationStatus.Canceled, default, null, []);
                }
                catch (Exception exception)
                {
                    var error = ApiErrorMapper.Map(exception);
                    result = new OperationRunResult<T>(
                        OperationStatus.Failed,
                        default,
                        error,
                        error.Diagnostics ?? []);
                }

                await CompleteAsync(entry, result.Status, result.Value, result.Error, result.Diagnostics)
                    .ConfigureAwait(false);
            });

            return CreateHandle<T>(entry, alreadyRunning: false);
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <summary>Reads the typed terminal outcome for a live or reopened operation, or null when
    /// unknown. Unknown result contracts and live/reopen type mismatches surface as
    /// <c>operation.result-unsupported</c>.</summary>
    public async Task<OperationOutcome<T>?> GetOperationOutcomeAsync<T>(
        string operationId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ct.ThrowIfCancellationRequested();
        OperationEntry? entry;
        lock (_gate)
            _entries.TryGetValue(operationId, out entry);
        if (entry is null)
            return null;
        if (entry.Completion is not null)
        {
            await entry.Completion.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        lock (_gate)
        {
            if (!_entries.ContainsKey(operationId))
                return null;
        }
        return DecodeOutcome<T>(entry);
    }

    /// <summary>Waits for a live operation or reads a retained terminal one and returns the
    /// canonical durable record (redacted error/diagnostics and canonical redacted result
    /// payload) without requiring a generic result type. Unknown or evicted operations return
    /// null. The server uses this to answer typed wire outcome reads without forwarding raw live
    /// in-memory values.</summary>
    public async Task<OperationRecord?> GetOperationOutcomeRecordAsync(
        string operationId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ct.ThrowIfCancellationRequested();
        OperationEntry? entry;
        TaskCompletionSource<OperationCompletion>? completion;
        lock (_gate)
        {
            _entries.TryGetValue(operationId, out entry);
            completion = entry?.Completion;
        }
        if (entry is null)
            return null;
        if (completion is not null)
            await completion.Task.WaitAsync(ct).ConfigureAwait(false);
        lock (_gate)
        {
            return _entries.TryGetValue(operationId, out entry)
                ? RecordLocked(entry)
                : null;
        }
    }

    private static bool Matches(
        OperationEntry entry,
        string kind,
        string requestFingerprint,
        OperationResultContract contract) =>
        string.Equals(entry.Kind, kind, StringComparison.Ordinal)
        && string.Equals(entry.RequestFingerprint, requestFingerprint, StringComparison.Ordinal)
        && entry.ResultContract == contract;

    private static bool Matches(
        OperationRecord record,
        string kind,
        string requestFingerprint,
        OperationResultContract contract) =>
        string.Equals(record.Kind, kind, StringComparison.Ordinal)
        && string.Equals(record.RequestFingerprint, requestFingerprint, StringComparison.Ordinal)
        && record.ResultContract == contract;

    private static ApiException Conflict(string operationId, string idempotencyKey) =>
        new(new ApiError(
            ApiErrorCodes.OperationIdConflict,
            "The idempotency key belongs to a different request or result type.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["operationId"] = operationId,
                ["idempotencyKey"] = idempotencyKey,
            }));

    private OperationHandle<T> CreateHandle<T>(OperationEntry entry, bool alreadyRunning)
    {
        var completion = entry.Completion;
        return new OperationHandle<T>(
            entry.OperationId,
            alreadyRunning,
            ct => WaitOutcomeAsync<T>(entry, completion, ct),
            (after, ct) => WatchOperationAsync(entry.OperationId, after, ct));
    }

    private static async Task<OperationOutcome<T>> WaitOutcomeAsync<T>(
        OperationEntry entry,
        TaskCompletionSource<OperationCompletion>? completion,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (completion is not null)
            await completion.Task.WaitAsync(ct).ConfigureAwait(false);
        // Decode the canonical durable payload so a live completion carries the same redacted
        // typed value as a reopened operation; raw in-memory values never leave the host.
        return DecodeOutcome<T>(entry);
    }

    private static OperationOutcome<T> DecodeOutcome<T>(OperationEntry entry)
    {
        var decoded = OperationResultContracts.TryDeserialize<T>(
            entry.ResultPayload, entry.ResultContract, out var value, out var decodeError);
        if (!decoded && decodeError is not null)
        {
            return WithResultFailure<T>(
                entry.OperationId,
                entry.Status,
                entry.Error,
                entry.Diagnostics,
                decodeError);
        }
        return new OperationOutcome<T>(
            entry.OperationId,
            entry.Status,
            value,
            entry.Error,
            entry.Diagnostics);
    }

    private static OperationOutcome<T> WithResultFailure<T>(
        string operationId,
        OperationStatus status,
        ApiError? existingError,
        IReadOnlyList<ApiDiagnostic> diagnostics,
        ApiError decodeError)
    {
        var merged = diagnostics.ToList();
        merged.Add(new ApiDiagnostic(
            decodeError.Code,
            ApiSeverity.Error,
            decodeError.Message,
            Details: decodeError.Details));
        return new OperationOutcome<T>(
            operationId,
            status == OperationStatus.Succeeded ? OperationStatus.Failed : status,
            default,
            decodeError,
            merged);
    }

    private async Task CompleteAsync(
        OperationEntry entry,
        OperationStatus status,
        object? value,
        ApiError? error,
        IReadOnlyList<ApiDiagnostic> diagnostics)
    {
        string[] secrets;
        lock (_gate)
            secrets = SecretTokens(entry.SecretAnswers);
        var diagnosticsList = diagnostics.ToList();
        string? payload = null;
        if (value is not null)
        {
            if (!OperationResultContracts.TrySerialize(
                    value, entry.ResultType, out payload, out var serializationError)
                && serializationError is not null)
            {
                if (status == OperationStatus.Succeeded)
                {
                    status = OperationStatus.Failed;
                    error = serializationError;
                    value = null;
                }
                else
                {
                    error ??= serializationError;
                }
                diagnosticsList.Add(new ApiDiagnostic(
                    ApiErrorCodes.OperationResultUnserializable,
                    status == OperationStatus.Failed
                        && string.Equals(
                            error?.Code,
                            ApiErrorCodes.OperationResultUnserializable,
                            StringComparison.Ordinal)
                        ? ApiSeverity.Error
                        : ApiSeverity.Warning,
                    serializationError.Message,
                    Details: serializationError.Details));
            }
        }
        if (payload is not null)
        {
            payload = RedactResultPayload(payload, secrets);
            // Redaction replaces each secret (including very short answers) with "***", so it can
            // expand a payload that passed the pre-redaction bound. Enforce the advertised bound on
            // the canonical redacted bytes actually stored and sent back over the wire.
            if (Encoding.UTF8.GetByteCount(payload)
                > OperationResultContracts.MaxTerminalResultBytes)
            {
                var boundError = new ApiError(
                    ApiErrorCodes.OperationResultUnserializable,
                    "The typed operation result could not be serialized for terminal-event replay.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["resultType"] = entry.ResultType.Name,
                        ["reason"] =
                            "The redacted terminal result payload exceeds the "
                            + $"{OperationResultContracts.MaxTerminalResultBytes} byte bound.",
                    });
                if (status == OperationStatus.Succeeded)
                {
                    status = OperationStatus.Failed;
                    error = boundError;
                    value = null;
                }
                else
                {
                    error ??= boundError;
                }
                diagnosticsList.Add(new ApiDiagnostic(
                    ApiErrorCodes.OperationResultUnserializable,
                    status == OperationStatus.Failed
                        && string.Equals(
                            error?.Code,
                            ApiErrorCodes.OperationResultUnserializable,
                            StringComparison.Ordinal)
                        ? ApiSeverity.Error
                        : ApiSeverity.Warning,
                    boundError.Message,
                    Details: boundError.Details));
                payload = null;
            }
        }
        var redactedError = error is null
            ? null
            : RedactSecrets(secrets, ApiRedaction.Redact(error));
        var redactedDiagnostics = RedactSecrets(
            secrets, ApiRedaction.RedactDiagnostics(diagnosticsList));

        OperationRecord record;
        OperationFinishedEvent finished;
        OperationEvent[] history;
        DateTimeOffset completedAt;
        long sequence;
        lock (_gate)
        {
            if (entry.Finished || entry.Completing)
                return;
            entry.Completing = true;
            completedAt = _time.GetUtcNow();
            sequence = entry.LastSequence + 1;
            finished = new OperationFinishedEvent(
                entry.OperationId,
                sequence,
                completedAt,
                status,
                redactedError?.Message,
                redactedError,
                entry.ResultContract,
                redactedDiagnostics);
            var pendingHistory = entry.History.Append(finished).ToList();
            TrimHistoryList(pendingHistory, _historyLimit);
            history = pendingHistory.ToArray();
            record = RecordForTerminal(
                entry, status, completedAt, sequence, payload, redactedError, redactedDiagnostics);
        }

        ApiError? commitError = null;
        try
        {
            await EnqueuePersist(() =>
                _store.CompleteAsync(record, history, finished, _historyLimit))
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // Fail closed: a terminal that could not be persisted is reported as a failure, never
            // silently acked as success. If the write actually committed before surfacing an
            // error (cancellation/transport ambiguity), adopt the durable terminal truth instead.
            commitError = new ApiError(
                ApiErrorCodes.Failed,
                "The operation terminal state could not be persisted.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["operationId"] = entry.OperationId,
                    ["reason"] = ApiRedaction.RedactText(exception.Message),
                });
            try
            {
                var durable = await _store
                    .LoadAsync(entry.OperationId, CancellationToken.None)
                    .ConfigureAwait(false);
                if (durable is { IsTerminal: true }
                    && durable.LastSequence == sequence
                    && durable.Status == status)
                {
                    commitError = null;
                }
            }
            catch
            {
                // Reconciliation is best effort; the original failure remains fail-closed.
            }
        }

        if (commitError is null)
        {
            List<TaskCompletionSource<PromptAnswer>> pending;
            List<Channel<OperationEvent>> subscribers;
            TaskCompletionSource<OperationCompletion>? completion;
            lock (_gate)
            {
                entry.Status = status;
                entry.CompletedAt = completedAt;
                if (status == OperationStatus.Succeeded)
                    entry.Fraction = 1;
                entry.Finished = true;
                entry.Completing = false;
                entry.Error = redactedError;
                entry.Diagnostics = redactedDiagnostics;
                entry.ResultPayload = payload;
                entry.LastSequence = sequence;
                _mutation++;
                pending = entry.PendingPrompts.Values.Select(item => item.Answer).ToList();
                entry.PendingPrompts.Clear();
                entry.AnsweredPrompts.Clear();
                entry.History.Clear();
                entry.History.AddRange(history);
                subscribers = entry.Subscribers.ToList();
                entry.Subscribers.Clear();
                completion = entry.Completion;
                DisposeCancellationLocked(entry);
                TrimRetentionLocked();
            }
            foreach (var prompt in pending)
                prompt.TrySetCanceled();
            // Best-effort retention runs after the terminal commit and before observers wake so
            // existing callers observe the same post-commit retention state; a prune failure is
            // swallowed and never turns the committed success into a failed terminal.
            await PruneBestEffortAsync().ConfigureAwait(false);
            foreach (var channel in subscribers)
            {
                channel.Writer.TryWrite(finished);
                channel.Writer.TryComplete();
            }
            completion?.TrySetResult(new OperationCompletion(
                status, redactedError, redactedDiagnostics, completedAt));
            return;
        }

        // Commit failed: reconcile in-memory state to the typed failure before notifying anyone
        // so callers/watch streams never observe an uncommitted success.
        var failedDiagnostics = redactedDiagnostics
            .Append(new ApiDiagnostic(
                ApiErrorCodes.Failed,
                ApiSeverity.Error,
                commitError.Message,
                Details: commitError.Details))
            .ToArray();
        var failedFinished = new OperationFinishedEvent(
            entry.OperationId,
            sequence,
            completedAt,
            OperationStatus.Failed,
            commitError.Message,
            commitError,
            entry.ResultContract,
            failedDiagnostics);
        List<TaskCompletionSource<PromptAnswer>> failedPending;
        List<Channel<OperationEvent>> failedSubscribers;
        TaskCompletionSource<OperationCompletion>? failedCompletion;
        lock (_gate)
        {
            entry.Status = OperationStatus.Failed;
            entry.CompletedAt = completedAt;
            entry.Finished = true;
            entry.Completing = false;
            entry.Error = commitError;
            entry.Diagnostics = failedDiagnostics;
            entry.ResultPayload = null;
            entry.LastSequence = sequence;
            _mutation++;
            failedPending = entry.PendingPrompts.Values.Select(item => item.Answer).ToList();
            entry.PendingPrompts.Clear();
            entry.AnsweredPrompts.Clear();
            entry.History.Clear();
            foreach (var item in history)
            {
                if (item is OperationFinishedEvent)
                    continue;
                entry.History.Add(item);
            }
            entry.History.Add(failedFinished);
            TrimHistoryLocked(entry);
            failedSubscribers = entry.Subscribers.ToList();
            entry.Subscribers.Clear();
            failedCompletion = entry.Completion;
            DisposeCancellationLocked(entry);
        }
        foreach (var prompt in failedPending)
            prompt.TrySetCanceled();
        foreach (var channel in failedSubscribers)
        {
            channel.Writer.TryWrite(failedFinished);
            channel.Writer.TryComplete();
        }
        failedCompletion?.TrySetResult(new OperationCompletion(
            OperationStatus.Failed, commitError, failedDiagnostics, completedAt));
    }

    private async Task PruneBestEffortAsync()
    {
        try
        {
            await EnqueuePersist(() => _store.PruneAsync(_retention, _historyLimit))
                .ConfigureAwait(false);
        }
        catch
        {
            // Retention pruning is best effort. The terminal commit already succeeded and is the
            // single truth; a prune failure must never publish a synthetic failed terminal.
        }
    }

    private static OperationRecord RecordForTerminal(
        OperationEntry entry,
        OperationStatus status,
        DateTimeOffset completedAt,
        long sequence,
        string? payload,
        ApiError? error,
        IReadOnlyList<ApiDiagnostic> diagnostics) => new()
    {
        OperationId = entry.OperationId,
        IdempotencyKey = entry.IdempotencyKey,
        RequestFingerprint = entry.RequestFingerprint,
        Kind = entry.Kind,
        Title = entry.Title,
        ResultContract = entry.ResultContract,
        Status = status,
        Fraction = status == OperationStatus.Succeeded ? 1 : entry.Fraction,
        Stage = entry.Stage,
        StartedAt = entry.StartedAt,
        CompletedAt = completedAt,
        GameId = entry.GameId,
        TargetId = entry.TargetId,
        ModuleId = entry.ModuleId,
        CatalogGeneration = entry.CatalogGeneration,
        CatalogDigest = entry.CatalogDigest,
        LastSequence = sequence,
        Error = error,
        Diagnostics = diagnostics,
        ResultPayload = payload,
    };

    private static void TrimHistoryList(List<OperationEvent> history, int limit)
    {
        while (history.Count > limit)
            history.RemoveAt(0);
    }

    internal void ReportProgress(OperationEntry entry, OperationProgress progress)
    {
        progress = ApiRedaction.Redact(progress);
        Task persist;
        lock (_gate)
        {
            if (entry.Finished || entry.Completing)
                return;
            progress = RedactProgressSecrets(SecretTokens(entry.SecretAnswers), progress);
            entry.Status = progress.Status;
            entry.Fraction = progress.Fraction;
            entry.Stage = progress.Stage;
            _mutation++;
            var evt = new OperationProgressEvent(
                entry.OperationId,
                ++entry.LastSequence,
                _time.GetUtcNow(),
                progress);
            AppendEventLocked(entry, evt);
            var record = RecordLocked(entry);
            // Enqueue under the gate so persistence order matches the host event sequence and a
            // terminal commit can never overtake an event that is already in history.
            persist = EnqueuePersist(() => _store.AppendEventAsync(record, evt, _historyLimit));
        }
        Observe(persist);
    }

    internal void Log(OperationEntry entry, string level, string message)
    {
        Task persist;
        lock (_gate)
        {
            if (entry.Finished || entry.Completing)
                return;
            var redacted = RedactSecretsText(
                SecretTokens(entry.SecretAnswers), ApiRedaction.RedactText(message));
            redacted = BoundUtf8(redacted, MaxLogLineUtf8Bytes);
            var evt = new OperationLogEvent(
                entry.OperationId,
                ++entry.LastSequence,
                _time.GetUtcNow(),
                level,
                redacted);
            _mutation++;
            AppendEventLocked(entry, evt);
            var record = RecordLocked(entry);
            persist = EnqueuePersist(() => _store.AppendEventAsync(record, evt, _historyLimit));
        }
        Observe(persist);
    }

    private static void Observe(Task task) =>
        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    internal async Task<PromptAnswer> PromptAsync(
        OperationEntry entry,
        OperationPrompt prompt,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        TaskCompletionSource<PromptAnswer>? pending;
        PromptAnswer immediate = new(string.Empty);
        Task persist;
        string promptId;
        lock (_gate)
        {
            if (entry.Finished || entry.Completing)
                throw new ApiException(new ApiError(
                    ApiErrorCodes.OperationFinished,
                    "The operation is no longer accepting prompts."));
            promptId = $"{entry.OperationId}:p{++entry.PromptSequence}";
            var sanitized = ApiRedaction.Redact(prompt with
            {
                PromptId = promptId,
                DefaultText = prompt.Kind == PromptKind.Secret ? null : prompt.DefaultText,
                RequiresAnswer = prompt.RequiresAnswer
                    && prompt.Kind is not (PromptKind.Show or PromptKind.OpenUrl),
            });
            sanitized = RedactPromptSecrets(SecretTokens(entry.SecretAnswers), sanitized);
            if (sanitized.RequiresAnswer)
            {
                pending = new TaskCompletionSource<PromptAnswer>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                entry.PendingPrompts[promptId] = new PendingPrompt(
                    sanitized, pending, entry.PromptSequence);
            }
            else
            {
                pending = null;
                immediate = new PromptAnswer(
                    promptId,
                    sanitized.DefaultConfirmed,
                    sanitized.DefaultText,
                    sanitized.DefaultIndex);
            }
            var evt = new OperationPromptEvent(
                entry.OperationId,
                ++entry.LastSequence,
                _time.GetUtcNow(),
                sanitized);
            _mutation++;
            AppendEventLocked(entry, evt);
            var record = RecordLocked(entry);
            persist = EnqueuePersist(() => _store.AppendEventAsync(record, evt, _historyLimit));
        }

        try
        {
            await persist.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (pending is not null)
        {
            lock (_gate)
                entry.PendingPrompts.Remove(promptId);
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            lock (_gate)
                entry.PendingPrompts.Remove(promptId);
            throw new ApiException(new ApiError(
                ApiErrorCodes.Failed,
                "The prompt event could not be persisted.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["operationId"] = entry.OperationId,
                    ["reason"] = ApiRedaction.RedactText(exception.Message),
                }));
        }

        if (pending is null)
            return immediate;
        try
        {
            return await pending.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
                entry.PendingPrompts.Remove(promptId);
        }
    }

    /// <summary>Every operation still in flight in this coordinator's in-memory ledger. Shutdown
    /// uses this instead of QueryOperationsAsync so a slow external-revision probe cannot block
    /// cancellation, and every row is covered without paging.</summary>
    internal IReadOnlyList<string> ActiveOperationIds()
    {
        lock (_gate)
        {
            return _entries.Values
                .Where(entry => !entry.Finished)
                .OrderByDescending(entry => entry.StartedAt)
                .ThenBy(entry => entry.OperationId, StringComparer.Ordinal)
                .Select(entry => entry.OperationId)
                .ToArray();
        }
    }

    /// <inheritdoc />
    public Task<Page<OperationSummary>> QueryOperationsAsync(
        OperationsQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();
        var snapshot = _state.Snapshot();
        var rows = new List<OperationSummary>();
        long mutation;
        lock (_gate)
        {
            mutation = _mutation;
            var entries = new List<OperationEntry>();
            foreach (var entry in _entries.Values)
            {
                if (!query.IncludeFinished && entry.Finished)
                    continue;
                if (query.Status is { } status && entry.Status != status)
                    continue;
                if (!string.IsNullOrWhiteSpace(query.GameId)
                    && !string.Equals(entry.GameId, query.GameId, StringComparison.Ordinal))
                {
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(query.ModuleId)
                    && !string.Equals(entry.ModuleId, query.ModuleId, StringComparison.Ordinal))
                {
                    continue;
                }
                entries.Add(entry);
            }
            entries.Sort((left, right) =>
            {
                var time = right.StartedAt.CompareTo(left.StartedAt);
                return time != 0
                    ? time
                    : StringComparer.Ordinal.Compare(left.OperationId, right.OperationId);
            });
            var pendingEntries = entries.Count(entry => entry.PendingPrompts.Count > 0);
            var remaining = MaxOperationsPagePendingPromptJsonBytes;
            foreach (var entry in entries)
            {
                var budget = 0;
                if (entry.PendingPrompts.Count > 0 && pendingEntries > 0)
                {
                    budget = Math.Min(
                        MaxPendingPromptSummaryJsonBytes, remaining / pendingEntries);
                    pendingEntries--;
                }
                var summary = Summary(entry, budget, out var used);
                if (entry.PendingPrompts.Count > 0)
                    remaining = Math.Max(0, remaining - used);
                rows.Add(summary);
            }
        }
        var key = EffectPlanner.Fingerprint(
            "operations",
            query.Status?.ToString(),
            query.GameId,
            query.ModuleId,
            query.IncludeFinished.ToString());
        return Task.FromResult(ApiPaging.Slice(
            rows, query.Page, key, snapshot, mutationRevision: mutation));
    }

    /// <inheritdoc />
    public Task<OperationSummary?> GetOperationAsync(
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
            return Task.FromResult(_entries.TryGetValue(operationId, out var entry)
                ? Summary(entry, MaxPendingPromptSummaryJsonBytes, out _)
                : null);
    }

    /// <inheritdoc />
    public IAsyncEnumerable<OperationEvent> WatchOperationAsync(
        string operationId,
        long afterSequence,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        lock (_gate)
        {
            if (!_entries.ContainsKey(operationId))
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.OperationNotFound,
                    $"Operation '{operationId}' is not hosted by this runtime."));
            }
        }
        return WatchCore(operationId, afterSequence, ct);
    }

    private async IAsyncEnumerable<OperationEvent> WatchCore(
        string operationId,
        long afterSequence,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (afterSequence < 0)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.ArgumentInvalid,
                "The replay sequence must not be negative."));
        }

        OperationEvent[] replay;
        Channel<OperationEvent>? channel = null;
        lock (_gate)
        {
            if (!_entries.TryGetValue(operationId, out var entry))
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.OperationNotFound,
                    $"Operation '{operationId}' is not hosted by this runtime."));
            }
            var earliest = entry.History.Count > 0
                ? entry.History[0].Sequence
                : entry.LastSequence + 1;
            if (entry.History.Count > 0 && afterSequence < earliest - 1)
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.OperationResyncRequired,
                    "The requested replay position is older than retained operation history.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["earliestSequence"] = earliest.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["lastSequence"] = entry.LastSequence.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    }));
            }
            replay = entry.History.Where(item => item.Sequence > afterSequence).ToArray();
            if (!entry.Finished)
            {
                channel = Channel.CreateBounded<OperationEvent>(
                    new BoundedChannelOptions(_subscriberLimit)
                    {
                        SingleReader = true,
                        SingleWriter = false,
                        FullMode = BoundedChannelFullMode.DropOldest,
                        AllowSynchronousContinuations = false,
                    });
                entry.Subscribers.Add(channel);
            }
        }

        try
        {
            foreach (var item in replay)
                yield return item;
            if (channel is null)
                yield break;
            await foreach (var item in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                yield return item;
        }
        finally
        {
            if (channel is not null)
            {
                lock (_gate)
                {
                    if (_entries.TryGetValue(operationId, out var entry))
                        entry.Subscribers.Remove(channel);
                }
            }
        }
    }

    /// <inheritdoc />
    public Task<CancelResult> CancelOperationAsync(
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ct.ThrowIfCancellationRequested();
        CancellationTokenSource cancellation;
        List<TaskCompletionSource<PromptAnswer>>? pending = null;
        lock (_gate)
        {
            if (!_entries.TryGetValue(operationId, out var entry))
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.OperationNotFound,
                    $"Operation '{operationId}' is not hosted by this runtime."));
            }
            if (entry.Finished || entry.Completing)
            {
                return Task.FromResult(new CancelResult(
                    false,
                    ApiErrorCodes.OperationFinished,
                    "The operation already reached a terminal state."));
            }
            cancellation = entry.Cancellation;
            if (entry.PendingPrompts.Count > 0)
            {
                pending = entry.PendingPrompts.Values
                    .Select(item => item.Answer)
                    .ToList();
                entry.PendingPrompts.Clear();
            }
            _mutation++;
        }
        BeginCancel(cancellation);
        if (pending is not null)
        {
            foreach (var item in pending)
                item.TrySetCanceled();
        }
        return Task.FromResult(new CancelResult(true));
    }

    private static void BeginCancel(CancellationTokenSource cancellation)
    {
        try
        {
            // CancelAsync queues registered callbacks asynchronously; never await it on a request
            // or shutdown path so a blocking callback cannot stall cancellation callers.
            var task = cancellation.CancelAsync();
            if (!task.IsCompleted)
            {
                _ = task.ContinueWith(
                    static completed => _ = completed.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted
                        | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
        catch (ObjectDisposedException)
        {
            // The operation reached its terminal state and released its cancellation source.
        }
    }

    private static void DisposeCancellationLocked(OperationEntry entry)
    {
        try
        {
            entry.Cancellation.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <inheritdoc />
    public Task<PromptAnswerResult> AnswerPromptAsync(
        string operationId,
        PromptAnswer answer,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(answer);
        ct.ThrowIfCancellationRequested();
        TaskCompletionSource<PromptAnswer> completion;
        lock (_gate)
        {
            if (!_entries.TryGetValue(operationId, out var entry))
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.OperationNotFound,
                    $"Operation '{operationId}' is not hosted by this runtime."));
            }
            if (entry.Finished || entry.Completing)
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.OperationFinished,
                    "The operation already ended; the prompt is stale.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["promptId"] = answer.PromptId ?? string.Empty,
                    }));
            }
            if (!entry.PendingPrompts.TryGetValue(answer.PromptId ?? string.Empty, out var pending))
            {
                var stale = entry.AnsweredPrompts.Contains(answer.PromptId ?? string.Empty);
                throw new ApiException(new ApiError(
                    stale ? ApiErrorCodes.PromptStale : ApiErrorCodes.PromptNotFound,
                    stale
                        ? "The prompt was already answered."
                        : "No prompt with that id is waiting on this operation.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["promptId"] = answer.PromptId ?? string.Empty,
                    }));
            }
            ValidateAnswer(pending.Prompt, answer);
            entry.PendingPrompts.Remove(pending.Prompt.PromptId);
            entry.AnsweredPrompts.Add(pending.Prompt.PromptId);
            if (pending.Prompt.Kind == PromptKind.Secret && answer.Text is { Length: > 0 } secret)
                entry.SecretAnswers.Add(secret);
            _mutation++;
            completion = pending.Answer;
        }
        completion.TrySetResult(answer);
        return Task.FromResult(new PromptAnswerResult(true));
    }

    private static void ValidateAnswer(OperationPrompt prompt, PromptAnswer answer)
    {
        var valid = prompt.Kind switch
        {
            PromptKind.Confirm => answer.Confirmed is not null,
            PromptKind.Select => answer.SelectedIndex is { } index
                && prompt.Options is { Count: > 0 } options
                && index >= 0 && index < options.Count,
            PromptKind.Text => answer.Text is { Length: <= 4096 },
            PromptKind.Secret => answer.Text is { Length: <= 4096 },
            _ => false,
        };
        if (!valid)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.PromptInvalidAnswer,
                "The answer does not satisfy the prompt kind or bounds.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["promptId"] = prompt.PromptId,
                    ["kind"] = prompt.Kind.ToString().ToLowerInvariant(),
                }));
        }
    }

    private void AppendEventLocked(OperationEntry entry, OperationEvent evt)
    {
        entry.History.Add(evt);
        TrimHistoryLocked(entry);
        foreach (var subscriber in entry.Subscribers)
            subscriber.Writer.TryWrite(evt);
    }

    private void TrimHistoryLocked(OperationEntry entry)
    {
        while (entry.History.Count > _historyLimit)
            entry.History.RemoveAt(0);
    }

    private void TrimRetentionLocked()
    {
        var finished = _entries.Values
            .Where(entry => entry.Finished)
            .OrderBy(entry => entry.CompletedAt ?? DateTimeOffset.MinValue)
            .ThenBy(entry => entry.StartedAt)
            .ThenBy(entry => entry.OperationId, StringComparer.Ordinal)
            .ToArray();
        var overflow = finished.Length - _retention;
        for (var index = 0; index < overflow; index++)
        {
            var evicted = finished[index];
            _entries.Remove(evicted.OperationId);
            DisposeCancellationLocked(evicted);
            if (_idempotency.TryGetValue(evicted.IdempotencyKey, out var bound)
                && string.Equals(bound, evicted.OperationId, StringComparison.Ordinal))
            {
                _idempotency.Remove(evicted.IdempotencyKey);
            }
        }
    }

    private static OperationRecord RecordLocked(OperationEntry entry) => new()
    {
        OperationId = entry.OperationId,
        IdempotencyKey = entry.IdempotencyKey,
        RequestFingerprint = entry.RequestFingerprint,
        Kind = entry.Kind,
        Title = entry.Title,
        ResultContract = entry.ResultContract,
        Status = entry.Status,
        Fraction = entry.Fraction,
        Stage = entry.Stage,
        StartedAt = entry.StartedAt,
        CompletedAt = entry.CompletedAt,
        GameId = entry.GameId,
        TargetId = entry.TargetId,
        ModuleId = entry.ModuleId,
        CatalogGeneration = entry.CatalogGeneration,
        CatalogDigest = entry.CatalogDigest,
        LastSequence = entry.LastSequence,
        Error = entry.Error,
        Diagnostics = entry.Diagnostics,
        ResultPayload = entry.ResultPayload,
    };

    private static OperationEntry FromRecord(
        OperationRecord record, IReadOnlyList<OperationEvent> events)
    {
        var entry = new OperationEntry
        {
            OperationId = record.OperationId,
            IdempotencyKey = record.IdempotencyKey,
            RequestFingerprint = record.RequestFingerprint,
            Title = record.Title,
            Kind = record.Kind,
            ResultContract = record.ResultContract,
            GameId = record.GameId,
            TargetId = record.TargetId,
            ModuleId = record.ModuleId,
            CatalogGeneration = record.CatalogGeneration,
            CatalogDigest = record.CatalogDigest,
            StartedAt = record.StartedAt,
            CompletedAt = record.CompletedAt,
            Status = record.Status,
            Fraction = record.Fraction,
            Stage = record.Stage,
            LastSequence = record.LastSequence,
            Finished = record.IsTerminal,
            Error = record.Error,
            Diagnostics = record.Diagnostics,
            ResultPayload = record.ResultPayload,
        };
        if (OperationResultContracts.TryResolveType(record.ResultContract, out var resultType))
            entry.ResultType = resultType;
        entry.History.AddRange(events);
        return entry;
    }

    private static string[] SecretTokens(IEnumerable<string> secrets) =>
        secrets
            .Where(secret => !string.IsNullOrEmpty(secret))
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(secret => secret.Length)
            .ToArray();

    private static string RedactSecretsText(IReadOnlyList<string> secrets, string text)
    {
        if (secrets.Count == 0 || string.IsNullOrEmpty(text))
            return text;
        foreach (var secret in secrets)
            text = text.Replace(secret, "***", StringComparison.Ordinal);
        return text;
    }

    private static string BoundUtf8(string value, int maxBytes)
    {
        if (value.Length == 0 || Encoding.UTF8.GetByteCount(value) <= maxBytes)
            return value;
        var bytes = 0;
        var index = 0;
        while (index < value.Length)
        {
            var pair = char.IsHighSurrogate(value[index])
                && index + 1 < value.Length
                && char.IsLowSurrogate(value[index + 1]);
            var size = pair
                ? 4
                : value[index] < 0x80
                    ? 1
                    : value[index] < 0x800
                        ? 2
                        : 3;
            if (bytes + size > maxBytes)
                break;
            bytes += size;
            index += pair ? 2 : 1;
        }
        return value[..index];
    }

    /// <summary>Redacts only JSON string values in a canonical terminal payload, preserving every
    /// object/array token, property name (including duplicates), boolean, number and null token.
    /// No reflection serializer is used; the reader/writer are Utf8JsonReader/Utf8JsonWriter.</summary>
    private static string RedactResultPayload(string payload, IReadOnlyList<string> secrets)
    {
        if (secrets.Count == 0 || string.IsNullOrEmpty(payload))
            return payload;
        var bytes = Encoding.UTF8.GetBytes(payload);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
        });
        using var stream = new MemoryStream(bytes.Length);
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = false,
            SkipValidation = false,
        }))
        {
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                        writer.WriteStartObject();
                        break;
                    case JsonTokenType.EndObject:
                        writer.WriteEndObject();
                        break;
                    case JsonTokenType.StartArray:
                        writer.WriteStartArray();
                        break;
                    case JsonTokenType.EndArray:
                        writer.WriteEndArray();
                        break;
                    case JsonTokenType.PropertyName:
                        writer.WritePropertyName(reader.GetString()!);
                        break;
                    case JsonTokenType.String:
                        writer.WriteStringValue(
                            RedactSecretsText(secrets, reader.GetString()!));
                        break;
                    case JsonTokenType.Number:
                        writer.WriteRawValue(reader.ValueSpan, skipInputValidation: true);
                        break;
                    case JsonTokenType.True:
                        writer.WriteBooleanValue(true);
                        break;
                    case JsonTokenType.False:
                        writer.WriteBooleanValue(false);
                        break;
                    case JsonTokenType.Null:
                        writer.WriteNullValue();
                        break;
                    default:
                        throw new JsonException(
                            $"Unexpected JSON token '{reader.TokenType}' in a result payload.");
                }
            }
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static IReadOnlyDictionary<string, string>? RedactSecrets(
        IReadOnlyList<string> secrets, IReadOnlyDictionary<string, string>? details)
    {
        if (details is null || secrets.Count == 0)
            return details;
        var result = new Dictionary<string, string>(details.Count, StringComparer.Ordinal);
        foreach (var pair in details)
            result[pair.Key] = RedactSecretsText(secrets, pair.Value);
        return result;
    }

    private static ApiError RedactSecrets(IReadOnlyList<string> secrets, ApiError error)
    {
        if (secrets.Count == 0)
            return error;
        return error with
        {
            Message = RedactSecretsText(secrets, error.Message),
            Details = RedactSecrets(secrets, error.Details),
            Diagnostics = error.Diagnostics?.Select(item => RedactSecrets(secrets, item)).ToArray(),
        };
    }

    private static ApiDiagnostic RedactSecrets(IReadOnlyList<string> secrets, ApiDiagnostic diagnostic)
    {
        if (secrets.Count == 0)
            return diagnostic;
        return diagnostic with
        {
            Message = RedactSecretsText(secrets, diagnostic.Message),
            Hint = diagnostic.Hint is null ? null : RedactSecretsText(secrets, diagnostic.Hint),
            Details = RedactSecrets(secrets, diagnostic.Details),
            Actions = diagnostic.Actions?.Select(action => action with
            {
                Subject = action.Subject is null
                    ? null
                    : RedactSecretsText(secrets, action.Subject),
                Parameters = RedactSecrets(secrets, action.Parameters),
            }).ToArray(),
        };
    }

    private static IReadOnlyList<ApiDiagnostic> RedactSecrets(
        IReadOnlyList<string> secrets, IReadOnlyList<ApiDiagnostic> diagnostics) =>
        secrets.Count == 0
            ? diagnostics
            : diagnostics.Select(item => RedactSecrets(secrets, item)).ToArray();

    private static OperationProgress RedactProgressSecrets(
        IReadOnlyList<string> secrets, OperationProgress progress)
    {
        if (secrets.Count == 0)
            return progress;
        return progress with
        {
            StageKey = progress.StageKey is null
                ? null
                : RedactSecretsText(secrets, progress.StageKey),
            Stage = progress.Stage is null ? null : RedactSecretsText(secrets, progress.Stage),
            CurrentItem = progress.CurrentItem is null
                ? null
                : RedactSecretsText(secrets, progress.CurrentItem),
            Summary = progress.Summary is null
                ? null
                : RedactSecretsText(secrets, progress.Summary),
        };
    }

    private static OperationPrompt RedactPromptSecrets(
        IReadOnlyList<string> secrets, OperationPrompt prompt)
    {
        if (secrets.Count == 0)
            return prompt;
        return prompt with
        {
            Label = RedactSecretsText(secrets, prompt.Label),
            DefaultText = prompt.DefaultText is null
                ? null
                : RedactSecretsText(secrets, prompt.DefaultText),
            Lines = prompt.Lines?.Select(line => RedactSecretsText(secrets, line)).ToArray(),
            Options = prompt.Options?.Select(option => option with
            {
                Value = RedactSecretsText(secrets, option.Value),
                Label = RedactSecretsText(secrets, option.Label),
            }).ToArray(),
        };
    }

    private OperationSummary Summary(
        OperationEntry entry, int pendingPromptJsonBytes, out int pendingPromptBytesUsed)
    {
        var pendingPrompts = PendingPromptsForSummary(
            entry,
            pendingPromptJsonBytes,
            out var truncated,
            out pendingPromptBytesUsed);
        return new OperationSummary(
            entry.OperationId,
            entry.Title,
            entry.Kind,
            entry.Status,
            entry.Fraction,
            entry.Stage,
            entry.StartedAt,
            entry.CompletedAt,
            entry.LastSequence,
            entry.GameId,
            entry.TargetId,
            entry.ModuleId,
            entry.ResultContract,
            entry.IdempotencyKey,
            entry.CatalogGeneration,
            entry.Error?.Code,
            entry.Error,
            entry.Diagnostics)
        {
            PendingPrompts = pendingPrompts,
            PendingPromptsTruncated = truncated,
        };
    }

    private IReadOnlyList<OperationPrompt> PendingPromptsForSummary(
        OperationEntry entry,
        int maxJsonBytes,
        out bool truncated,
        out int usedBytes)
    {
        truncated = false;
        usedBytes = 0;
        if (entry.PendingPrompts.Count == 0)
            return [];
        if (maxJsonBytes <= 0)
        {
            truncated = true;
            return [];
        }
        var secrets = SecretTokens(entry.SecretAnswers);
        var prompts = new List<OperationPrompt>(
            Math.Min(entry.PendingPrompts.Count, MaxPendingPromptsInSummary));
        var remaining = maxJsonBytes;
        foreach (var pending in entry.PendingPrompts.Values.OrderBy(item => item.Sequence))
        {
            if (prompts.Count >= MaxPendingPromptsInSummary)
            {
                truncated = true;
                break;
            }
            var redacted = RedactPromptSecrets(secrets, ApiRedaction.Redact(pending.Prompt));
            var bounded = BoundPendingPrompt(redacted, out var fieldTruncated);
            if (remaining <= 0)
            {
                truncated = true;
                break;
            }
            var fitted = FitPendingPromptJson(bounded, remaining, out var fitTruncated);
            if (fitted is null)
            {
                truncated = true;
                break;
            }
            // Never replace a complete permission prompt with an approvable partial scope.
            if (redacted.IsModuleAccess && (fieldTruncated || fitTruncated))
            {
                truncated = true;
                continue;
            }
            var bytes = JsonPromptBytes(fitted);
            if (bytes > remaining)
            {
                truncated = true;
                break;
            }
            prompts.Add(fitted);
            usedBytes += bytes;
            remaining -= bytes;
            if (fieldTruncated || fitTruncated)
                truncated = true;
        }
        if (!truncated && prompts.Count < entry.PendingPrompts.Count)
            truncated = true;
        return prompts;
    }

    private static OperationPrompt BoundPendingPrompt(OperationPrompt prompt, out bool truncated)
    {
        truncated = false;
        var promptId = prompt.PromptId ?? string.Empty;
        var boundedPromptId = BoundUtf8(promptId, MaxPendingPromptIdUtf8Bytes);
        if (!string.Equals(boundedPromptId, promptId, StringComparison.Ordinal))
            truncated = true;
        var label = prompt.Label ?? string.Empty;
        var boundedLabel = BoundUtf8(label, MaxPendingPromptLabelUtf8Bytes);
        if (!string.Equals(boundedLabel, label, StringComparison.Ordinal))
            truncated = true;
        var options = prompt.Options is null
            ? null
            : BoundOptions(prompt.Options, ref truncated);
        var defaultIndex = prompt.DefaultIndex;
        if (defaultIndex is { } index
            && (options is null || index < 0 || index >= options.Length))
        {
            defaultIndex = null;
            truncated = true;
        }
        var lines = prompt.Lines is null
            ? null
            : BoundLines(prompt.Lines, ref truncated);
        string? defaultText = null;
        if (prompt.Kind != PromptKind.Secret && prompt.DefaultText is not null)
        {
            defaultText = BoundUtf8(
                prompt.DefaultText, MaxPendingPromptDefaultTextUtf8Bytes);
            if (!string.Equals(defaultText, prompt.DefaultText, StringComparison.Ordinal))
                truncated = true;
        }
        return prompt with
        {
            PromptId = boundedPromptId,
            Label = boundedLabel,
            DefaultText = defaultText,
            Options = options,
            DefaultIndex = defaultIndex,
            Lines = lines,
            RequiresAnswer = prompt.RequiresAnswer
                && prompt.Kind is not (PromptKind.Show or PromptKind.OpenUrl),
        };
    }

    private static PromptOption[] BoundOptions(
        IReadOnlyList<PromptOption> options, ref bool truncated)
    {
        if (options.Count > MaxPendingPromptOptions)
            truncated = true;
        var bounded = new List<PromptOption>(
            Math.Min(options.Count, MaxPendingPromptOptions));
        foreach (var option in options.Take(MaxPendingPromptOptions))
        {
            if (option is null)
            {
                truncated = true;
                continue;
            }
            var value = option.Value ?? string.Empty;
            var boundedValue = BoundUtf8(value, MaxPendingPromptOptionValueUtf8Bytes);
            if (!string.Equals(boundedValue, value, StringComparison.Ordinal))
                truncated = true;
            var label = option.Label ?? string.Empty;
            var boundedLabel = BoundUtf8(label, MaxPendingPromptOptionLabelUtf8Bytes);
            if (!string.Equals(boundedLabel, label, StringComparison.Ordinal))
                truncated = true;
            bounded.Add(new PromptOption(boundedValue, boundedLabel));
        }
        return bounded.ToArray();
    }

    private static string[] BoundLines(
        IReadOnlyList<string> lines, ref bool truncated)
    {
        if (lines.Count > MaxPendingPromptLines)
            truncated = true;
        var bounded = new List<string>(Math.Min(lines.Count, MaxPendingPromptLines));
        foreach (var line in lines.Take(MaxPendingPromptLines))
        {
            var text = line ?? string.Empty;
            var boundedLine = BoundUtf8(text, MaxPendingPromptLineUtf8Bytes);
            if (!string.Equals(boundedLine, text, StringComparison.Ordinal))
                truncated = true;
            bounded.Add(boundedLine);
        }
        return bounded.ToArray();
    }

    private static OperationPrompt? FitPendingPromptJson(
        OperationPrompt prompt, int maxJsonBytes, out bool truncated)
    {
        truncated = false;
        if (maxJsonBytes <= 0)
            return null;
        if (JsonPromptBytes(prompt) <= maxJsonBytes)
            return prompt;
        truncated = true;
        var reduced = prompt with { Lines = null, Options = null, DefaultIndex = null };
        if (JsonPromptBytes(reduced) <= maxJsonBytes)
            return reduced;
        if (reduced.DefaultText is not null)
        {
            reduced = reduced with { DefaultText = null };
            if (JsonPromptBytes(reduced) <= maxJsonBytes)
                return reduced;
        }
        var emptyLabel = reduced with { Label = string.Empty };
        if (JsonPromptBytes(emptyLabel) > maxJsonBytes)
            return null;
        var label = reduced.Label ?? string.Empty;
        var boundaries = new List<int> { 0 };
        for (var index = 0; index < label.Length; index++)
        {
            if (char.IsHighSurrogate(label[index])
                && index + 1 < label.Length
                && char.IsLowSurrogate(label[index + 1]))
            {
                index++;
            }
            boundaries.Add(index + 1);
        }
        var low = 0;
        var high = boundaries.Count - 1;
        while (low < high)
        {
            var mid = low + (high - low + 1) / 2;
            var candidate = reduced with { Label = label[..boundaries[mid]] };
            if (JsonPromptBytes(candidate) <= maxJsonBytes)
                low = mid;
            else
                high = mid - 1;
        }
        return reduced with { Label = label[..boundaries[low]] };
    }

    private static int JsonPromptBytes(OperationPrompt prompt) =>
        OperationPromptJsonBounds.EncodedBytes(prompt);

    private Task EnqueuePersist(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_persistence.Writer.TryWrite(new PersistenceWork(action, completion)))
            completion.TrySetException(new InvalidOperationException("The operation store queue closed."));
        return completion.Task;
    }

    private async Task ProcessPersistenceAsync()
    {
        await foreach (var work in _persistence.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                await work.Action().ConfigureAwait(false);
                work.Completion.TrySetResult();
            }
            catch (Exception exception)
            {
                work.Completion.TrySetException(exception);
            }
        }
    }

    private sealed record PersistenceWork(
        Func<Task> Action,
        TaskCompletionSource Completion);
}
