using System.Globalization;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;
using ApiEffect = Re.Product.Api.Effect;

namespace Re.Application.Api;

/// <summary>Stable error and diagnostic codes for reviewed surface form plans and submissions.</summary>
internal static class SurfaceFormCodes
{
    public const string Unsupported = "surface.form-unsupported";
    public const string ReadOnly = "surface.form-read-only";
    public const string ItemNotFound = "surface.item-not-found";
    public const string InputInvalid = "surface.form-input-invalid";
    public const string Stale = "surface.form-stale";
    public const string Rejected = "surface.form-rejected";
}

public sealed partial class ApplicationApi : ISurfaceFormApi
{
    private const string FormKind = "surface.form";

    private sealed record SurfaceFormResolution(
        EffectPlanView Plan,
        ResolvedSurface Resolved,
        ISurfaceFormProvider Provider,
        SurfaceForm Form,
        string InputFingerprint,
        SurfaceFormRequest CanonicalRequest);

    /// <inheritdoc />
    public async Task<EffectPlanView> PlanSurfaceFormAsync(
        SurfaceFormRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SurfaceFormRequestGuard.EnsureValid(request);
        var state = Snapshot();
        var resolution = await ResolveFormAsync(request, state, ct).ConfigureAwait(false);
        return resolution.Plan;
    }

    /// <inheritdoc />
    public async Task<OperationHandle<bool>> SubmitSurfaceFormAsync(
        SurfaceFormRequest request,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SurfaceFormRequestGuard.EnsureValid(request);
        SurfaceFormResolution preflight = null!;
        StateSnapshot preflightState = default!;
        await _planner.ExclusiveAsync(async token =>
        {
            preflightState = Snapshot();
            preflight = await ResolveFormAsync(request, preflightState, token)
                .ConfigureAwait(false);
            EffectPlanner.RequirePlan(preflight.Plan, consent);
            return true;
        }, ct).ConfigureAwait(false);

        var fingerprint = EffectPlanner.RequestFingerprint(
            FormKind,
            preflight.InputFingerprint,
            preflightState,
            preflight.Plan.PlanHash,
            consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Apply {preflight.Form.Submit} for {request.SurfaceId}",
            FormKind,
            async (context, token) =>
            {
                SurfaceFormResolution locked = null!;
                await _planner.ExclusiveAsync(async lockToken =>
                {
                    locked = await ResolveFormAsync(request, Snapshot(), lockToken)
                        .ConfigureAwait(false);
                    EffectPlanner.RequirePlan(locked.Plan, consent);
                    return true;
                }, token).ConfigureAwait(false);
                var provider = locked.Provider;
                var canonicalRequest = locked.CanonicalRequest;
                return await RunOperationAsync(async inner =>
                {
                    AuthorizeDependency(provider, FormKind);
                    try
                    {
                        await provider.SubmitAsync(canonicalRequest, inner).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (SurfaceEditException exception)
                    {
                        throw MapFormRefusal(request, locked, exception);
                    }
                    catch (NotSupportedException)
                    {
                        throw SurfaceError(
                            SurfaceFormCodes.Unsupported,
                            $"Surface '{request.SurfaceId}' does not support form submission.",
                            request.SurfaceId,
                            locked.Resolved.Owner,
                            itemId: request.ItemId);
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        throw SurfaceError(
                            SurfaceFormCodes.Rejected,
                            "The surface provider rejected the form submission.",
                            request.SurfaceId,
                            locked.Resolved.Owner,
                            itemId: request.ItemId,
                            reason: RedactFormMessage(
                                exception.Message,
                                locked.CanonicalRequest.Values));
                    }

                    _state.PublishDomain("surfaces", operationId: context.OperationId);
                    return OperationRunResult<bool>.Success(true);
                }, token).ConfigureAwait(false);
            },
            moduleId: preflight.Resolved.Owner);
    }

    private async Task<SurfaceFormResolution> ResolveFormAsync(
        SurfaceFormRequest request,
        StateSnapshot state,
        CancellationToken ct)
    {
        var resolved = await ResolveSurfaceAsync(
            request.SurfaceId,
            FormKind,
            kind: FormKind,
            requireCatalogRole: false,
            ct).ConfigureAwait(false);
        var item = FindSurfaceItem(resolved.Surface, request.ItemId)
            ?? throw SurfaceError(
                SurfaceFormCodes.ItemNotFound,
                $"Surface '{request.SurfaceId}' has no item '{request.ItemId}'.",
                request.SurfaceId,
                resolved.Owner,
                itemId: request.ItemId);
        var form = item.Form
            ?? throw SurfaceError(
                SurfaceFormCodes.Unsupported,
                $"Surface item '{request.ItemId}' is not an interactive form.",
                request.SurfaceId,
                resolved.Owner,
                itemId: request.ItemId);
        if (form.Submit is null)
        {
            throw SurfaceError(
                SurfaceFormCodes.ReadOnly,
                $"Surface item '{request.ItemId}' is read-only.",
                request.SurfaceId,
                resolved.Owner,
                itemId: request.ItemId);
        }
        if (resolved.Registration.Provider is not ISurfaceFormProvider provider)
        {
            throw SurfaceError(
                SurfaceFormCodes.Unsupported,
                $"Surface '{request.SurfaceId}' does not support form submission.",
                request.SurfaceId,
                resolved.Owner,
                itemId: request.ItemId);
        }
        if (!string.Equals(form.Revision, request.Revision, StringComparison.Ordinal))
        {
            throw SurfaceError(
                SurfaceFormCodes.Stale,
                "The form changed since it was reviewed.",
                request.SurfaceId,
                resolved.Owner,
                itemId: request.ItemId);
        }

        var canonical = ValidateFormValues(form, request, resolved);
        var effects = form.Effects!
            .Distinct(StringComparer.Ordinal)
            .OrderBy(token => token, StringComparer.Ordinal)
            .Select(token => new ApiEffect(
                FormEffectKind(token),
                $"surface:{request.SurfaceId}/item:{request.ItemId}",
                $"{ApiRedaction.RedactText(form.Submit)} {ApiRedaction.RedactText(item.Title)}"))
            .ToArray();
        var grants = effects.Select(effect => effect.Kind).Distinct().ToArray();
        var input = BuildFormInputFingerprint(request, resolved, item, form, canonical);
        var plan = EffectPlanner.Plan(
            FormKind,
            input,
            null,
            true,
            effects,
            grants,
            [],
            state);
        var canonicalRequest = new SurfaceFormRequest(
            request.SurfaceId,
            request.ItemId,
            request.Revision,
            canonical);
        return new SurfaceFormResolution(
            plan, resolved, provider, form, input, canonicalRequest);
    }

    private static IReadOnlyDictionary<string, string> ValidateFormValues(
        SurfaceForm form,
        SurfaceFormRequest request,
        ResolvedSurface resolved)
    {
        var editable = form.Fields.Where(field => !field.ReadOnly).ToArray();
        if (request.Values.Count != editable.Length)
            throw FormInputInvalid(request, resolved);
        var editableNames = new HashSet<string>(
            editable.Select(field => field.Name),
            StringComparer.Ordinal);
        var supplied = new Dictionary<string, string>(request.Values.Count, StringComparer.Ordinal);
        foreach (var pair in request.Values)
        {
            if (pair.Key is null
                || pair.Value is null
                || !editableNames.Contains(pair.Key)
                || !supplied.TryAdd(pair.Key, pair.Value))
            {
                throw FormInputInvalid(request, resolved);
            }
        }
        if (supplied.Count != editable.Length)
            throw FormInputInvalid(request, resolved);
        var canonical = new Dictionary<string, string>(editable.Length, StringComparer.Ordinal);
        foreach (var field in editable)
        {
            if (!supplied.TryGetValue(field.Name, out var value)
                || !ValidateFormValue(field, value))
            {
                throw FormInputInvalid(request, resolved);
            }
            canonical[field.Name] = CanonicalFormValue(field, value);
        }
        return canonical;
    }

    private static string CanonicalFormValue(SettingField field, string value) =>
        field.Type == "int"
            ? int.Parse(
                value,
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)
            : value;

    private static string BuildFormInputFingerprint(
        SurfaceFormRequest request,
        ResolvedSurface resolved,
        SurfaceItem item,
        SurfaceForm form,
        IReadOnlyDictionary<string, string> canonical)
    {
        var parts = new List<string?>
        {
            "surface.form",
            resolved.Owner ?? string.Empty,
            resolved.Surface.Id,
            request.SurfaceId,
            request.ItemId,
            item.GameId ?? string.Empty,
            item.Title,
            item.Subtitle ?? string.Empty,
            item.RelatedItemId ?? string.Empty,
            form.Submit,
            form.Revision,
            string.Join(
                ',',
                form.Effects!.OrderBy(token => token, StringComparer.Ordinal)),
        };
        foreach (var field in form.Fields.OrderBy(field => field.Name, StringComparer.Ordinal))
        {
            parts.Add(field.Name);
            parts.Add(field.Type);
            parts.Add(field.Label);
            parts.Add(field.Default ?? "\0");
            parts.Add(field.ReadOnly ? "1" : "0");
            parts.Add(field.Choices is null ? "\0" : string.Join('\u001f', field.Choices));
        }
        foreach (var pair in canonical.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            parts.Add(pair.Key);
            parts.Add(pair.Value);
        }
        return EffectPlanner.Fingerprint(parts.ToArray());
    }

    private static EffectKind FormEffectKind(string token) => token switch
    {
        SurfaceFormEffects.Write => EffectKind.Write,
        SurfaceFormEffects.Delete => EffectKind.Delete,
        SurfaceFormEffects.Network => EffectKind.Network,
        SurfaceFormEffects.Process => EffectKind.Process,
        _ => throw new InvalidOperationException("Unknown form effect token."),
    };

    private static ApiException FormInputInvalid(
        SurfaceFormRequest request,
        ResolvedSurface resolved) =>
        SurfaceError(
            SurfaceFormCodes.InputInvalid,
            "The form values do not match the current editable fields.",
            request.SurfaceId,
            resolved.Owner,
            itemId: request.ItemId);

    private static ApiException MapFormRefusal(
        SurfaceFormRequest request,
        SurfaceFormResolution resolution,
        SurfaceEditException exception)
    {
        var code = IsSafeCodeToken(exception.Code)
            ? exception.Code
            : SurfaceFormCodes.Rejected;
        var message = string.IsNullOrWhiteSpace(exception.Message)
            ? "The surface provider rejected the form submission."
            : RedactFormMessage(
                exception.Message,
                resolution.CanonicalRequest.Values);
        return SurfaceError(
            code,
            message,
            request.SurfaceId,
            resolution.Resolved.Owner,
            itemId: request.ItemId);
    }

    private static string RedactFormMessage(
        string? message,
        IReadOnlyDictionary<string, string> values)
    {
        var text = ApiRedaction.RedactText(message ?? string.Empty);
        foreach (var value in values.Values
            .Where(value => !string.IsNullOrEmpty(value))
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(value => value.Length))
        {
            text = text.Replace(value, "***", StringComparison.Ordinal);
        }
        return text;
    }
}
