using System.Globalization;
using Re.Product;
using Re.Product.Api;
using ApiEffect = Re.Product.Api.Effect;

namespace Re.Application.Api;

/// <summary>Stable error and diagnostic codes for reviewed surface package installs and removals.</summary>
internal static class SurfaceInstallCodes
{
    public const string Unsupported = "surface.install-unsupported";
    public const string Stale = "surface.install-stale";
    public const string Rejected = "surface.install-rejected";
    public const string ItemNotFound = "surface.item-not-found";
    public const string Installed = "surface.install-installed";
    public const string Incompatible = "surface.install-incompatible";
    public const string RemoveUnsupported = "surface.remove-unsupported";
    public const string RemoveRejected = "surface.remove-rejected";
    public const string RemoveNotInstalled = "surface.remove-not-installed";
}

public sealed partial class ApplicationApi : ISurfaceInstallApi
{
    private const string InstallKind = "surface.install";
    private const string RemoveKind = "surface.remove";
    private const int MaximumReportedStageLength = 256;

    private sealed record SurfaceInstallResolution(
        EffectPlanView Plan,
        ResolvedSurface Resolved,
        ISurfacePackageInstaller Installer,
        ISurfacePackageRemover? Remover,
        SurfaceItem Item,
        SurfacePackage Package);

    /// <inheritdoc />
    public async Task<EffectPlanView> PlanSurfaceInstallAsync(
        SurfaceInstallRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateSurfaceInstallRequest(request);
        var state = Snapshot();
        var resolution = await ResolveInstallAsync(request, state, ct).ConfigureAwait(false);
        return resolution.Plan;
    }

    /// <inheritdoc />
    public async Task<OperationHandle<bool>> InstallSurfacePackageAsync(
        SurfaceInstallRequest request,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateSurfaceInstallRequest(request);
        var removing = request.Remove;
        var kind = removing ? RemoveKind : InstallKind;
        SurfaceInstallResolution preflight = null!;
        StateSnapshot preflightState = default!;
        await _planner.ExclusiveAsync(async token =>
        {
            preflightState = Snapshot();
            preflight = await ResolveInstallAsync(request, preflightState, token)
                .ConfigureAwait(false);
            EffectPlanner.RequirePlan(preflight.Plan, consent);
            return true;
        }, ct).ConfigureAwait(false);

        var input = EffectPlanner.Fingerprint(
            kind,
            request.SurfaceId,
            request.ItemId,
            request.Revision);
        var fingerprint = EffectPlanner.RequestFingerprint(
            kind, input, preflightState, preflight.Plan.PlanHash, consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"{(removing ? "Remove" : "Install")} package from {request.SurfaceId}",
            kind,
            async (context, token) =>
            {
                SurfaceInstallResolution locked = null!;
                await _planner.ExclusiveAsync(async lockToken =>
                {
                    locked = await ResolveInstallAsync(request, Snapshot(), lockToken)
                        .ConfigureAwait(false);
                    EffectPlanner.RequirePlan(locked.Plan, consent);
                    return true;
                }, token).ConfigureAwait(false);
                var installer = locked.Installer;
                var remover = locked.Remover;
                var itemId = request.ItemId;
                var revision = request.Revision;
                return await RunOperationAsync(async inner =>
                {
                    AuthorizeDependency(removing ? remover! : installer, kind);
                    try
                    {
                        if (removing)
                        {
                            await remover!.RemoveAsync(
                                itemId,
                                revision,
                                stage => ReportInstallStage(context, stage),
                                inner).ConfigureAwait(false);
                        }
                        else
                        {
                            await installer.InstallAsync(
                                itemId,
                                revision,
                                stage => ReportInstallStage(context, stage),
                                inner).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (SurfaceEditException exception)
                    {
                        throw MapInstallRefusal(request, locked, exception);
                    }
                    catch (NotSupportedException)
                    {
                        throw SurfaceError(
                            removing ? SurfaceInstallCodes.RemoveUnsupported
                                : SurfaceInstallCodes.Unsupported,
                            removing
                                ? $"Surface '{request.SurfaceId}' does not support package removal."
                                : $"Surface '{request.SurfaceId}' does not support package installation.",
                            request.SurfaceId,
                            locked.Resolved.Owner,
                            itemId: request.ItemId);
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        throw SurfaceError(
                            removing ? SurfaceInstallCodes.RemoveRejected
                                : SurfaceInstallCodes.Rejected,
                            removing
                                ? "The surface provider rejected the package removal."
                                : "The surface provider rejected the package installation.",
                            request.SurfaceId,
                            locked.Resolved.Owner,
                            reason: exception.Message,
                            itemId: request.ItemId);
                    }

                    _state.PublishDomain("surfaces", operationId: context.OperationId);
                    return OperationRunResult<bool>.Success(true);
                }, token).ConfigureAwait(false);
            },
            moduleId: preflight.Resolved.Owner);
    }

    private async Task<SurfaceInstallResolution> ResolveInstallAsync(
        SurfaceInstallRequest request,
        StateSnapshot state,
        CancellationToken ct)
    {
        var removing = request.Remove;
        var kind = removing ? RemoveKind : InstallKind;
        var resolved = await ResolveSurfaceAsync(
            request.SurfaceId,
            kind,
            kind: null,
            requireCatalogRole: false,
            ct).ConfigureAwait(false);
        ISurfacePackageInstaller installer;
        ISurfacePackageRemover? remover = null;
        if (removing)
        {
            if (resolved.Registration.Provider is not ISurfacePackageRemover removeProvider)
            {
                throw SurfaceError(
                    SurfaceInstallCodes.RemoveUnsupported,
                    $"Surface '{request.SurfaceId}' does not support package removal.",
                    request.SurfaceId,
                    resolved.Owner);
            }
            installer = removeProvider;
            remover = removeProvider;
        }
        else
        {
            if (resolved.Registration.Provider is not ISurfacePackageInstaller installProvider)
            {
                throw SurfaceError(
                    SurfaceInstallCodes.Unsupported,
                    $"Surface '{request.SurfaceId}' does not support package installation.",
                    request.SurfaceId,
                    resolved.Owner);
            }
            installer = installProvider;
        }

        var item = FindSurfaceItem(resolved.Surface, request.ItemId)
            ?? throw SurfaceError(
                SurfaceInstallCodes.ItemNotFound,
                $"Surface '{request.SurfaceId}' has no item '{request.ItemId}'.",
                request.SurfaceId,
                resolved.Owner,
                itemId: request.ItemId);
        if (item.Package is not { } package)
        {
            throw SurfaceError(
                removing ? SurfaceInstallCodes.RemoveUnsupported
                    : SurfaceInstallCodes.Unsupported,
                removing
                    ? $"Surface item '{request.ItemId}' is not a removable package."
                    : $"Surface item '{request.ItemId}' is not an installable package offer.",
                request.SurfaceId,
                resolved.Owner,
                itemId: request.ItemId);
        }
        if (!string.Equals(package.Revision, request.Revision, StringComparison.Ordinal))
        {
            throw SurfaceError(
                SurfaceInstallCodes.Stale,
                "The package offer changed since it was reviewed.",
                request.SurfaceId,
                resolved.Owner,
                itemId: request.ItemId);
        }

        var diagnostics = new List<ApiDiagnostic>();
        bool canApply;
        if (removing)
        {
            if (!package.Installed)
            {
                diagnostics.Add(PackageDiagnostic(
                    SurfaceInstallCodes.RemoveNotInstalled,
                    "This package is not installed and cannot be removed.",
                    request,
                    package));
            }
            if (!package.CanRemove)
            {
                diagnostics.Add(PackageDiagnostic(
                    SurfaceInstallCodes.RemoveUnsupported,
                    "This package cannot be removed by its provider.",
                    request,
                    package));
            }
            canApply = package.Installed && package.CanRemove;
        }
        else
        {
            if (!package.Compatible)
            {
                diagnostics.Add(PackageDiagnostic(
                    SurfaceInstallCodes.Incompatible,
                    "This package is not compatible with this host.",
                    request,
                    package));
            }
            if (package.Installed)
            {
                diagnostics.Add(PackageDiagnostic(
                    SurfaceInstallCodes.Installed,
                    "This exact package is already installed.",
                    request,
                    package));
            }
            canApply = package.Compatible && !package.Installed;
        }

        var packageLabel = PackageLabel(package);
        var detail = removing
            ? $"Remove {packageLabel}{TargetSuffix(package, "from")}"
            : $"Install {packageLabel}{TargetSuffix(package, "to")}{UpdateSuffix(package)}";
        var effects = removing
            ? new[]
            {
                new ApiEffect(
                    EffectKind.Delete,
                    $"surface:{request.SurfaceId}/item:{item.Id}",
                    detail),
            }
            : new[]
            {
                new ApiEffect(
                    EffectKind.Write,
                    $"surface:{request.SurfaceId}/item:{item.Id}",
                    detail),
                new ApiEffect(
                    EffectKind.Network,
                    $"surface:{request.SurfaceId}/provider:{package.Provider}",
                    packageLabel),
            };
        var grants = removing
            ? new[] { EffectKind.Delete }
            : new[] { EffectKind.Write, EffectKind.Network };
        var input = EffectPlanner.Fingerprint(
            kind,
            request.SurfaceId,
            request.ItemId,
            request.Revision,
            item.Title,
            item.Subtitle ?? string.Empty,
            item.GameId ?? string.Empty,
            item.RelatedItemId ?? string.Empty,
            package.Provider,
            package.Version,
            package.Channel,
            package.Architecture,
            package.Bytes.ToString(CultureInfo.InvariantCulture),
            package.Compatible ? "compatible" : "incompatible",
            package.Installed ? "installed" : "absent",
            package.Target ?? string.Empty,
            package.ReleaseTag ?? string.Empty,
            package.UpdateFrom ?? string.Empty,
            package.CanRemove ? "removable" : "locked");
        var payload = EffectPlanner.Fingerprint(
            "surface.package",
            kind,
            package.Provider,
            package.Version,
            package.Channel,
            package.Architecture,
            package.Revision,
            package.Bytes.ToString(CultureInfo.InvariantCulture),
            package.Target ?? string.Empty,
            package.ReleaseTag ?? string.Empty,
            package.UpdateFrom ?? string.Empty,
            package.CanRemove ? "removable" : "locked",
            item.Title,
            item.RelatedItemId ?? string.Empty);
        var plan = EffectPlanner.Plan(
            kind,
            input,
            payload,
            canApply,
            effects,
            grants,
            diagnostics,
            state);
        return new SurfaceInstallResolution(plan, resolved, installer, remover, item, package);
    }

    private static void ValidateSurfaceInstallRequest(SurfaceInstallRequest request)
    {
        if (!IsQualifiedSurfaceId(request.SurfaceId))
            throw Invalid("'SurfaceId' must be a qualified surface id.");
        if (!IsSafeToken(request.ItemId))
            throw Invalid("'ItemId' must be a safe non-empty id.");
        if (!IsPackageRevision(request.Revision))
        {
            throw Invalid(
                "'Revision' must be a 128-character lowercase hexadecimal revision.");
        }
    }

    private static SurfaceItem? FindSurfaceItem(ModuleSurface surface, string itemId)
    {
        foreach (var section in surface.Sections)
        {
            foreach (var item in section.Items)
            {
                if (string.Equals(item.Id, itemId, StringComparison.Ordinal))
                    return item;
            }
        }
        return null;
    }

    private static string PackageLabel(SurfacePackage package)
    {
        var label = string.IsNullOrWhiteSpace(package.ReleaseTag)
            ? package.Version
            : $"{package.Version} ({package.ReleaseTag})";
        return ApiRedaction.RedactText(label);
    }

    private static string TargetSuffix(SurfacePackage package, string preposition) =>
        string.IsNullOrWhiteSpace(package.Target)
            ? string.Empty
            : $" {preposition} {ApiRedaction.RedactText(package.Target)}";

    private static string UpdateSuffix(SurfacePackage package) =>
        string.IsNullOrWhiteSpace(package.UpdateFrom)
            ? string.Empty
            : $" alongside {ApiRedaction.RedactText(package.UpdateFrom)} (previous stays installed)";

    private static ApiDiagnostic PackageDiagnostic(
        string code,
        string message,
        SurfaceInstallRequest request,
        SurfacePackage package)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["surfaceId"] = request.SurfaceId,
            ["itemId"] = request.ItemId,
            ["revision"] = package.Revision,
            ["provider"] = package.Provider,
            ["version"] = package.Version,
            ["canRemove"] = package.CanRemove ? "true" : "false",
        };
        if (!string.IsNullOrWhiteSpace(package.Target))
            details["target"] = ApiRedaction.RedactText(package.Target);
        if (!string.IsNullOrWhiteSpace(package.ReleaseTag))
            details["releaseTag"] = ApiRedaction.RedactText(package.ReleaseTag);
        if (!string.IsNullOrWhiteSpace(package.UpdateFrom))
            details["updateFrom"] = ApiRedaction.RedactText(package.UpdateFrom);
        if (request.Remove)
            details["operation"] = "remove";
        return new ApiDiagnostic(
            code,
            ApiSeverity.Error,
            message,
            Details: details);
    }

    private static ApiException MapInstallRefusal(
        SurfaceInstallRequest request,
        SurfaceInstallResolution resolution,
        SurfaceEditException exception)
    {
        var code = IsSafeCodeToken(exception.Code)
            ? exception.Code
            : request.Remove
                ? SurfaceInstallCodes.RemoveRejected
                : SurfaceInstallCodes.Rejected;
        var message = string.IsNullOrWhiteSpace(exception.Message)
            ? request.Remove
                ? "The surface provider rejected the package removal."
                : "The surface provider rejected the package installation."
            : ApiRedaction.RedactText(exception.Message);
        return SurfaceError(
            code,
            message,
            request.SurfaceId,
            resolution.Resolved.Owner,
            itemId: request.ItemId);
    }

    private static void ReportInstallStage(OperationContext context, string? stage)
    {
        if (string.IsNullOrWhiteSpace(stage))
            return;
        var text = ApiRedaction.RedactText(stage.Trim());
        if (text.Length > MaximumReportedStageLength)
            text = text[..MaximumReportedStageLength];
        if (text.Length == 0)
            return;
        context.ReportProgress(new OperationProgress(
            context.OperationId,
            OperationStatus.Running,
            text,
            text,
            0,
            0,
            0,
            0,
            0));
    }
}
