using System.Text;
using Re.Product.Api;

namespace Re.Daemon;

/// <summary>Bounds and redacts every error, diagnostic and detail map before it becomes an error
/// frame or terminal outcome payload. The protocol's control budget is 64 KiB; these conservative
/// caps keep even a fully populated refusal comfortably inside it without ever echoing a secret.</summary>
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

    internal static ApiError Bound(ApiError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var redacted = ApiRedaction.Redact(error);
        return redacted with
        {
            Code = BoundText(redacted.Code, MaxCodeBytes),
            Message = BoundText(redacted.Message, MaxMessageBytes),
            Details = BoundDetails(redacted.Details, MaxDetails, MaxDetailKeyBytes, MaxDetailValueBytes),
            Diagnostics = BoundDiagnostics(redacted.Diagnostics),
        };
    }

    internal static ApiDiagnostic Bound(ApiDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        var redacted = ApiRedaction.Redact(diagnostic);
        return redacted with
        {
            Code = BoundText(redacted.Code, MaxCodeBytes),
            Message = BoundText(redacted.Message, MaxDiagnosticMessageBytes),
            Hint = redacted.Hint is null
                ? null
                : BoundText(redacted.Hint, MaxDiagnosticHintBytes),
            Details = BoundDetails(
                redacted.Details,
                MaxDiagnosticDetails,
                MaxDiagnosticKeyBytes,
                MaxDiagnosticValueBytes),
            Actions = BoundActions(redacted.Actions),
            Path = redacted.Path is null ? null : BoundText(redacted.Path, 256),
        };
    }

    internal static IReadOnlyList<ApiDiagnostic>? BoundDiagnostics(
        IReadOnlyList<ApiDiagnostic>? diagnostics)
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
            bounded.Add(Bound(diagnostic));
        }
        return bounded;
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

    private static IReadOnlyDictionary<string, string>? BoundDetails(
        IReadOnlyDictionary<string, string>? details,
        int maxCount,
        int maxKeyBytes,
        int maxValueBytes)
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
            bounded[BoundText(pair.Key, maxKeyBytes)] = BoundText(pair.Value, maxValueBytes);
        }
        return bounded;
    }

    private static IReadOnlyList<NextAction>? BoundActions(IReadOnlyList<NextAction>? actions)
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
            bounded.Add(action with
            {
                Kind = BoundText(action.Kind, MaxCodeBytes),
                Subject = action.Subject is null ? null : BoundText(action.Subject, 256),
                OperationId = action.OperationId is null
                    ? null
                    : BoundText(action.OperationId, MaxDiagnosticKeyBytes),
                Parameters = BoundDetails(
                    action.Parameters,
                    4,
                    MaxDiagnosticKeyBytes,
                    MaxActionParameterBytes),
            });
        }
        return bounded;
    }
}
