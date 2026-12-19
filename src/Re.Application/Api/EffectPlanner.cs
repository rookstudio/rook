using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Re.Abi;
using Re.Accounts;
using Re.Application.ContentUpdates;
using Re.Application.Doctor;
using Re.Product;
using Re.Product.Api;
using ApiEffect = Re.Product.Api.Effect;

namespace Re.Application.Api;

/// <summary>Builds deterministic plan ids/hashes, enforces explicit consent grants and provides the
/// lock under which effectful flows re-plan before touching durable state.</summary>
internal sealed class EffectPlanner
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Runs only a re-plan/consent validation callback under the planner lock. Callers
    /// release the lock before executing any effect, so long downloads, supervised launches and
    /// unrelated mutations never serialize behind one global lock.</summary>
    public async Task<T> ExclusiveAsync<T>(
        Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(action);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await action(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Builds a deterministic plan view bound to the input, payload, effects and state.</summary>
    public static EffectPlanView Plan(
        string kind,
        string inputFingerprint,
        string? payloadFingerprint,
        bool canApply,
        IReadOnlyList<ApiEffect> effects,
        IReadOnlyList<EffectKind> requiredGrants,
        IReadOnlyList<ApiDiagnostic> diagnostics,
        StateSnapshot state)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(inputFingerprint);
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(requiredGrants);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(state);
        var normalizedEffects = effects
            .OrderBy(effect => effect.Kind)
            .ThenBy(effect => effect.Scope, StringComparer.Ordinal)
            .ThenBy(effect => effect.Detail, StringComparer.Ordinal)
            .ToArray();
        var normalizedGrants = requiredGrants.Distinct().OrderBy(grant => grant).ToArray();
        var hash = ComputeHash(
            kind,
            inputFingerprint,
            payloadFingerprint ?? string.Empty,
            canApply ? "1" : "0",
            state.Revision.ToString(CultureInfo.InvariantCulture),
            state.CatalogGeneration,
            normalizedEffects,
            normalizedGrants);
        var planId = $"{kind}:{hash[..16]}";
        return new EffectPlanView(
            planId,
            hash,
            canApply,
            normalizedEffects,
            normalizedGrants,
            diagnostics.Select(ApiRedaction.Redact).ToArray());
    }

    /// <summary>Hashes two arbitrary input tokens deterministically for a plan fingerprint.</summary>
    public static string Fingerprint(params string?[] parts)
    {
        var builder = new StringBuilder();
        foreach (var part in parts)
        {
            builder.Append(part?.Length ?? -1).Append(':').Append(part).Append('\n');
        }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    /// <summary>Builds the full idempotency request fingerprint: normalized inputs, operation
    /// kind, consumed plan hash, consent effect set, state revision and catalog identity. A retry
    /// with the same idempotency key only matches when all of these are unchanged.</summary>
    public static string RequestFingerprint(
        string kind,
        string inputFingerprint,
        StateSnapshot state,
        string? planHash = null,
        IEnumerable<EffectKind>? consentEffects = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(inputFingerprint);
        ArgumentNullException.ThrowIfNull(state);
        var effects = (consentEffects ?? [])
            .Distinct()
            .OrderBy(effect => effect)
            .Select(Token)
            .ToArray();
        return Fingerprint(
            "request",
            kind,
            inputFingerprint,
            planHash ?? string.Empty,
            string.Join(",", effects),
            state.Revision.ToString(CultureInfo.InvariantCulture),
            state.CatalogGeneration,
            state.CatalogDigest);
    }

    /// <summary>Validates a grant against the re-planned workflow plan.</summary>
    public static void RequirePlan(EffectPlanView expected, ConsentGrant? grant)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (grant is null
            || string.IsNullOrWhiteSpace(grant.PlanId)
            || string.IsNullOrWhiteSpace(grant.PlanHash))
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.ConsentRequired,
                "This operation needs a reviewed plan and an explicit consent grant.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["planId"] = expected.PlanId,
                    ["planHash"] = expected.PlanHash,
                }));
        }

        if (!string.Equals(grant.PlanId, expected.PlanId, StringComparison.Ordinal)
            || !string.Equals(grant.PlanHash, expected.PlanHash, StringComparison.Ordinal))
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.ConsentPlanMismatch,
                "The consent grant does not match the current plan.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["planId"] = expected.PlanId,
                    ["planHash"] = expected.PlanHash,
                    ["grantedPlanId"] = grant.PlanId ?? string.Empty,
                    ["grantedPlanHash"] = grant.PlanHash ?? string.Empty,
                }));
        }

        RequireGrants(expected.RequiredGrants, grant.Granted, expected.PlanId);
        if (!expected.CanApply)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.PlanNotApplicable,
                "The reviewed plan cannot be applied.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["planId"] = expected.PlanId,
                    ["planHash"] = expected.PlanHash,
                },
                expected.Diagnostics));
        }
    }

    /// <summary>Validates a planless grant for a single-step mutation.</summary>
    public static void RequireSingleStep(
        ConsentGrant? grant,
        params EffectKind[] required)
    {
        if (grant is null || grant.Granted is null || grant.Granted.Count == 0)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.ConsentRequired,
                "This operation needs an explicit consent grant.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["required"] = string.Join(",", required.Select(Token)),
                }));
        }

        if (!string.IsNullOrWhiteSpace(grant.PlanId) || !string.IsNullOrWhiteSpace(grant.PlanHash))
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.ConsentPlanMismatch,
                "This single-step mutation accepts only a planless consent grant."));
        }

        RequireGrants(required, grant.Granted, planId: null);
    }

    private static void RequireGrants(
        IReadOnlyList<EffectKind> required,
        IReadOnlyList<EffectKind>? granted,
        string? planId)
    {
        if (required.Count == 0)
            return;
        var provided = granted ?? [];
        var missing = required.Where(kind => !provided.Contains(kind)).ToArray();
        if (missing.Length == 0)
            return;
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["missing"] = string.Join(",", missing.Select(Token)),
        };
        if (planId is not null)
            details["planId"] = planId;
        throw new ApiException(new ApiError(
            ApiErrorCodes.ConsentRequired,
            "The consent grant does not cover every required effect.",
            details));
    }

    /// <summary>Stable lowercase token for an effect kind.</summary>
    public static string Token(EffectKind kind) => kind.ToString().ToLowerInvariant();

    private static string ComputeHash(
        string kind,
        string input,
        string payload,
        string canApply,
        string revision,
        string generation,
        IReadOnlyList<ApiEffect> effects,
        IReadOnlyList<EffectKind> grants)
    {
        var builder = new StringBuilder();
        builder.Append("kind=").Append(kind).Append('\n');
        builder.Append("input=").Append(input).Append('\n');
        builder.Append("payload=").Append(payload).Append('\n');
        builder.Append("canApply=").Append(canApply).Append('\n');
        builder.Append("revision=").Append(revision).Append('\n');
        builder.Append("generation=").Append(generation).Append('\n');
        foreach (var effect in effects)
        {
            builder.Append("effect=").Append(Token(effect.Kind)).Append('|')
                .Append(effect.Scope).Append('|').Append(effect.Detail ?? string.Empty).Append('\n');
        }
        foreach (var grant in grants)
            builder.Append("grant=").Append(Token(grant)).Append('\n');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }
}

/// <summary>Pages a host-owned list with an opaque cursor bound to the query, catalog generation
/// and state revision. Any mutation increments the revision and invalidates the cursor.</summary>
internal static class ApiPaging
{
    private const int DefaultLimit = 50;
    private const int MaximumLimit = 200;

    public static Page<T> Slice<T>(
        IEnumerable<T> source,
        PageRequest? request,
        string queryKey,
        StateSnapshot state,
        long mutationRevision = 0)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(state);
        var limit = request?.Limit ?? DefaultLimit;
        if (limit < 1 || limit > MaximumLimit)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.ArgumentInvalid,
                $"Page limit must be between 1 and {MaximumLimit}."));
        }

        var offset = DecodeOffset(request?.Cursor, queryKey, state, mutationRevision);
        var items = source.ToArray();
        if (offset > items.Length)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.StaleCursor,
                "The page cursor is past the end of the current result set.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["generation"] = state.CatalogGeneration,
                    ["stateRevision"] = state.Revision.ToString(CultureInfo.InvariantCulture),
                    ["daemonEpoch"] = state.DaemonEpoch,
                }));
        }
        var page = offset == 0 && items.Length <= limit
            ? items
            : items.Skip(offset).Take(limit).ToArray();
        var nextOffset = offset + page.Length;
        var next = nextOffset < items.Length
            ? Encode(queryKey, state, nextOffset, mutationRevision)
            : null;
        return new Page<T>(page, next, state.CatalogGeneration, state.Revision, state.DaemonEpoch);
    }

    internal static int DecodeOffset(
        string? cursor,
        string queryKey,
        StateSnapshot state,
        long mutationRevision = 0)
    {
        if (string.IsNullOrWhiteSpace(cursor))
            return 0;
        try
        {
            var raw = Encoding.UTF8.GetString(Base64UrlDecode(cursor));
            var parts = raw.Split('\0');
            if (parts.Length != 6
                || !int.TryParse(parts[5], NumberStyles.None, CultureInfo.InvariantCulture, out var offset)
                || offset < 0)
            {
                throw Invalid();
            }
            var key = Hash(queryKey);
            if (!string.Equals(parts[0], key, StringComparison.Ordinal))
                throw Invalid();
            if (!string.Equals(parts[1], state.CatalogGeneration, StringComparison.Ordinal)
                || !string.Equals(
                    parts[2],
                    state.Revision.ToString(CultureInfo.InvariantCulture),
                    StringComparison.Ordinal)
                || !string.Equals(
                    parts[3],
                    mutationRevision.ToString(CultureInfo.InvariantCulture),
                    StringComparison.Ordinal)
                || !string.Equals(parts[4], state.DaemonEpoch, StringComparison.Ordinal))
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.StaleCursor,
                    "The page cursor was bound to another daemon epoch, state revision or catalog generation.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["generation"] = state.CatalogGeneration,
                        ["stateRevision"] = state.Revision.ToString(CultureInfo.InvariantCulture),
                        ["daemonEpoch"] = state.DaemonEpoch,
                    }));
            }
            return offset;
        }
        catch (FormatException)
        {
            throw Invalid();
        }
    }

    internal static string Encode(
        string queryKey,
        StateSnapshot state,
        int offset,
        long mutationRevision = 0)
    {
        var raw = string.Join(
            '\0',
            Hash(queryKey),
            state.CatalogGeneration,
            state.Revision.ToString(CultureInfo.InvariantCulture),
            mutationRevision.ToString(CultureInfo.InvariantCulture),
            state.DaemonEpoch,
            offset.ToString(CultureInfo.InvariantCulture));
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
        return Convert.FromBase64String(padded);
    }

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];

    private static ApiException Invalid() => new(new ApiError(
        ApiErrorCodes.InvalidCursor,
        "The page cursor is not valid for this query."));
}

/// <summary>Maps domain exceptions onto stable API error codes without collapsing them.</summary>
internal static class ApiErrorMapper
{
    public static ApiError Map(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var mapped = exception switch
        {
            ApiException api => api.Error,
            GameTargetException target => WithCode(target.Code, target.Message),
            DiagnosticException diagnostic => WithCode(diagnostic.Code, diagnostic.Message),
            ContentCapabilityException content => WithCode(content.Code, content.Message),
            ContentUpdateException updates => WithCode(updates.Code, updates.Message),
            ContentPackException pack => WithCode(pack.Code, pack.Message),
            GameUpdateException gameUpdate => WithCode(gameUpdate.Code, gameUpdate.Message),
            ProductSettingException setting => WithCode(setting.Code, setting.Message),
            AccountProviderException account => WithCode($"account.{account.Code}", account.Message),
            KeyNotFoundException missing => WithCode(ApiErrorCodes.NotFound, missing.Message),
            ArgumentException argument => WithCode(ApiErrorCodes.ArgumentInvalid, argument.Message),
            _ => WithCode(ApiErrorCodes.Failed, exception.Message),
        };
        return ApiRedaction.Redact(mapped);
    }

    public static ApiException Exception(Exception exception) => exception is ApiException api
        ? api
        : new ApiException(Map(exception));

    private static ApiError WithCode(string code, string message) =>
        new(code, ApiRedaction.RedactText(message));
}
