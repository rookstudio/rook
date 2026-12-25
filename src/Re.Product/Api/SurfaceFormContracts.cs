using Re.Product;

namespace Re.Product.Api;

/// <summary>Optional reviewed form submission on module surfaces. The form, its fields and the
/// provider-owned revision belong to the owning surface; the host validates and plans the exact
/// reviewed change before any provider write is invoked.</summary>
public interface ISurfaceFormApi
{
    /// <summary>Resolve the exact form item and its provider-owned revision, and describe the
    /// effects and fields requiring review without writing or echoing raw inputs.</summary>
    Task<EffectPlanView> PlanSurfaceFormAsync(
        SurfaceFormRequest request,
        CancellationToken ct = default);

    /// <summary>Start a cancellable operation only for the approved matching plan bound to the
    /// owner, exact form/item, revision, effects and canonical inputs.</summary>
    Task<OperationHandle<bool>> SubmitSurfaceFormAsync(
        SurfaceFormRequest request,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default);
}

/// <summary>Transport-safe structural bounds and validation shared by the daemon, client and
/// application API. Refusals name only a constant rule, never a submitted key or value, so raw
/// form inputs never cross an error frame or diagnostic.</summary>
internal static class SurfaceFormRequestGuard
{
    internal const int MaxFields = 32;
    internal const int MaxValueLength = 512;
    internal const int MaxFieldNameLength = 512;
    internal const int MaxSurfaceIdLength = 200;
    internal const int MaxTokenLength = 512;
    internal const int MaxRevisionLength = 128;

    internal static void EnsureValid(SurfaceFormRequest? request)
    {
        if (request is null)
            throw Invalid("request");
        var reason = Validate(request);
        if (reason is not null)
            throw Invalid(reason);
    }

    internal static string? Validate(SurfaceFormRequest request)
    {
        if (!IsQualifiedSurfaceId(request.SurfaceId))
            return "surface-id";
        if (!IsSafeToken(request.ItemId))
            return "item-id";
        if (!IsFormRevision(request.Revision))
            return "revision";
        if (request.Values is null)
            return "values";
        if (request.Values.Count > MaxFields)
            return "field-count";
        foreach (var pair in request.Values)
        {
            if (!IsSingleLine(pair.Key, MaxFieldNameLength))
                return "field-name";
            if (!IsSingleLine(pair.Value, MaxValueLength))
                return "field-value";
        }
        return null;
    }

    internal static bool IsQualifiedSurfaceId(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxSurfaceIdLength)
            return false;
        var segments = value.Split('.');
        if (segments.Length < 2)
            return false;
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || !char.IsAsciiLetterOrDigit(segment[0]))
                return false;
            foreach (var character in segment)
            {
                if (!char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-'))
                    return false;
            }
        }
        return true;
    }

    internal static bool IsSafeToken(string? value)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > MaxTokenLength
            || string.IsNullOrWhiteSpace(value)
            || !string.Equals(value, value.Trim(), StringComparison.Ordinal)
            || value.Contains("..", StringComparison.Ordinal))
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

    internal static bool IsFormRevision(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxRevisionLength)
            return false;
        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character)
                && character is not ('.' or '_' or ':' or '-'))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsSingleLine(string? value, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximumLength)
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
            "The surface form request is invalid.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["reason"] = reason,
            }));
}
