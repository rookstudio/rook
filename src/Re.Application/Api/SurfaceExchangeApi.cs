using System.Globalization;
using System.Text.Json;
using Re.Product;
using Re.Product.Api;
using ApiEffect = Re.Product.Api.Effect;

namespace Re.Application.Api;

/// <summary>Stable error codes for private surface exchange plans and direct results.</summary>
internal static class SurfaceExchangeCodes
{
    public const string Unsupported = "surface.exchange-unsupported";
    public const string Invalid = "surface.exchange-invalid";
    public const string Rejected = "surface.exchange-rejected";
    public const string TooLarge = "surface.exchange-too-large";
    public const string ItemNotFound = "surface.item-not-found";
}

public sealed partial class ApplicationApi : ISurfaceExchangeApi
{
    private const string ExchangeKind = "surface.exchange";
    private const int MaximumExchangeEffects = 4;

    private sealed record SurfaceExchangeResolution(
        EffectPlanView Plan,
        ResolvedSurface Resolved,
        ISurfaceExchangeProvider Provider,
        IReadOnlyList<string> Effects,
        SurfaceExchangeRequest CanonicalRequest);

    /// <inheritdoc />
    public async Task<SurfaceExchangeResult> ExchangeSurfaceAsync(
        SurfaceExchangeRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SurfaceExchangeRequestGuard.EnsureValid(request);
        var resolution = await ResolveExchangeAsync(
            request, Snapshot(), requireReadOnly: true, ct).ConfigureAwait(false);
        return await InvokeExchangeAsync(resolution, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<EffectPlanView> PlanSurfaceExchangeAsync(
        SurfaceExchangeRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SurfaceExchangeRequestGuard.EnsureValid(request);
        var resolution = await ResolveExchangeAsync(
            request, Snapshot(), requireReadOnly: false, ct).ConfigureAwait(false);
        return resolution.Plan;
    }

    /// <inheritdoc />
    public async Task<SurfaceExchangeResult> SubmitSurfaceExchangeAsync(
        SurfaceExchangeRequest request,
        ConsentGrant consent,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(consent);
        SurfaceExchangeRequestGuard.EnsureValid(request);
        SurfaceExchangeResolution locked = null!;
        await _planner.ExclusiveAsync(async lockToken =>
        {
            locked = await ResolveExchangeAsync(
                request, Snapshot(), requireReadOnly: false, lockToken).ConfigureAwait(false);
            EffectPlanner.RequirePlan(locked.Plan, consent);
            return true;
        }, ct).ConfigureAwait(false);
        return await InvokeExchangeAsync(locked, ct).ConfigureAwait(false);
    }

    private async Task<SurfaceExchangeResolution> ResolveExchangeAsync(
        SurfaceExchangeRequest request,
        StateSnapshot state,
        bool requireReadOnly,
        CancellationToken ct)
    {
        var resolved = await ResolveSurfaceAsync(
            request.SurfaceId,
            ExchangeKind,
            kind: null,
            requireCatalogRole: false,
            ct).ConfigureAwait(false);
        if (resolved.Registration.Provider is not ISurfaceExchangeProvider provider)
        {
            throw SurfaceError(
                SurfaceExchangeCodes.Unsupported,
                $"Surface '{request.SurfaceId}' does not support private exchange.",
                request.SurfaceId,
                resolved.Owner);
        }

        var declaredEffects = ReadDeclaredEffects(provider, request, resolved);
        if (requireReadOnly && declaredEffects.Count > 0)
        {
            var details = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["surfaceId"] = request.SurfaceId,
                ["action"] = request.Action,
                ["required"] = string.Join(",", declaredEffects),
            };
            if (request.ItemId is not null)
                details["itemId"] = request.ItemId;
            throw new ApiException(new ApiError(
                ApiErrorCodes.ConsentRequired,
                "This surface exchange declares effects and needs a reviewed plan and explicit consent.",
                details));
        }

        SurfaceItem? item = null;
        if (request.ItemId is not null)
        {
            item = FindSurfaceItem(resolved.Surface, request.ItemId)
                ?? throw SurfaceError(
                    SurfaceExchangeCodes.ItemNotFound,
                    $"Surface '{request.SurfaceId}' has no item '{request.ItemId}'.",
                    request.SurfaceId,
                    resolved.Owner,
                    itemId: request.ItemId);
        }

        var canonicalRequest = Canonicalize(request);
        var input = BuildExchangeInputFingerprint(
            resolved, canonicalRequest, declaredEffects, item);
        var scope = request.ItemId is null
            ? $"surface:{request.SurfaceId}/action:{request.Action}"
            : $"surface:{request.SurfaceId}/item:{request.ItemId}";
        var detail = ApiRedaction.RedactText(
            $"{request.Action} {item?.Title ?? resolved.Surface.Title}");
        var effects = declaredEffects
            .Select(token => new ApiEffect(FormEffectKind(token), scope, detail))
            .ToArray();
        var grants = effects
            .Select(effect => effect.Kind)
            .Distinct()
            .ToArray();
        var plan = EffectPlanner.Plan(
            ExchangeKind,
            input,
            null,
            canApply: true,
            effects,
            grants,
            [],
            state);
        return new SurfaceExchangeResolution(plan, resolved, provider, declaredEffects, canonicalRequest);
    }

    private static IReadOnlyList<string> ReadDeclaredEffects(
        ISurfaceExchangeProvider provider,
        SurfaceExchangeRequest request,
        ResolvedSurface resolved)
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>>? declarations;
        try
        {
            declarations = provider.Exchanges;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw SurfaceError(
                SurfaceExchangeCodes.Invalid,
                "The surface provider declared invalid exchange capabilities.",
                request.SurfaceId,
                resolved.Owner);
        }
        if (declarations is null
            || !declarations.TryGetValue(request.Action, out var declared)
            || declared is null)
        {
            throw SurfaceError(
                SurfaceExchangeCodes.Unsupported,
                $"Surface '{request.SurfaceId}' does not support action '{request.Action}'.",
                request.SurfaceId,
                resolved.Owner);
        }
        if (declared.Count > MaximumExchangeEffects)
        {
            throw SurfaceError(
                SurfaceExchangeCodes.Invalid,
                "The surface provider declared invalid exchange effects.",
                request.SurfaceId,
                resolved.Owner);
        }
        var effects = new List<string>(declared.Count);
        foreach (var token in declared)
        {
            if (!SurfaceFormEffects.IsKnown(token))
            {
                throw SurfaceError(
                    SurfaceExchangeCodes.Invalid,
                    "The surface provider declared an unknown exchange effect.",
                    request.SurfaceId,
                    resolved.Owner);
            }
            if (!effects.Contains(token, StringComparer.Ordinal))
                effects.Add(token);
        }
        effects.Sort(StringComparer.Ordinal);
        return effects;
    }

    private static SurfaceExchangeRequest Canonicalize(SurfaceExchangeRequest request)
    {
        if (request.Options is null)
            return request;
        var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in request.Options)
            sorted[pair.Key] = pair.Value;
        return new SurfaceExchangeRequest(
            request.SurfaceId,
            request.Action,
            request.ItemId,
            request.Input,
            sorted,
            request.Revision);
    }

    private static string BuildExchangeInputFingerprint(
        ResolvedSurface resolved,
        SurfaceExchangeRequest request,
        IReadOnlyList<string> declaredEffects,
        SurfaceItem? item)
    {
        var parts = new List<string?>
        {
            "surface.exchange.input",
            resolved.Owner,
            resolved.Surface.Id,
            request.SurfaceId,
            request.Action,
            request.ItemId,
            request.Revision,
            request.Input,
            string.Join(",", declaredEffects),
            SurfaceSnapshotFingerprint(resolved.Surface),
        };
        if (item is not null)
        {
            parts.Add("item");
            parts.Add(item.Id);
            parts.Add(item.Title);
            parts.Add(item.Subtitle);
            parts.Add(item.GameId);
            parts.Add(item.RelatedItemId);
            parts.Add(item.Form?.Submit);
            parts.Add(item.Form?.Revision);
            var formEffects = item.Form?.Effects;
            parts.Add(formEffects is null ? null : string.Join(",", formEffects));
        }
        if (request.Options is null)
        {
            parts.Add(null);
        }
        else
        {
            parts.Add(request.Options.Count.ToString(CultureInfo.InvariantCulture));
            foreach (var pair in request.Options.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                parts.Add(pair.Key);
                parts.Add(pair.Value);
            }
        }
        return EffectPlanner.Fingerprint(parts.ToArray());
    }

    private static string SurfaceSnapshotFingerprint(ModuleSurface surface)
    {
        var parts = new List<string?>
        {
            "surface.snapshot",
            surface.Id,
            surface.Title,
            surface.Version.ToString(CultureInfo.InvariantCulture),
        };
        foreach (var section in surface.Sections)
        {
            parts.Add("section");
            parts.Add(section.Id);
            parts.Add(section.Title);
            foreach (var item in section.Items)
            {
                parts.Add("item");
                parts.Add(item.Id);
                parts.Add(item.Title);
                parts.Add(item.Subtitle);
                parts.Add(item.GameId);
                parts.Add(item.RelatedItemId);
                parts.Add(item.Form?.Submit);
                parts.Add(item.Form?.Revision);
                var formEffects = item.Form?.Effects;
                parts.Add(formEffects is null ? null : string.Join(",", formEffects));
            }
        }
        return EffectPlanner.Fingerprint(parts.ToArray());
    }

    private async Task<SurfaceExchangeResult> InvokeExchangeAsync(
        SurfaceExchangeResolution resolution,
        CancellationToken ct)
    {
        var request = resolution.CanonicalRequest;
        AuthorizeDependency(resolution.Provider, ExchangeKind);
        SurfaceExchangeResult? result;
        try
        {
            result = await resolution.Provider.ExchangeAsync(request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SurfaceEditException exception)
        {
            throw MapExchangeRefusal(resolution, exception);
        }
        catch (NotSupportedException)
        {
            throw SurfaceError(
                SurfaceExchangeCodes.Unsupported,
                $"Surface '{request.SurfaceId}' does not support private exchange.",
                request.SurfaceId,
                resolution.Resolved.Owner,
                itemId: request.ItemId);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw SurfaceError(
                SurfaceExchangeCodes.Rejected,
                "The surface provider rejected the exchange.",
                request.SurfaceId,
                resolution.Resolved.Owner,
                reason: RedactExchangeMessage(exception.Message, request),
                itemId: request.ItemId);
        }

        if (resolution.Effects.Count > 0)
            _state.PublishDomain("surfaces");

        return ValidateExchangeResult(result, resolution);
    }

    private static SurfaceExchangeResult ValidateExchangeResult(
        SurfaceExchangeResult? result,
        SurfaceExchangeResolution resolution)
    {
        var request = resolution.CanonicalRequest;
        var basic = SurfaceExchangeRequestGuard.ValidateResultBasics(result);
        if (basic is not null)
        {
            throw SurfaceError(
                SurfaceExchangeCodes.Invalid,
                "The surface provider returned an invalid exchange result.",
                request.SurfaceId,
                resolution.Resolved.Owner,
                reason: basic,
                itemId: request.ItemId);
        }

        var validated = result!;
        if (validated.Sections is not null)
        {
            var surface = new ModuleSurface(
                resolution.Resolved.Surface.Id,
                resolution.Resolved.Surface.Title,
                validated.Sections);
            var validation = ValidateSurface(
                surface, resolution.Resolved.Owner, canOrganizeCatalog: false);
            if (validation.Code is not null)
            {
                throw SurfaceError(
                    SurfaceExchangeCodes.Invalid,
                    "The surface provider returned an invalid exchange result.",
                    request.SurfaceId,
                    resolution.Resolved.Owner,
                    reason: "sections",
                    itemId: request.ItemId);
            }
        }

        var encoded = JsonSerializer.SerializeToUtf8Bytes(
            validated, ApplicationApiJsonContext.Default.SurfaceExchangeResult);
        if (encoded.Length > SurfaceExchangeRequestGuard.MaxResultUtf8Bytes)
        {
            throw SurfaceError(
                SurfaceExchangeCodes.TooLarge,
                "The surface exchange result exceeds the response bound; use a file or URL reference instead of returning large content inline.",
                request.SurfaceId,
                resolution.Resolved.Owner,
                itemId: request.ItemId);
        }
        return validated;
    }

    private static ApiException MapExchangeRefusal(
        SurfaceExchangeResolution resolution,
        SurfaceEditException exception)
    {
        var request = resolution.CanonicalRequest;
        var code = IsSafeCodeToken(exception.Code)
            ? exception.Code
            : SurfaceExchangeCodes.Rejected;
        var message = string.IsNullOrWhiteSpace(exception.Message)
            ? "The surface provider rejected the exchange."
            : RedactExchangeMessage(exception.Message, request);
        return SurfaceError(
            code,
            message,
            request.SurfaceId,
            resolution.Resolved.Owner,
            itemId: request.ItemId);
    }

    private static string RedactExchangeMessage(
        string? message,
        SurfaceExchangeRequest request)
    {
        var text = ApiRedaction.RedactText(message ?? string.Empty);
        var values = new List<string>();
        if (!string.IsNullOrEmpty(request.Input))
            values.Add(request.Input);
        if (request.Options is not null)
        {
            foreach (var value in request.Options.Values)
            {
                if (!string.IsNullOrEmpty(value))
                    values.Add(value);
            }
        }
        foreach (var value in values
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(value => value.Length))
        {
            text = text.Replace(value, "***", StringComparison.Ordinal);
        }
        return text;
    }
}
