using System.Text;
using System.Text.Json;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon;

/// <summary>Bounds and redacts every error, diagnostic and detail map before it becomes an error
/// frame or terminal outcome payload. Per-field caps and one shared JSON-encoded content budget
/// keep even a fully populated refusal inside the protocol's 64 KiB control budget without ever
/// echoing a secret.</summary>
internal static class DaemonServerErrors
{
    private const int MaxCodeBytes = 128;
    private const int MaxMessageBytes = 1024;
    private const int MaxDetails = 16;
    private const int MaxDetailKeyBytes = 128;
    private const int MaxDetailValueBytes = 512;
    private const int MaxDiagnostics = 8;
    private const int MaxDiagnosticMessageBytes = 512;
    private const int MaxDiagnosticHintBytes = 256;
    private const int MaxDiagnosticDetails = 4;
    private const int MaxDiagnosticKeyBytes = 64;
    private const int MaxDiagnosticValueBytes = 256;
    private const int MaxDiagnosticActions = 4;
    private const int MaxActionParameterBytes = 128;

    /// <summary>Maximum UTF-8 bytes of JSON-encoded string content in one error payload. The
    /// remainder of <see cref="DaemonLimits.MaxControlFrameBytes"/> is reserved for property
    /// names, braces, commas, enum values and the StreamControl wrapper, so a maximally populated
    /// error fits both Error and StreamControl frames after serialization.</summary>
    private const int MaxErrorEncodedBytes = DaemonLimits.MaxControlFrameBytes - 4096;

    internal static ApiError Bound(ApiError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var redacted = ApiRedaction.Redact(error);
        var budget = new ByteBudget(MaxErrorEncodedBytes);
        return redacted with
        {
            Code = TakeRequired(redacted.Code, MaxCodeBytes, budget),
            Message = TakeRequired(redacted.Message, MaxMessageBytes, budget),
            Details = BoundDetails(
                redacted.Details,
                MaxDetails,
                MaxDetailKeyBytes,
                MaxDetailValueBytes,
                budget),
            Diagnostics = BoundDiagnosticsCore(redacted.Diagnostics, budget),
        };
    }

    internal static ApiDiagnostic Bound(ApiDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        var budget = new ByteBudget(MaxErrorEncodedBytes);
        return BoundDiagnosticCore(ApiRedaction.Redact(diagnostic), budget)
            ?? new ApiDiagnostic(
                BoundText(diagnostic.Code, MaxCodeBytes),
                diagnostic.Severity,
                BoundText(diagnostic.Message, MaxDiagnosticMessageBytes));
    }

    internal static IReadOnlyList<ApiDiagnostic>? BoundDiagnostics(
        IReadOnlyList<ApiDiagnostic>? diagnostics)
    {
        if (diagnostics is null)
            return null;
        if (diagnostics.Count == 0)
            return [];
        return BoundDiagnosticsCore(diagnostics, new ByteBudget(MaxErrorEncodedBytes));
    }

    internal static IReadOnlyList<ApiDiagnostic> BoundDiagnosticsList(
        IReadOnlyList<ApiDiagnostic>? diagnostics) =>
        BoundDiagnostics(diagnostics) ?? [];

    internal static string BoundText(string value, int maxBytes)
    {
        if (string.IsNullOrEmpty(value) || Encoding.UTF8.GetByteCount(value) <= maxBytes)
            return value ?? string.Empty;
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

    private static IReadOnlyList<ApiDiagnostic>? BoundDiagnosticsCore(
        IReadOnlyList<ApiDiagnostic>? diagnostics,
        ByteBudget budget)
    {
        if (diagnostics is null)
            return null;
        if (diagnostics.Count == 0)
            return [];
        var bounded = new List<ApiDiagnostic>(Math.Min(diagnostics.Count, MaxDiagnostics));
        foreach (var diagnostic in diagnostics)
        {
            if (bounded.Count >= MaxDiagnostics)
                break;
            if (diagnostic is null)
                continue;
            var next = BoundDiagnosticCore(ApiRedaction.Redact(diagnostic), budget);
            if (next is null)
                break;
            bounded.Add(next);
        }
        return bounded;
    }

    private static ApiDiagnostic? BoundDiagnosticCore(
        ApiDiagnostic diagnostic,
        ByteBudget budget)
    {
        var code = BoundText(diagnostic.Code, MaxCodeBytes);
        var message = BoundText(diagnostic.Message, MaxDiagnosticMessageBytes);
        if (!budget.TryTake(JsonStringBytes(code) + JsonStringBytes(message)))
            return null;
        var hint = diagnostic.Hint is null
            ? null
            : TakeOptional(diagnostic.Hint, MaxDiagnosticHintBytes, budget);
        var path = diagnostic.Path is null
            ? null
            : TakeOptional(diagnostic.Path, 256, budget);
        return diagnostic with
        {
            Code = code,
            Message = message,
            Hint = hint,
            Details = BoundDetails(
                diagnostic.Details,
                MaxDiagnosticDetails,
                MaxDiagnosticKeyBytes,
                MaxDiagnosticValueBytes,
                budget),
            Actions = BoundActions(diagnostic.Actions, budget),
            Path = path,
        };
    }

    private static string TakeRequired(string value, int maxBytes, ByteBudget budget)
    {
        var text = BoundText(value, maxBytes);
        if (budget.TryTake(JsonStringBytes(text)))
            return text;
        // Required field caps are far smaller than the shared budget; if a future cap change
        // ever exhausts it, drop the field rather than emit an oversized control frame.
        return string.Empty;
    }

    private static string? TakeOptional(string value, int maxBytes, ByteBudget budget)
    {
        var text = BoundText(value, maxBytes);
        return budget.TryTake(JsonStringBytes(text)) ? text : null;
    }

    private static IReadOnlyDictionary<string, string>? BoundDetails(
        IReadOnlyDictionary<string, string>? details,
        int maxCount,
        int maxKeyBytes,
        int maxValueBytes,
        ByteBudget budget)
    {
        if (details is null)
            return null;
        if (details.Count == 0)
            return new Dictionary<string, string>(StringComparer.Ordinal);
        var bounded = new Dictionary<string, string>(
            Math.Min(details.Count, maxCount), StringComparer.Ordinal);
        foreach (var pair in details
                     .OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (bounded.Count >= maxCount)
                break;
            var key = BoundText(pair.Key, maxKeyBytes);
            var value = BoundText(pair.Value, maxValueBytes);
            if (!budget.TryTake(JsonStringBytes(key) + JsonStringBytes(value)))
                continue;
            bounded[key] = value;
        }
        return bounded;
    }

    private static IReadOnlyList<NextAction>? BoundActions(
        IReadOnlyList<NextAction>? actions,
        ByteBudget budget)
    {
        if (actions is null)
            return null;
        if (actions.Count == 0)
            return [];
        var bounded = new List<NextAction>(Math.Min(actions.Count, MaxDiagnosticActions));
        foreach (var action in actions)
        {
            if (bounded.Count >= MaxDiagnosticActions)
                break;
            if (action is null)
                continue;
            var kind = BoundText(action.Kind, MaxCodeBytes);
            if (!budget.TryTake(JsonStringBytes(kind)))
                break;
            bounded.Add(action with
            {
                Kind = kind,
                Subject = action.Subject is null
                    ? null
                    : TakeOptional(action.Subject, 256, budget),
                OperationId = action.OperationId is null
                    ? null
                    : TakeOptional(action.OperationId, MaxDiagnosticKeyBytes, budget),
                Parameters = BoundDetails(
                    action.Parameters,
                    4,
                    MaxDiagnosticKeyBytes,
                    MaxActionParameterBytes,
                    budget),
            });
        }
        return bounded;
    }

    private static int JsonStringBytes(string value)
    {
        if (value.Length == 0)
            return 2;
        return 2 + Encoding.UTF8.GetByteCount(JsonEncodedText.Encode(value).Value);
    }

    private sealed class ByteBudget(int limit)
    {
        private int _remaining = limit;

        internal bool TryTake(int bytes)
        {
            if (bytes < 0 || bytes > _remaining)
                return false;
            _remaining -= bytes;
            return true;
        }
    }
}
