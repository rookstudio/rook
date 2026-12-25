using System.Text.Json.Serialization;
using Re.Accounts;
using Re.Application;
using Re.Product;

namespace Re.Product.Api;

/// <summary>Query for accounts and optional consumer bindings.</summary>
public sealed record AccountsQuery(bool IncludeBindings = false, string? ConsumerId = null);

/// <summary>Non-secret account list plus the installed providers and current selection.</summary>
public sealed record AccountsState(
    IReadOnlyList<AccountSummary> Accounts,
    IReadOnlyList<LauncherAccountProvider> Providers,
    string? SelectedAccountId,
    IReadOnlyList<AccountBinding>? Bindings)
{
    /// <summary>The catalog generation this snapshot was read from.</summary>
    public string CatalogGeneration { get; init; } = string.Empty;

    /// <summary>The state revision this snapshot was read from.</summary>
    public long StateRevision { get; init; }

    /// <summary>The daemon boot epoch this snapshot was read from.</summary>
    public string DaemonEpoch { get; init; } = string.Empty;
}

/// <summary>Input for an interactive or local account sign-in.</summary>
public sealed record AccountLoginCommand(
    string Provider,
    string? Name = null,
    string? UsernameHint = null);

/// <summary>Typed sign-in outcome; contains only non-secret account metadata.</summary>
public sealed record AccountLoginOutcome(
    AccountSummary Account,
    bool Selected);

/// <summary>Typed refresh outcome.</summary>
public sealed record AccountRefreshOutcome(
    AccountSummary Account,
    bool CredentialsRotated,
    bool OldCredentialCleanupPending);

/// <summary>Typed account removal outcome.</summary>
public sealed record AccountRemoveOutcome(
    string AccountId,
    bool Removed);

/// <summary>Non-secret accounts and bindings.</summary>
public interface IAccountsApi
{
    /// <summary>Reads non-secret account metadata and installed providers.</summary>
    Task<AccountsState> QueryAccountsAsync(
        AccountsQuery? query = null, CancellationToken ct = default);

    /// <summary>Lists explicit consumer bindings with bounded paging.</summary>
    Task<Page<AccountBinding>> QueryAccountBindingsAsync(
        string? consumerId = null, PageRequest? page = null, CancellationToken ct = default);

    /// <summary>Selects an account for one consumer after explicit single-step write consent.</summary>
    Task<AccountBinding> SetAccountBindingAsync(
        string consumerId, string accountId, ConsentGrant consent, CancellationToken ct = default);

    /// <summary>Runs one provider sign-in as an operation with typed prompts after explicit
    /// single-step write, network and secret consent.</summary>
    Task<OperationHandle<AccountLoginOutcome>> StartLoginAsync(
        AccountLoginCommand command,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default);

    /// <summary>Refreshes one account's credential as an operation after explicit single-step
    /// write, network and secret consent.</summary>
    Task<OperationHandle<AccountRefreshOutcome>> RefreshAccountAsync(
        string accountId,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default);

    /// <summary>Removes one account and its credentials after explicit delete consent.</summary>
    Task<OperationHandle<AccountRemoveOutcome>> RemoveAccountAsync(
        string accountId, ConsentGrant consent, string? idempotencyKey = null, CancellationToken ct = default);
}

/// <summary>One operation hosted by this runtime, without presentation text. The coordinator's
/// operation store is the single truth; durable retention and terminal recovery are store-owned.</summary>
public sealed record OperationSummary(
    string OperationId,
    string Title,
    string Kind,
    OperationStatus Status,
    double Fraction,
    string? Stage,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    long LastSequence,
    string? GameId = null,
    string? TargetId = null,
    string? ModuleId = null,
    OperationResultContract? ResultContract = null,
    string? IdempotencyKey = null,
    string? CatalogGeneration = null,
    string? ErrorCode = null,
    ApiError? Error = null,
    IReadOnlyList<ApiDiagnostic>? Diagnostics = null)
{
    /// <summary>Redacted, bounded descriptors of prompts that currently require an answer on
    /// this operation. The live coordinator ledger is authoritative, so this list survives event
    /// history trimming and clears as soon as a prompt is answered, the operation cancels or ends,
    /// or a restart seals an interrupted operation. Secret prompt defaults are never included and
    /// secret answers already supplied are redacted from every descriptor. Fields and the list
    /// are bounded by JSON-encoded byte budgets shared across query pages; when bounds clip or
    /// omit descriptors, <see cref="PendingPromptsTruncated"/> is true.</summary>
    public IReadOnlyList<OperationPrompt>? PendingPrompts { get; init; }

    /// <summary>True when pending prompt descriptors were clipped, shortened or omitted by the
    /// count or JSON-encoded byte bounds, including a shared query-page budget. The caller can
    /// re-read a single operation for the bounded single-summary projection.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PendingPromptsTruncated { get; init; }
}

/// <summary>Query the host's hosted operations.</summary>
public sealed record OperationsQuery(
    OperationStatus? Status = null,
    string? GameId = null,
    string? ModuleId = null,
    bool IncludeFinished = true,
    PageRequest? Page = null);

/// <summary>Result of an explicit cooperative cancellation request.</summary>
public sealed record CancelResult(bool Accepted, string? Code = null, string? Message = null);

/// <summary>Result of answering a pending operation prompt.</summary>
public sealed record PromptAnswerResult(bool Accepted);

/// <summary>One typed progress event with a per-operation monotonic sequence.</summary>
public sealed record OperationProgressEvent(
    string OperationId,
    long Sequence,
    DateTimeOffset At,
    OperationProgress Progress) : OperationEvent(OperationId, Sequence, At);

/// <summary>One bounded log line emitted by an operation.</summary>
public sealed record OperationLogEvent(
    string OperationId,
    long Sequence,
    DateTimeOffset At,
    string Level,
    string Message) : OperationEvent(OperationId, Sequence, At);

/// <summary>One prompt an operation is waiting for; secret answers never appear in events.</summary>
public sealed record OperationPromptEvent(
    string OperationId,
    long Sequence,
    DateTimeOffset At,
    OperationPrompt Prompt) : OperationEvent(OperationId, Sequence, At);

/// <summary>The terminal event of one operation. It carries the stable result-contract identity and
/// never a JSON blob: the coordinator stores the canonical typed payload once in the ledger and
/// transport layers serialize typed results through their closed source-generated codecs.</summary>
public sealed record OperationFinishedEvent(
    string OperationId,
    long Sequence,
    DateTimeOffset At,
    OperationStatus Status,
    string? Summary,
    ApiError? Error,
    OperationResultContract? ResultContract,
    IReadOnlyList<ApiDiagnostic> Diagnostics) : OperationEvent(OperationId, Sequence, At);

/// <summary>Base type of every operation stream event.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(OperationProgressEvent), "progress")]
[JsonDerivedType(typeof(OperationLogEvent), "log")]
[JsonDerivedType(typeof(OperationPromptEvent), "prompt")]
[JsonDerivedType(typeof(OperationFinishedEvent), "finished")]
public abstract record OperationEvent(
    string OperationId,
    long Sequence,
    DateTimeOffset At);

/// <summary>Typed prompts an operation can wait on.</summary>
public enum PromptKind
{
    /// <summary>Ask for yes/no confirmation.</summary>
    Confirm,
    /// <summary>Choose one option.</summary>
    Select,
    /// <summary>Enter plain text.</summary>
    Text,
    /// <summary>Enter a secret redacted from logs and history.</summary>
    Secret,
    /// <summary>Open a URI.</summary>
    OpenUrl,
    /// <summary>Show informational lines.</summary>
    Show,
}

/// <summary>One selectable option in a <see cref="PromptKind.Select"/> prompt.</summary>
public sealed record PromptOption(string Value, string Label);

/// <summary>A typed prompt an operation waits for. <see cref="PromptKind.Show"/> and
/// <see cref="PromptKind.OpenUrl"/> are informational and are always emitted with
/// <see cref="RequiresAnswer"/> false, regardless of the value supplied here.</summary>
public sealed record OperationPrompt(
    string PromptId,
    PromptKind Kind,
    string Label,
    string? DefaultText = null,
    bool DefaultConfirmed = false,
    IReadOnlyList<PromptOption>? Options = null,
    int? DefaultIndex = null,
    IReadOnlyList<string>? Lines = null,
    bool RequiresAnswer = true)
{
    /// <summary>Package access prompt. Each line contains a heading and its newline-separated scope.</summary>
    public bool IsModuleAccess { get; init; }
}

/// <summary>One answer to a pending prompt.</summary>
public sealed record PromptAnswer(
    string PromptId,
    bool? Confirmed = null,
    string? Text = null,
    int? SelectedIndex = null);

/// <summary>Operation queries, event replay, prompts and cancellation.</summary>
public interface IOperationsApi
{
    /// <summary>Lists hosted operations with bounded paging.</summary>
    Task<Page<OperationSummary>> QueryOperationsAsync(
        OperationsQuery query, CancellationToken ct = default);

    /// <summary>Reads one operation summary or null when it is unknown.</summary>
    Task<OperationSummary?> GetOperationAsync(
        string operationId, CancellationToken ct = default);

    /// <summary>Replays retained operation events after the given sequence and tails live events.</summary>
    IAsyncEnumerable<OperationEvent> WatchOperationAsync(
        string operationId, long afterSequence, CancellationToken ct = default);

    /// <summary>Requests cooperative cancellation; cleanup runs and the terminal state and history
    /// commit to the operation store once cleanup completes. Disconnecting never cancels work.</summary>
    Task<CancelResult> CancelOperationAsync(
        string operationId, CancellationToken ct = default);

    /// <summary>Answers one pending prompt after validating the operation and prompt id.</summary>
    Task<PromptAnswerResult> AnswerPromptAsync(
        string operationId, PromptAnswer answer, CancellationToken ct = default);

    /// <summary>Reads the typed terminal outcome for a hosted or retained operation, waiting for
    /// completion while live and decoding the canonical persisted payload when reopened. Unknown
    /// operations return null; contract/type mismatches fail closed with
    /// <c>operation.result-unsupported</c>.</summary>
    Task<OperationOutcome<T>?> GetOperationOutcomeAsync<T>(
        string operationId, CancellationToken ct = default);
}

/// <summary>Optional filter for domain state events.</summary>
public sealed record StateQuery(
    IReadOnlyList<string>? Domains = null,
    string? GameId = null,
    string? InstanceId = null);

/// <summary>One state-stream event bound to a monotonic revision.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(DomainChangedEvent), "domain-changed")]
[JsonDerivedType(typeof(CatalogChangedEvent), "catalog-changed")]
[JsonDerivedType(typeof(ResyncRequiredEvent), "resync-required")]
public abstract record StateEvent(long Revision, DateTimeOffset At)
{
    /// <summary>The daemon boot epoch this event belongs to.</summary>
    public string? DaemonEpoch { get; init; }
}

/// <summary>A domain mutation invalidated cached reads.</summary>
public sealed record DomainChangedEvent(
    long Revision,
    DateTimeOffset At,
    string Domain,
    string? GameId = null,
    string? InstanceId = null,
    string? TargetId = null,
    string? OperationId = null,
    IReadOnlyList<ApiDiagnostic>? Diagnostics = null) : StateEvent(Revision, At);

/// <summary>The module catalog generation changed.</summary>
public sealed record CatalogChangedEvent(
    long Revision,
    DateTimeOffset At,
    string CatalogGeneration,
    string CatalogDigest,
    string TrustMode,
    string ModuleContractVersion,
    IReadOnlyList<string> ChangedModules) : StateEvent(Revision, At);

/// <summary>The client's cursor is stale; re-query snapshots before trusting cached data.</summary>
public sealed record ResyncRequiredEvent(
    long Revision,
    DateTimeOffset At,
    string Reason) : StateEvent(Revision, At)
{
    /// <summary>The current catalog generation the client must resynchronize to.</summary>
    public string? CatalogGeneration { get; init; }
}

/// <summary>One resolved product setting with its control value kind.</summary>
public sealed record SettingView(
    string Key,
    string Value,
    string Source,
    string Default,
    string? Description,
    IReadOnlyList<string> Allowed,
    string ValueKind);

/// <summary>All product settings plus the state snapshot they were read from.</summary>
public sealed record SettingsSnapshot(
    IReadOnlyList<SettingView> Settings,
    string CatalogGeneration,
    long StateRevision)
{
    /// <summary>The daemon boot epoch this snapshot was read from.</summary>
    public string DaemonEpoch { get; init; } = string.Empty;
}

/// <summary>Settings, local identity and launcher update operations.</summary>
public interface ISettingsApi
{
    /// <summary>Lists every product setting with its effective value and source.</summary>
    Task<SettingsSnapshot> GetSettingsAsync(CancellationToken ct = default);

    /// <summary>Reads one product setting by key.</summary>
    Task<SettingView> GetSettingAsync(string key, CancellationToken ct = default);

    /// <summary>Stores one validated setting value after explicit single-step write consent.</summary>
    Task<SettingView> SetSettingAsync(
        string key, string value, ConsentGrant consent, CancellationToken ct = default);

    /// <summary>Reads the installation's single local identity, or null before first use.</summary>
    Task<LocalIdentity?> GetLocalIdentityAsync(CancellationToken ct = default);

    /// <summary>Renames the local identity while preserving its stable id after explicit
    /// single-step write consent.</summary>
    Task<LocalIdentity> RenameLocalIdentityAsync(
        string displayName, ConsentGrant consent, CancellationToken ct = default);
}

/// <summary>The single versioned application API: queries, commands, plans, operations and state.</summary>
public interface IApplicationApi :
    IOverviewApi,
    IGamesApi,
    IContentApi,
    IAccountsApi,
    IOperationsApi,
    ISettingsApi,
    IModulesApi,
    IDiagnosticsApi
{
    /// <summary>Streams state events after a cursor and updates the caller when a resync is needed.</summary>
    IAsyncEnumerable<StateEvent> WatchStateAsync(
        StateCursor cursor,
        StateQuery? filter = null,
        CancellationToken ct = default);
}
