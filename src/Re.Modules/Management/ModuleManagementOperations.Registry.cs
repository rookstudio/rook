using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Modules.Management;

internal sealed partial class ModuleManagementOperations
{
    private async Task<ProductCommandResult> RegistryUpdateAsync(
        ModuleRegistryUpdateInput input,
        CancellationToken ct)
    {
        var requested = string.IsNullOrWhiteSpace(input.Id) ? null : input.Id.Trim();
        if (requested is not null && input.All)
        {
            return ProductCommandResult.Failure(
                "Pass either a module id or --all, not both; nothing was updated.");
        }

        if (requested is null && !input.All)
        {
            return ProductCommandResult.Failure(
                "Name an installed registry module id, or pass --all; nothing was updated.");
        }

        if (requested is not null && !IsSafeModuleId(requested))
        {
            return ProductCommandResult.Failure(
                $"'{requested}' is not a safe module id; nothing was updated.");
        }

        if (input.All
            && (!string.IsNullOrWhiteSpace(input.Range)
                || !string.IsNullOrWhiteSpace(input.With)))
        {
            return ProductCommandResult.Failure(
                "--range and --with apply to one module id; they cannot be combined with --all. "
                + "Nothing was updated.");
        }

        var loader = new ModuleRegistryLoader(deployment, services);
        var load = await loader.LoadAsync(input.Registry, input.Refresh, ct).ConfigureAwait(false);
        if (load.Registry is null)
            return ProductCommandResult.Failure(load.Error ?? "The module registry could not be loaded.");

        var feed = await RevocationFeedAsync(deployment.TrustPolicy, ct).ConfigureAwait(false);
        if (feed.Error is not null)
            return ProductCommandResult.Failure(feed.Error);

        var root = RootPath();
        var installed = InstalledUserModules();
        var rows = new List<ModuleRegistryUpdateRow>();
        if (requested is not null)
        {
            if (BundledModulePath(requested) is { } bundled)
            {
                return ProductCommandResult.Failure(
                    $"Module '{requested}' is bundled with the launcher at '{bundled}'. "
                    + "Install a launcher update for it; the registry cannot replace a bundled "
                    + "module.");
            }

            if (!installed.TryGetValue(requested, out var state))
            {
                return ProductCommandResult.Failure(
                    $"Module '{requested}' is not installed in '{root}'. "
                    + $"Use `rl module registry install {requested}` for a first installation.");
            }

            if (!state.Registry)
            {
                return ProductCommandResult.Failure(
                    $"Module '{requested}' was installed from a local directory "
                    + $"(distribution '{ModuleDistributions.Bundled}'). Only modules whose "
                    + "manifest declares distribution 'registry' update from the registry.");
            }

            var installView = await AppendRegistryUpdateAsync(
                requested, state.Version, rows, loader, load, feed, input, ct)
                .ConfigureAwait(false);
            return RegistryUpdateResult(load, input, requested, rows, feed, installView);
        }
        else
        {
            return await RegistryUpdateAllAsync(loader, load, feed, input, ct)
                .ConfigureAwait(false);
        }
    }

    private static ProductCommandResult RegistryUpdateResult(
        ModuleRegistryLoad load,
        ModuleRegistryUpdateInput input,
        string? requested,
        List<ModuleRegistryUpdateRow> rows,
        ModuleRevocationFeedResult feed,
        ModuleRegistryInstallView? installView = null)
    {
        var updated = rows.Count(row => row.Status == "updated");
        var failed = rows
            .Where(row => row.Status == "failed")
            .Select(row => row.Id)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var warnings = new List<string>();
        void AddWarning(string? warning)
        {
            if (!string.IsNullOrWhiteSpace(warning) && !warnings.Contains(warning))
                warnings.Add(warning);
        }

        AddWarning(load.Warning);
        AddWarning(feed.Warning);
        foreach (var warning in installView?.Warnings ?? [])
            AddWarning(warning);
        var revocation = installView?.Revocation
            ?? (feed.List is null ? feed.State : feed.List.Stale ? "stale" : "fresh");
        var view = new ModuleRegistryUpdateView(
            requested,
            input.All,
            load.Source,
            rows.ToArray())
        {
            Warnings = warnings,
            Skipped = installView?.Skipped ?? [],
            Revocation = revocation,
        };
        var fields = new List<ResultField>
        {
            new("Registry", load.Registry!.Document.Name),
            new("Source", load.Source),
            new("Requested", requested ?? "all"),
            new("Updated", updated == 0 ? "none" : updated.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var row in rows)
        {
            var detail = row.To is null ? row.From : $"{row.From} -> {row.To}";
            if (row.Reason is { Length: > 0 } reason
                && row.Status is "failed" or "skipped")
            {
                detail += $"  ({reason})";
            }

            if (row.Backup is not null)
                detail += $"  backup {row.Backup}";
            fields.Add(new ResultField(row.Id, $"{detail}  [{row.Status}]"));
        }

        foreach (var warning in warnings)
            fields.Add(new ResultField("Warning", warning));
        fields.Add(new ResultField(
            "Next",
            updated == 0 ? "Nothing changed." : RestartAdvice));

        if (failed.Length > 0)
        {
            var message =
                $"registry update failed for {string.Join(", ", failed)}; the transaction was "
                + "rolled back and no module changed.";
            fields.Add(new ResultField("Error", message));
            return new ProductCommandResult(false, fields, view)
            {
                Error = new ProductError("module.registry.update-failed", message),
            };
        }

        return new ProductCommandResult(true, fields, view);
    }

    /// <summary>Resolves every installed registry root against one shared selection, then commits
    /// the whole result as one transaction. A cross-root dependency conflict or any failed package
    /// leaves the profile exactly as it was; <c>--all</c> is no longer a sequence of independent
    /// installs.</summary>
    private async Task<ProductCommandResult> RegistryUpdateAllAsync(
        ModuleRegistryLoader loader,
        ModuleRegistryLoad load,
        ModuleRevocationFeedResult feed,
        ModuleRegistryUpdateInput input,
        CancellationToken ct)
    {
        var installed = InstalledUserModules();
        var rows = new List<ModuleRegistryUpdateRow>();
        var roots = new List<ModuleRegistryDependency>();
        var provided = InstalledVersions();
        foreach (var (id, state) in installed.OrderBy(
                     pair => pair.Key,
                     StringComparer.Ordinal))
        {
            if (!state.Registry)
            {
                rows.Add(new ModuleRegistryUpdateRow(
                    id,
                    state.Version,
                    null,
                    "skipped",
                    null,
                    null,
                    "installed from a local directory (distribution "
                    + $"'{ModuleDistributions.Bundled}')"));
                continue;
            }

            if (BundledModulePath(id) is not null)
            {
                rows.Add(new ModuleRegistryUpdateRow(
                    id,
                    state.Version,
                    null,
                    "skipped",
                    null,
                    null,
                    "bundled with the launcher"));
                continue;
            }

            var offer = HighestOffer(load.Registry!, id);
            if (offer is null)
            {
                rows.Add(new ModuleRegistryUpdateRow(
                    id,
                    state.Version,
                    null,
                    "failed",
                    null,
                    null,
                    "the signed registry has no offer for this module"));
                continue;
            }

            if (IsAtLeast(state.Version, offer.Value.ToString()))
            {
                rows.Add(new ModuleRegistryUpdateRow(
                    id,
                    state.Version,
                    offer.Value.ToString(),
                    "up-to-date",
                    null,
                    null,
                    null));
                continue;
            }

            roots.Add(new ModuleRegistryDependency(id, "*"));
            provided.Remove(id);
        }

        if (rows.Any(row => row.Status == "failed"))
            return RegistryUpdateResult(load, input, requested: null, rows, feed);
        if (roots.Count == 0)
            return RegistryUpdateResult(load, input, requested: null, rows, feed);

        var resolution = load.Registry!.ResolveAll(roots, provided, out var error);
        if (resolution is null)
        {
            foreach (var root in roots)
            {
                rows.Add(new ModuleRegistryUpdateRow(
                    root.Id,
                    installed.TryGetValue(root.Id, out var state) ? state.Version : string.Empty,
                    null,
                    "failed",
                    null,
                    null,
                    error));
            }

            return RegistryUpdateResult(load, input, requested: null, rows, feed);
        }

        if (TryFindDowngrade(resolution, InstalledVersions(), out var downgrade))
        {
            foreach (var root in roots)
            {
                rows.Add(new ModuleRegistryUpdateRow(
                    root.Id,
                    installed.TryGetValue(root.Id, out var state) ? state.Version : string.Empty,
                    null,
                    "failed",
                    null,
                    null,
                    downgrade));
            }

            return RegistryUpdateResult(load, input, requested: null, rows, feed);
        }

        var selectInput = new ModuleRegistryInstallInput(
            "all",
            input.Registry,
            Range: null,
            With: null,
            Replace: false,
            Refresh: false);
        var install = await ApplyRegistryResolutionAsync(
                loader, load, feed, selectInput, resolution, ct)
            .ConfigureAwait(false);
        if (!install.Succeeded)
        {
            foreach (var root in roots)
            {
                rows.Add(new ModuleRegistryUpdateRow(
                    root.Id,
                    installed.TryGetValue(root.Id, out var state) ? state.Version : string.Empty,
                    null,
                    "failed",
                    null,
                    null,
                    FailureText(install)));
            }

            return RegistryUpdateResult(load, input, requested: null, rows, feed);
        }

        var installView = install.Payload as ModuleRegistryInstallView;
        var packages = installView?.Packages ?? [];
        var rootIds = roots.Select(root => root.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var root in roots)
        {
            var package = packages.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, root.Id, StringComparison.Ordinal));
            if (package is null)
            {
                rows.Add(new ModuleRegistryUpdateRow(
                    root.Id,
                    installed.TryGetValue(root.Id, out var state) ? state.Version : string.Empty,
                    null,
                    "up-to-date",
                    null,
                    null,
                    null));
                continue;
            }

            rows.Add(new ModuleRegistryUpdateRow(
                root.Id,
                installed.TryGetValue(root.Id, out var previousState) ? previousState.Version : string.Empty,
                package.Version,
                "updated",
                package.Backup,
                package.Path,
                null));
        }

        foreach (var package in packages)
        {
            if (rootIds.Contains(package.Id)
                || rows.Any(row => string.Equals(row.Id, package.Id, StringComparison.Ordinal)))
                continue;

            rows.Add(new ModuleRegistryUpdateRow(
                package.Id,
                provided.TryGetValue(package.Id, out var previous) ? previous : string.Empty,
                package.Version,
                "updated",
                package.Backup,
                package.Path,
                "dependency"));
        }

        return RegistryUpdateResult(load, input, requested: null, rows, feed, installView);
    }

    private static bool TryFindDowngrade(
        ModuleRegistryResolution resolution,
        IReadOnlyDictionary<string, string> installed,
        out string message)
    {
        foreach (var package in resolution.Packages)
        {
            if (!installed.TryGetValue(package.Id, out var current)
                || !ModuleVersion.TryParse(current, out var currentVersion, out _)
                || !ModuleVersion.TryParse(package.Version, out var selectedVersion, out _)
                || selectedVersion.CompareTo(currentVersion) >= 0)
            {
                continue;
            }

            message = $"the update would downgrade '{package.Id}' from {current} to "
                + $"{package.Version}; install that version explicitly instead.";
            return true;
        }

        message = string.Empty;
        return false;
    }

    private static ModuleVersion? HighestOffer(ModuleRegistry registry, string id)
    {
        ModuleVersion? highest = null;
        foreach (var entry in registry.Document.Modules ?? [])
        {
            if (!string.Equals(entry.Id, id, StringComparison.Ordinal)
                || !ModuleVersion.TryParse(entry.Version, out var version, out _))
                continue;
            if (highest is null || version.CompareTo(highest.Value) > 0)
                highest = version;
        }

        return highest;
    }

    /// <summary>Resolves and installs the newest offer for one installed module, then records the
    /// outcome. Dependencies installed with it also get a row so a surface shows the whole
    /// change; an id already recorded by an earlier target is not duplicated.</summary>
    private async Task<ModuleRegistryInstallView?> AppendRegistryUpdateAsync(
        string id,
        string fromVersion,
        List<ModuleRegistryUpdateRow> rows,
        ModuleRegistryLoader loader,
        ModuleRegistryLoad load,
        ModuleRevocationFeedResult feed,
        ModuleRegistryUpdateInput input,
        CancellationToken ct)
    {
        var before = InstalledVersions();
        before.Remove(id);
        var resolution = load.Registry!.Resolve(
            id,
            input.Range,
            ParseOptionalIds(input.With),
            before,
            out var error);
        if (resolution is null)
        {
            rows.Add(new ModuleRegistryUpdateRow(
                id, fromVersion, null, "failed", null, null, error));
            return null;
        }

        var offer = resolution.Packages.FirstOrDefault(
            package => string.Equals(package.Id, id, StringComparison.Ordinal));
        if (offer is null)
        {
            rows.Add(new ModuleRegistryUpdateRow(
                id,
                fromVersion,
                null,
                "failed",
                null,
                null,
                "the signed registry has no offer for this module"));
            return null;
        }

        if (TryFindDowngrade(resolution, before, out var downgrade))
        {
            rows.Add(new ModuleRegistryUpdateRow(
                id,
                fromVersion,
                null,
                "failed",
                null,
                null,
                downgrade));
            return null;
        }

        var rootCurrent = IsAtLeast(fromVersion, offer.Version);
        if (rootCurrent)
        {
            var pending = resolution.Packages.Any(selection =>
                !string.Equals(selection.Id, id, StringComparison.Ordinal)
                && (!before.TryGetValue(selection.Id, out var present)
                    || !string.Equals(present, selection.Version, StringComparison.Ordinal)));
            if (!pending)
            {
                rows.Add(new ModuleRegistryUpdateRow(
                    id, fromVersion, offer.Version, "up-to-date", null, null, null));
                return null;
            }
        }

        var install = await ApplyRegistryInstallAsync(
            loader,
            load,
            feed,
            new ModuleRegistryInstallInput(
                id,
                input.Registry,
                input.Range,
                input.With,
                Replace: false,
                Refresh: false),
            ct,
            includeRequested: !rootCurrent).ConfigureAwait(false);
        if (!install.Succeeded)
        {
            rows.Add(new ModuleRegistryUpdateRow(
                id, fromVersion, offer.Version, "failed", null, null, FailureText(install)));
            return null;
        }

        var installView = install.Payload as ModuleRegistryInstallView;
        var packages = installView?.Packages ?? [];
        var target = packages.FirstOrDefault(
            package => string.Equals(package.Id, id, StringComparison.Ordinal));
        if (target is null)
        {
            // The root was already current, but a dependency may still have moved.
            rows.Add(new ModuleRegistryUpdateRow(
                id, fromVersion, offer.Version, "up-to-date", null, null, null));
        }
        else
        {
            rows.Add(new ModuleRegistryUpdateRow(
                id, fromVersion, target.Version, "updated", target.Backup, target.Path, null));
        }

        foreach (var package in packages)
        {
            if (string.Equals(package.Id, id, StringComparison.Ordinal))
                continue;
            if (rows.Any(row => string.Equals(row.Id, package.Id, StringComparison.Ordinal)))
                continue;

            rows.Add(new ModuleRegistryUpdateRow(
                package.Id,
                before.TryGetValue(package.Id, out var previous) ? previous : string.Empty,
                package.Version,
                "updated",
                package.Backup,
                package.Path,
                "dependency"));
        }

        return installView;
    }

}
