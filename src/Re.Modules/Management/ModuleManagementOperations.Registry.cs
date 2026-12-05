using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using Re.Abi;
using Re.Application.Operations;
using Re.Contracts.Commands;
using Re.Modules;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Vocab.Core;
using Re.Product;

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

            await AppendRegistryUpdateAsync(
                requested, state.Version, rows, loader, load, feed, input, ct)
                .ConfigureAwait(false);
        }
        else
        {
            foreach (var (id, state) in installed.OrderBy(
                         pair => pair.Key,
                         StringComparer.Ordinal))
            {
                if (rows.Any(row => string.Equals(row.Id, id, StringComparison.Ordinal)))
                    continue;

                if (!state.Registry)
                {
                    rows.Add(new ModuleRegistryUpdateRow(
                        id,
                        state.Version,
                        null,
                        "skipped",
                        null,
                        null,
                        $"installed from a local directory (distribution "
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

                await AppendRegistryUpdateAsync(
                    id, state.Version, rows, loader, load, feed, input, ct)
                    .ConfigureAwait(false);
            }
        }

        var updated = rows.Count(row => row.Status == "updated");
        var failed = rows
            .Where(row => row.Status == "failed")
            .Select(row => row.Id)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var unsuccessful = rows
            .Where(row => row.Status is "failed" or "skipped")
            .Select(row => row.Id)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var view = new ModuleRegistryUpdateView(
            requested,
            input.All,
            load.Source,
            rows.ToArray());
        var fields = new List<ResultField>
        {
            new("Registry", load.Registry.Document.Name),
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

        if (load.Warning is not null)
            fields.Add(new ResultField("Warning", load.Warning));
        fields.Add(new ResultField(
            "Next",
            updated == 0 ? "Nothing changed." : RestartAdvice));

        if (failed.Length > 0)
        {
            fields.Add(new ResultField(
                "Error",
                $"registry update did not complete for {string.Join(", ", unsuccessful)}; "
                + "modules that did update keep their previous version as a rollback point."));
            return new ProductCommandResult(false, fields, view);
        }

        return new ProductCommandResult(true, fields, view);
    }

    /// <summary>Resolves and installs the newest offer for one installed module, then records the
    /// outcome. Dependencies installed with it also get a row so a surface shows the whole
    /// change; an id already recorded by an earlier target is not duplicated.</summary>
    private async Task AppendRegistryUpdateAsync(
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
            return;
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
            return;
        }

        if (IsAtLeast(fromVersion, offer.Version))
        {
            var pending = resolution.Packages.Any(selection =>
                !string.Equals(selection.Id, id, StringComparison.Ordinal)
                && (!before.TryGetValue(selection.Id, out var present)
                    || !IsAtLeast(present, selection.Version)));
            if (!pending)
            {
                rows.Add(new ModuleRegistryUpdateRow(
                    id, fromVersion, offer.Version, "up-to-date", null, null, null));
                return;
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
            ct).ConfigureAwait(false);
        if (!install.Succeeded)
        {
            rows.Add(new ModuleRegistryUpdateRow(
                id, fromVersion, offer.Version, "failed", null, null, FailureText(install)));
            return;
        }

        var packages = (install.Payload as ModuleRegistryInstallView)?.Packages ?? [];
        var target = packages.FirstOrDefault(
            package => string.Equals(package.Id, id, StringComparison.Ordinal));
        if (target is null)
        {
            rows.Add(new ModuleRegistryUpdateRow(
                id, fromVersion, offer.Version, "up-to-date", null, null, null));
            return;
        }

        rows.Add(new ModuleRegistryUpdateRow(
            id, fromVersion, target.Version, "updated", target.Backup, target.Path, null));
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
    }

}
