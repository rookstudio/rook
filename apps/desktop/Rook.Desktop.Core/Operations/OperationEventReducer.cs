using System.Text;
using Re.Application;
using Re.Product.Api;
using Rook.Desktop.Core.Common;

namespace Rook.Desktop.Core.Operations;

/// <summary>One bounded log line retained by an operation session.</summary>
public sealed record OperationLogEntry(long Sequence, DateTimeOffset At, string Level, string Message);

/// <summary>Bounded sizes for retained operation logs, diagnostics and informational prompts.</summary>
public sealed record OperationLimits
{
    /// <summary>Maximum number of retained log lines.</summary>
    public int MaxLogLines { get; init; } = 500;

    /// <summary>Maximum UTF-8 bytes retained across log lines (levels plus messages).</summary>
    public int MaxLogBytes { get; init; } = 64 * 1024;

    /// <summary>Maximum retained operation diagnostics.</summary>
    public int MaxDiagnostics { get; init; } = 64;

    /// <summary>Maximum retained informational (non-answerable) prompts.</summary>
    public int MaxInformationalPrompts { get; init; } = 16;

    /// <summary>Default limits used when none are supplied.</summary>
    public static OperationLimits Default { get; } = new();
}

/// <summary>Outcome of applying one event to a reducer state.</summary>
public enum OperationApplyStatus
{
    /// <summary>The event advanced the state.</summary>
    Applied,

    /// <summary>The event was a duplicate or arrived after the terminal event and was ignored.</summary>
    Duplicate,

    /// <summary>The event sequence skipped ahead, so the watch must resynchronize.</summary>
    ResyncRequired,
}

/// <summary>Immutable snapshot of one operation's replayed state. Secret prompt answers and
/// secret-shaped text never enter this state.</summary>
public sealed record OperationViewState
{
    /// <summary>Host-issued operation id.</summary>
    public required string OperationId { get; init; }

    /// <summary>Last applied event sequence (or the requested replay start initially).</summary>
    public long LastSequence { get; init; }

    /// <summary>Latest lifecycle status reported by progress or the terminal event.</summary>
    public OperationStatus? Status { get; init; }

    /// <summary>Latest progress snapshot.</summary>
    public OperationProgress? Progress { get; init; }

    /// <summary>Latest progress fraction.</summary>
    public double Fraction { get; init; }

    /// <summary>Latest progress stage label.</summary>
    public string? Stage { get; init; }

    /// <summary>Bounded retained logs in arrival order.</summary>
    public IReadOnlyList<OperationLogEntry> Logs { get; init; } = [];

    /// <summary>Prompts that still require an answer, in arrival order.</summary>
    public IReadOnlyList<OperationPrompt> PendingPrompts { get; init; } = [];

    /// <summary>Bounded informational prompts that require no answer.</summary>
    public IReadOnlyList<OperationPrompt> InformationalPrompts { get; init; } = [];

    /// <summary>Whether the last host summary's pending prompt projection was clipped or omitted
    /// by host bounds. It is true until a complete summary or terminal state replaces the list.</summary>
    public bool PendingPromptsTruncated { get; init; }

    /// <summary>Highest host summary sequence whose pending prompt projection was complete and
    /// authoritative. Replay of prompt events at or below this sequence only reconciles already
    /// queued prompts and never resurrects answered prompts.</summary>
    public long? PendingPromptsCompleteThrough { get; init; }

    /// <summary>Bounded structured diagnostics.</summary>
    public IReadOnlyList<ApiDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>Redacted terminal or summary error.</summary>
    public ApiError? Error { get; init; }

    /// <summary>Redacted terminal summary text when the host supplied one.</summary>
    public string? Summary { get; init; }

    /// <summary>Terminal result contract identity when known.</summary>
    public OperationResultContract? ResultContract { get; init; }

    /// <summary>Whether the terminal event has been applied.</summary>
    public bool Finished { get; init; }

    /// <summary>Whether history was trimmed before the client could replay it.</summary>
    public bool HistoryTruncated { get; init; }
}

/// <summary>Pure reducer over typed operation events: validates monotonic sequence, bounds logs
/// and diagnostics, reconstructs pending prompts, ignores duplicates and signals sequence gaps.</summary>
public static class OperationEventReducer
{
    /// <summary>Creates the initial state for watching an operation after a sequence.</summary>
    public static OperationViewState Initial(string operationId, long afterSequence = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        if (afterSequence < 0)
            throw new ArgumentOutOfRangeException(nameof(afterSequence));
        return new OperationViewState
        {
            OperationId = operationId,
            LastSequence = afterSequence,
        };
    }

    /// <summary>Whether a status is terminal.</summary>
    public static bool IsTerminal(OperationStatus status) => status is
        OperationStatus.Succeeded
        or OperationStatus.Failed
        or OperationStatus.Canceled
        or OperationStatus.RecoveryRequired;

    /// <summary>Applies one event to the state, returning the new state and whether it advanced,
    /// duplicated an older sequence or exposed a sequence gap.</summary>
    public static (OperationViewState State, OperationApplyStatus Status) Reduce(
        OperationViewState state,
        OperationEvent evt,
        OperationLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(evt);
        limits ??= OperationLimits.Default;
        ValidateLimits(limits);
        if (!string.Equals(evt.OperationId, state.OperationId, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "The event belongs to a different operation.",
                nameof(evt));
        }
        if (state.Finished || evt.Sequence <= state.LastSequence)
            return (state, OperationApplyStatus.Duplicate);
        if (evt.Sequence != state.LastSequence + 1)
            return (state, OperationApplyStatus.ResyncRequired);

        OperationViewState next;
        switch (evt)
        {
            case OperationProgressEvent progressEvent:
            {
                var progress = ApiRedaction.Redact(progressEvent.Progress);
                next = state with
                {
                    LastSequence = evt.Sequence,
                    Progress = progress,
                    Status = progress.Status,
                    Fraction = progress.Fraction,
                    Stage = progress.Stage,
                };
                break;
            }
            case OperationLogEvent logEvent:
            {
                var level = ApiRedaction.RedactText(logEvent.Level);
                var message = ApiRedaction.RedactText(logEvent.Message);
                var logs = AppendLog(
                    state.Logs,
                    new OperationLogEntry(evt.Sequence, evt.At, level, message),
                    limits);
                next = state with
                {
                    LastSequence = evt.Sequence,
                    Logs = logs,
                };
                break;
            }
            case OperationPromptEvent promptEvent:
            {
                var prompt = SanitizePrompt(ApiRedaction.Redact(promptEvent.Prompt));
                var requiresAnswer = prompt.RequiresAnswer
                    && prompt.Kind is not (PromptKind.Show or PromptKind.OpenUrl);
                if (requiresAnswer)
                {
                    var alreadyPending = state.PendingPrompts.Any(item =>
                        string.Equals(item.PromptId, prompt.PromptId, StringComparison.Ordinal));
                    if (!alreadyPending
                        && state.PendingPromptsCompleteThrough is { } completeThrough
                        && evt.Sequence <= completeThrough)
                    {
                        next = state with
                        {
                            LastSequence = evt.Sequence,
                        };
                    }
                    else
                    {
                        var pending = state.PendingPrompts
                            .Where(item => !string.Equals(item.PromptId, prompt.PromptId, StringComparison.Ordinal))
                            .Append(prompt)
                            .ToArray();
                        next = state with
                        {
                            LastSequence = evt.Sequence,
                            PendingPrompts = pending,
                        };
                    }
                }
                else
                {
                    var informational = state.InformationalPrompts
                        .Where(item => !string.Equals(item.PromptId, prompt.PromptId, StringComparison.Ordinal))
                        .Append(prompt)
                        .ToArray();
                    if (informational.Length > limits.MaxInformationalPrompts)
                    {
                        informational = informational[^limits.MaxInformationalPrompts..];
                    }
                    next = state with
                    {
                        LastSequence = evt.Sequence,
                        InformationalPrompts = informational,
                    };
                }
                break;
            }
            case OperationFinishedEvent finished:
            {
                var error = finished.Error is null ? null : ApiRedaction.Redact(finished.Error);
                // Keep local warnings already attached (for example a trimmed-history marker)
                // alongside the terminal event's own diagnostics.
                var diagnostics = BoundDiagnostics(
                    state.Diagnostics
                        .Concat((finished.Diagnostics ?? []).Select(ApiRedaction.Redact)),
                    limits);
                diagnostics = RemoveTruncationDiagnostic(diagnostics);
                next = state with
                {
                    LastSequence = evt.Sequence,
                    Status = finished.Status,
                    Fraction = finished.Status == OperationStatus.Succeeded ? 1 : state.Fraction,
                    Finished = true,
                    Summary = finished.Summary is null
                        ? null
                        : ApiRedaction.RedactText(finished.Summary),
                    Error = error,
                    Diagnostics = diagnostics,
                    ResultContract = finished.ResultContract,
                    PendingPrompts = [],
                    PendingPromptsTruncated = false,
                };
                break;
            }
            default:
                throw new InvalidOperationException(
                    $"Unsupported operation event type '{evt.GetType().Name}'.");
        }
        return (next, OperationApplyStatus.Applied);
    }

    /// <summary>Removes a pending prompt after it was answered or found stale.</summary>
    public static OperationViewState RemovePrompt(OperationViewState state, string promptId)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (string.IsNullOrEmpty(promptId))
            return state;
        if (state.PendingPrompts.All(item =>
                !string.Equals(item.PromptId, promptId, StringComparison.Ordinal)))
        {
            return state;
        }
        return state with
        {
            PendingPrompts = state.PendingPrompts
                .Where(item => !string.Equals(item.PromptId, promptId, StringComparison.Ordinal))
                .ToArray(),
        };
    }

    /// <summary>Merges a host operation summary into the state without inventing missing events.
    /// Used when retained history was trimmed or a prompt refusal showed the operation already
    /// finished; <see cref="OperationViewState.HistoryTruncated"/> is preserved.</summary>
    public static OperationViewState ApplySummary(
        OperationViewState state,
        OperationSummary summary,
        bool historyTruncated,
        ApiDiagnostic? diagnostic = null,
        OperationLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(summary);
        limits ??= OperationLimits.Default;
        ValidateLimits(limits);
        if (!string.Equals(summary.OperationId, state.OperationId, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "The summary belongs to a different operation.",
                nameof(summary));
        }

        var terminal = IsTerminal(summary.Status) || state.Finished;
        var mergedDiagnostics = new List<ApiDiagnostic>();
        if (summary.Diagnostics is not null)
            mergedDiagnostics.AddRange(summary.Diagnostics.Select(ApiRedaction.Redact));
        mergedDiagnostics.AddRange(state.Diagnostics);
        if (diagnostic is not null)
            mergedDiagnostics.Add(ApiRedaction.Redact(diagnostic));
        var error = summary.Error is null ? null : ApiRedaction.Redact(summary.Error);
        var next = state with
        {
            LastSequence = Math.Max(state.LastSequence, summary.LastSequence),
            Status = summary.Status,
            Fraction = summary.Fraction,
            Stage = summary.Stage,
            Error = terminal ? error : state.Error ?? error,
            Diagnostics = BoundDiagnostics(mergedDiagnostics, limits),
            Finished = terminal,
            HistoryTruncated = state.HistoryTruncated || historyTruncated,
            ResultContract = summary.ResultContract ?? state.ResultContract,
        };
        if (!terminal && summary.LastSequence < PromptProjectionSequence(state))
            return state;
        next = AdvanceCompletePendingBaseline(next, summary);
        return WithSummaryPendingPrompts(
            next,
            summary.PendingPrompts,
            summary.PendingPromptsTruncated,
            terminal,
            limits);
    }

    /// <summary>Reconciles only the pending prompt projection and truncation status from a host
    /// summary into a state without changing status, sequence or log replay position. Used when
    /// attaching or reattaching an operation so the global queue sees restored prompts without
    /// skipping event replay.</summary>
    public static OperationViewState ApplyPendingPrompts(
        OperationViewState state,
        OperationSummary summary,
        OperationLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(summary);
        limits ??= OperationLimits.Default;
        ValidateLimits(limits);
        if (!string.Equals(summary.OperationId, state.OperationId, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "The summary belongs to a different operation.",
                nameof(summary));
        }
        var terminal = state.Finished || IsTerminal(summary.Status);
        if (!terminal && summary.LastSequence < PromptProjectionSequence(state))
            return state;
        var next = AdvanceCompletePendingBaseline(state, summary);
        return WithSummaryPendingPrompts(
            next,
            summary.PendingPrompts,
            summary.PendingPromptsTruncated,
            terminal,
            limits);
    }

    private static long PromptProjectionSequence(OperationViewState state) =>
        state.PendingPromptsCompleteThrough is { } completeThrough
            ? Math.Max(state.LastSequence, completeThrough)
            : state.LastSequence;

    private static OperationViewState AdvanceCompletePendingBaseline(
        OperationViewState state,
        OperationSummary summary)
    {
        if (summary.PendingPrompts is null || summary.PendingPromptsTruncated)
            return state;
        var baseline = state.PendingPromptsCompleteThrough is { } existing
            ? Math.Max(existing, summary.LastSequence)
            : summary.LastSequence;
        return baseline == state.PendingPromptsCompleteThrough
            ? state
            : state with { PendingPromptsCompleteThrough = baseline };
    }

    private static OperationViewState WithSummaryPendingPrompts(
        OperationViewState state,
        IReadOnlyList<OperationPrompt>? pendingPrompts,
        bool truncated,
        bool terminal,
        OperationLimits limits)
    {
        if (terminal)
        {
            if (state.PendingPrompts.Count == 0
                && !state.PendingPromptsTruncated
                && !HasTruncationDiagnostic(state.Diagnostics))
            {
                return state;
            }
            return state with
            {
                PendingPrompts = [],
                PendingPromptsTruncated = false,
                Diagnostics = RemoveTruncationDiagnostic(state.Diagnostics),
            };
        }
        if (pendingPrompts is null && !truncated)
            return state;

        var incomingPending = new List<OperationPrompt>();
        var incomingInformational = new List<OperationPrompt>();
        if (pendingPrompts is not null)
        {
            foreach (var raw in pendingPrompts)
            {
                if (raw is null)
                    continue;
                var prompt = SanitizePrompt(ApiRedaction.Redact(raw));
                if (prompt.RequiresAnswer)
                    UpsertPrompt(incomingPending, prompt);
                else
                    UpsertPrompt(incomingInformational, prompt);
            }
        }

        IReadOnlyList<OperationPrompt> pending;
        if (truncated)
        {
            var merged = new List<OperationPrompt>(state.PendingPrompts);
            foreach (var prompt in incomingPending)
                UpsertPrompt(merged, prompt);
            pending = merged.ToArray();
        }
        else
        {
            pending = incomingPending.ToArray();
        }

        var informational = state.InformationalPrompts.ToList();
        foreach (var prompt in incomingInformational)
            UpsertPrompt(informational, prompt);
        if (informational.Count > limits.MaxInformationalPrompts)
            informational.RemoveRange(0, informational.Count - limits.MaxInformationalPrompts);

        var diagnostics = RemoveTruncationDiagnostic(state.Diagnostics);
        if (truncated)
        {
            diagnostics = BoundDiagnostics(
                diagnostics.Append(new ApiDiagnostic(
                    DesktopErrorCodes.OperationPendingPromptsTruncated,
                    ApiSeverity.Warning,
                    "Pending prompt descriptors were truncated by the host; some prompts may not be shown.",
                    Hint: "Re-read the operation summary for the current pending prompt list.",
                    Details: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["operationId"] = state.OperationId,
                    })),
                limits);
        }

        return state with
        {
            PendingPrompts = pending,
            InformationalPrompts = informational,
            PendingPromptsTruncated = truncated,
            Diagnostics = diagnostics,
        };
    }

    private static void UpsertPrompt(List<OperationPrompt> prompts, OperationPrompt prompt)
    {
        var index = prompts.FindIndex(item =>
            string.Equals(item.PromptId, prompt.PromptId, StringComparison.Ordinal));
        if (index >= 0)
            prompts[index] = prompt;
        else
            prompts.Add(prompt);
    }

    private static bool HasTruncationDiagnostic(IReadOnlyList<ApiDiagnostic> diagnostics) =>
        diagnostics.Any(item =>
            string.Equals(
                item.Code,
                DesktopErrorCodes.OperationPendingPromptsTruncated,
                StringComparison.Ordinal));

    private static IReadOnlyList<ApiDiagnostic> RemoveTruncationDiagnostic(
        IReadOnlyList<ApiDiagnostic> diagnostics)
    {
        if (!HasTruncationDiagnostic(diagnostics))
            return diagnostics;
        return diagnostics
            .Where(item => !string.Equals(
                item.Code,
                DesktopErrorCodes.OperationPendingPromptsTruncated,
                StringComparison.Ordinal))
            .ToArray();
    }

    /// <summary>Appends one redacted diagnostic to a bounded list.</summary>
    public static OperationViewState AddDiagnostic(
        OperationViewState state,
        ApiDiagnostic diagnostic,
        OperationLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(diagnostic);
        limits ??= OperationLimits.Default;
        ValidateLimits(limits);
        var diagnostics = BoundDiagnostics(
            state.Diagnostics.Append(ApiRedaction.Redact(diagnostic)),
            limits);
        return state with { Diagnostics = diagnostics };
    }

    /// <summary>Replaces or removes a prompt notification without changing sequence tracking.</summary>
    public static OperationViewState ClearPendingPrompts(OperationViewState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.PendingPrompts.Count == 0
            && !state.PendingPromptsTruncated
            && !HasTruncationDiagnostic(state.Diagnostics))
        {
            return state;
        }
        return state with
        {
            PendingPrompts = [],
            PendingPromptsTruncated = false,
            Diagnostics = RemoveTruncationDiagnostic(state.Diagnostics),
        };
    }

    private static OperationPrompt SanitizePrompt(OperationPrompt prompt)
    {
        var sanitized = prompt;
        if (sanitized.Kind == PromptKind.Secret && sanitized.DefaultText is not null)
            sanitized = sanitized with { DefaultText = null };
        return sanitized with
        {
            RequiresAnswer = sanitized.RequiresAnswer
                && sanitized.Kind is not (PromptKind.Show or PromptKind.OpenUrl),
        };
    }

    private static IReadOnlyList<OperationLogEntry> AppendLog(
        IReadOnlyList<OperationLogEntry> existing,
        OperationLogEntry entry,
        OperationLimits limits)
    {
        var level = BoundPart(entry.Level, limits.MaxLogBytes);
        var levelBytes = Encoding.UTF8.GetByteCount(level);
        var message = BoundPart(entry.Message, Math.Max(0, limits.MaxLogBytes - levelBytes));
        var bounded = entry with { Level = level, Message = message };
        var list = new List<OperationLogEntry>(existing.Count + 1);
        list.AddRange(existing);
        list.Add(bounded);
        while (list.Count > limits.MaxLogLines)
            list.RemoveAt(0);
        var total = list.Sum(LogBytes);
        while (list.Count > 1 && total > limits.MaxLogBytes)
        {
            total -= LogBytes(list[0]);
            list.RemoveAt(0);
        }
        return list;
    }

    private static int LogBytes(OperationLogEntry entry) =>
        Encoding.UTF8.GetByteCount(entry.Level) + Encoding.UTF8.GetByteCount(entry.Message);

    private static string BoundPart(string value, int maxBytes)
    {
        if (maxBytes <= 0 || string.IsNullOrEmpty(value))
            return string.Empty;
        return Encoding.UTF8.GetByteCount(value) <= maxBytes
            ? value
            : TruncateUtf8(value, maxBytes);
    }

    private static string TruncateUtf8(string value, int maxBytes)
    {
        var builder = new StringBuilder(value.Length);
        var used = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            var bytes = rune.Utf8SequenceLength;
            if (used + bytes > maxBytes)
                break;
            builder.Append(rune.ToString());
            used += bytes;
        }
        return builder.ToString();
    }

    private static IReadOnlyList<ApiDiagnostic> BoundDiagnostics(
        IEnumerable<ApiDiagnostic> diagnostics,
        OperationLimits limits)
    {
        var list = diagnostics.ToList();
        if (list.Count > limits.MaxDiagnostics)
            list = list[^limits.MaxDiagnostics..];
        return list.ToArray();
    }

    private static void ValidateLimits(OperationLimits limits)
    {
        if (limits.MaxLogLines < 1)
            throw new ArgumentOutOfRangeException(nameof(limits), "MaxLogLines must be positive.");
        if (limits.MaxLogBytes < 16)
            throw new ArgumentOutOfRangeException(nameof(limits), "MaxLogBytes must be at least 16.");
        if (limits.MaxDiagnostics < 1)
            throw new ArgumentOutOfRangeException(nameof(limits), "MaxDiagnostics must be positive.");
        if (limits.MaxInformationalPrompts < 1)
            throw new ArgumentOutOfRangeException(nameof(limits), "MaxInformationalPrompts must be positive.");
    }
}
