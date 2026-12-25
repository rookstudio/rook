using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Serialization;
using Re.Abi;
using Re.Accounts;
using Re.Application.Diagnostics;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Assets;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Sharing;
using Re.Vocab.Core;

namespace Re.Modules.Management;
/// <summary>Implements module installation operations over one deployment root.</summary>
internal sealed partial class ModuleManagementOperations(
    ModuleDeployment deployment,
    ModuleServices services,
    ModuleRevocationList? startupRevocations = null,
    bool readOnly = false,
    IReadOnlyList<ModuleReleaseRefusal>? releaseRefusals = null,
    ModuleReleaseAuthority? releaseAuthority = null) : IModuleManagement
{
    private const string StagingDirectoryName = ".staging";
    private const string BackupDirectoryName = ".backups";
    private const string RemovingDirectoryName = ".removing";
    private const string StaleDirectoryName = ".stale";
    private const int MaximumBackups = 3;
    private readonly IReadOnlyList<ModuleReleaseRefusal> _releaseRefusals = releaseRefusals ?? [];
    private const int MaximumIdLength = 64;
    private const int MaximumArchiveEntries = 4096;
    private const long MaximumArchiveBytes = 256L * 1024 * 1024;

    private const string RestartAdvice =
        "New rl processes see the change immediately; a running daemon swaps its module generation "
        + "in place once the current command session ends.";

    internal const string TrustWarning =
        "Modules run as trusted code in the launcher process. Signatures are admission control, "
        + "not a sandbox; a module can reach the launcher's filesystem and environment.";

    /// <inheritdoc />
    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!readOnly
                && operation is not "module.new" and not "module.cache.prune"
                and not "module.pack" and not "module.check" and not "module.schema"
                and not "module.grants" and not "module.unsandboxed.plan")
            {
                try
                {
                    DeliveryTransaction.Recover(
                        ModuleReceiptStore.TransactionDirectoryFor(RootPath()));
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or InvalidOperationException)
                {
                    return ProductCommandResult.Failure(
                        $"Module delivery recovery failed: {exception.Message}");
                }

                SweepRemoving();
            }

            var result = operation switch
            {
                "module.list" when input is ModuleListInput inventory => List(inventory.Details, inventory.Health),
                "module.show" when input is ModuleShowInput show => Show(show),
                "module.audit" => await AuditAsync(ct).ConfigureAwait(false),
                "module.new" when input is ModuleNewInput create => New(create),
                "module.schema" when input is ModuleSchemaInput schema => Schema(schema),
                "module.grants" when input is ModuleGrantsInput grants => Grants(grants),
                "module.install" when input is ModuleInstallInput install =>
                    await InstallAsync(install, ct).ConfigureAwait(false),
                "module.update" when input is ModuleUpdateInput update =>
                    await UpdateAsync(update, ct).ConfigureAwait(false),
                "module.rollback" when input is ModuleRollbackInput rollback =>
                    await RollbackAsync(rollback, ct).ConfigureAwait(false),
                "module.verify" when input is ModuleVerifyInput verify =>
                    await VerifyAsync(verify, ct).ConfigureAwait(false),
                "module.pack" when input is ModulePackInput pack =>
                    await PackAsync(pack, ct).ConfigureAwait(false),
                "module.check" when input is ModuleCheckInput check =>
                    await CheckAsync(check, ct).ConfigureAwait(false),
                "module.index.verify" when input is ModuleIndexVerifyInput verifyIndex =>
                    VerifyIndex(verifyIndex),
                "module.index.install" when input is ModuleIndexInstallInput installIndex =>
                    await InstallIndexAsync(installIndex, ct).ConfigureAwait(false),
                "module.registry.list" when input is ModuleRegistryListInput list =>
                    await RegistryListAsync(list, ct).ConfigureAwait(false),
                "module.registry.verify" when input is ModuleRegistryVerifyInput verifyRegistry =>
                    await RegistryVerifyAsync(verifyRegistry, ct).ConfigureAwait(false),
                "module.registry.check" when input is ModuleRegistryCheckInput checkRegistry =>
                    RegistryCheck(checkRegistry),
                "module.registry.install" when input is ModuleRegistryInstallInput installRegistry =>
                    await RegistryInstallAsync(installRegistry, ct).ConfigureAwait(false),
                "module.registry.update" when input is ModuleRegistryUpdateInput updateRegistry =>
                    await RegistryUpdateAsync(updateRegistry, ct).ConfigureAwait(false),
                "module.remove" when input is ModuleRemoveInput remove => Remove(remove),
                "module.cleanup" when input is ModuleCleanupInput cleanup => Cleanup(cleanup),
                "module.cache.prune" when input is ModuleCachePruneInput prune => PruneCache(prune),
                "module.lock" => Lock(),
                "module.restore" when input is ModuleRestoreInput restore =>
                    await RestoreAsync(restore, ct).ConfigureAwait(false),
                "module.trust.accept" when input is ModuleTrustAcceptInput accept =>
                    await AcceptTrustRotationAsync(accept, ct).ConfigureAwait(false),
                "module.official.refresh" when input is ModuleOfficialRefreshInput =>
                    await RefreshOfficialAddonsAsync(ct).ConfigureAwait(false),
                "module.unsandboxed.plan" when input is ModuleUnsandboxedPlanInput plan =>
                    await UnsandboxedPlanAsync(plan, ct).ConfigureAwait(false),
                "module.unsandboxed.grant" when input is ModuleUnsandboxedGrantInput grant =>
                    await UnsandboxedGrantAsync(grant, ct).ConfigureAwait(false),
                "module.unsandboxed.revoke" when input is ModuleUnsandboxedRevokeInput revoke =>
                    await UnsandboxedRevokeAsync(revoke, ct).ConfigureAwait(false),
                _ => ProductCommandResult.Failure(
                    $"Module operation '{operation}' is not available in this build."),
            };
            if (!readOnly)
            {
                result = RefreshLock(operation, result);
                if (result.Succeeded
                    && MutatesCatalog(operation)
                    && CatalogMutationChanged(operation, result))
                {
                    // A module add/remove/rebuild changes commands and the passive inventory that
                    // no stable file timestamp necessarily covers (module code can register
                    // dynamic commands). Invalidate before notifying a daemon so the reload's
                    // published generation and inventory carry the committed revision.
                    InvalidateCatalogReadModels(services.Find<ProductPaths>());
                }
                result = await NotifyDaemonOfChangeAsync(operation, result, ct).ConfigureAwait(false);
            }
            return result;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> AcceptTrustRotationAsync(
        ModuleTrustAcceptInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
        {
            return ProductCommandResult.Failure(
                "Pass --yes to record the current signer for installed module digests.");
        }

        var feed = await RevocationFeedAsync(deployment.TrustPolicy, ct).ConfigureAwait(false);
        if (feed.Error is not null)
            return ProductCommandResult.Failure(feed.Error);
        var root = RootPath();
        var signer = ModuleTrustStore.ComputeSigner(deployment.TrustPolicy);
        if (signer is null)
        {
            return ProductCommandResult.Failure(
                "No module trust key is configured, so there is no signer to accept.");
        }

        var audit = Primary(InspectRoots(feed.List));
        var records = 0;
        var warnings = new List<string>();
        foreach (var module in audit.Modules)
        {
            if (string.IsNullOrWhiteSpace(module.Sha256))
                continue;
            var warning = ModuleTrustStore.Record(
                root,
                module.Id,
                module.Version,
                module.Sha256,
                module.Verification,
                signer,
                "key-rotation",
                DateTimeOffset.UtcNow);
            if (warning is null)
                records++;
            else
                warnings.Add(warning);
        }

        var fields = new List<ResultField>
        {
            new("Signer", signer),
            new("Records", records.ToString(CultureInfo.InvariantCulture)),
            new("TrustStore", ModuleTrustStore.PathFor(root)),
        };
        foreach (var warning in warnings)
            fields.Add(new ResultField("Warning", warning));
        var response = new ProductCommandResult(
            warnings.Count == 0,
            fields,
            new ModuleTrustAcceptView(signer, records, ModuleTrustStore.PathFor(root), warnings));
        return warnings.Count == 0
            ? response
            : response with
            {
                Error = new ProductError(
                    "module.trust.accept-failed",
                    "One or more installed module digests could not be recorded: "
                    + string.Join("; ", warnings)),
            };
    }

    private static object? WithWarning(object? payload, string warning) => payload switch
    {
        ModuleInstallView view => view with { Warnings = [.. view.Warnings, warning] },
        ModuleRollbackView view => view with { Warnings = [.. view.Warnings, warning] },
        ModuleIndexInstallView view => view with { Warnings = [.. view.Warnings, warning] },
        ModuleRegistryInstallView view => view with { Warnings = [.. view.Warnings, warning] },
        ModuleRegistryUpdateView view => view with { Warnings = [.. view.Warnings, warning] },
        ModuleRemoveView view => view with { Warnings = [.. view.Warnings, warning] },
        ModuleCleanupView view => view with { Warnings = [.. view.Warnings, warning] },
        ModuleTrustAcceptView view => view with { Warnings = [.. view.Warnings, warning] },
        _ => payload,
    };

    private static object? WithWarnings(object? payload, IEnumerable<string> warnings)
    {
        foreach (var warning in warnings)
            payload = WithWarning(payload, warning);
        return payload;
    }

    private static object? WithDaemon(object? payload, string message) => payload switch
    {
        ModuleInstallView view => view with { Daemon = message },
        ModuleRollbackView view => view with { Daemon = message },
        ModuleIndexInstallView view => view with { Daemon = message },
        ModuleRegistryInstallView view => view with { Daemon = message },
        ModuleRegistryUpdateView view => view with { Daemon = message },
        ModuleRemoveView view => view with { Daemon = message },
        ModuleCleanupView view => view with { Daemon = message },
        ModuleTrustAcceptView view => view with { Daemon = message },
        _ => payload,
    };

    private static object? WithLock(object? payload, string path) => payload switch
    {
        ModuleInstallView view => view with { Lock = path },
        ModuleRollbackView view => view with { Lock = path },
        ModuleIndexInstallView view => view with { Lock = path },
        ModuleRegistryInstallView view => view with { Lock = path },
        ModuleRemoveView view => view with { Lock = path },
        ModuleCleanupView view => view with { Lock = path },
        _ => payload,
    };

    private static bool MutatesCatalog(string operation) => operation is
        "module.install" or "module.update" or "module.rollback" or "module.remove"
        or "module.cleanup"
        or "module.index.install" or "module.registry.install"
        or "module.registry.update" or "module.restore" or "module.trust.accept"
        or "module.official.refresh" or "module.unsandboxed.grant"
        or "module.unsandboxed.revoke";

    /// <summary>True only when a catalog-mutating operation actually committed a changed module
    /// set. A no-op registry install/update or an asset-only install leaves passive snapshots
    /// valid and must not force the next read through an active composition.</summary>
    private static bool CatalogMutationChanged(
        string operation,
        ProductCommandResult result) => operation switch
    {
        "module.registry.install" or "module.restore" =>
            result.Payload is ModuleRegistryInstallView { Packages.Count: > 0 },
        "module.registry.update" =>
            result.Payload is ModuleRegistryUpdateView view
            && view.Modules.Any(row =>
                string.Equals(row.Status, "updated", StringComparison.Ordinal)),
        "module.index.install" =>
            result.Payload is ModuleIndexInstallView { Packages.Count: > 0 },
        "module.cleanup" =>
            result.Payload is ModuleCleanupView { Moved: true },
        _ => true,
    };

    /// <summary>Marks passive command and inventory snapshots stale for a committed module
    /// mutation. If the cache revision marker cannot be written, dropping the inventory snapshot
    /// still forces the next passive module read through active composition.</summary>
    internal static void InvalidateCatalogReadModels(ProductPaths? paths)
    {
        if (paths is null)
            return;
        if (ProductCatalogRevision.Bump(paths))
            return;
        ModuleInventoryReadModelStore.ForPaths(paths).Invalidate();
    }

    private ProductCommandResult RefreshLock(string operation, ProductCommandResult result)
    {
        if (!result.Succeeded || operation is not (
                "module.install" or "module.update" or "module.rollback" or "module.remove"
                or "module.cleanup"
                or "module.index.install" or "module.registry.install"
                or "module.registry.update" or "module.restore"))
        {
            return result;
        }

        var warning = ModuleLockStore.Refresh(RootPath());
        return warning is null
            ? result
            : result with
            {
                Fields = [.. result.Fields, new ResultField("Warning", warning)],
                Payload = WithWarning(result.Payload, warning),
            };
    }

    private ProductCommandResult Lock()
    {
        var root = RootPath();
        var receipts = ModuleReceiptStore.ReadAll(root, out var errors);
        if (errors.Count > 0)
            return ProductCommandResult.Failure(string.Join(" ", errors));
        try
        {
            var path = ModuleLockStore.Write(root, receipts, DateTimeOffset.UtcNow);
            var restorable = receipts.Count(receipt => receipt.Archive is not null);
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Lock", path),
                    new ResultField(
                        "Modules",
                        receipts.Count.ToString(CultureInfo.InvariantCulture)),
                    new ResultField(
                        "Restorable",
                        restorable.ToString(CultureInfo.InvariantCulture)),
                ],
                new ModuleLockView(path, receipts.Count, restorable));
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return ProductCommandResult.Failure(
                $"modules.lock.json could not be written: {exception.Message}");
        }
    }

    private async Task<ProductCommandResult> RestoreAsync(
        ModuleRestoreInput input,
        CancellationToken ct)
    {
        var root = RootPath();
        string path;
        try
        {
            path = string.IsNullOrWhiteSpace(input.Lock)
                ? ModuleLockStore.PathFor(root)
                : Path.GetFullPath(input.Lock);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return ProductCommandResult.Failure(
                $"Lockfile path '{input.Lock}' is not usable: {exception.Message}");
        }

        var document = ModuleLockStore.ReadFile(path, out var error);
        if (document is null)
            return ProductCommandResult.Failure(error ?? $"No module lockfile exists at {path}.");
        if (document.Modules.Count == 0)
            return ProductCommandResult.Failure($"Module lockfile '{path}' lists no modules.");

        var local = document.Modules
            .Where(entry => entry.Archive is null || entry.ArchiveSha256 is null)
            .Select(entry => entry.Id)
            .ToArray();
        if (local.Length > 0)
        {
            return ProductCommandResult.Failure(
                "The lockfile cannot restore local directory installs: "
                + string.Join(", ", local)
                + ". Reinstall those packages from their original paths.");
        }

        var feed = await RevocationFeedAsync(deployment.TrustPolicy, ct).ConfigureAwait(false);
        if (feed.Error is not null)
            return ProductCommandResult.Failure(feed.Error);

        var registry = ModuleRegistry.FromLock(path, document);
        var entries = registry.Document.Modules!
            .ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var selections = document.Modules
            .Select(entry => new ModuleRegistrySelection(
                entry.Id,
                entry.Version,
                entries[entry.Id]))
            .ToArray();
        var resolution = new ModuleRegistryResolution(path, selections, Stale: false);
        var loader = new ModuleRegistryLoader(deployment, services);
        var load = new ModuleRegistryLoad(registry, path, null, null, registry.Signed);
        var install = await ApplyRegistryResolutionAsync(
                loader,
                load,
                feed,
                new ModuleRegistryInstallInput(
                    "restore",
                    Registry: null,
                    Range: null,
                    With: null,
                    Replace: true,
                    Refresh: false),
                resolution,
                ct)
            .ConfigureAwait(false);
        if (!install.Succeeded)
            return install;
        return install with
        {
            Fields = [.. install.Fields, new ResultField("Lock", path)],
            Payload = WithLock(install.Payload, path),
        };
    }

    private ProductCommandResult PruneCache(ModuleCachePruneInput input)
    {
        if (!input.DryRun && !input.Yes)
        {
            return ProductCommandResult.Failure(
                "Pass --yes to delete cached module downloads, or --dry-run to preview.");
        }

        if (input.Days < 1)
            return ProductCommandResult.Failure("--days must be at least 1.");
        if (input.Keep < 0)
            return ProductCommandResult.Failure("--keep cannot be negative.");

        using var transaction = DeliveryTransaction.Begin(
            ModuleReceiptStore.TransactionDirectoryFor(RootPath()),
            "module-cache-prune");
        var result = ModuleCachePruner.Prune(
            ModuleRegistryLoader.CacheRootFor(services),
            TimeSpan.FromDays(input.Days),
            input.Keep,
            input.DryRun);
        var fields = new List<ResultField>
        {
            new("Cache", result.Root),
            new("Mode", result.DryRun ? "dry run" : "deleted"),
            new("Files", result.Deleted.ToString(CultureInfo.InvariantCulture)),
            new("Kept", result.Kept.ToString(CultureInfo.InvariantCulture)),
            new("Bytes", result.Bytes.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var error in result.Errors)
            fields.Add(new ResultField("Error", error));
        var response = new ProductCommandResult(
            result.Errors.Count == 0,
            fields,
            new ModuleCachePruneView(
                result.Root,
                result.DryRun ? "dry run" : "deleted",
                result.Deleted,
                result.Kept,
                result.Bytes,
                result.Errors));
        return result.Errors.Count == 0
            ? response
            : response with
            {
                Error = new ProductError(
                    "module.cache.prune-failed",
                    "One or more cached module files could not be removed: "
                    + string.Join("; ", result.Errors)),
            };
    }

    /// <summary>Asks a running daemon to swap its module generation after a module change. The
    /// surface adapter answers whether a live compatible daemon accepted the reload; a direct CLI
    /// run sees the daemon only when one is running.</summary>
    private async Task<ProductCommandResult> NotifyDaemonOfChangeAsync(
        string operation,
        ProductCommandResult result,
        CancellationToken ct)
    {
        if (!result.Succeeded || operation is not (
                "module.install" or "module.update" or "module.rollback" or "module.remove"
                or "module.index.install" or "module.registry.install"
                or "module.registry.update" or "module.restore" or "module.trust.accept"
                or "module.official.refresh"))
            return result;

        if (services.Find<IDaemonReloadNotifier>() is not { } daemon)
            return result;

        try
        {
            if (!await daemon.RequestReloadAsync(ct).ConfigureAwait(false))
                return result;
            return result with
            {
                Fields = [.. result.Fields, new ResultField("Daemon", "reloading after this command")],
                Payload = WithDaemon(result.Payload, "reloading after this command"),
            };
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The package is installed and valid; a daemon that could not be reached must not
            // turn that into a failed install. The next daemon start reads the new set.
            return result with
            {
                Fields = [.. result.Fields, new ResultField(
                    "Daemon",
                    $"reload deferred: {exception.Message}")],
                Payload = WithDaemon(result.Payload, $"reload deferred: {exception.Message}"),
            };
        }
    }

    private ProductCommandResult Show(ModuleShowInput input)
    {
        var matches = InspectRoots(startupRevocations)
            .SelectMany(audit => audit.Audit.Modules.Select(module => (Audit: audit, Module: module)))
            .Where(match => string.Equals(match.Module.Id, input.Id, StringComparison.Ordinal))
            .ToArray();
        if (matches.Length == 0)
            return ProductCommandResult.Refusal(
                "module.not-found", $"No installed module has id '{input.Id}'.");
        if (matches.Length > 1)
            return ProductCommandResult.Refusal(
                "module.duplicate-id",
                $"Module '{input.Id}' is installed in more than one root; remove the duplicate first.");
        if (matches[0].Module.Error is { } trustError)
            return ProductCommandResult.Refusal("module.untrusted", trustError);

        var match = matches[0];
        var module = match.Module;
        var entry = new ModuleListEntry(
            module.Id,
            module.Version,
            module.Entry,
            module.Assembly,
            module.Directory,
            module.Permissions,
            module.Settings,
            module.Capabilities,
            module.Verification == ModuleVerification.Signed,
            VerificationText(module.Verification))
        {
            Kind = module.Kind,
            Root = match.Audit.Root,
            Origin = match.Audit.Origin,
            Distribution = module.Distribution,
            Execution = module.Execution,
            UnsandboxedGrant = UnsandboxedGrantSummary(module.Id),
        };
        var fields = new List<ResultField>
        {
            new("Id", entry.Id),
            new("Version", entry.Version),
            new("Kind", entry.Kind),
            new("Distribution", entry.Distribution),
            new("Execution", entry.Execution),
            new("Origin", entry.Origin),
            new("Verification", entry.Verification),
            new("Assembly", entry.Assembly),
            new("Entry", entry.Entry),
            new("Directory", entry.Directory),
        };
        if (entry.UnsandboxedGrant is not null)
        {
            fields.Add(new ResultField("Grant", entry.UnsandboxedGrant));
            if (UnsandboxedGrantWarning(entry.Id) is { } grantWarning)
                fields.Add(new ResultField("Warning", grantWarning));
        }
        var games = module.Games.ToArray();
        if (games.Length > 0)
        {
            foreach (var game in games)
                fields.Add(new ResultField("Game", $"{game.Name} ({game.Id})"));
        }
        if (entry.Capabilities.Count > 0)
            fields.Add(new ResultField("Capabilities", string.Join(", ", entry.Capabilities)));
        if (entry.Permissions.Count > 0)
            fields.Add(new ResultField("Permissions", string.Join(", ", entry.Permissions)));
        if (entry.Settings.Count > 0)
            fields.Add(new ResultField("Settings", string.Join(", ", entry.Settings)));
        var summary = new FieldsSection([
            PresentedField.Of("Version", entry.Version, Emphasis.Accent),
            PresentedField.Of("Origin", entry.Origin),
            PresentedField.Of("Verification", entry.Verification, entry.Signed ? Emphasis.Positive : Emphasis.Warning),
            .. games.Select(game => PresentedField.Of("Game", $"{game.Name} ({game.Id})")),
        ])
        { Title = entry.Id };
        return new RichProductResult(true, fields, new PresentationView([
            summary, new FieldsSection(ManifestFields(entry)) { Title = "Manifest" },
            new FieldsSection([PresentedField.Of("Directory", entry.Directory)]),
        ]), new ModuleShowView(entry, games));
    }

    private static IReadOnlyList<PresentedField> ManifestFields(ModuleListEntry entry)
    {
        var fields = new List<PresentedField>
        {
            PresentedField.Of("Kind", entry.Kind),
            PresentedField.Of("Distribution", entry.Distribution),
            PresentedField.Of("Execution", entry.Execution),
            PresentedField.Of("Assembly", entry.Assembly),
            PresentedField.Of("Entry", entry.Entry),
        };
        if (entry.Capabilities.Count > 0)
            fields.Add(PresentedField.Of("Capabilities", string.Join(", ", entry.Capabilities)));
        if (entry.Permissions.Count > 0)
            fields.Add(PresentedField.Of("Permissions", string.Join(", ", entry.Permissions), Emphasis.Warning));
        if (entry.Settings.Count > 0)
            fields.Add(PresentedField.Of("Settings", string.Join(", ", entry.Settings)));
        return fields;
    }

    private ProductCommandResult List(bool details, bool health)
    {
        var root = RootPath();
        var audits = InspectRoots(startupRevocations);
        var primary = Primary(audits);
        var entries = audits
            .SelectMany(audit => audit.Audit.Modules.Select(module => new ModuleListEntry(
                module.Id,
                module.Version,
                module.Entry,
                module.Assembly,
                module.Directory,
                module.Permissions,
                module.Settings,
                module.Capabilities,
                module.Verification == ModuleVerification.Signed,
                VerificationText(module.Verification))
            {
                Kind = module.Kind,
                Root = audit.Root,
                Origin = audit.Origin,
                Distribution = module.Distribution,
                Execution = module.Execution,
                UnsandboxedGrant = UnsandboxedGrantSummary(module.Id),
            }))
            .ToList();
        var diagnostics = audits
            .SelectMany(audit => audit.Audit.Errors)
            .Concat(CrossRootDuplicateErrors(entries.Select(entry => (entry.Id, entry.Root))))
            .Concat(IgnoredRefusalWarnings(root))
            .Concat(entries
                .Select(entry => UnsandboxedGrantWarning(entry.Id))
                .Where(warning => warning is not null)
                .Select(warning => warning!)
                .Distinct(StringComparer.Ordinal))
            .ToList();

        var fields = new List<ResultField>
        {
            new("Modules", entries.Count == 0
                ? "none"
                : entries.Count.ToString(CultureInfo.InvariantCulture)),
            new("Trust", primary.TrustMode),
            new("Root", root),
            new("Warning", TrustWarning),
        };
        foreach (var bundledRoot in deployment.BundledRoots ?? [])
            fields.Insert(fields.Count - 1, new ResultField("Bundled", bundledRoot));
        var settingsSection = new FieldsSection(fields.Skip(1)
            .Select(field => PresentedField.Of(field.Label, field.Value)).ToArray())
        { Title = "Module settings" };
        foreach (var entry in entries)
        {
            var permissions = entry.Permissions.Count == 0
                ? "no declared permissions"
                : string.Join(", ", entry.Permissions);
            var settings = entry.Settings.Count == 0
                ? "no declared settings"
                : "settings: " + string.Join(", ", entry.Settings);
            var capabilities = entry.Capabilities.Count == 0
                ? "no declared capabilities"
                : "capabilities: " + string.Join(", ", entry.Capabilities);
            fields.Add(new ResultField(
                entry.Id,
                $"{entry.Version}  {entry.Entry}  ({entry.Assembly})"
                + $"  [{entry.Kind}; {entry.Distribution}; {entry.Execution}; {entry.Origin}; "
                + $"{entry.Verification}; "
                + $"{permissions}; {settings}; {capabilities}]"));
        }
        foreach (var diagnostic in diagnostics)
            fields.Add(new ResultField("Warning", diagnostic));

        var healthViews = new List<ModuleHealthView>();
        var conflictViews = new List<ModuleConflictView>();
        string? healthUnavailable = null;
        var healthFields = new List<ResultField>();
        if (health)
        {
            var observed = services.Find<ModuleHealthRegistry>();
            if (observed is null)
            {
                healthUnavailable = "unavailable in this composition";
                healthFields.Add(new ResultField("Health", healthUnavailable));
            }
            else
            {
                var snapshot = observed.Snapshot();
                foreach (var module in snapshot)
                {
                    var plugins = module.Plugins.Count == 0
                        ? "no plugins"
                        : string.Join(", ", module.Plugins.Select(entry => $"{entry.Key}={entry.Value}"));
                    healthViews.Add(new ModuleHealthView(
                        module.ModuleId,
                        module.State,
                        module.Errors,
                        module.Plugins));
                    healthFields.Add(new ResultField(
                        "Health " + (module.ModuleId.Length == 0 ? "(loader)" : module.ModuleId),
                        $"{module.State}; {plugins}"
                        + (module.Errors.Count == 0
                            ? string.Empty
                            : "; " + string.Join(" | ", module.Errors))));
                }
                if (snapshot.Count == 0)
                {
                    healthUnavailable = "no module load state observed";
                    healthFields.Add(new ResultField("Health", healthUnavailable));
                }
            }
            AppendProviderConflicts(healthFields, conflictViews);
            fields.AddRange(healthFields);
        }

        var sections = new List<PresentationSection>();
        if (entries.Count == 0)
            sections.Add(new FieldsSection([
                PresentedField.Of("Library", "No modules installed."),
                PresentedField.Of("Next", "rl module registry list", Emphasis.Accent),
            ])
            { Title = "Installed modules (0)" });
        else
            sections.Add(new TableSection(
                ["Module", "Version", "Origin", "Signature"],
                entries.Select(entry => (IReadOnlyList<PresentedValue>)[
                    new(entry.Id, Emphasis.Accent), new(entry.Version), new(entry.Origin),
                    new(entry.Verification, entry.Signed ? Emphasis.Positive : Emphasis.Warning),
                ]).ToArray())
            { Title = $"Installed modules ({entries.Count})" });
        if (diagnostics.Count > 0)
            sections.Add(new FieldsSection(diagnostics.Select(message =>
                PresentedField.Of("Warning", message, Emphasis.Warning)).ToArray())
            { Title = "Warnings" });
        if (healthFields.Count > 0)
            sections.Add(new FieldsSection(healthFields.Select(field =>
            {
                var value = field.Value ?? string.Empty;
                var emphasis = value.StartsWith("failed", StringComparison.Ordinal)
                    || value.StartsWith("quarantined", StringComparison.Ordinal)
                        ? Emphasis.Negative
                        : value.StartsWith("degraded", StringComparison.Ordinal)
                            ? Emphasis.Warning
                            : Emphasis.Neutral;
                return PresentedField.Of(field.Label, value, emphasis);
            }).ToArray())
            { Title = "Module health" });
        if (details)
            sections.Add(settingsSection);
        else
            sections.Add(new FieldsSection([
                PresentedField.Of("Trust", primary.TrustMode),
                PresentedField.Of("Warning", TrustWarning),
                PresentedField.Of("Details", "rl module list --details", Emphasis.Accent),
            ]));
        if (details && entries.Count > 0)
        {
            var manifests = entries.Select(entry => new PresentedCard(entry.Id, null, ManifestFields(entry))
            {
                TitleEmphasis = Emphasis.Accent,
            }).ToArray();
            sections.Add(new CardsSection(manifests) { Title = "Manifest details" });
        }
        return new RichProductResult(true, fields, new PresentationView(sections),
            new ModuleListView(entries, primary.TrustMode, root, diagnostics, TrustWarning)
            {
                BundledRoots = deployment.BundledRoots?.ToArray() ?? [],
                Health = health ? healthViews : null,
                Conflicts = health ? conflictViews : null,
                HealthUnavailable = health ? healthUnavailable : null,
            });
    }

    /// <summary>Resolves the signed revocation feed for one command. Commands are the only place a
    /// module surface touches the network; startup and module load never call this.</summary>
    private async Task<ModuleRevocationFeedResult> RevocationFeedAsync(
        ModuleTrustPolicy policy,
        CancellationToken ct)
    {
        var cacheRoot = services.Find<ProductPaths>()?.Cache
            ?? (!string.IsNullOrWhiteSpace(policy.RevocationPath)
                ? Path.GetDirectoryName(Path.GetFullPath(policy.RevocationPath))!
                : Path.Combine(Path.GetTempPath(), "rook-cache"));
        ModuleTrustKeySet keys;
        string? keyError;
        if (policy.HasSeparateRevocationAnchor)
        {
            keys = ModuleTrustVerifier.LoadRevocationKeys(policy, out keyError);
        }
        else
        {
            keys = ModuleTrustVerifier.LoadPolicyKeys(policy, out keyError);
        }

        using (keys)
        {
            return await ModuleRevocationFeed.LoadWithKeysAsync(
                    policy,
                    keys.Keys,
                    keyError,
                    cacheRoot,
                    DateTimeOffset.UtcNow,
                    ct)
                .ConfigureAwait(false);
        }
    }

    private async Task<ProductCommandResult> AuditAsync(CancellationToken ct)
    {
        var feed = await RevocationFeedAsync(deployment.TrustPolicy, ct).ConfigureAwait(false);
        var root = RootPath();
        var audits = InspectRoots(feed.List);
        var primary = Primary(audits);
        var modules = audits
            .SelectMany(audit => audit.Audit.Modules.Select(module => new ModuleAuditEntry(
                module.Id,
                VerificationText(module.Verification),
                module.Permissions,
                module.Capabilities)
            {
                Kind = module.Kind,
                Origin = audit.Origin,
                Distribution = module.Distribution,
                Execution = module.Execution,
                UnsandboxedGrant = UnsandboxedGrantSummary(module.Id),
            }))
            .ToArray();
        var receiptFindings = ModuleReceiptAudit.Check(root, InstalledVersions());
        var lockFindings = ModuleLockStore.Check(root, InstalledVersions());
        var errors = audits
            .SelectMany(audit => audit.Audit.Errors)
            .Concat(feed.Error is null ? Array.Empty<string>() : [feed.Error])
            .Concat(CrossRootDuplicateErrors(modules.Select(module => (module.Id, module.Origin))))
            .Concat(receiptFindings
                .Where(finding => finding.IsError)
                .Select(finding => finding.Message))
            .Concat(lockFindings
                .Where(finding => finding.IsError)
                .Select(finding => finding.Message))
            .Concat(IgnoredRefusalWarnings(root))
            .ToArray();
        var revocationState = feed.List is null ? feed.State : primary.Revocation;
        var fields = new List<ResultField>
        {
            new("Trust", primary.TrustMode),
            new("Modules", modules.Length.ToString(CultureInfo.InvariantCulture)),
            new("Healthy", errors.Length == 0 ? "yes" : "no"),
            new("Warning", TrustWarning),
        };
        foreach (var bundledRoot in deployment.BundledRoots ?? [])
            fields.Insert(fields.Count - 1, new ResultField("Bundled", bundledRoot));
        foreach (var module in modules)
        {
            var capabilities = module.Capabilities.Count == 0
                ? "no declared capabilities"
                : "capabilities: " + string.Join(", ", module.Capabilities);
            fields.Add(new ResultField(
                module.Id,
                $"{module.Kind}; {module.Distribution}; {module.Execution}; {module.Origin}; "
                + $"{module.Verification}; "
                + (module.Permissions.Count == 0
                    ? "no declared permissions"
                    : string.Join(", ", module.Permissions))
                + $"; {capabilities}"));
        }
        fields.Add(new ResultField("Revocation", revocationState));
        if (feed.Warning is not null)
            fields.Add(new ResultField("Warning", feed.Warning));
        fields.Add(new ResultField(
            "TrustStore",
            $"{primary.TrustStore} ({primary.TrustRecords} records) {primary.TrustStorePath}"));
        foreach (var finding in receiptFindings)
        {
            fields.Add(new ResultField(
                finding.IsError ? "Dependency error" : "Dependency",
                finding.Message));
        }
        foreach (var finding in lockFindings)
        {
            fields.Add(new ResultField(
                finding.IsError ? "Lock error" : "Lock",
                finding.Message));
        }
        foreach (var error in errors)
            fields.Add(new ResultField("Finding", error));

        var sections = new List<PresentationSection>
        {
            new FieldsSection([
                PresentedField.Of("Healthy", errors.Length == 0 ? "yes" : "no",
                    errors.Length == 0 ? Emphasis.Positive : Emphasis.Negative),
                PresentedField.Of("Trust", primary.TrustMode),
                PresentedField.Of("Revocation", revocationState),
                PresentedField.Of("TrustStore", $"{primary.TrustStore} ({primary.TrustRecords} records) {primary.TrustStorePath}"),
                .. (deployment.BundledRoots ?? []).Select(path => PresentedField.Of("Bundled", path)),
            ]) { Title = $"Module audit ({modules.Length})" },
        };
        if (errors.Length > 0)
            sections.Add(new FieldsSection(errors.Select(message =>
                PresentedField.Of("", message, Emphasis.Negative)).ToArray())
            { Title = $"Findings ({errors.Length})" });
        var auditNotes = receiptFindings.Where(item => !item.IsError).Select(item => item.Message)
            .Concat(lockFindings.Where(item => !item.IsError).Select(item => item.Message)).ToArray();
        var auditWarnings = new List<string> { TrustWarning };
        if (!string.IsNullOrWhiteSpace(feed.Warning))
            auditWarnings.Add(feed.Warning);
        foreach (var grantWarning in modules
                     .Select(module => UnsandboxedGrantWarning(module.Id))
                     .Where(warning => warning is not null)
                     .Select(warning => warning!)
                     .Distinct(StringComparer.Ordinal))
        {
            auditWarnings.Add(grantWarning);
            fields.Add(new ResultField("Grant warning", grantWarning));
        }
        var notes = receiptFindings.Where(item => !item.IsError).Select(item => PresentedField.Of("Dependency", item.Message))
            .Concat(lockFindings.Where(item => !item.IsError).Select(item => PresentedField.Of("Lock", item.Message))).ToList();
        if (feed.Warning is not null)
            notes.Add(PresentedField.Of("Warning", feed.Warning));
        notes.Add(PresentedField.Of("Warning", TrustWarning));
        foreach (var grantWarning in modules
                     .Select(module => UnsandboxedGrantWarning(module.Id))
                     .Where(warning => warning is not null)
                     .Select(warning => warning!)
                     .Distinct(StringComparer.Ordinal))
        {
            notes.Add(PresentedField.Of("Grant warning", grantWarning, Emphasis.Warning));
        }
        sections.Add(new FieldsSection(notes));
        if (modules.Length > 0)
            sections.Add(new CardsSection(modules.Select(module => new PresentedCard(module.Id, null, [
                PresentedField.Of("Signature", module.Verification,
                    module.Verification == "signed" ? Emphasis.Positive : Emphasis.Warning),
                PresentedField.Of("Package", $"{module.Kind} · {module.Origin} · {module.Distribution} · {module.Execution}"),
                PresentedField.Of("Permissions", module.Permissions.Count == 0 ? "none declared" : string.Join(", ", module.Permissions)),
                PresentedField.Of("Declared capabilities", module.Capabilities.Count == 0 ? "none" : string.Join(", ", module.Capabilities)),
            ])
            { TitleEmphasis = Emphasis.Accent }).ToArray())
            { Title = "Access by module" });
        var auditResult = new RichProductResult(
            errors.Length == 0,
            fields,
            new PresentationView(sections),
            new ModuleAuditView(
                primary.TrustMode, errors.Length == 0, modules, errors,
                revocationState, primary.TrustStore, primary.TrustStorePath,
                primary.TrustRecords, TrustWarning)
            {
                BundledRoots = deployment.BundledRoots?.ToArray() ?? [],
                Warnings = auditWarnings,
                Notes = auditNotes,
            });
        return errors.Length == 0
            ? auditResult
            : auditResult with
            {
                Error = new ProductError(
                    "module.audit-failed",
                    "The module audit reported findings: " + string.Join("; ", errors)),
            };
    }

    private readonly record struct AuditRoot(
        string Root,
        string Origin,
        ModuleTrustAuditResult Audit);

    private IReadOnlyList<AuditRoot> InspectRoots(ModuleRevocationList? revocations)
    {
        var userRoot = RootPath();
        var ignored = ModuleReleaseRefusalSummary.InUserRoot(_releaseRefusals, userRoot)
            .Select(refusal => Path.TrimEndingDirectorySeparator(Path.GetFullPath(refusal.Directory)))
            .ToHashSet(ModuleReleaseRefusalSummary.PathComparer);
        return deployment.LoadRoots
            .Select(root => new AuditRoot(
                root,
                string.Equals(root, userRoot, ModuleReleaseRefusalSummary.PathComparison)
                    ? "user"
                    : "bundled",
                ModuleTrustAudit.Inspect(
                    root,
                    deployment.TrustPolicy,
                    revocations,
                    string.Equals(root, userRoot, ModuleReleaseRefusalSummary.PathComparison)
                        ? ignored
                        : null)))
            .ToArray();
    }

    private IEnumerable<string> IgnoredRefusalWarnings(string root)
    {
        var ignored = ModuleReleaseRefusalSummary.InUserRoot(_releaseRefusals, root);
        if (ignored.Count == 0)
            yield break;
        yield return ModuleReleaseRefusalSummary.Warning(ignored.Count);
    }

    private static ModuleTrustAuditResult Primary(IReadOnlyList<AuditRoot> audits)
    {
        for (var index = 0; index < audits.Count; index++)
        {
            if (audits[index].Origin == "user")
                return audits[index].Audit;
        }

        return audits[^1].Audit;
    }

    private static IEnumerable<string> CrossRootDuplicateErrors(
        IEnumerable<(string Id, string Origin)> modules)
    {
        foreach (var duplicate in modules
                     .GroupBy(module => module.Id, StringComparer.Ordinal)
                     .Where(group => group.Count() > 1))
        {
            yield return $"Module '{duplicate.Key}' is installed in more than one root; "
                + "the bundled copy loads and the user copy is ignored.";
        }
    }

    private ProductCommandResult New(ModuleNewInput input)
    {
        var template = (input.Template ?? "game").Trim().ToLowerInvariant() switch
        {
            "game" => ModuleTemplateKind.Game,
            "extension" => ModuleTemplateKind.Extension,
            _ => (ModuleTemplateKind?)null,
        };
        if (template is null)
            return ProductCommandResult.Failure(
                $"--template must be 'game' or 'extension', got '{input.Template}'.");

        // A source CLI sits inside a checkout; using its project references keeps the no-argument
        // scaffold working before the SDK package is published. An explicit project is also a
        // project-reference request; an explicit version or a packaged release keeps the package
        // path.
        var contractsProject = input.ContractsProject;
        var localProjects = !string.IsNullOrWhiteSpace(contractsProject);
        if (string.IsNullOrWhiteSpace(contractsProject)
            && string.IsNullOrWhiteSpace(input.ContractsVersion)
            && string.IsNullOrWhiteSpace(input.SdkFeed))
        {
            var roots = new List<string>
            {
                Directory.GetCurrentDirectory(),
                AppContext.BaseDirectory,
            };
            foreach (var variable in new[] { "ROOK_CORE_ROOT", "ROOK_ROOT" })
            {
                if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } root)
                    roots.Add(root);
            }
            contractsProject = ModuleTemplate.FindContractsProject([.. roots]);
            localProjects = contractsProject is not null;
        }

        var sdkFeed = input.SdkFeed;
        if (localProjects)
        {
            sdkFeed = null;
        }
        else if (string.IsNullOrWhiteSpace(sdkFeed))
        {
            var roots = new List<string>
            {
                Directory.GetCurrentDirectory(),
                AppContext.BaseDirectory,
            };
            foreach (var variable in new[] { "ROOK_CORE_ROOT", "ROOK_ROOT" })
            {
                if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } root)
                    roots.Add(root);
            }
            sdkFeed = ModuleTemplate.FindSdkFeed(
                input.ContractsVersion ?? ModuleTemplate.DefaultContractsVersion,
                [.. roots]);
        }
        else if (!Directory.Exists(sdkFeed))
        {
            return ProductCommandResult.Failure($"SDK feed '{sdkFeed}' does not exist.");
        }

        var analyzersVersion = input.ContractsVersion ?? ModuleTemplate.DefaultContractsVersion;
        if (!localProjects && !string.IsNullOrWhiteSpace(sdkFeed))
        {
            var analyzerPackage = Path.Combine(
                sdkFeed, $"Re.Module.Analyzers.{analyzersVersion}.nupkg");
            if (!File.Exists(analyzerPackage))
            {
                return ProductCommandResult.Failure(
                    $"SDK feed '{sdkFeed}' is missing Re.Module.Analyzers {analyzersVersion}. "
                    + "Run rook/scripts/pack-sdk.sh or install a launcher release that carries "
                    + "the analyzer package, then retry.");
            }
        }

        var result = ModuleTemplate.Create(new ModuleTemplateRequest(
            input.Name,
            input.Id,
            input.Group,
            input.Output,
            contractsProject,
            input.ContractsVersion,
            input.TestingProject,
            input.TestingVersion,
            template.Value,
            sdkFeed,
            AnalyzersVersion: analyzersVersion));
        return new ProductCommandResult(
            true,
            [
                new ResultField("Module", result.ModuleId),
                new ResultField("Project", result.Project),
                new ResultField("Entry", result.EntryType),
                new ResultField("Template", template.Value.ToString().ToLowerInvariant()),
                new ResultField("Group", result.Group),
                new ResultField(
                    "Contract",
                    $"{ModuleAbi.HostAssemblyVersion} (minHostApi {ModuleTemplate.MinimumHostApi})"),
                new ResultField("Files", result.Files.Count.ToString(CultureInfo.InvariantCulture)),
                new ResultField("References", localProjects ? "local projects" : "packages"),
                .. string.IsNullOrWhiteSpace(sdkFeed)
                    ? Array.Empty<ResultField>()
                    : [new ResultField("SdkFeed", sdkFeed)],
                new ResultField("Next", $"dotnet test \"{result.TestProject}\""),
                new ResultField("Warning", TrustWarning),
            ],
            new ModuleNewView(
                result.Root,
                result.Project,
                result.TestProject,
                result.ModuleId,
                result.EntryType,
                result.Group,
                result.Files)
            {
                Template = template.Value.ToString().ToLowerInvariant(),
                Contract = $"{ModuleAbi.HostAssemblyVersion} (minHostApi {ModuleTemplate.MinimumHostApi})",
                References = localProjects ? "local projects" : "packages",
                SdkFeed = string.IsNullOrWhiteSpace(sdkFeed) ? null : sdkFeed,
                Warnings = [TrustWarning],
            });
    }

    private static string VerificationText(ModuleVerification verification) => verification switch
    {
        ModuleVerification.Signed => "signed",
        ModuleVerification.DigestOnly => "digest-only",
        ModuleVerification.Revoked => "revoked",
        _ => "unsigned",
    };

    /// <summary>Every mutating path resolves the signed revocation feed first. A local directory
    /// install, an update and a rollback are admission decisions just like a registry install.</summary>
    private async Task<ProductCommandResult> InstallAsync(
        ModuleInstallInput input,
        CancellationToken ct)
    {
        var feed = await RevocationFeedAsync(deployment.TrustPolicy, ct).ConfigureAwait(false);
        if (feed.Error is not null)
            return ProductCommandResult.Failure(feed.Error);

        return InstallPackage(
            input.Source,
            replace: input.Replace,
            requireInstalled: false,
            revocations: feed.List);
    }

    private async Task<ProductCommandResult> UpdateAsync(
        ModuleUpdateInput input,
        CancellationToken ct)
    {
        var feed = await RevocationFeedAsync(deployment.TrustPolicy, ct).ConfigureAwait(false);
        if (feed.Error is not null)
            return ProductCommandResult.Failure(feed.Error);

        return InstallPackage(
            input.Source,
            replace: true,
            requireInstalled: true,
            revocations: feed.List);
    }

    private ProductCommandResult InstallPackage(
        string sourceText,
        bool replace,
        bool requireInstalled,
        ModuleRevocationList? revocations = null)
    {
        var root = RootPath();
        var source = ResolveSource(sourceText, root, out var sourceError);
        if (source is null)
            return ProductCommandResult.Failure(sourceError!);

        var extractionRoot = Path.Combine(
            Path.GetTempPath(),
            "rl-module-source-" + Guid.NewGuid().ToString("N"));
        try
        {
            var packageDirectory = PreparePackageSource(
                source,
                extractionRoot,
                out var packageError);
            if (packageDirectory is null)
                return ProductCommandResult.Failure(packageError!);

            if (!ModuleManifestReader.TryRead(
                    packageDirectory,
                    out var manifest,
                    out var manifestError))
                return ProductCommandResult.Failure(manifestError!);

            if (!IsSafeModuleId(manifest.Id))
            {
                return ProductCommandResult.Failure(
                    $"Module manifest declares id '{manifest.Id}', which is not a safe module id "
                    + $"(1-{MaximumIdLength} ASCII letters, digits, '-', '_' or '.', starting with a "
                    + "letter or digit).");
            }

            if (OfficialAddonLocalInstallRefusal(manifest.Id) is { } officialAddonRefusal)
                return ProductCommandResult.Failure(officialAddonRefusal);

            if (BundledModulePath(manifest.Id) is { } bundled)
            {
                return ProductCommandResult.Failure(
                    $"Module '{manifest.Id}' is bundled with the launcher at '{bundled}'. "
                    + "Install a launcher update for it; the writable module root cannot shadow a "
                    + "bundled module.");
            }

            var target = Path.Combine(root, manifest.Id);
            var hadPrevious = PathExists(target);
            if (requireInstalled && !hadPrevious)
            {
                return ProductCommandResult.Failure(
                    $"Module '{manifest.Id}' is not installed at '{target}'. Use `rl module install` "
                    + "for the first installation.");
            }
            if (hadPrevious && !replace)
            {
                return ProductCommandResult.Failure(
                    $"Module '{manifest.Id}' is already installed at '{target}'. "
                    + "Re-run with --replace to overwrite it.");
            }

            Directory.CreateDirectory(root);
            var stagingRoot = Path.Combine(
                root,
                StagingDirectoryName,
                Guid.NewGuid().ToString("N"));
            try
            {
                var staged = Path.Combine(stagingRoot, manifest.Id);
                CopyPackage(packageDirectory, staged);

                var validationError = ValidatePackage(
                    stagingRoot,
                    manifest.Id,
                    InstalledModuleIds().Append(manifest.Id).ToHashSet(StringComparer.Ordinal),
                    revocations);
                if (validationError is not null)
                    return ProductCommandResult.Failure(validationError);

                var audit = ModuleTrustAudit.Inspect(stagingRoot, deployment.TrustPolicy, revocations);
                if (!audit.Healthy)
                {
                    return ProductCommandResult.Failure(
                        "The staged package changed or failed its post-validation trust audit: "
                        + string.Join("; ", audit.Errors));
                }
                var trustEntry = audit.Modules
                    .FirstOrDefault(entry => string.Equals(entry.Id, manifest.Id, StringComparison.Ordinal));
                var signer = ModuleTrustStore.ComputeSigner(deployment.TrustPolicy);

                var backup = NextBackupPath(root, manifest.Id);
                var receiptTarget = ModuleReceiptStore.PathFor(root, manifest.Id);
                var receiptBackup = File.Exists(receiptTarget)
                    ? backup + ".receipt.json"
                    : null;
                var localArchive = File.Exists(source) ? source : null;
                var receipt = new ModuleReceipt(
                    ModuleReceipt.CurrentSchemaVersion,
                    manifest.Id,
                    manifest.Version,
                    trustEntry?.Sha256 ?? string.Empty,
                    source,
                    DateTimeOffset.UtcNow,
                    [])
                {
                    Archive = localArchive,
                    ArchiveSha256 = localArchive is null
                        ? null
                        : ModuleTrustVerifier.ComputeSha256(localArchive),
                };
                var stagedReceipt = ModuleReceiptStore.Stage(stagingRoot, receipt);
                using (var transaction = DeliveryTransaction.Begin(
                           ModuleReceiptStore.TransactionDirectoryFor(root),
                           "module-install"))
                {
                    if (PathExists(target) != hadPrevious)
                    {
                        return ProductCommandResult.Failure(
                            $"Module '{manifest.Id}' changed while the package was staged; "
                            + "nothing was installed. Retry the command.");
                    }
                    transaction.Plan(target, staged, backup);
                    transaction.Plan(receiptTarget, stagedReceipt, receiptBackup);
                    transaction.Commit();
                }

                PruneBackups(root, manifest.Id);
                var trustWarning = trustEntry is null
                    ? "trust history was not updated: the installed manifest could not be audited."
                    : ModuleTrustStore.Record(
                        root,
                        trustEntry.Id,
                        trustEntry.Version,
                        trustEntry.Sha256,
                        trustEntry.Verification,
                        signer,
                        source);
                return new ProductCommandResult(
                    true,
                    [
                        new ResultField("Module", manifest.Id),
                    new ResultField("Version", manifest.Version),
                    new ResultField("Path", target),
                    new ResultField("Replaced", hadPrevious ? "yes" : "no"),
                    .. hadPrevious
                        ? [new ResultField("Backup", backup)]
                        : Array.Empty<ResultField>(),
                    .. trustWarning is null
                        ? Array.Empty<ResultField>()
                        : [new ResultField("TrustStore", trustWarning)],
                    new ResultField("Next", "rl status"),
                    new ResultField("Advice", RestartAdvice),
                    new ResultField("Warning", TrustWarning),
                    ],
                    new ModuleInstallView(
                        manifest.Id,
                        manifest.Version,
                        target,
                        hadPrevious,
                        hadPrevious ? backup : null)
                    {
                        Warnings = trustWarning is null
                            ? [TrustWarning]
                            : [trustWarning, TrustWarning],
                    });
            }
            finally
            {
                TryDeleteDirectory(stagingRoot);
                TryDeleteEmptyDirectory(Path.Combine(root, StagingDirectoryName));
            }
        }
        finally
        {
            TryDeleteDirectory(extractionRoot);
        }
    }

    private async Task<ProductCommandResult> RollbackAsync(
        ModuleRollbackInput input,
        CancellationToken ct, ModuleInstallObservation? expected = null)
    {
        if (!IsSafeModuleId(input.Id))
        {
            return ProductCommandResult.Failure(
                $"'{input.Id}' is not a safe module id; nothing was restored.");
        }

        if (BundledModulePath(input.Id) is { } bundled)
        {
            return ProductCommandResult.Failure(
                $"Module '{input.Id}' is bundled with the launcher at '{bundled}'; "
                + "roll back the launcher itself, not a user-installed copy.");
        }

        var root = RootPath();
        if (!OfficialAddonStore.TryReadActive(root, input.Id, out var officialActive, out var officialActiveError))
        {
            return ProductCommandResult.Failure(
                officialActiveError ?? $"Official add-on '{input.Id}' active record is invalid.");
        }
        if (officialActive is not null || IsOfficialAddonId(input.Id))
            return await RollbackOfficialAddonAsync(input, officialActive, ct, expected).ConfigureAwait(false);
        var target = Path.Combine(root, input.Id);
        if (!PathExists(target))
        {
            return ProductCommandResult.Failure(
                $"Module '{input.Id}' is not installed at '{target}'; there is nothing to roll back.");
        }

        var backup = LatestBackup(root, input.Id);
        if (backup is null)
        {
            return ProductCommandResult.Failure(
                $"Module '{input.Id}' has no retained rollback directory. "
                + "Update it or install with --replace first.");
        }

        if (!ModuleManifestReader.TryRead(backup, out var manifest, out var manifestError))
            return ProductCommandResult.Failure(manifestError!);
        if (!string.Equals(manifest.Id, input.Id, StringComparison.Ordinal))
        {
            return ProductCommandResult.Failure(
                $"Rollback directory for '{input.Id}' declares module '{manifest.Id}'; refusing.");
        }

        var feed = await RevocationFeedAsync(deployment.TrustPolicy, ct).ConfigureAwait(false);
        if (feed.Error is not null)
            return ProductCommandResult.Failure(feed.Error);

        var temporaryRoot = Path.Combine(
            Path.GetTempPath(),
            "rl-module-rollback-" + Guid.NewGuid().ToString("N"));
        try
        {
            var staged = Path.Combine(temporaryRoot, input.Id);
            CopyPackage(backup, staged);
            var validationError = ValidatePackage(
                temporaryRoot,
                input.Id,
                InstalledModuleIds().Append(input.Id).ToHashSet(StringComparer.Ordinal),
                feed.List);
            if (validationError is not null)
                return ProductCommandResult.Failure(validationError);

            var audit = ModuleTrustAudit.Inspect(
                temporaryRoot,
                deployment.TrustPolicy,
                feed.List);
            if (!audit.Healthy)
            {
                return ProductCommandResult.Failure(
                    "The rollback package failed its post-validation trust audit: "
                    + string.Join("; ", audit.Errors));
            }
            var trustEntry = audit.Modules
                .FirstOrDefault(entry => string.Equals(entry.Id, input.Id, StringComparison.Ordinal));
            if (expected is not null && (trustEntry?.Verification != ModuleVerification.Signed
                || manifest.Version != expected.ResolvedVersion || ManifestDigest(staged) != expected.PackageSha256))
                return ProductCommandResult.Failure("The retained package is unsigned or changed since review.");
            var signer = ModuleTrustStore.ComputeSigner(deployment.TrustPolicy);

            var receiptTarget = ModuleReceiptStore.PathFor(root, input.Id);
            var aside = NextBackupPath(root, input.Id);
            var receiptBackup = File.Exists(receiptTarget)
                ? aside + ".receipt.json"
                : null;
            var backupReceipt = backup + ".receipt.json";
            var stagedReceipt = File.Exists(backupReceipt)
                ? backupReceipt
                : ModuleReceiptStore.Stage(
                    temporaryRoot,
                    new ModuleReceipt(
                        ModuleReceipt.CurrentSchemaVersion,
                        input.Id,
                        manifest.Version,
                        trustEntry?.Sha256 ?? string.Empty,
                        "rollback:" + backup,
                        DateTimeOffset.UtcNow,
                        []));
            using (var transaction = DeliveryTransaction.Begin(
                       ModuleReceiptStore.TransactionDirectoryFor(root),
                       "module-rollback"))
            {
                if (ValidateRollback(input.Id, manifest, backupReceipt, expected) is { } refusal)
                    return ProductCommandResult.Failure(refusal);
                transaction.Plan(target, staged, aside);
                transaction.Plan(receiptTarget, stagedReceipt, receiptBackup);
                transaction.Commit();
            }

            // The backup tree was the rollback source; the aside tree now holds the version that
            // was replaced, so the consumed copy would only duplicate it.
            TryDeletePath(backup);
            TryDeletePath(backupReceipt);
            PruneBackups(root, input.Id);
            var trustWarning = trustEntry is null
                ? "trust history was not updated: the restored manifest could not be audited."
                : ModuleTrustStore.Record(
                    root,
                    trustEntry.Id,
                    trustEntry.Version,
                    trustEntry.Sha256,
                    trustEntry.Verification,
                    signer,
                    backup);
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Module", input.Id),
                    new ResultField("Version", manifest.Version),
                    new ResultField("Path", target),
                    new ResultField("RestoredFrom", backup),
                    new ResultField("Previous", aside),
                    .. trustWarning is null
                        ? Array.Empty<ResultField>()
                        : [new ResultField("TrustStore", trustWarning)],
                    new ResultField("Next", RestartAdvice),
                ],
                new ModuleRollbackView(input.Id, manifest.Version, target, backup, aside)
                {
                    Warnings = trustWarning is null ? [] : [trustWarning],
                });
        }
        finally
        {
            TryDeleteDirectory(temporaryRoot);
        }
    }

    private async Task<ProductCommandResult> VerifyAsync(
        ModuleVerifyInput input,
        CancellationToken ct)
    {
        var policy = deployment.TrustPolicy;
        if (!string.IsNullOrWhiteSpace(input.TrustMode))
        {
            policy = input.TrustMode.Trim().ToLowerInvariant() switch
            {
                "permissive" => policy with { Mode = ModuleTrustMode.Permissive },
                "pinned" => policy with { Mode = ModuleTrustMode.Pinned },
                _ => null!,
            };
            if (policy is null)
                return ProductCommandResult.Failure(
                    $"--trust-mode must be 'permissive' or 'pinned', got '{input.TrustMode}'.");
        }
        if (!string.IsNullOrWhiteSpace(input.TrustKey))
        {
            var key = Path.GetFullPath(input.TrustKey);
            if (!File.Exists(key))
                return ProductCommandResult.Failure($"Trust key '{input.TrustKey}' does not exist.");
            policy = policy with
            {
                PublicKeyPath = key,
                PublicKeyPem = null,
                Keys = [],
            };
        }

        var feed = await RevocationFeedAsync(policy, ct).ConfigureAwait(false);
        if (feed.Error is not null)
            return ProductCommandResult.Failure(feed.Error);

        var root = RootPath();
        var source = ResolveSource(input.Source, root, out var sourceError);
        if (source is null)
            return ProductCommandResult.Failure(sourceError!);

        var extractionRoot = Path.Combine(
            Path.GetTempPath(),
            "rl-module-verify-source-" + Guid.NewGuid().ToString("N"));
        try
        {
            var packageDirectory = PreparePackageSource(
                source,
                extractionRoot,
                out var packageError);
            if (packageDirectory is null)
                return ProductCommandResult.Failure(packageError!);

            if (!ModuleManifestReader.TryRead(
                    packageDirectory,
                    out var manifest,
                    out var manifestError))
                return ProductCommandResult.Failure(manifestError!);

            if (!IsSafeModuleId(manifest.Id))
            {
                return ProductCommandResult.Failure(
                    $"Module manifest declares id '{manifest.Id}', which is not a safe module id.");
            }

            if (input.Tests)
            {
                var testProject = FindTestProject(packageDirectory);
                if (testProject is null)
                {
                    return ProductCommandResult.Failure(
                        "No test project found under tests/; omit --tests or pass a source tree.");
                }
                var tests = await RunProcessAsync(
                    "dotnet",
                    ["test", testProject, "--configuration", "Release", "--nologo"],
                    packageDirectory,
                    ct).ConfigureAwait(false);
                if (tests.ExitCode != 0)
                {
                    return ProductCommandResult.Failure(
                        $"dotnet test failed with exit {tests.ExitCode}.\n{Tail(tests.Output)}");
                }
            }

            // verify accepts a source tree as well as a package. After a build or test,
            // the assembly lives under bin/Release; stage that output with the manifest so
            // the same trust/load path sees a real package shape.
            packageDirectory = PackageBuiltAssembly(
                packageDirectory,
                manifest.Assembly,
                extractionRoot) ?? packageDirectory;

            var assemblyPath = Path.Combine(packageDirectory, manifest.Assembly);
            if (!IsUnder(packageDirectory, assemblyPath) || !File.Exists(assemblyPath))
            {
                return ProductCommandResult.Failure(
                    $"Module package '{manifest.Id}' is missing entry assembly '{manifest.Assembly}'.");
            }

            var known = InstalledModuleIds().Append(manifest.Id)
                .ToHashSet(StringComparer.Ordinal);
            var inspection = ModulePackageInspector.InspectDirectory(
                packageDirectory,
                policy,
                known,
                now: null,
                revocations: feed.List);
            if (!inspection.Valid || inspection.Descriptor is null || inspection.EntryAbi is null)
            {
                return ProductCommandResult.Failure(
                    inspection.Error ?? $"Module package '{manifest.Id}' failed verification.");
            }

            var verification = inspection.Verification;
            var abi = inspection.EntryAbi;
            var fields = new List<ResultField>
            {
                new("Module", verification.Id),
                new("Version", verification.Version),
                new("Package", source),
                new("ABI", abi.ActualText),
                new("Verification", VerificationText(verification.Verification)),
                new("Trust", verification.TrustMode),
                new("Sha256", verification.Sha256),
                new("Dependencies", verification.Dependencies.Count == 0
                    ? "none"
                    : string.Join(", ", verification.Dependencies)),
                new(
                    "Validation",
                    input.Load
                        ? "passed (manifest, ABI, entry metadata, file tree; no assembly loaded)"
                        : "trust-only passed (manifest, ABI, entry metadata, digest, signature, dependencies, file tree; no assembly loaded)"),
                new(
                    "Next",
                    $"rl module install \"{source}\" to install after the data-only inspection"),
                new(
                    "Revocation",
                    feed.List is null
                        ? feed.State
                        : feed.List.Stale ? "stale" : "fresh"),
            };
            var warnings = new List<string>();
            if (feed.Warning is not null)
            {
                fields.Add(new ResultField("Warning", feed.Warning));
                warnings.Add(feed.Warning);
            }
            fields.Add(new ResultField("Warning", TrustWarning));
            warnings.Add(TrustWarning);
            return new ProductCommandResult(
                true,
                fields,
                new ModuleVerifyView(
                    verification.Id,
                    verification.Version,
                    source,
                    abi.ActualText,
                    VerificationText(verification.Verification),
                    verification.TrustMode,
                    verification.Sha256,
                    verification.Dependencies,
                    input.Load
                        ? "passed (manifest, ABI, entry metadata, file tree; no assembly loaded)"
                        : "trust-only passed (manifest, ABI, entry metadata, digest, signature, dependencies, file tree; no assembly loaded)",
                    $"rl module install \"{source}\" to install after the data-only inspection",
                    feed.List is null
                        ? feed.State
                        : feed.List.Stale ? "stale" : "fresh",
                    warnings));
        }
        finally
        {
            TryDeleteDirectory(extractionRoot);
        }
    }

    private static string? PackageBuiltAssembly(
        string sourceDirectory,
        string assembly,
        string extractionRoot)
    {
        if (File.Exists(Path.Combine(sourceDirectory, assembly)))
            return sourceDirectory;
        var release = Path.Combine(sourceDirectory, "bin", "Release");
        if (!Directory.Exists(release))
            return null;
        var built = Directory.EnumerateFiles(release, assembly, SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .FirstOrDefault();
        if (built is null)
            return null;
        var source = Path.GetDirectoryName(built)!;
        var target = Path.Combine(extractionRoot, "built");
        if (Directory.Exists(target))
            TryDeleteDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var destination = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
        File.Copy(
            Path.Combine(sourceDirectory, "module.json"),
            Path.Combine(target, "module.json"),
            overwrite: true);
        return target;
    }

    private ProductCommandResult VerifyIndex(ModuleIndexVerifyInput input)
    {
        var index = LoadIndex(input.Index, out var error);
        if (index is null)
            return ProductCommandResult.Failure(error!);

        var entries = index.Document.Modules ?? [];
        return new ProductCommandResult(
            true,
            [
                new ResultField("Index", index.Path),
                new ResultField("Entries", entries.Count.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Issued", index.Document.IssuedAt.ToString("u", CultureInfo.InvariantCulture)),
                new ResultField("Expires", index.Document.ExpiresAt.ToString("u", CultureInfo.InvariantCulture)),
                new ResultField("Freshness", index.Stale ? "stale-within-grace" : "fresh"),
                new ResultField("Warning", TrustWarning),
            ],
            new ModuleIndexView(
                index.Path,
                entries.Count,
                index.Document.IssuedAt,
                index.Document.ExpiresAt,
                index.Stale)
            {
                Warnings = [TrustWarning],
            });
    }

    private async Task<ProductCommandResult> RegistryListAsync(
        ModuleRegistryListInput input,
        CancellationToken ct)
    {
        var load = await new ModuleRegistryLoader(deployment, services)
            .LoadAsync(input.Registry, input.Refresh, ct)
            .ConfigureAwait(false);
        return BuildRegistryResult(load, includeInstalled: true);
    }

    private async Task<ProductCommandResult> RegistryVerifyAsync(
        ModuleRegistryVerifyInput input,
        CancellationToken ct)
    {
        var load = await new ModuleRegistryLoader(deployment, services)
            .LoadAsync(input.Registry, input.Refresh, ct)
            .ConfigureAwait(false);
        return BuildRegistryResult(load, includeInstalled: false);
    }

    private ProductCommandResult BuildRegistryResult(
        ModuleRegistryLoad load,
        bool includeInstalled)
    {
        if (load.Registry is null)
            return ProductCommandResult.Failure(load.Error ?? "The module registry could not be loaded.");

        var registry = load.Registry;
        var installed = includeInstalled ? InstalledVersions() : new Dictionary<string, string>();
        var allOffers = registry.Document.Modules ?? [];
        var compatibleOffers = allOffers
            .Where(entry => ModulePlatforms.Supports(entry.Platforms))
            .ToArray();
        var entries = compatibleOffers
            .Select(entry => RegistryEntryView(registry, entry, installed))
            .OrderBy(entry => entry.Kind == ModuleKinds.Game ? 0 : 1)
            .ThenBy(entry => entry.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var fields = new List<ResultField>
        {
            new("Registry", registry.Document.Name),
            new("Source", load.Source),
            new("Registries", registry.Sources.Count.ToString(CultureInfo.InvariantCulture)),
            new("Entries", entries.Length.ToString(CultureInfo.InvariantCulture)),
            new("Issued", registry.Document.IssuedAt.ToString("u", CultureInfo.InvariantCulture)),
            new("Expires", registry.Document.ExpiresAt.ToString("u", CultureInfo.InvariantCulture)),
            new("Freshness", registry.Stale ? "stale-within-grace" : "fresh"),
        };
        if (allOffers.Count > compatibleOffers.Length)
        {
            fields.Add(new ResultField(
                "Hidden for this platform",
                (allOffers.Count - compatibleOffers.Length).ToString(CultureInfo.InvariantCulture)));
        }
        foreach (var source in registry.Sources)
        {
            fields.Add(new ResultField(
                "Registry source",
                $"{source.Name}  [{source.Source}; "
                + (source.Stale ? "stale-within-grace" : "fresh") + "]"));
        }
        if (load.Warning is not null)
            fields.Add(new ResultField("Warning", load.Warning));
        foreach (var entry in entries)
        {
            var state = !entry.Installed
                ? "not-installed"
                : entry.UpdateAvailable
                    ? "update-available"
                    : "installed";
            fields.Add(new ResultField(
                entry.Id,
                $"{entry.DisplayName} {entry.Version}  [{entry.Kind}; {state}"
                + (entry.Optional ? "; optional" : string.Empty)
                + (entry.Default ? "; default" : string.Empty)
                + $"; sha256 {entry.Sha256[..12]}…]"));
        }

        var view = new ModuleRegistryView(
            load.Source,
            registry.Document.Name,
            registry.Document.IssuedAt,
            registry.Document.ExpiresAt,
            registry.Stale,
            load.Warning,
            entries,
            registry.Sources
                .Select(source => new ModuleRegistrySourceView(
                    source.Name,
                    source.Source,
                    source.Stale,
                    source.Warning))
                .ToArray());
        if (!includeInstalled)
            return new ProductCommandResult(true, fields, view);

        var sections = new List<PresentationSection>();
        foreach (var (title, offers) in new[]
        {
            ("Games", entries.Where(entry => entry.Kind == ModuleKinds.Game)),
            ("Extensions", entries.Where(entry => entry.Kind == ModuleKinds.Extension)),
            ("Assets", entries.Where(entry => entry.Kind == "assets")),
        })
        {
            var cards = offers.Select(entry =>
            {
                var name = string.Equals(entry.DisplayName, entry.Id, StringComparison.OrdinalIgnoreCase)
                    ? entry.Id : $"{entry.DisplayName} ({entry.Id})";
                var state = !entry.Installed ? "available"
                    : entry.UpdateAvailable ? $"update from {entry.InstalledVersion}"
                    : "installed";
                return new PresentedCard(name, null, [
                    PresentedField.Of(string.Empty, $"{entry.Version} · {state}", Emphasis.Muted),
                    PresentedField.Of(string.Empty, entry.Summary),
                ]);
            }).ToArray();
            if (cards.Length > 0)
                sections.Add(new CardsSection(cards) { Title = $"{title} ({cards.Length})" });
        }
        if (entries.Length == 0)
            sections.Add(new FieldsSection([PresentedField.Of(string.Empty, "This registry offers no modules.")]));
        else if (entries.Any(entry => !entry.Installed))
            sections.Add(new FieldsSection([
                PresentedField.Of("Next", "rl module registry install <id>", Emphasis.Accent),
                PresentedField.Of("Advice", "Use the ID shown by the offer. For a custom registry, pass the same --registry option."),
            ]));
        var metadata = new List<PresentedField> { PresentedField.Of("Registries", view.Sources.Count.ToString(CultureInfo.InvariantCulture)) };
        if (load.Warning is not null)
            metadata.Add(PresentedField.Of("Warning", load.Warning, Emphasis.Warning));
        sections.Insert(0, new FieldsSection(metadata) { Title = registry.Document.Name });
        return new RichProductResult(true, fields, new PresentationView(sections), view);
    }

    private async Task<ProductCommandResult> RegistryInstallAsync(
        ModuleRegistryInstallInput input,
        CancellationToken ct)
    {
        var loader = new ModuleRegistryLoader(deployment, services);
        var load = await loader.LoadAsync(input.Registry, input.Refresh, ct).ConfigureAwait(false);
        if (load.Registry is null)
            return ProductCommandResult.Failure(load.Error ?? "The module registry could not be loaded.");

        var feed = await RevocationFeedAsync(deployment.TrustPolicy, ct).ConfigureAwait(false);
        if (feed.Error is not null)
            return ProductCommandResult.Failure(feed.Error);

        return await ApplyRegistryInstallAsync(loader, load, feed, input, ct).ConfigureAwait(false);
    }

    /// <summary>The shared registry install path: resolve against the loaded registry, verify
    /// every digest, stage and validate the whole resolution, then move it into place as one
    /// transaction. A dependency selected with a new root is installed with it or not at all;
    /// <c>registry update</c> reuses this so both commands install identically.</summary>
    private async Task<ProductCommandResult> ApplyRegistryInstallAsync(
        ModuleRegistryLoader loader,
        ModuleRegistryLoad load,
        ModuleRevocationFeedResult feed,
        ModuleRegistryInstallInput input,
        CancellationToken ct,
        bool includeRequested = true,
        Func<ModuleRegistryResolution, string?>? validateResolution = null,
        bool requireSignedProvenance = false,
        bool requireSignedPackages = false)
    {
        var optional = ParseOptionalIds(input.With);
        var provided = InstalledVersions();
        if (includeRequested)
            provided.Remove(input.Id);
        var resolution = load.Registry!.Resolve(
            input.Id,
            input.Range,
            optional,
            provided,
            out var error);
        if (resolution is null)
            return ProductCommandResult.Failure(error!);
        if (validateResolution?.Invoke(resolution) is { } invalidResolution)
            return ProductCommandResult.Failure(invalidResolution);

        return await ApplyRegistryResolutionAsync(
                loader,
                load,
                feed,
                input,
                resolution,
                ct,
                requireSignedProvenance,
                requireSignedPackages)
            .ConfigureAwait(false);
    }

    /// <summary>Installs a registry resolution made only of data-only packages. Each archive is
    /// still downloaded through the digest-checking loader and then validated by the asset
    /// installer; no module generation, receipt or trust audit is involved.</summary>
    private async Task<ProductCommandResult> InstallAssetResolutionAsync(
        ModuleRegistryLoader loader,
        ModuleRegistryLoad load,
        ModuleRevocationFeedResult feed,
        ModuleRegistryResolution resolution,
        ModuleRegistryInstallInput input,
        CancellationToken ct)
    {
        var registry = load.Registry
            ?? throw new InvalidOperationException("The registry was not loaded.");
        if (feed.List is null
            && resolution.Packages.Any(selection => registry.IsSigned(selection.Entry)))
        {
            return ProductCommandResult.Failure(
                "A signed registry asset package requires verified revocation evidence before "
                + "installation, and no verified revocation list is available."
                + (string.IsNullOrWhiteSpace(feed.Warning)
                    ? string.Empty
                    : " " + feed.Warning));
        }

        var installer = new AssetPackageInstaller(deployment.AssetRoot);
        var installed = new List<AssetPackageInfo>();
        foreach (var selection in resolution.Packages)
        {
            var registrySigned = registry.IsSigned(selection.Entry);
            if (feed.List is not null)
            {
                var revoked = feed.List.Match(
                    selection.Entry.Id,
                    selection.Entry.Version,
                    selection.Entry.Package.Sha256);
                if (revoked is not null)
                {
                    return ProductCommandResult.Refusal(
                        AssetPackageErrorCodes.Revoked,
                        $"Asset package '{selection.Entry.Id}' {selection.Entry.Version} {revoked}");
                }
            }

            var download = await loader.DownloadAsync(registry, selection.Entry, ct)
                .ConfigureAwait(false);
            if (download.Path is null)
                return ProductCommandResult.Failure(download.Error!);
            try
            {
                installed.Add(await installer.InstallAsync(
                    download.Path,
                    selection.Entry.Package.Sha256,
                    input.Replace,
                    DiagnosticAssetOrigins.Registry,
                    registrySigned,
                    selection.Entry.Id,
                    selection.Entry.Version,
                    ct).ConfigureAwait(false));
            }
            catch (AssetPackageException exception)
            {
                return ProductCommandResult.Refusal(exception.Code, exception.Message);
            }
        }

        var revocation = feed.List is null
            ? feed.State
            : feed.List.Stale ? "stale" : "fresh";
        var warnings = new List<string>();
        if (!string.IsNullOrWhiteSpace(feed.Warning))
            warnings.Add(feed.Warning);
        if (!string.IsNullOrWhiteSpace(load.Warning))
            warnings.Add(load.Warning);
        return new ProductCommandResult(
            true,
            [
                new ResultField(
                    "Installed",
                    string.Join(", ", installed.Select(package => $"{package.Id} {package.Version}"))),
                new ResultField("Assets", installed.Count.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Revocation", revocation),
                .. string.IsNullOrWhiteSpace(feed.Warning)
                    ? Array.Empty<ResultField>()
                    : [new ResultField("Warning", feed.Warning)],
                .. string.IsNullOrWhiteSpace(load.Warning)
                    ? Array.Empty<ResultField>()
                    : [new ResultField("Warning", load.Warning)],
            ],
            new ModuleRegistryInstallView(
                input.Id,
                load.Source,
                resolution.Stale,
                [])
            {
                Assets = installed.Select(AssetPayloadView.Of).ToArray(),
                Revocation = revocation,
                Warnings = warnings,
            });
    }

    /// <summary>Stages, validates and commits an already resolved registry set. Callers that
    /// resolve one root and callers that resolve every installed root share this path, so the
    /// transaction and receipt rules cannot drift.</summary>
    private async Task<ProductCommandResult> ApplyRegistryResolutionAsync(
        ModuleRegistryLoader loader,
        ModuleRegistryLoad load,
        ModuleRevocationFeedResult feed,
        ModuleRegistryInstallInput input,
        ModuleRegistryResolution resolution,
        CancellationToken ct,
        bool requireSignedProvenance = false,
        bool requireSignedPackages = false)
    {
        var registry = load.Registry
            ?? throw new InvalidOperationException("The registry was not loaded.");
        if (requireSignedProvenance)
        {
            var unsigned = resolution.Packages.FirstOrDefault(selection =>
                !registry.IsSigned(selection.Entry));
            if (unsigned is not null)
            {
                return ProductCommandResult.Failure(
                    $"Registry offer for '{unsigned.Id}' {unsigned.Version} is not from a signed "
                    + "registry source; refusing the install.");
            }
        }
        if (resolution.Packages.Any(selection => IsOfficialAddonId(selection.Id)))
        {
            if (deployment.OfficialAddons is not { } officialAuthority)
            {
                return ProductCommandResult.Failure(
                    "The registry resolution includes an official add-on id, but the verified "
                    + "official add-on inventory is unavailable; refusing the install or update.");
            }
            return await ApplyOfficialAddonRegistryResolutionAsync(
                    loader,
                    load,
                    feed,
                    input,
                    resolution,
                    officialAuthority,
                    requireSignedPackages,
                    ct)
                .ConfigureAwait(false);
        }
        if (deployment.OfficialInventoryIds is { Count: > 0 } cachedOfficialIds
            && resolution.Packages.Any(selection => cachedOfficialIds.Contains(selection.Id)))
        {
            return ProductCommandResult.Failure(
                "The registry resolution includes an id listed in the cached official add-on "
                + "inventory, but verified official enrollment and revocation authority is "
                + "unavailable; refusing a fallback guest install.");
        }
        if (resolution.Packages.Any(selection => selection.Entry.Kind == "assets"))
        {
            return resolution.Packages.All(selection => selection.Entry.Kind == "assets")
                ? await InstallAssetResolutionAsync(loader, load, feed, resolution, input, ct)
                    .ConfigureAwait(false)
                : ProductCommandResult.Failure(
                    "A registry resolution cannot mix data-only asset packages with executable modules.");
        }

        var installed = InstalledVersions();
        var selections = new List<ModuleRegistrySelection>();
        var skipped = new List<string>();
        foreach (var selection in resolution.Packages)
        {
            if (BundledModulePath(selection.Id) is { } bundled)
            {
                // The resolver only selects a bundled id when the installed copy does not satisfy
                // the range. Replacing it is a launcher update, never a module install.
                return ProductCommandResult.Failure(
                    $"Module '{selection.Id}' is bundled with the launcher at '{bundled}' and the "
                    + $"installed copy does not satisfy '{selection.Id}' {selection.Version}. "
                    + "Install a launcher update instead.");
            }

            if (installed.TryGetValue(selection.Id, out var installedVersion))
            {
                if (string.Equals(installedVersion, selection.Version, StringComparison.Ordinal)
                    && !input.Replace)
                {
                    skipped.Add($"{selection.Id}: already installed at {installedVersion}");
                    continue;
                }

                if (!input.Replace
                    && ModuleVersion.TryParse(installedVersion, out var current, out _)
                    && ModuleVersion.TryParse(selection.Version, out var selected, out _)
                    && selected.CompareTo(current) < 0)
                {
                    return ProductCommandResult.Failure(
                        $"'{selection.Id}' {installedVersion} is installed, but the resolution "
                        + $"selects older {selection.Version}. Re-run with --replace to downgrade.");
                }
            }

            selections.Add(selection);
        }

        var packages = new List<ModuleRegistryInstalledView>();
        var trustWarnings = new List<string>();
        if (selections.Count > 0)
        {
            var root = RootPath();
            Directory.CreateDirectory(root);
            var stagingRoot = Path.Combine(
                root,
                StagingDirectoryName,
                Guid.NewGuid().ToString("N"));
            try
            {
                // Payloads are immutable and verified before anything is staged. A download or
                // manifest mismatch therefore leaves the installed profile exactly as it was.
                foreach (var selection in selections)
                {
                    var download = await loader.DownloadAsync(registry, selection.Entry, ct)
                        .ConfigureAwait(false);
                    if (download.Path is null)
                        return ProductCommandResult.Failure(download.Error!);

                    var extractionRoot = Path.Combine(
                        Path.GetTempPath(),
                        "rl-registry-install-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        var packageDirectory = PreparePackageSource(
                            download.Path,
                            extractionRoot,
                            out var packageError);
                        if (packageDirectory is null)
                            return ProductCommandResult.Failure(packageError!);
                        if (!ModuleManifestReader.TryRead(
                                packageDirectory,
                                out var manifest,
                                out var manifestError))
                        {
                            return ProductCommandResult.Failure(manifestError!);
                        }
                        if (!string.Equals(manifest.Id, selection.Id, StringComparison.Ordinal)
                            || !string.Equals(
                                manifest.Version,
                                selection.Version,
                                StringComparison.Ordinal))
                        {
                            return ProductCommandResult.Failure(
                                $"Registry entry '{selection.Id}' {selection.Version} contains "
                                + $"manifest '{manifest.Id}' {manifest.Version}; refusing the "
                                + "package.");
                        }

                        CopyPackage(packageDirectory, Path.Combine(stagingRoot, selection.Id));
                    }
                    finally
                    {
                        TryDeleteDirectory(extractionRoot);
                    }
                }

                var known = InstalledModuleIds();
                foreach (var selection in selections)
                    known.Add(selection.Id);
                var validationError = ValidatePackage(
                    stagingRoot,
                    selections[^1].Id,
                    known,
                    feed.List);
                if (validationError is not null)
                    return ProductCommandResult.Failure(validationError);

                var audit = ModuleTrustAudit.Inspect(stagingRoot, deployment.TrustPolicy, feed.List);
                if (!audit.Healthy)
                {
                    return ProductCommandResult.Failure(
                        "The staged registry packages changed or failed their post-validation trust "
                        + "audit: " + string.Join("; ", audit.Errors));
                }
                if (requireSignedPackages)
                {
                    foreach (var selection in selections)
                    {
                        var audited = audit.Modules.FirstOrDefault(candidate =>
                            string.Equals(candidate.Id, selection.Id, StringComparison.Ordinal));
                        if (audited is null
                            || audited.Verification != ModuleVerification.Signed)
                        {
                            return ProductCommandResult.Failure(
                                $"Module '{selection.Id}' {selection.Version} is not signed; a signed "
                                + "package signature is required for a typed registry install.");
                        }
                    }
                }
                var signer = ModuleTrustStore.ComputeSigner(deployment.TrustPolicy);
                var resolvedVersions = new Dictionary<string, string>(installed, StringComparer.Ordinal);
                foreach (var selection in selections)
                    resolvedVersions[selection.Id] = selection.Version;

                var backups = new Dictionary<string, string>(StringComparer.Ordinal);
                var replaced = new Dictionary<string, bool>(StringComparer.Ordinal);
                var receipts = new List<(string Staged, string Target, string? Backup)>();
                foreach (var selection in selections)
                {
                    var target = Path.Combine(root, selection.Id);
                    replaced[selection.Id] = PathExists(target);
                    var backup = NextBackupPath(root, selection.Id);
                    backups[selection.Id] = backup;

                    var receiptTarget = ModuleReceiptStore.PathFor(root, selection.Id);
                    var receiptBackup = File.Exists(receiptTarget)
                        ? backup + ".receipt.json"
                        : null;
                    var dependencies = (selection.Entry.Dependencies ?? [])
                        .Select(dependency => new ModuleReceiptDependency(
                            dependency.Id,
                            dependency.Range,
                            resolvedVersions.TryGetValue(dependency.Id, out var version)
                                ? version
                                : string.Empty))
                        .ToArray();
                    var receipt = new ModuleReceipt(
                        ModuleReceipt.CurrentSchemaVersion,
                        selection.Id,
                        selection.Version,
                        selection.Entry.Package.Sha256,
                        selection.Entry.Origin ?? load.Source,
                        DateTimeOffset.UtcNow,
                        dependencies)
                    {
                        Archive = load.Registry.ResolvePackageUrl(selection.Entry),
                        ArchiveSha256 = selection.Entry.Package.Sha256,
                    };
                    receipts.Add((
                        ModuleReceiptStore.Stage(stagingRoot, receipt),
                        receiptTarget,
                        receiptBackup));
                }

                using (var transaction = DeliveryTransaction.Begin(
                           ModuleReceiptStore.TransactionDirectoryFor(root),
                           "module-registry-install"))
                {
                    if (!SameVersions(installed, InstalledVersions()))
                    {
                        return ProductCommandResult.Failure(
                            "The installed module set changed while the registry plan was staged; "
                            + "nothing was installed. Retry the command.");
                    }
                    foreach (var selection in selections)
                    {
                        transaction.Plan(
                            Path.Combine(root, selection.Id),
                            Path.Combine(stagingRoot, selection.Id),
                            backups[selection.Id]);
                    }
                    foreach (var receipt in receipts)
                        transaction.Plan(receipt.Target, receipt.Staged, receipt.Backup);
                    transaction.Commit();
                }

                foreach (var selection in selections)
                {
                    var entry = audit.Modules.FirstOrDefault(candidate =>
                        string.Equals(candidate.Id, selection.Id, StringComparison.Ordinal));
                    if (entry is null)
                        continue;

                    var trustWarning = ModuleTrustStore.Record(
                        root,
                        entry.Id,
                        entry.Version,
                        entry.Sha256,
                        entry.Verification,
                        signer,
                        selection.Entry.Origin ?? load.Source);
                    if (trustWarning is not null)
                        trustWarnings.Add(trustWarning);
                }

                foreach (var selection in selections)
                    PruneBackups(root, selection.Id);

                foreach (var selection in selections)
                {
                    packages.Add(new ModuleRegistryInstalledView(
                        selection.Id,
                        selection.Version,
                        Path.Combine(root, selection.Id),
                        replaced[selection.Id],
                        replaced[selection.Id] ? backups[selection.Id] : null));
                }
            }
            finally
            {
                TryDeleteDirectory(stagingRoot);
                TryDeleteEmptyDirectory(Path.Combine(root, StagingDirectoryName));
            }
        }

        var revocation = feed.List is null
            ? feed.State
            : feed.List.Stale ? "stale" : "fresh";
        if (packages.Count == 0)
        {
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Registry", registry.Document.Name),
                    new ResultField("Requested", input.Id),
                    new ResultField("Installed", "none"),
                    .. skipped.Select(note => new ResultField("Skipped", note)),
                    new ResultField("Revocation", revocation),
                    .. feed.Warning is null
                        ? Array.Empty<ResultField>()
                        : [new ResultField("Warning", feed.Warning)],
                    .. load.Warning is null
                        ? Array.Empty<ResultField>()
                        : [new ResultField("Warning", load.Warning)],
                    new ResultField("Next", RestartAdvice),
                ],
                new ModuleRegistryInstallView(input.Id, load.Source, resolution.Stale, [])
                {
                    Skipped = skipped.ToArray(),
                    Revocation = revocation,
                    Warnings = [
                        .. trustWarnings,
                        .. feed.Warning is null ? Array.Empty<string>() : [feed.Warning],
                        .. load.Warning is null ? Array.Empty<string>() : [load.Warning],
                    ],
                });
        }

        return new ProductCommandResult(
            true,
            [
                new ResultField("Registry", registry.Document.Name),
                new ResultField("Requested", input.Id),
                new ResultField("Installed", packages.Count.ToString(CultureInfo.InvariantCulture)),
                .. packages.Select(package => new ResultField(
                    package.Id,
                    package.Version
                    + (package.Replaced ? "  (replaced)" : string.Empty))),
                .. skipped.Select(note => new ResultField("Skipped", note)),
                .. trustWarnings.Select(warning => new ResultField("TrustStore", warning)),
                new ResultField("Freshness", resolution.Stale ? "stale-within-grace" : "fresh"),
                new ResultField("Revocation", revocation),
                .. feed.Warning is null
                    ? Array.Empty<ResultField>()
                    : [new ResultField("Warning", feed.Warning)],
                .. load.Warning is null
                    ? Array.Empty<ResultField>()
                    : [new ResultField("Warning", load.Warning)],
                new ResultField("Next", RestartAdvice),
            ],
            new ModuleRegistryInstallView(input.Id, load.Source, resolution.Stale, packages)
            {
                Skipped = skipped.ToArray(),
                Revocation = revocation,
                Warnings = [
                    .. trustWarnings,
                    .. feed.Warning is null ? Array.Empty<string>() : [feed.Warning],
                    .. load.Warning is null ? Array.Empty<string>() : [load.Warning],
                ],
            });
    }

    private static bool SameVersions(
        IReadOnlyDictionary<string, string> left,
        IReadOnlyDictionary<string, string> right)
    {
        if (left.Count != right.Count)
            return false;
        foreach (var (id, version) in left)
        {
            if (!right.TryGetValue(id, out var other)
                || !string.Equals(version, other, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static string FailureText(ProductCommandResult result) =>
        result.Fields.FirstOrDefault(
            field => field.Label is "Error" or "Reason" or "Refusal").Value
        ?? "the registry install failed";

    private static bool IsAtLeast(string installed, string offered) =>
        ModuleVersion.TryParse(installed, out var installedVersion, out _)
        && ModuleVersion.TryParse(offered, out var offeredVersion, out _)
        && installedVersion.CompareTo(offeredVersion) >= 0;

    private static string[] ParseOptionalIds(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

    private Dictionary<string, string> InstalledVersions()
    {
        var versions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var root in deployment.LoadRoots)
        {
            foreach (var module in ModuleTrustAudit.Inspect(root, deployment.TrustPolicy).Modules)
                versions.TryAdd(module.Id, module.Version);
        }

        return versions;
    }

    /// <summary>Manifests the writable root owns, with the distribution each declares. A module
    /// absent here is bundled only or not installed; either way the registry must not replace it.</summary>
    private Dictionary<string, InstalledModuleState> InstalledUserModules()
    {
        var modules = new Dictionary<string, InstalledModuleState>(StringComparer.Ordinal);
        var root = RootPath();
        if (!Directory.Exists(root))
            return modules;

        foreach (var directory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            if (!ModuleManifestReader.TryRead(directory, out var manifest, out _))
                continue;
            modules[manifest.Id] = new InstalledModuleState(
                manifest.Version,
                manifest.IsRegistryOnly);
        }
        foreach (var (record, _) in OfficialAddonStore.ActiveDirectories(root, out _))
        {
            modules[record.Id] = new InstalledModuleState(
                record.Version,
                Registry: true);
        }

        return modules;
    }

    private readonly record struct InstalledModuleState(string Version, bool Registry);

    private static ModuleRegistryEntryView RegistryEntryView(
        ModuleRegistry registry,
        ModuleRegistryEntry entry,
        IReadOnlyDictionary<string, string> installed)
    {
        installed.TryGetValue(entry.Id, out var installedVersion);
        var update = installedVersion is null;
        if (installedVersion is not null
            && ModuleVersion.TryParse(installedVersion, out var installedValue, out _)
            && ModuleVersion.TryParse(entry.Version, out var offeredValue, out _))
        {
            update = offeredValue.CompareTo(installedValue) > 0;
        }

        return new ModuleRegistryEntryView(
            entry.Id,
            entry.Version,
            entry.Kind,
            entry.DisplayName,
            entry.Summary,
            entry.Optional,
            entry.Default,
            entry.Group,
            entry.Tags?.ToArray() ?? [],
            entry.Platforms?.ToArray() ?? [],
            ModulePlatforms.Supports(entry.Platforms),
            (entry.Dependencies ?? [])
                .Select(dependency => $"{dependency.Id} {dependency.Range}")
                .ToArray(),
            registry.ResolvePackageUrl(entry),
            entry.Package.Sha256,
            entry.License,
            entry.Homepage,
            entry.Source,
            installedVersion is not null,
            installedVersion,
            update);
    }

    private async Task<ProductCommandResult> InstallIndexAsync(
        ModuleIndexInstallInput input,
        CancellationToken ct)
    {
        if (!IsSafeModuleId(input.Id))
        {
            return ProductCommandResult.Failure(
                $"'{input.Id}' is not a safe module id; nothing was installed.");
        }

        var index = LoadIndex(input.Index, out var error);
        if (index is null)
            return ProductCommandResult.Failure(error!);
        var resolution = index.Resolve(input.Id, input.Range, out error);
        if (resolution is null)
            return ProductCommandResult.Failure(error!);

        foreach (var package in resolution.Packages)
        {
            if (OfficialAddonLocalInstallRefusal(package.Id) is { } officialAddonRefusal)
                return ProductCommandResult.Failure(officialAddonRefusal);
            if (BundledModulePath(package.Id) is { } bundled)
            {
                return ProductCommandResult.Failure(
                    $"Module '{package.Id}' is bundled with the launcher at '{bundled}'. "
                    + "Install a launcher update for it; the signed index cannot shadow it.");
            }
        }

        var feed = await RevocationFeedAsync(deployment.TrustPolicy, ct).ConfigureAwait(false);
        if (feed.Error is not null)
            return ProductCommandResult.Failure(feed.Error);

        var root = RootPath();
        var known = InstalledModuleIds();
        foreach (var package in resolution.Packages)
            known.Add(package.Id);
        Directory.CreateDirectory(root);
        var stagingRoot = Path.Combine(
            root,
            StagingDirectoryName,
            Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var package in resolution.Packages)
            {
                var staged = Path.Combine(stagingRoot, package.Id);
                CopyPackage(package.Directory, staged);
            }

            var validationError = ValidatePackage(
                stagingRoot,
                resolution.Packages[^1].Id,
                known,
                feed.List);
            if (validationError is not null)
                return ProductCommandResult.Failure(validationError);

            var audit = ModuleTrustAudit.Inspect(stagingRoot, deployment.TrustPolicy, feed.List);
            if (!audit.Healthy)
            {
                return ProductCommandResult.Failure(
                    "The staged index packages changed or failed their post-validation trust audit: "
                    + string.Join("; ", audit.Errors));
            }
            var signer = ModuleTrustStore.ComputeSigner(deployment.TrustPolicy);
            var installedBefore = InstalledVersions();
            var resolvedVersions = new Dictionary<string, string>(
                installedBefore,
                StringComparer.Ordinal);
            foreach (var package in resolution.Packages)
                resolvedVersions[package.Id] = package.Version;

            var backups = new Dictionary<string, string>(StringComparer.Ordinal);
            var replaced = new Dictionary<string, bool>(StringComparer.Ordinal);
            var receipts = new List<(string Staged, string Target, string? Backup)>();
            foreach (var package in resolution.Packages)
            {
                var target = Path.Combine(root, package.Id);
                replaced[package.Id] = PathExists(target);
                var backup = NextBackupPath(root, package.Id);
                backups[package.Id] = backup;
                var receiptTarget = ModuleReceiptStore.PathFor(root, package.Id);
                var receiptBackup = File.Exists(receiptTarget)
                    ? backup + ".receipt.json"
                    : null;
                var receipt = new ModuleReceipt(
                    ModuleReceipt.CurrentSchemaVersion,
                    package.Id,
                    package.Version,
                    package.ManifestSha256,
                    resolution.IndexPath,
                    DateTimeOffset.UtcNow,
                    (package.Entry.Dependencies ?? [])
                        .Select(dependency => new ModuleReceiptDependency(
                            dependency.Id,
                            dependency.Range,
                            resolvedVersions.TryGetValue(dependency.Id, out var version)
                                ? version
                                : string.Empty))
                        .ToArray());
                receipts.Add((
                    ModuleReceiptStore.Stage(stagingRoot, receipt),
                    receiptTarget,
                    receiptBackup));
            }

            using (var transaction = DeliveryTransaction.Begin(
                       ModuleReceiptStore.TransactionDirectoryFor(root),
                       "module-index-install"))
            {
                if (!SameVersions(installedBefore, InstalledVersions()))
                {
                    return ProductCommandResult.Failure(
                        "The installed module set changed while the signed index was staged; "
                        + "nothing was installed. Retry the command.");
                }
                foreach (var package in resolution.Packages)
                {
                    transaction.Plan(
                        Path.Combine(root, package.Id),
                        Path.Combine(stagingRoot, package.Id),
                        backups[package.Id]);
                }
                foreach (var receipt in receipts)
                    transaction.Plan(receipt.Target, receipt.Staged, receipt.Backup);
                transaction.Commit();
            }

            var trustWarnings = new List<string>();
            foreach (var package in resolution.Packages)
            {
                var entry = audit.Modules.FirstOrDefault(candidate =>
                    string.Equals(candidate.Id, package.Id, StringComparison.Ordinal));
                if (entry is null)
                {
                    trustWarnings.Add(
                        $"trust history was not updated for '{package.Id}': manifest could not be audited.");
                    continue;
                }

                var warning = ModuleTrustStore.Record(
                    root,
                    entry.Id,
                    entry.Version,
                    entry.Sha256,
                    entry.Verification,
                    signer,
                    package.Directory);
                if (warning is not null)
                    trustWarnings.Add(warning);
            }

            foreach (var package in resolution.Packages)
                PruneBackups(root, package.Id);

            var installed = resolution.Packages
                .Select(package => new ModuleIndexPackageView(
                    package.Id,
                    package.Version,
                    Path.Combine(root, package.Id),
                    replaced[package.Id] ? backups[package.Id] : null))
                .ToArray();
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Requested", input.Id),
                    new ResultField("Packages", installed.Length.ToString(CultureInfo.InvariantCulture)),
                    .. installed.Select(package => new ResultField(
                        package.Id,
                        package.Version + (package.Backup is null ? string.Empty : "  (backup)"))),
                    .. trustWarnings.Select(warning => new ResultField("TrustStore", warning)),
                    new ResultField("Freshness", resolution.Stale ? "stale-within-grace" : "fresh"),
                    new ResultField("Next", RestartAdvice),
                    new ResultField("Warning", TrustWarning),
                ],
                new ModuleIndexInstallView(
                    input.Id,
                    resolution.Stale,
                    installed)
                {
                    Warnings = [.. trustWarnings, TrustWarning],
                });
        }
        finally
        {
            TryDeleteDirectory(stagingRoot);
            TryDeleteEmptyDirectory(Path.Combine(root, StagingDirectoryName));
        }
    }

    private ModuleIndex? LoadIndex(string pathText, out string? error)
    {
        string path;
        try
        {
            path = Path.GetFullPath(pathText);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            error = $"Index '{pathText}' is not a usable path: {exception.Message}";
            return null;
        }

        if (!File.Exists(path))
        {
            error = $"Module index '{path}' does not exist.";
            return null;
        }

        return ModuleIndex.Load(path, deployment.TrustPolicy, DateTimeOffset.UtcNow, out error);
    }

    private sealed record CleanupCandidate(
        string Directory,
        string Folder,
        string Module,
        string? Version,
        string Reason);

    private ProductCommandResult Cleanup(ModuleCleanupInput input)
    {
        var root = RootPath();
        var ignored = ModuleReleaseRefusalSummary.InUserRoot(_releaseRefusals, root);
        var candidates = new List<CleanupCandidate>();
        var skipped = new List<string>();
        foreach (var refusal in ignored)
        {
            var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(refusal.Directory));
            if (!ModuleReleaseRefusalSummary.IsDirectChild(root, directory)
                || !Directory.Exists(directory))
            {
                continue;
            }

            var folder = Path.GetFileName(directory);
            if (string.IsNullOrWhiteSpace(folder))
                continue;
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(directory);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
                skipped.Add($"'{folder}' could not be inspected: {exception.Message}");
                continue;
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                skipped.Add($"'{folder}' is a symbolic link or junction and is not moved.");
                continue;
            }
            if ((attributes & FileAttributes.Directory) == 0)
                continue;

            var module = refusal.ModuleId ?? folder;
            string? version = null;
            if (ModuleManifestReader.TryRead(directory, out var manifest, out _))
            {
                module = manifest.Id;
                version = manifest.Version;
            }
            candidates.Add(new CleanupCandidate(
                directory,
                folder,
                module,
                version,
                ModuleReleaseRefusalSummary.Reason(refusal)));
        }
        candidates.Sort((left, right) => StringComparer.Ordinal.Compare(left.Folder, right.Folder));
        var items = candidates
            .Select(candidate => new ModuleCleanupItem(
                candidate.Folder,
                candidate.Module,
                candidate.Version,
                candidate.Reason))
            .ToArray();
        var fields = new List<ResultField>
        {
            new("Ignored", items.Length.ToString(CultureInfo.InvariantCulture)),
            new("Moved", "0"),
        };
        foreach (var message in skipped)
            fields.Add(new ResultField("Skipped", message));
        if (candidates.Count == 0)
        {
            if (skipped.Count == 0)
            {
                return new RichProductResult(
                    true,
                    fields,
                    new PresentationView([
                        new FieldsSection([
                            PresentedField.Of("Status", "Nothing to clean."),
                            PresentedField.Of("Ignored", "No ignored module folders remain."),
                        ])
                        {
                            Title = "Module cleanup",
                        },
                    ]),
                    new ModuleCleanupView(items, false));
            }
            var diagnostic = "No ignored module folders could be moved: " + string.Join(" ", skipped);
            return new ProductCommandResult(
                false,
                [.. fields, new ResultField("Error", diagnostic)],
                new ModuleCleanupView(items, false))
            {
                Error = new ProductError("module.cleanup-failed", diagnostic),
            };
        }

        if (!input.Yes)
        {
            const string next = "rl module cleanup --yes";
            fields.Add(new ResultField("Next", next));
            var rows = candidates
                .Select(candidate => (IReadOnlyList<PresentedValue>)[
                    new PresentedValue(candidate.Folder, Emphasis.Accent),
                    new PresentedValue(candidate.Module),
                    new PresentedValue(candidate.Version ?? "-"),
                    new PresentedValue(candidate.Reason),
                ])
                .ToArray();
            var sections = new List<PresentationSection>
            {
                new FieldsSection([
                    PresentedField.Of("Status", "Preview only; nothing was moved."),
                    PresentedField.Of("Next", next, Emphasis.Accent),
                ])
                {
                    Title = "Module cleanup",
                },
                new TableSection(["Folder", "Module", "Version", "Reason"], rows)
                {
                    Title = $"Ignored modules ({candidates.Count})",
                },
            };
            if (skipped.Count > 0)
            {
                sections.Add(new FieldsSection(skipped.Select(message =>
                    PresentedField.Of("Skipped", message, Emphasis.Warning)).ToArray())
                {
                    Title = "Skipped",
                });
            }
            return new RichProductResult(
                true,
                fields,
                new PresentationView(sections),
                new ModuleCleanupView(items, false, null, next));
        }

        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
            + "-"
            + Guid.NewGuid().ToString("N")[..8];
        var backup = Path.Combine(root, StaleDirectoryName, "cleanup-" + stamp);
        Directory.CreateDirectory(backup);
        var moved = new List<ModuleCleanupItem>();
        var failures = new List<string>();
        foreach (var candidate in candidates)
        {
            try
            {
                Directory.Move(candidate.Directory, Path.Combine(backup, candidate.Folder));
                moved.Add(new ModuleCleanupItem(
                    candidate.Folder,
                    candidate.Module,
                    candidate.Version,
                    candidate.Reason));
                if (IsSafeModuleId(candidate.Module))
                    TryDeletePath(ModuleReceiptStore.PathFor(root, candidate.Module));
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
                failures.Add($"'{candidate.Folder}': {exception.Message}");
            }
        }

        if (failures.Count > 0)
        {
            var diagnostic = $"Module cleanup moved {moved.Count} of {candidates.Count} folder(s) "
                + $"to '{backup}' but failed on {failures.Count}: {string.Join("; ", failures)}";
            return new ProductCommandResult(
                false,
                [
                    .. fields,
                    new ResultField("Moved", moved.Count.ToString(CultureInfo.InvariantCulture)),
                    new ResultField("Backup", backup),
                    new ResultField("Error", diagnostic),
                ],
                new ModuleCleanupView(moved.ToArray(), moved.Count > 0, backup))
            {
                Error = new ProductError("module.cleanup-failed", diagnostic),
            };
        }

        if (moved.Count == 0)
            TryDeleteEmptyDirectory(backup);
        TryDeleteEmptyDirectory(ModuleReceiptStore.DirectoryFor(root));
        var summary = new List<ResultField>
        {
            new("Ignored", moved.Count.ToString(CultureInfo.InvariantCulture)),
            new("Moved", moved.Count.ToString(CultureInfo.InvariantCulture)),
            new("Backup", backup),
        };
        foreach (var message in skipped)
            summary.Add(new ResultField("Skipped", message));
        var completionSections = new List<PresentationSection>
        {
            new FieldsSection([
                PresentedField.Of("Moved", moved.Count.ToString(CultureInfo.InvariantCulture), Emphasis.Positive),
                PresentedField.Of("Backup", backup),
                PresentedField.Of("Next", "rl module list --details", Emphasis.Accent),
            ])
            {
                Title = "Module cleanup",
            },
        };
        if (skipped.Count > 0)
        {
            completionSections.Add(new FieldsSection(skipped.Select(message =>
                PresentedField.Of("Skipped", message, Emphasis.Warning)).ToArray())
            {
                Title = "Skipped",
            });
        }
        return new RichProductResult(
            true,
            summary,
            new PresentationView(completionSections),
            new ModuleCleanupView(moved.ToArray(), true, backup));
    }

    private ProductCommandResult Remove(ModuleRemoveInput input)
    {
        if (!IsSafeModuleId(input.Id))
        {
            return ProductCommandResult.Failure(
                $"'{input.Id}' is not a safe module id; nothing was deleted.");
        }

        if (BundledModulePath(input.Id) is { } bundled)
        {
            return ProductCommandResult.Failure(
                $"Module '{input.Id}' is bundled with the launcher at '{bundled}' and cannot be "
                + "removed from the user module root. Launcher updates manage it.");
        }

        var root = RootPath();
        if (!OfficialAddonStore.TryReadActive(root, input.Id, out var officialActive, out var officialActiveError))
        {
            return ProductCommandResult.Failure(
                officialActiveError ?? $"Official add-on '{input.Id}' active record is invalid.");
        }
        if (officialActive is not null)
            return RemoveOfficialAddon(root, input.Id, officialActive, input);
        var target = Path.Combine(root, input.Id);
        if (!IsUnder(root, target))
        {
            return ProductCommandResult.Failure(
                $"Refusing to delete '{target}': it is not under the module root '{root}'.");
        }

        if (!PathExists(target))
            return ProductCommandResult.Failure($"Module '{input.Id}' is not installed at '{target}'.");

        var dependents = ModuleTrustAudit.Dependents(input.Id, deployment.LoadRoots)
            .ToHashSet(StringComparer.Ordinal);
        var installedIds = InstalledVersions().Keys.ToHashSet(StringComparer.Ordinal);
        foreach (var receipt in ModuleReceiptStore.ReadAll(root, out _))
        {
            if (installedIds.Contains(receipt.Id)
                && receipt.Dependencies.Any(dependency =>
                    string.Equals(dependency.Id, input.Id, StringComparison.Ordinal)))
            {
                dependents.Add(receipt.Id);
            }
        }
        if (dependents.Count > 0)
        {
            return ProductCommandResult.Failure(
                $"Refusing to remove module '{input.Id}': it is required by "
                + $"{string.Join(", ", dependents.Select(id => $"'{id}'"))}. Remove those modules "
                + "first or keep this one installed.");
        }

        if (!input.Yes)
        {
            return ProductCommandResult.Failure(
                $"Refusing to delete '{target}' without --yes. "
                + $"Re-run `rl module remove {input.Id} --yes` to confirm.");
        }

        var attributes = File.GetAttributes(target);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            return ProductCommandResult.Failure(
                $"Refusing to delete '{target}': it is a symbolic link or junction, not a module "
                + "directory this command installed.");
        }

        if ((attributes & FileAttributes.Directory) != 0)
            RemoveWithTombstone(root, target);
        else
            File.Delete(target);

        RemoveWithTombstone(root, Path.Combine(root, BackupDirectoryName, input.Id));
        TryDeleteEmptyDirectory(Path.Combine(root, BackupDirectoryName));
        TryDeletePath(ModuleReceiptStore.PathFor(root, input.Id));
        ModulePackageState.SetDisabled(root, input.Id, false);
        TryDeleteEmptyDirectory(ModuleReceiptStore.DirectoryFor(root));

        return new ProductCommandResult(
            true,
            [
                new ResultField("Module", input.Id),
                new ResultField("Removed", target),
                new ResultField("Next", RestartAdvice),
            ],
            new ModuleRemoveView(input.Id, target, RestartAdvice));
    }

    /// <summary>Deletes an installed module tree. Windows refuses to delete an assembly that this
    /// process has loaded, and the command surface always loads the startup modules before it runs;
    /// the tree that cannot be deleted is renamed out of discovery instead, and the next process
    /// deletes the tombstone. Unix deletes it directly.</summary>
    private static void RemoveWithTombstone(string root, string target)
    {
        var isDirectory = Directory.Exists(target);
        if (!isDirectory && !File.Exists(target))
            return;

        try
        {
            if (isDirectory)
                Directory.Delete(target, recursive: true);
            else
                File.Delete(target);
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            var name = Path.GetFileName(target);
            var quarantine = Path.Combine(
                root, RemovingDirectoryName,
                name + "-" + Guid.NewGuid().ToString("N") + (isDirectory ? string.Empty : ".file"));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(quarantine)!);
                if (isDirectory)
                    Directory.Move(target, quarantine);
                else
                    File.Move(target, quarantine);
            }
            catch (Exception move) when (move is IOException or UnauthorizedAccessException)
            {
                throw new IOException(
                    $"Module '{name}' could not be deleted ({exception.Message}) or moved "
                    + $"aside ({move.Message}). Close any process using it and retry.",
                    move);
            }
            TryDeletePath(quarantine);
        }
    }

    /// <summary>Removes tombstones left by a process that still had the module's assembly mapped.
    /// Called before module operations so the next run finishes the previous removal.</summary>
    private void SweepRemoving()
    {
        var removing = Path.Combine(RootPath(), RemovingDirectoryName);
        if (!Directory.Exists(removing))
            return;
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(removing))
                TryDeletePath(entry);
            TryDeleteEmptyDirectory(removing);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A concurrent process may still hold a tombstone; the next run sweeps it.
        }
    }

    /// <summary>Inspects every staged package without loading its assembly or running its
    /// registration. The candidate must agree with the manifest id and pass the same manifest,
    /// trust, revocation, ABI, entry-metadata, dependency and file-tree checks used by release
    /// inventory generation. A package that cannot be proven inertly never becomes installed.</summary>
    private string? ValidatePackage(
        string stagingRoot,
        string id,
        IReadOnlySet<string>? availableModuleIds = null,
        ModuleRevocationList? revocations = null)
    {
        if (!Directory.Exists(stagingRoot))
            return $"Module package '{id}' staging directory does not exist.";

        var single = File.Exists(Path.Combine(stagingRoot, ModuleManifest.FileName));
        string[] candidates = single
            ? [stagingRoot]
            : Directory.EnumerateDirectories(stagingRoot)
                .Where(directory => File.Exists(Path.Combine(directory, ModuleManifest.FileName)))
                .OrderBy(directory => directory, StringComparer.Ordinal)
                .ToArray();
        if (candidates.Length == 0)
            return $"Module package '{id}' contains no module manifest.";

        var errors = new List<string>();
        var foundId = false;
        foreach (var candidate in candidates)
        {
            if (!ModuleManifestReader.TryRead(candidate, out var manifest, out var manifestError))
            {
                errors.Add(manifestError);
                continue;
            }

            if (string.Equals(manifest.Id, id, StringComparison.Ordinal))
                foundId = true;
            var inspection = ModulePackageInspector.InspectDirectory(
                candidate,
                deployment.TrustPolicy,
                availableModuleIds,
                revocations: revocations);
            if (!inspection.Valid && inspection.Error is not null)
                errors.Add(inspection.Error);
        }

        if (!foundId)
        {
            errors.Add(
                $"Module package '{id}' did not contain a manifest declaring id '{id}'; the "
                + "manifest and the package must agree.");
        }

        return errors.Count == 0
            ? null
            : string.Join(Environment.NewLine, errors.Distinct(StringComparer.Ordinal));
    }

    /// <summary>Ids of modules already installed under every load root. A staged candidate with an
    /// <c>after</c> edge to one of these is validated against the installation it will join, not
    /// against the staging directory alone.</summary>
    private HashSet<string> InstalledModuleIds()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in deployment.LoadRoots)
        {
            if (!Directory.Exists(root))
                continue;

            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                if (!ModuleManifestReader.TryRead(directory, out var manifest, out _))
                    continue;
                ids.Add(manifest.Id);
            }
            foreach (var (record, _) in OfficialAddonStore.ActiveDirectories(root, out _))
                ids.Add(record.Id);
        }

        return ids;
    }

    /// <summary>The directory of a bundled module with this id, or null when it is not bundled.</summary>
    private string? BundledModulePath(string id)
    {
        foreach (var root in deployment.BundledRoots ?? [])
        {
            var candidate = Path.Combine(root, id);
            if (PathExists(candidate))
                return candidate;
        }

        return null;
    }

    private string RootPath()
    {
        if (string.IsNullOrWhiteSpace(deployment.Root))
            throw new InvalidOperationException("The module root is not configured.");

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(deployment.Root));
    }

    private static string? ResolveSource(string sourceText, string root, out string? error)
    {
        string source;
        try
        {
            source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceText));
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            error = $"Source '{sourceText}' is not a usable path: {exception.Message}";
            return null;
        }

        if (!Directory.Exists(source))
        {
            if (!File.Exists(source))
            {
                error = $"Source '{source}' does not exist.";
                return null;
            }

            if (!IsPackageArchive(source))
            {
                error = $"Source '{source}' is neither a module directory nor a supported package "
                    + "archive (.zip, .tar, .tar.gz, .tgz).";
                return null;
            }
        }

        if (string.Equals(source, root, StringComparison.Ordinal))
        {
            error = "The module root itself is not a package; name the directory that contains "
                + "module.json.";
            return null;
        }

        if (IsUnder(source, root))
        {
            error = $"Source '{source}' contains the module root '{root}'. Name the package "
                + "directory itself, not one of its ancestors.";
            return null;
        }

        var stagingArea = Path.Combine(root, StagingDirectoryName);
        if (IsUnder(stagingArea, source) || string.Equals(source, stagingArea, StringComparison.Ordinal))
        {
            error = "The module staging area is internal; install from the package directory instead.";
            return null;
        }

        error = null;
        return source;
    }

    /// <summary>A conservative id grammar: the id becomes a directory name, so separators and
    /// traversal spellings are never accepted.</summary>
    internal static bool IsSafeModuleId(string id) =>
        id.Length is > 0 and <= MaximumIdLength
        && char.IsAsciiLetterOrDigit(id[0])
        && id.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');

    private static bool IsPackageArchive(string path)
    {
        var name = path.ToLowerInvariant();
        return name.EndsWith(".zip", StringComparison.Ordinal)
            || name.EndsWith(".tar", StringComparison.Ordinal)
            || name.EndsWith(".tar.gz", StringComparison.Ordinal)
            || name.EndsWith(".tgz", StringComparison.Ordinal);
    }

    /// <summary>Returns a directory containing module.json. A package archive is extracted into
    /// <paramref name="temporaryRoot"/>; a directory source is used in place.</summary>
    private static string? PreparePackageSource(
        string source,
        string temporaryRoot,
        out string? error)
    {
        error = null;
        if (Directory.Exists(source))
            return source;

        try
        {
            Directory.CreateDirectory(temporaryRoot);
            ExtractPackageArchive(source, temporaryRoot);
            return FindPackageRoot(temporaryRoot);
        }
        catch (Exception exception) when (exception is IOException
            or InvalidDataException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            error = $"Package '{source}' could not be read: {exception.Message}";
            return null;
        }
    }

    private static string FindPackageRoot(string directory)
    {
        if (File.Exists(Path.Combine(directory, ModuleManifest.FileName)))
            return directory;

        var children = Directory.EnumerateDirectories(directory).ToArray();
        if (children.Length == 1
            && File.Exists(Path.Combine(children[0], ModuleManifest.FileName)))
            return children[0];

        throw new InvalidDataException(
            "the archive must contain module.json at its root or inside one top-level directory.");
    }

    private void AppendProviderConflicts(
        List<ResultField> fields,
        List<ModuleConflictView> conflicts)
    {
        AddConflicts("Account provider", services.Find<AccountProviderRegistry>()?.Conflicts);
        AddConflicts("Share adapter", services.Find<ShareGameRegistry>()?.Conflicts);
        AddConflicts("Content sort provider",
            services.Find<ContentSortProviderRegistry>()?.Conflicts);
        AddConflicts("Netplay adapter", services.Find<NetplayGameRegistry>()?.Conflicts);
        AddConflicts("Server browser", services.Find<ServerBrowserRegistry>()?.Conflicts);
        AddConflicts("Party provider", services.Find<PartyInviteRegistry>()?.Conflicts);
        if (services.Find<GameStatusRegistry>() is { } games)
        {
            foreach (var conflict in games.ListConflicts())
            {
                conflicts.Add(new ModuleConflictView(
                    "Game card",
                    conflict.Id,
                    Policy: null,
                    conflict.Winner,
                    conflict.Loser,
                    Reason: null));
                fields.Add(new ResultField(
                    "Game card conflict",
                    $"{conflict.Id}: {conflict.Winner} -> {conflict.Loser}"));
            }
        }

        void AddConflicts(string source, IReadOnlyList<ProviderConflict<string>>? sourceConflicts)
        {
            if (sourceConflicts is null)
                return;
            foreach (var conflict in sourceConflicts)
            {
                conflicts.Add(new ModuleConflictView(
                    source,
                    conflict.Key,
                    conflict.Policy,
                    conflict.ExistingOwner,
                    conflict.IncomingOwner,
                    conflict.Reason));
                fields.Add(new ResultField(
                    source + " conflict",
                    $"{conflict.Key}: {conflict.Policy}; "
                    + $"{conflict.ExistingOwner ?? "host"} -> {conflict.IncomingOwner ?? "host"}"));
            }
        }
    }

}

internal sealed record ModuleInstallView(
    string Id,
    string Version,
    string Path,
    bool Replaced,
    string? Backup)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Daemon { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Lock { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>The typed payload of a successful <c>module rollback</c>.</summary>
internal sealed record ModuleRollbackView(
    string Id,
    string Version,
    string Path,
    string RestoredFrom,
    string Previous)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Daemon { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Lock { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>The typed payload of a verified signed index.</summary>
internal sealed record ModuleIndexView(
    string Index,
    int Entries,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    bool Stale)
{
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>One package the signed index installed.</summary>
internal sealed record ModuleIndexPackageView(
    string Id,
    string Version,
    string Path,
    string? Backup);

/// <summary>The typed payload of a signed-index install.</summary>
internal sealed record ModuleIndexInstallView(
    string Requested,
    bool Stale,
    IReadOnlyList<ModuleIndexPackageView> Packages)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Daemon { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Lock { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>One offer from the signed registry as a discover surface renders it.</summary>
internal sealed record ModuleRegistryEntryView(
    string Id,
    string Version,
    string Kind,
    string DisplayName,
    string Summary,
    bool Optional,
    bool Default,
    string? Group,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Platforms,
    bool Supported,
    IReadOnlyList<string> Dependencies,
    string PackageUrl,
    string Sha256,
    string? License,
    string? Homepage,
    string? Source,
    bool Installed,
    string? InstalledVersion,
    bool UpdateAvailable);

/// <summary>One child registry behind the signed root index.</summary>
internal sealed record ModuleRegistrySourceView(
    string Name,
    string Source,
    bool Stale,
    string? Warning);

/// <summary>The typed payload of <c>module registry list/verify</c>.</summary>
internal sealed record ModuleRegistryView(
    string Source,
    string Name,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    bool Stale,
    string? Warning,
    IReadOnlyList<ModuleRegistryEntryView> Modules,
    IReadOnlyList<ModuleRegistrySourceView> Sources);

/// <summary>One package a registry install wrote to the user module root.</summary>
internal sealed record ModuleRegistryInstalledView(
    string Id,
    string Version,
    string Path,
    bool Replaced,
    string? Backup);

/// <summary>The typed payload of a registry install. <c>Packages</c> may be empty when every
/// selected module was already installed or bundled.</summary>
internal sealed record ModuleRegistryInstallView(
    string Requested,
    string Source,
    bool Stale,
    IReadOnlyList<ModuleRegistryInstalledView> Packages)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Daemon { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Lock { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Modules already installed at the selected version and therefore not rewritten.</summary>
    public IReadOnlyList<string> Skipped { get; init; } = [];

    /// <summary>The revocation feed state consulted for this install, when one was consulted.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Revocation { get; init; }

    /// <summary>Data-only asset packages when this install resolved assets instead of modules.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<AssetPackageView>? Assets { get; init; }
}

/// <summary>One module a registry update considered. <c>From</c> is the installed version,
/// <c>To</c> the offer or written version, and <c>Status</c> is <c>updated</c>,
/// <c>up-to-date</c>, <c>skipped</c> or <c>failed</c>.</summary>
internal sealed record ModuleRegistryUpdateRow(
    string Id,
    string From,
    string? To,
    string Status,
    string? Backup,
    string? Path,
    string? Reason);

/// <summary>The typed payload of <c>module registry update</c>. <c>Requested</c> is the explicit
/// id, or null when <c>All</c> selected the installed registry modules.</summary>
internal sealed record ModuleRegistryUpdateView(
    string? Requested,
    bool All,
    string Source,
    IReadOnlyList<ModuleRegistryUpdateRow> Modules)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Daemon { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Lock { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Child packages the resolution skipped as already current.</summary>
    public IReadOnlyList<string> Skipped { get; init; } = [];

    /// <summary>The revocation feed state consulted for this update, when one was consulted.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Revocation { get; init; }
}

/// <summary>Typed machine payload of <c>module lock</c>.</summary>
internal sealed record ModuleLockView(string Lock, int Modules, int Restorable);

/// <summary>One ignored folder the cleanup command can move out of the module root.</summary>
internal sealed record ModuleCleanupItem(
    string Folder,
    string Module,
    string? Version,
    string Reason);

/// <summary>Typed machine payload of <c>module cleanup</c>.</summary>
internal sealed record ModuleCleanupView(
    IReadOnlyList<ModuleCleanupItem> Ignored,
    bool Moved,
    string? Backup = null,
    string? Next = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Daemon { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Lock { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>Typed machine payload of <c>module remove</c>.</summary>
internal sealed record ModuleRemoveView(string Module, string Removed, string? Next = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Daemon { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Lock { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>Typed machine payload of <c>module verify</c>.</summary>
internal sealed record ModuleVerifyView(
    string Module,
    string Version,
    string Package,
    string Abi,
    string Verification,
    string Trust,
    string Sha256,
    IReadOnlyList<string> Dependencies,
    string Validation,
    string? Next,
    string Revocation,
    IReadOnlyList<string> Warnings);

/// <summary>Typed machine payload of <c>module trust accept</c>.</summary>
internal sealed record ModuleTrustAcceptView(
    string Signer,
    int Records,
    string TrustStore,
    IReadOnlyList<string> Warnings)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Daemon { get; init; }
}

/// <summary>Typed machine payload of <c>module cache prune</c>.</summary>
internal sealed record ModuleCachePruneView(
    string Cache,
    string Mode,
    long Files,
    long Kept,
    long Bytes,
    IReadOnlyList<string> Errors);

/// <summary>One package the registry publication gate accepted or rejected.</summary>
internal sealed record ModuleRegistryCheckEntryView(
    string Id,
    string Version,
    string Kind,
    string Package,
    string Sha256,
    string Abi,
    string Signature,
    bool Valid,
    string? Error);

/// <summary>The typed payload of <c>module registry check</c>. The command verifies the source
/// entry, the exact archive bytes, the manifest and the assembly ABI without loading module code.</summary>
internal sealed record ModuleRegistryCheckView(
    string Directory,
    int Entries,
    int Packages,
    int Verified,
    bool Valid,
    IReadOnlyList<ModuleRegistryCheckEntryView> Modules,
    string? Error)
{
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>The typed payload of a successful <c>module new</c>.</summary>
internal sealed record ModuleNewView(
    string Root,
    string Project,
    string TestProject,
    string ModuleId,
    string EntryType,
    string Group,
    IReadOnlyList<string> Files)
{
    public string? Template { get; init; }
    public string? Contract { get; init; }
    public string? References { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SdkFeed { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}
