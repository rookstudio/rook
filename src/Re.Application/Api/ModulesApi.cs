using Re.Product;
using Re.Product.Api;

namespace Re.Application.Api;

public sealed partial class ApplicationApi
{
    /// <inheritdoc />
    public Task<ModulesPage> QueryModulesAsync(
        ModulesQuery? query = null,
        CancellationToken ct = default)
    {
        var request = query ?? new ModulesQuery();
        return GuardAsync(async token =>
        {
            var source = Require(_deps.Modules, "modules");
            var observation = await source
                .ReadModulesAsync(request.IncludeHealth, token)
                .ConfigureAwait(false);
            var state = Snapshot();
            var page = ApiPaging.Slice(
                observation.Modules,
                request.Page,
                EffectPlanner.Fingerprint(
                    "modules", request.IncludeHealth ? "health" : "status"),
                state);
            return new ModulesPage(
                page.Items,
                page.NextCursor,
                page.Generation,
                page.StateRevision,
                page.DaemonEpoch,
                observation.TrustMode,
                observation.Root,
                observation.BundledRoots,
                observation.Audit,
                observation.Warnings,
                observation.DuplicateIds,
                observation.HealthAvailable,
                observation.ObservedAt);
        }, ct);
    }

    /// <inheritdoc />
    public Task<ModuleDetail> GetModuleAsync(
        string moduleId,
        CancellationToken ct = default)
    {
        var id = RequireText(moduleId, nameof(moduleId));
        return GuardAsync(async token =>
        {
            var source = Require(_deps.Modules, "modules");
            var observation = await source
                .ReadModulesAsync(includeHealth: true, token)
                .ConfigureAwait(false);
            if (observation.DuplicateIds.Contains(id, StringComparer.Ordinal))
            {
                throw new ApiException(new ApiError(
                    ModuleErrorCodes.DuplicateId,
                    $"Module '{id}' is installed in more than one root."));
            }
            var matches = observation.Modules
                .Where(module => string.Equals(module.Id, id, StringComparison.Ordinal))
                .ToArray();
            if (matches.Length == 0)
            {
                throw new ApiException(new ApiError(
                    ModuleErrorCodes.NotFound,
                    $"No installed module has id '{id}'."));
            }
            if (matches.Length > 1)
            {
                throw new ApiException(new ApiError(
                    ModuleErrorCodes.DuplicateId,
                    $"Module '{id}' is installed in more than one root."));
            }
            var state = Snapshot();
            return new ModuleDetail(
                matches[0],
                observation.TrustMode,
                observation.Audit,
                observation.Warnings,
                observation.HealthAvailable,
                state.CatalogGeneration,
                state.Revision)
            {
                DaemonEpoch = state.DaemonEpoch,
            };
        }, ct);
    }

    /// <inheritdoc />
    public Task<ModuleRegistryPage> QueryModuleRegistryAsync(
        ModuleRegistryQuery? query = null,
        CancellationToken ct = default)
    {
        var request = query ?? new ModuleRegistryQuery();
        return GuardAsync(async token =>
        {
            var source = Require(_deps.Modules, "modules");
            var observation = await source
                .ReadRegistryAsync(request.Refresh, token)
                .ConfigureAwait(false);
            var state = Snapshot();
            var page = ApiPaging.Slice(
                observation.Modules,
                request.Page,
                EffectPlanner.Fingerprint(
                    "module-registry", request.Refresh ? "refresh" : "cached"),
                state);
            return new ModuleRegistryPage(
                page.Items,
                page.NextCursor,
                page.Generation,
                page.StateRevision,
                page.DaemonEpoch,
                observation.Source,
                observation.Name,
                observation.IssuedAt,
                observation.ExpiresAt,
                observation.Stale,
                observation.Warning,
                observation.Sources,
                observation.HiddenForPlatform);
        }, ct);
    }
}
