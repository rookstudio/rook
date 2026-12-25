using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Re.Application;
using Re.Product;

namespace Re.Product.Api;

/// <summary>Version of the typed application API contract. Major changes are incompatible; minor
/// additions preserve existing records.</summary>
public static class ApplicationApiVersion
{
    /// <summary>Major contract version understood by this assembly. Major 2 adds host-enforced
    /// single-step consent to account binding, login, refresh, settings, local identity rename and
    /// content-update policy mutations; the new required parameters and record field are
    /// wire-incompatible with major 1.</summary>
    public const int Major = 2;

    /// <summary>Minor contract version understood by this assembly. Minor 1 added the read-only
    /// typed diagnostics surface (<see cref="IDiagnosticsApi"/>); minor 2 adds the typed module
    /// install plan and operation surface over signed registry and verified official-addon
    /// inventory authorities; minor 3 adds the bounded application-install trigger snapshot query
    /// over the host's lazy cached presence detector; minor 4 adds the planned per-module,
    /// per-profile unsandboxed grant/revocation surface with exact plan id/hash and Write+Execute
    /// consent; minor 5 adds optional game branding to overview and single-game reads; minor 6
    /// adds optional module-supplied surfaces to overview snapshots and the optional
    /// <see cref="ISurfaceApi"/> edit capability; minor 7 adds optional package offers and
    /// <see cref="ISurfaceInstallApi"/> for reviewed installs; minor 8 adds side-by-side update
    /// and explicit removal metadata with distinct removal plans and the daemon's negotiated
    /// removal capability; minor 9 adds optional provider-owned surface forms and
    /// <see cref="ISurfaceFormApi"/> for reviewed plans and submissions; minor 10 adds optional
    /// private surface exchange with direct short-lived results and
    /// <see cref="ISurfaceExchangeApi"/>.
    /// All additions are wire-compatible with earlier minor readers.</summary>
    public const int Minor = 10;

    /// <summary>The stable contract id a daemon handshake carries.</summary>
    public const string Contract = "re.application";
}

/// <summary>Stable API-level error codes. Domain refusals keep their own stable codes; these cover
/// transport and host invariants only and never collapse a domain failure into a generic code.</summary>
public static class ApiErrorCodes
{
    /// <summary>A page cursor could not be parsed for the requested query.</summary>
    public const string InvalidCursor = "query.invalid-cursor";

    /// <summary>A page cursor was bound to another query or an older generation.</summary>
    public const string StaleCursor = "query.stale-cursor";

    /// <summary>An effectful call needs an explicit consent grant.</summary>
    public const string ConsentRequired = "consent.required";

    /// <summary>The supplied consent grant does not match the host's re-planned effects.</summary>
    public const string ConsentPlanMismatch = "consent.plan-mismatch";

    /// <summary>The operation id is unknown to this host.</summary>
    public const string OperationNotFound = "operation.not-found";

    /// <summary>The requested operation replay start is older than retained history.</summary>
    public const string OperationResyncRequired = "operation.resync-required";

    /// <summary>A stable operation id was submitted with a different result type.</summary>
    public const string OperationIdConflict = "operation.id-conflict";

    /// <summary>The operation already reached a terminal state.</summary>
    public const string OperationFinished = "operation.finished";

    /// <summary>A typed operation result could not be serialized for terminal-event replay.</summary>
    public const string OperationResultUnserializable = "operation.result-unserializable";

    /// <summary>A terminal result contract is unknown to this host or cannot be replayed.</summary>
    public const string OperationResultUnsupported = "operation.result-unsupported";

    /// <summary>An operation was still in flight when the daemon stopped; it was sealed without replay.</summary>
    public const string OperationInterrupted = "operation.interrupted";

    /// <summary>A trust-mode setting change could not reload the catalog generation.</summary>
    public const string CatalogReloadFailed = "catalog.reload-failed";

    /// <summary>The prompt id is not open on the operation.</summary>
    public const string PromptNotFound = "prompt.not-found";

    /// <summary>The prompt was already answered or the operation ended while awaiting it.</summary>
    public const string PromptStale = "prompt.stale";

    /// <summary>The supplied answer does not satisfy the prompt kind or bounds.</summary>
    public const string PromptInvalidAnswer = "prompt.invalid-answer";

    /// <summary>The service required for this API surface is not wired into the runtime.</summary>
    public const string CapabilityUnavailable = "api.capability-unavailable";

    /// <summary>A required input was null, empty or outside its closed set.</summary>
    public const string ArgumentInvalid = "api.argument-invalid";

    /// <summary>The requested object does not exist.</summary>
    public const string NotFound = "api.not-found";

    /// <summary>No installed game contribution owns the requested id.</summary>
    public const string GameNotFound = "game.not-found";

    /// <summary>The target does not exist for the requested game.</summary>
    public const string TargetNotFound = "target.not-found";

    /// <summary>A read-only plan reported it cannot be applied.</summary>
    public const string PlanNotApplicable = "plan.not-applicable";

    /// <summary>An unexpected failure escaped a workflow without a typed domain error.</summary>
    public const string Failed = "api.failed";

    /// <summary>The daemon is draining; new operation starts are refused until the drain ends.</summary>
    public const string DaemonBusy = "daemon.busy";

    /// <summary>The compiled module contract version does not match the running host.</summary>
    public const string ModuleContractMismatch = "module.contract-mismatch";
}

/// <summary>Opaque list paging request. A cursor is bound to the query, catalog generation and
/// state revision, so any domain mutation invalidates it with <c>query.stale-cursor</c>.</summary>
public sealed record PageRequest(int Limit = 50, string? Cursor = null);

/// <summary>One bounded page of results together with the catalog/generation, daemon epoch and
/// state revision it was read from and the cursor for the next page.</summary>
public sealed record Page<T>(
    IReadOnlyList<T> Items,
    string? NextCursor,
    string Generation,
    long StateRevision,
    string DaemonEpoch);

/// <summary>Current state revision, catalog generation and daemon boot epoch a cursor was read at.
/// The epoch invalidates cursors across a daemon restart even when generation and revision match.</summary>
public sealed record StateCursor(long Revision, string CatalogGeneration, string DaemonEpoch);

/// <summary>Closed resync reason tokens carried by <see cref="ResyncRequiredEvent"/>.</summary>
public static class StateResyncReasons
{
    /// <summary>The daemon epoch changed; all cached state and cursors are stale.</summary>
    public const string EpochChanged = "epoch.changed";

    /// <summary>The catalog generation changed.</summary>
    public const string CatalogChanged = "catalog.changed";

    /// <summary>The cursor revision is outside the retained history or ahead of the host.</summary>
    public const string CursorOutOfRange = "cursor.out-of-range";

    /// <summary>The cursor revision is older than retained state history.</summary>
    public const string HistoryTrimmed = "history.trimmed";

    /// <summary>A live subscriber fell behind and its pending queue overflowed.</summary>
    public const string StreamOverflow = "stream.overflow";

    /// <summary>A durable external writer mutated shared product state outside this host.</summary>
    public const string ExternalWrite = "state.external-write";
}

/// <summary>Severity of one structured diagnostic.</summary>
public enum ApiSeverity
{
    /// <summary>Additional context that does not require action.</summary>
    Info,
    /// <summary>A degraded or recoverable condition.</summary>
    Warning,
    /// <summary>A condition that prevents the requested outcome.</summary>
    Error,
}

/// <summary>A typed next step a machine can branch on. It is never prose and never an argv line.</summary>
public sealed record NextAction(
    string Kind,
    string? Subject = null,
    string? OperationId = null,
    IReadOnlyDictionary<string, string>? Parameters = null);

/// <summary>One bounded, structured diagnostic safe for every product surface.</summary>
public sealed record ApiDiagnostic(
    string Code,
    ApiSeverity Severity,
    string Message,
    string? Hint = null,
    IReadOnlyDictionary<string, string>? Details = null,
    IReadOnlyList<NextAction>? Actions = null,
    string? Path = null);

/// <summary>A typed, non-secret refusal with its stable machine code.</summary>
public sealed record ApiError(
    string Code,
    string Message,
    IReadOnlyDictionary<string, string>? Details = null,
    IReadOnlyList<ApiDiagnostic>? Diagnostics = null);

/// <summary>The exception in-process callers receive for a typed refusal.</summary>
public sealed class ApiException(ApiError error) : Exception(error.Message)
{
    /// <summary>The structured refusal.</summary>
    public ApiError Error { get; } = error ?? throw new ArgumentNullException(nameof(error));
}

/// <summary>The effect families an operation may declare. Grants are matched by kind.</summary>
public enum EffectKind
{
    /// <summary>Local read-only inspection.</summary>
    Read,
    /// <summary>Writes durable state or files.</summary>
    Write,
    /// <summary>Deletes durable state or files.</summary>
    Delete,
    /// <summary>Uses the network.</summary>
    Network,
    /// <summary>Starts or observes a process.</summary>
    Process,
    /// <summary>Uses credential material.</summary>
    Secret,
    /// <summary>Waits for a person to answer a prompt.</summary>
    Prompt,
    /// <summary>Loads and activates executable module code in-process.</summary>
    Execute,
}

/// <summary>One declared effect of an operation, addressed by a neutral scope token.</summary>
public sealed record Effect(EffectKind Kind, string Scope, string? Detail = null);

/// <summary>A caller's explicit authorization for a reviewed plan and its effect kinds.</summary>
public sealed record ConsentGrant(
    string? PlanId = null,
    string? PlanHash = null,
    IReadOnlyList<EffectKind>? Granted = null);

/// <summary>The read-only preflight of an effectful operation. Applying re-plans under the host lock
/// and requires a consent grant matching this plan id and hash.</summary>
public record EffectPlanView(
    string PlanId,
    string PlanHash,
    bool CanApply,
    IReadOnlyList<Effect> Effects,
    IReadOnlyList<EffectKind> RequiredGrants,
    IReadOnlyList<ApiDiagnostic> Diagnostics);

/// <summary>Typed result of an operation that reached its terminal state.</summary>
public sealed record OperationOutcome<T>(
    string OperationId,
    OperationStatus Status,
    T? Value,
    ApiError? Error,
    IReadOnlyList<ApiDiagnostic> Diagnostics)
{
    /// <summary>Whether the operation completed successfully.</summary>
    public bool IsSuccess => Status == OperationStatus.Succeeded;
}

/// <summary>Handle to one hosted operation. Creating a handle performs no outcome call and holds
/// no in-flight call slot; <see cref="WaitAsync"/> retrieves the typed outcome lazily when
/// invoked, and cancellation abandons only that wait so it can be retried. <see cref="Watch"/>
/// streams the typed events.</summary>
public sealed class OperationHandle<T>
{
    private readonly Func<CancellationToken, Task<OperationOutcome<T>>> _wait;
    private readonly Func<long, CancellationToken, IAsyncEnumerable<OperationEvent>> _watch;

    /// <summary>Creates a lazy handle over the supplied outcome wait and event watch operations.</summary>
    public OperationHandle(
        string operationId,
        bool alreadyRunning,
        Func<CancellationToken, Task<OperationOutcome<T>>> wait,
        Func<long, CancellationToken, IAsyncEnumerable<OperationEvent>> watch)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(wait);
        ArgumentNullException.ThrowIfNull(watch);
        OperationId = operationId;
        AlreadyRunning = alreadyRunning;
        _wait = wait;
        _watch = watch;
    }

    /// <summary>The host-issued opaque operation id.</summary>
    public string OperationId { get; }

    /// <summary>Whether the idempotent start joined an operation already in flight.</summary>
    public bool AlreadyRunning { get; }

    /// <summary>Waits for the terminal outcome, or reads it when the operation is already terminal.
    /// Outcome retrieval starts only when this method is called; a proxy sends one outcome read per
    /// invocation and only while awaited. Cancellation abandons this wait without cancelling the
    /// operation and may be retried.</summary>
    public Task<OperationOutcome<T>> WaitAsync(CancellationToken cancellationToken = default) =>
        _wait(cancellationToken);

    /// <summary>Replays and tails the operation's typed events after <paramref name="afterSequence"/>.
    /// A connection drop reopens the stream from the last received sequence.</summary>
    public IAsyncEnumerable<OperationEvent> Watch(
        long afterSequence, CancellationToken cancellationToken = default) =>
        _watch(afterSequence, cancellationToken);
}

/// <summary>Redacts secret-shaped values at every API boundary: error and diagnostic details, log
/// and outcome text, next-action parameters and typed projections.</summary>
public static class ApiRedaction
{
    private static readonly string[] SecretTokens =
    [
        "secret", "password", "passwd", "passphrase", "pwd", "token", "credential",
        "authorization", "cookie", "apikey", "api-key", "api_key", "private-key",
        "private_key", "bearer", "access-key", "access_key",
    ];

    private static readonly Regex Assignment = new(
        "(?<lead>[\"']?)(?<key>\\b[A-Za-z0-9_-]*(?:access[_-]?key|api[_-]?key|apikey|"
            + "private[_-]?key|client[_-]?secret|refresh[_-]?token|access[_-]?token|"
            + "token|secret|password|passwd|passphrase|pwd|credential|authorization|"
            + "cookie|bearer)[A-Za-z0-9_-]*\\b)(?<trail>[\"']?)(?<sep>\\s*[:=]\\s*|\\s+)"
            + "(?:\"(?<dquoted>[^\"\\r\\n]*)\"|'(?<squoted>[^'\\r\\n]*)'|"
            + "(?<value>[^\"'\\s,;&}\\]]+))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex AuthorizationScheme = new(
        "\\b(?<scheme>Bearer|Basic)\\s+[A-Za-z0-9._~+/=-]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Redacts a details map; null stays null and secret-shaped keys become <c>***</c>.</summary>
    public static IReadOnlyDictionary<string, string>? Redact(
        IReadOnlyDictionary<string, string>? details)
    {
        if (details is null)
            return null;
        var result = new Dictionary<string, string>(details.Count, StringComparer.Ordinal);
        foreach (var pair in details)
            result[pair.Key] = IsSecretKey(pair.Key) ? "***" : RedactText(pair.Value);
        return result;
    }

    /// <summary>Redacts structured diagnostic details and its next-action parameters.</summary>
    public static ApiDiagnostic Redact(ApiDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        return diagnostic with
        {
            Details = Redact(diagnostic.Details),
            Actions = diagnostic.Actions?.Select(Redact).ToArray(),
            Message = RedactText(diagnostic.Message),
            Hint = diagnostic.Hint is null ? null : RedactText(diagnostic.Hint),
        };
    }

    /// <summary>Redacts an error and every diagnostic it carries.</summary>
    public static ApiError Redact(ApiError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error with
        {
            Details = Redact(error.Details),
            Diagnostics = error.Diagnostics?.Select(Redact).ToArray(),
            Message = RedactText(error.Message),
        };
    }

    /// <summary>Redacts next-action parameters by key.</summary>
    public static NextAction Redact(NextAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return action with
        {
            Subject = action.Subject is null ? null : RedactText(action.Subject),
            Parameters = Redact(action.Parameters),
        };
    }

    /// <summary>Redacts a prompt's labels, lines and defaults without touching its structure.</summary>
    public static OperationPrompt Redact(OperationPrompt prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        return prompt with
        {
            Label = RedactText(prompt.Label),
            DefaultText = prompt.DefaultText is null ? null : RedactText(prompt.DefaultText),
            Lines = prompt.Lines?.Select(RedactText).ToArray(),
            Options = prompt.Options?
                .Select(option => option with
                {
                    Value = RedactText(option.Value),
                    Label = RedactText(option.Label),
                })
                .ToArray(),
        };
    }

    /// <summary>Redacts a list of human-readable strings.</summary>
    public static IReadOnlyList<string> RedactLines(IReadOnlyList<string>? lines) =>
        lines is null ? [] : lines.Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(RedactText).ToArray();

    /// <summary>Redacts the human-readable fields of one operation progress snapshot.</summary>
    public static OperationProgress Redact(OperationProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return progress with
        {
            StageKey = progress.StageKey is null ? null : RedactText(progress.StageKey),
            Stage = progress.Stage is null ? null : RedactText(progress.Stage),
            CurrentItem = progress.CurrentItem is null ? null : RedactText(progress.CurrentItem),
            Summary = progress.Summary is null ? null : RedactText(progress.Summary),
        };
    }

    /// <summary>Redacts one content plan conflict message.</summary>
    public static ContentConflict Redact(ContentConflict conflict)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        return conflict with { Message = RedactText(conflict.Message) };
    }

    /// <summary>Redacts one deployment conflict message.</summary>
    public static ContentFileConflict Redact(ContentFileConflict conflict)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        return conflict with { Message = RedactText(conflict.Message) };
    }

    /// <summary>Redacts one pack check summary and its change lines.</summary>
    public static ContentPackCheck Redact(ContentPackCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return check with
        {
            Summary = RedactText(check.Summary),
            Changes = RedactLines(check.Changes),
        };
    }

    /// <summary>Builds a redacted diagnostic list.</summary>
    public static IReadOnlyList<ApiDiagnostic> RedactDiagnostics(
        IReadOnlyList<ApiDiagnostic>? diagnostics) =>
        diagnostics is null ? [] : diagnostics.Select(Redact).ToArray();

    /// <summary>Redacts a typed launch outcome as one value.</summary>
    public static LaunchOutcome Redact(LaunchOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return outcome with
        {
            Error = outcome.Error is null ? null : RedactText(outcome.Error),
            Consent = outcome.Consent is null ? null : RedactText(outcome.Consent),
            Caveat = outcome.Caveat is null ? null : RedactText(outcome.Caveat),
            Recovered = RedactLines(outcome.Recovered),
            Refusal = outcome.Refusal is { } refusal
                ? refusal with { Message = RedactText(refusal.Message) }
                : null,
            Diagnostics = RedactDiagnostics(outcome.Diagnostics),
        };
    }

    private static Re.Vocab.Core.ImageRef? RedactImage(Re.Vocab.Core.ImageRef? image) =>
        image is null ? null : image with
        {
            Source = RedactText(image.Source),
            Caption = image.Caption is null ? null : RedactText(image.Caption),
            FallbackSeed = image.FallbackSeed is null ? null : RedactText(image.FallbackSeed),
        };

    private static GameBranding? RedactBranding(GameBranding? branding) =>
        branding is null ? null : branding with
        {
            Logo = RedactImage(branding.Logo),
            Backdrop = RedactImage(branding.Backdrop),
            Lettering = branding.Lettering is null ? null : RedactText(branding.Lettering),
        };

    /// <summary>Redacts one module-supplied presentation surface while preserving canonical ids,
    /// aliases and collection membership keys that clients match on.</summary>
    public static ModuleSurface Redact(ModuleSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        return surface with
        {
            Title = RedactText(surface.Title),
            Sections = surface.Sections.Select(Redact).ToArray(),
            Catalog = surface.Catalog is null ? null : Redact(surface.Catalog),
        };
    }

    /// <summary>Redacts one surface section's display text and items.</summary>
    public static SurfaceSection Redact(SurfaceSection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        return section with
        {
            Title = RedactText(section.Title),
            Items = section.Items.Select(Redact).ToArray(),
        };
    }

    /// <summary>Redacts one surface item's display text without touching its canonical ids.</summary>
    public static SurfaceItem Redact(SurfaceItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item with
        {
            Title = RedactText(item.Title),
            Subtitle = item.Subtitle is null ? null : RedactText(item.Subtitle),
            Package = item.Package is null
                ? null
                : item.Package with
                {
                    Target = item.Package.Target is null
                        ? null
                        : RedactText(item.Package.Target),
                    ReleaseTag = item.Package.ReleaseTag is null
                        ? null
                        : RedactText(item.Package.ReleaseTag),
                    UpdateFrom = item.Package.UpdateFrom is null
                        ? null
                        : RedactText(item.Package.UpdateFrom),
                },
            Form = item.Form is null ? null : Redact(item.Form),
        };
    }

    /// <summary>Redacts a surface form's human-facing labels, defaults and enum choices while
    /// preserving its canonical field names, types, revision and closed effect tokens.</summary>
    public static SurfaceForm Redact(SurfaceForm form)
    {
        ArgumentNullException.ThrowIfNull(form);
        return form with
        {
            Fields = form.Fields is null ? [] : form.Fields.Select(Redact).ToArray(),
            Submit = form.Submit is null ? null : RedactText(form.Submit),
        };
    }

    /// <summary>Redacts one setting field's label, default and enum choices without touching its
    /// canonical field name, declared type or read-only flag.</summary>
    public static Re.Vocab.Core.SettingField Redact(Re.Vocab.Core.SettingField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return field with
        {
            Label = RedactText(field.Label),
            Default = field.Default is null ? null : RedactText(field.Default),
            Choices = field.Choices is null
                ? null
                : field.Choices.Select(RedactText).ToArray(),
        };
    }

    /// <summary>Redacts a surface catalog's display text and artwork while preserving game ids,
    /// aliases, collection names and member ids that edits route on.</summary>
    public static SurfaceCatalog Redact(SurfaceCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return catalog with { Games = catalog.Games.Select(Redact).ToArray() };
    }

    /// <summary>Redacts one surface catalog game's display text and branding.</summary>
    public static SurfaceGame Redact(SurfaceGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return game with
        {
            Title = RedactText(game.Title),
            Image = RedactImage(game.Image),
            Branding = RedactBranding(game.Branding),
        };
    }

    /// <summary>Redacts one projected game card, including nested facts, identity, install
    /// evidence, instance metadata and play stats.</summary>
    public static GameCard Redact(GameCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card with
        {
            DisplayName = RedactText(card.DisplayName),
            Summary = card.Summary is null ? null : RedactText(card.Summary),
            InstallDetail = card.InstallDetail is null ? null : RedactText(card.InstallDetail),
            InstallEvidence = card.InstallEvidence is { } evidence
                ? evidence with
                {
                    Source = RedactText(evidence.Source),
                    BuildId = evidence.BuildId is null ? null : RedactText(evidence.BuildId),
                }
                : null,
            SelectedIdentity = card.SelectedIdentity is { } identity
                ? identity with { DisplayName = RedactText(identity.DisplayName) }
                : null,
            SelectedSubject = card.SelectedSubject is { } subject
                ? subject with
                {
                    DisplayName = subject.DisplayName is null
                        ? null
                        : RedactText(subject.DisplayName),
                }
                : null,
            Image = RedactImage(card.Image),
            Branding = RedactBranding(card.Branding),
            ExternalIdentity = card.ExternalIdentity is { } external
                ? external with { Value = RedactText(external.Value) }
                : null,
            Instances = card.Instances
                .Select(instance => instance with
                {
                    Facts = RedactMap(instance.Facts),
                    Metadata = instance.Metadata is { } metadata
                        ? metadata with
                        {
                            Description = metadata.Description is null
                                ? null
                                : RedactText(metadata.Description),
                            Environment = RedactMap(metadata.Environment),
                        }
                        : null,
                })
                .ToArray(),
            Facts = RedactMap(card.Facts),
            Stats = card.Stats is { } stats
                ? stats with
                {
                    Instances = stats.Instances
                        .Select(instance => instance with
                        {
                            InstanceName = RedactText(instance.InstanceName),
                        })
                        .ToArray(),
                }
                : null,
            Steps = card.Steps
                .Select(step => step with
                {
                    Label = RedactText(step.Label),
                    Action = step.Action is null ? null : Redact(step.Action),
                })
                .ToArray(),
            NextAction = card.NextAction is null ? null : Redact(card.NextAction),
            UnavailableReason = card.UnavailableReason is null
                ? null
                : Redact(card.UnavailableReason),
        };
    }

    private static IReadOnlyDictionary<string, string> RedactMap(
        IReadOnlyDictionary<string, string>? map)
    {
        if (map is null)
            return new Dictionary<string, string>(StringComparer.Ordinal);
        var result = new Dictionary<string, string>(map.Count, StringComparer.Ordinal);
        foreach (var pair in map)
            result[pair.Key] = IsSecretKey(pair.Key) ? "***" : RedactText(pair.Value);
        return result;
    }

    /// <summary>Masks common secret assignment forms (key=value, key: value, JSON, whitespace)
    /// and authorization schemes so a provider message cannot echo a credential accidentally.</summary>
    public static string RedactText(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return text ?? string.Empty;
        var redacted = AuthorizationScheme.Replace(
            text,
            match => $"{match.Groups["scheme"].Value} ***");
        redacted = Assignment.Replace(
            redacted,
            match =>
            {
                var prefix = string.Concat(
                    match.Groups["lead"].Value,
                    match.Groups["key"].Value,
                    match.Groups["trail"].Value,
                    match.Groups["sep"].Value);
                if (match.Groups["dquoted"].Success)
                    return prefix + "\"***\"";
                if (match.Groups["squoted"].Success)
                    return prefix + "'***'";
                return prefix + "***";
            });
        return redacted;
    }

    /// <summary>Whether a property name looks secret-shaped.</summary>
    public static bool IsSecretKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;
        return SecretTokens.Any(token =>
            key.Contains(token, StringComparison.OrdinalIgnoreCase));
    }
}
