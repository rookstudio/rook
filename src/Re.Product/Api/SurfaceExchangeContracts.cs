using System.Text;
using Re.Product;

namespace Re.Product.Api;

/// <summary>Optional private surface exchange over module surfaces. Read-only actions return a
/// short-lived result directly; effectful actions require a reviewed plan and explicit consent
/// bound to the owner, exact command, inputs, options, revision and declared effects. Results are
/// never persisted, logged, streamed or included in overview or operation history.</summary>
public interface ISurfaceExchangeApi
{
    /// <summary>Runs one declared read-only exchange (empty declared effects) and returns its
    /// short-lived result directly. An effectful action requires a plan and consent instead.</summary>
    Task<SurfaceExchangeResult> ExchangeSurfaceAsync(
        SurfaceExchangeRequest request,
        CancellationToken ct = default);

    /// <summary>Resolve the live surface, declared action and effects and describe the review
    /// without invoking the provider exchange or echoing raw inputs.</summary>
    Task<EffectPlanView> PlanSurfaceExchangeAsync(
        SurfaceExchangeRequest request,
        CancellationToken ct = default);

    /// <summary>Run one declared exchange only for an approved matching plan bound to the owner,
    /// exact request and declared effects. Returns the short-lived result directly without
    /// operation persistence or history.</summary>
    Task<SurfaceExchangeResult> SubmitSurfaceExchangeAsync(
        SurfaceExchangeRequest request,
        ConsentGrant consent,
        CancellationToken ct = default);
}

/// <summary>Transport-safe bounds and validation shared by the daemon, client and application
/// API. Refusals name only a constant rule, never a submitted key or value, so raw exchange inputs
/// never cross an error frame or diagnostic.</summary>
internal static class SurfaceExchangeRequestGuard
{
    internal const int MaxActionLength = 128;
    internal const int MaxRevisionLength = 128;
    internal const int MaxInputLength = 128 * 1024;
    internal const int MaxInputUtf8Bytes = 256 * 1024;
    internal const int MaxOptions = 16;
    internal const int MaxOptionNameLength = 64;
    internal const int MaxOptionValueLength = 512;
    internal const int MaxOutputLength = 128 * 1024;
    internal const int MaxOutputUtf8Bytes = 256 * 1024;
    internal const int MaxResultUtf8Bytes = 512 * 1024;

    internal static void EnsureValid(SurfaceExchangeRequest? request)
    {
        if (request is null)
            throw Invalid("request");
        var reason = Validate(request);
        if (reason is not null)
            throw Invalid(reason);
    }

    internal static string? Validate(SurfaceExchangeRequest request)
    {
        if (!SurfaceFormRequestGuard.IsQualifiedSurfaceId(request.SurfaceId))
            return "surface-id";
        if (!IsAction(request.Action))
            return "action";
        if (request.ItemId is not null && !SurfaceFormRequestGuard.IsSafeToken(request.ItemId))
            return "item-id";
        if (request.Revision is not null
            && (!SurfaceFormRequestGuard.IsFormRevision(request.Revision)
                || request.Revision.Length > MaxRevisionLength))
        {
            return "revision";
        }
        if (request.Input is not null
            && !IsBoundedText(request.Input, MaxInputLength, MaxInputUtf8Bytes))
        {
            return "input";
        }
        if (request.Options is not null)
        {
            if (request.Options.Count > MaxOptions)
                return "option-count";
            foreach (var pair in request.Options)
            {
                if (pair.Key is null
                    || pair.Key.Length > MaxOptionNameLength
                    || !SurfaceFormRequestGuard.IsSafeToken(pair.Key))
                {
                    return "option-name";
                }
                if (pair.Value is null || !IsOptionValue(pair.Value))
                    return "option-value";
            }
        }
        return null;
    }

    /// <summary>Validates the bounded scalar fields of a provider result before structural section
    /// validation and serialized frame accounting.</summary>
    internal static string? ValidateResultBasics(SurfaceExchangeResult? result)
    {
        if (result is null)
            return "result";
        if (result.Output is not null
            && !IsBoundedText(result.Output, MaxOutputLength, MaxOutputUtf8Bytes))
        {
            return "output";
        }
        if (result.Revision is not null
            && (!SurfaceFormRequestGuard.IsFormRevision(result.Revision)
                || result.Revision.Length > MaxRevisionLength))
        {
            return "revision";
        }
        return null;
    }

    internal static bool IsBoundedText(string value, int maxChars, int maxUtf8Bytes)
    {
        if (value.Length > maxChars)
            return false;
        return Encoding.UTF8.GetByteCount(value) <= maxUtf8Bytes;
    }

    private static bool IsAction(string? value)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > MaxActionLength
            || value.Contains("..", StringComparison.Ordinal)
            || !char.IsAsciiLetterOrDigit(value[0]))
        {
            return false;
        }
        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character)
                && character is not ('_' or '-' or ':' or '.'))
            {
                return false;
            }
        }
        return value[^1] is not (':' or '.');
    }

    private static bool IsOptionValue(string value)
    {
        if (value.Length > MaxOptionValueLength)
            return false;
        foreach (var character in value)
        {
            if (char.IsControl(character))
                return false;
        }
        return true;
    }

    private static ApiException Invalid(string reason) =>
        new(new ApiError(
            ApiErrorCodes.ArgumentInvalid,
            reason == "input"
                ? "The surface exchange input exceeds the private transport bound; use a file or URL reference instead of sending large content inline."
                : "The surface exchange request is invalid.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["reason"] = reason,
            },
            Diagnostics: reason == "input"
                ? new ApiDiagnostic[]
                {
                    new(
                        "surface.exchange-too-large",
                        ApiSeverity.Error,
                        "The exchange input exceeds the private transport bound.",
                        "Use a file or URL reference instead of pasting a large code."),
                }
                : null));
}
