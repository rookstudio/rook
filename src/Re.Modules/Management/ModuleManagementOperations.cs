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
/// <summary>Implements module installation operations over one deployment root.</summary>
internal sealed partial class ModuleManagementOperations(
    ModuleDeployment deployment,
    ModuleServices services) : IModuleManagement
{
    private const string StagingDirectoryName = ".staging";
    private const string BackupDirectoryName = ".backups";
    private const int MaximumBackups = 3;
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
            var result = operation switch
            {
                "module.list" => List(),
                "module.audit" => await AuditAsync(ct).ConfigureAwait(false),
                "module.new" when input is ModuleNewInput create => New(create),
                "module.install" when input is ModuleInstallInput install => Install(install),
                "module.update" when input is ModuleUpdateInput update => Update(update),
                "module.rollback" when input is ModuleRollbackInput rollback => Rollback(rollback),
                "module.verify" when input is ModuleVerifyInput verify =>
                    await VerifyAsync(verify, ct).ConfigureAwait(false),
                "module.index.verify" when input is ModuleIndexVerifyInput verifyIndex =>
                    VerifyIndex(verifyIndex),
                "module.index.install" when input is ModuleIndexInstallInput installIndex =>
                    InstallIndex(installIndex),
                "module.registry.list" when input is ModuleRegistryListInput list =>
                    await RegistryListAsync(list, ct).ConfigureAwait(false),
                "module.registry.verify" when input is ModuleRegistryVerifyInput verifyRegistry =>
                    await RegistryVerifyAsync(verifyRegistry, ct).ConfigureAwait(false),
                "module.registry.install" when input is ModuleRegistryInstallInput installRegistry =>
                    await RegistryInstallAsync(installRegistry, ct).ConfigureAwait(false),
                "module.registry.update" when input is ModuleRegistryUpdateInput updateRegistry =>
                    await RegistryUpdateAsync(updateRegistry, ct).ConfigureAwait(false),
                "module.remove" when input is ModuleRemoveInput remove => Remove(remove),
                _ => ProductCommandResult.Failure(
                    $"Module operation '{operation}' is not available in this build."),
            };
            return await NotifyDaemonOfChangeAsync(operation, result, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    /// <summary>Asks a running daemon to end its module generation after this session. The
    /// installer is itself a daemon-hosted child: the daemon acknowledges immediately, lets this
    /// command finish, then reloads. A direct CLI run sees the daemon only when one is running.</summary>
    private async Task<ProductCommandResult> NotifyDaemonOfChangeAsync(
        string operation,
        ProductCommandResult result,
        CancellationToken ct)
    {
        if (!result.Succeeded || operation is not (
                "module.install" or "module.update" or "module.rollback" or "module.remove"
                or "module.index.install" or "module.registry.install"
                or "module.registry.update"))
            return result;

        if (services.Find<DaemonGateway>() is not { } daemon)
            return result;

        try
        {
            if (!await daemon.RequestReloadAsync(ct).ConfigureAwait(false))
                return result;
            return result with
            {
                Fields = [.. result.Fields, new ResultField("Daemon", "reloading after this command")],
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
            };
        }
    }

    private ProductCommandResult List()
    {
        var root = RootPath();
        var audits = InspectRoots();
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
            }))
            .ToList();
        var diagnostics = audits
            .SelectMany(audit => audit.Audit.Errors)
            .Concat(CrossRootDuplicateErrors(entries.Select(entry => (entry.Id, entry.Root))))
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
            .Select(field => PresentedField.Of(field.Label, field.Value)).ToArray()) { Title = "Module settings" };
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

        var sections = new List<PresentationSection>();
        if (entries.Count == 0)
            sections.Add(new FieldsSection([
                PresentedField.Of("Library", "No modules installed."),
                PresentedField.Of("Next", "rl module install <package>", Emphasis.Accent),
            ]) { Title = "Installed modules (0)" });
        else
            sections.Add(new TableSection(
                ["Module", "Version", "Kind", "Execution", "Origin", "Signature"],
                entries.Select(entry => (IReadOnlyList<PresentedValue>)[
                    new(entry.Id, Emphasis.Accent), new(entry.Version), new(entry.Kind),
                    new(entry.Execution), new(entry.Origin),
                    new(entry.Verification, entry.Signed ? Emphasis.Positive : Emphasis.Warning),
                ]).ToArray()) { Title = $"Installed modules ({entries.Count})" });
        if (diagnostics.Count > 0)
            sections.Add(new FieldsSection(diagnostics.Select(message =>
                PresentedField.Of("Warning", message, Emphasis.Warning)).ToArray()) { Title = "Warnings" });
        sections.Add(settingsSection);
        if (entries.Count > 0)
        {
            var manifests = entries.Select(entry =>
            {
                var detail = new List<string>
                {
                    entry.Entry,
                    entry.Assembly,
                    "Distribution: " + entry.Distribution,
                    "Execution: " + entry.Execution,
                };
                if (entry.Capabilities.Count > 0)
                    detail.Add("Capabilities: " + string.Join(", ", entry.Capabilities));
                if (entry.Permissions.Count > 0)
                    detail.Add("Permissions: " + string.Join(", ", entry.Permissions));
                if (entry.Settings.Count > 0)
                    detail.Add("Settings: " + string.Join(", ", entry.Settings));
                return PresentedField.Of(entry.Id, string.Join('\n', detail));
            }).ToArray();
            sections.Add(new FieldsSection(manifests) { Title = "Manifest details" });
        }
        return new RichProductResult(true, fields, new PresentationView(sections),
            new ModuleListView(entries, primary.TrustMode, root, diagnostics, TrustWarning)
            {
                BundledRoots = deployment.BundledRoots?.ToArray() ?? [],
            });
    }

    /// <summary>Resolves the signed revocation feed for one command. Commands are the only place a
    /// module surface touches the network; startup and module load never call this.</summary>
    private async Task<ModuleRevocationFeedResult> RevocationFeedAsync(
        ModuleTrustPolicy policy,
        CancellationToken ct)
    {
        var cacheRoot = services.Find<ProductPaths>()?.Cache
            ?? Path.Combine(Path.GetTempPath(), "rook-cache");
        using var keys = ModuleTrustVerifier.LoadPolicyKeys(policy, out var keyError);
        return await ModuleRevocationFeed.LoadWithKeysAsync(
                policy,
                keys.Keys,
                keyError,
                cacheRoot,
                DateTimeOffset.UtcNow,
                ct)
            .ConfigureAwait(false);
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
            }))
            .ToArray();
        var errors = audits
            .SelectMany(audit => audit.Audit.Errors)
            .Concat(feed.Error is null ? Array.Empty<string>() : [feed.Error])
            .Concat(CrossRootDuplicateErrors(modules.Select(module => (module.Id, module.Origin))))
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
        foreach (var error in errors)
            fields.Add(new ResultField("Finding", error));

        return new ProductCommandResult(
            errors.Length == 0,
            fields,
            new ModuleAuditView(
                primary.TrustMode, errors.Length == 0, modules, errors,
                revocationState, primary.TrustStore, primary.TrustStorePath,
                primary.TrustRecords, TrustWarning)
            {
                BundledRoots = deployment.BundledRoots?.ToArray() ?? [],
            });
    }

    private readonly record struct AuditRoot(
        string Root,
        string Origin,
        ModuleTrustAuditResult Audit);

    private IReadOnlyList<AuditRoot> InspectRoots(ModuleRevocationList? revocations = null)
    {
        var userRoot = RootPath();
        return deployment.LoadRoots
            .Select(root => new AuditRoot(
                root,
                string.Equals(root, userRoot, StringComparison.Ordinal) ? "user" : "bundled",
                ModuleTrustAudit.Inspect(root, deployment.TrustPolicy, revocations)))
            .ToArray();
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
        var result = ModuleTemplate.Create(new ModuleTemplateRequest(
            input.Name,
            input.Id,
            input.Group,
            input.Output,
            input.ContractsProject,
            input.ContractsVersion,
            input.TestingProject,
            input.TestingVersion));
        return new ProductCommandResult(
            true,
            [
                new ResultField("Module", result.ModuleId),
                new ResultField("Project", result.Project),
                new ResultField("Entry", result.EntryType),
                new ResultField("Group", result.Group),
                new ResultField("Files", result.Files.Count.ToString(CultureInfo.InvariantCulture)),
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
                result.Files));
    }

    private static string VerificationText(ModuleVerification verification) => verification switch
    {
        ModuleVerification.Signed => "signed",
        ModuleVerification.SignedEntryOnly => "signed-entry-only",
        ModuleVerification.DigestOnly => "digest-only",
        ModuleVerification.Revoked => "revoked",
        _ => "unsigned",
    };

    private ProductCommandResult Install(ModuleInstallInput input) =>
        InstallPackage(input.Source, replace: input.Replace, requireInstalled: false);

    private ProductCommandResult Update(ModuleUpdateInput input) =>
        InstallPackage(input.Source, replace: true, requireInstalled: true);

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

            var trustEntry = ModuleTrustAudit.Inspect(stagingRoot, deployment.TrustPolicy, revocations)
                .Modules
                .FirstOrDefault(entry => string.Equals(entry.Id, manifest.Id, StringComparison.Ordinal));
            var signer = ModuleTrustStore.ComputeSigner(deployment.TrustPolicy);

            var backup = hadPrevious
                ? MoveToBackup(root, manifest.Id, target)
                : null;
            try
            {
                Directory.Move(staged, target);
            }
            catch
            {
                if (backup is not null)
                    Restore(backup, target);
                throw;
            }

            if (backup is not null)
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
                    .. backup is null
                        ? Array.Empty<ResultField>()
                        : [new ResultField("Backup", backup)],
                    .. trustWarning is null
                        ? Array.Empty<ResultField>()
                        : [new ResultField("TrustStore", trustWarning)],
                    new ResultField("Next", "rl status"),
                    new ResultField("Advice", RestartAdvice),
                    new ResultField("Warning", TrustWarning),
                ],
                new ModuleInstallView(
                    manifest.Id, manifest.Version, target, hadPrevious, backup));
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

    private ProductCommandResult Rollback(ModuleRollbackInput input)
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
        var target = Path.Combine(root, input.Id);
        if (!PathExists(target))
        {
            return ProductCommandResult.Failure(
                $"Module '{input.Id}' is not installed at '{target}'; there is nothing to roll back.");
        }

        var backupRoot = Path.Combine(root, BackupDirectoryName, input.Id);
        var backup = Directory.Exists(backupRoot)
            ? Directory.EnumerateDirectories(backupRoot)
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
                .LastOrDefault()
            : null;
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
                InstalledModuleIds().Append(input.Id).ToHashSet(StringComparer.Ordinal));
            if (validationError is not null)
                return ProductCommandResult.Failure(validationError);

            var trustEntry = ModuleTrustAudit.Inspect(temporaryRoot, deployment.TrustPolicy)
                .Modules
                .FirstOrDefault(entry => string.Equals(entry.Id, input.Id, StringComparison.Ordinal));
            var signer = ModuleTrustStore.ComputeSigner(deployment.TrustPolicy);

            var aside = MoveToBackup(root, input.Id, target);
            try
            {
                MoveAside(backup, target);
            }
            catch
            {
                Restore(aside, target);
                throw;
            }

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
                new ModuleRollbackView(input.Id, manifest.Version, target, backup, aside));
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
        var feed = await RevocationFeedAsync(deployment.TrustPolicy, ct).ConfigureAwait(false);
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

            // Trust-only: read the manifest, check compatibility, digest, signature, policy and
            // declared dependencies. No assembly is loaded and Register never runs.
            var verification = ModuleTrustAudit.VerifyPackage(
                packageDirectory,
                deployment.TrustPolicy,
                InstalledModuleIds().Append(manifest.Id).ToHashSet(StringComparer.Ordinal),
                now: null,
                revocations: feed.List);
            if (!verification.Valid)
            {
                return ProductCommandResult.Failure(
                    verification.Error ?? $"Module package '{manifest.Id}' failed verification.");
            }

            return new ProductCommandResult(
                true,
                [
                    new ResultField("Module", verification.Id),
                    new ResultField("Version", verification.Version),
                    new ResultField("Package", source),
                    new ResultField("Verification", VerificationText(verification.Verification)),
                    new ResultField("Trust", verification.TrustMode),
                    new ResultField("Sha256", verification.Sha256),
                    new ResultField("Dependencies", verification.Dependencies.Count == 0
                        ? "none"
                        : string.Join(", ", verification.Dependencies)),
                    new ResultField("Validation", "passed"),
                    new ResultField(
                        "Revocation",
                        feed.List is null
                            ? feed.State
                            : feed.List.Stale ? "stale" : "fresh"),
                    .. feed.Warning is null
                        ? Array.Empty<ResultField>()
                        : [new ResultField("Warning", feed.Warning)],
                    new ResultField("Warning", TrustWarning),
                ]);
        }
        finally
        {
            TryDeleteDirectory(extractionRoot);
        }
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
                index.Stale));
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
        var entries = (registry.Document.Modules ?? [])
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
        return new ProductCommandResult(true, fields, view);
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
    /// each digest, then run the package through the same staging, trust and rollback gate as a
    /// local install. <c>registry update</c> reuses this so both commands install identically.</summary>
    private async Task<ProductCommandResult> ApplyRegistryInstallAsync(
        ModuleRegistryLoader loader,
        ModuleRegistryLoad load,
        ModuleRevocationFeedResult feed,
        ModuleRegistryInstallInput input,
        CancellationToken ct)
    {
        var optional = ParseOptionalIds(input.With);
        var provided = InstalledVersions();
        provided.Remove(input.Id);
        var resolution = load.Registry!.Resolve(
            input.Id,
            input.Range,
            optional,
            provided,
            out var error);
        if (resolution is null)
            return ProductCommandResult.Failure(error!);

        var installed = InstalledVersions();
        var packages = new List<ModuleRegistryInstalledView>();
        var skipped = new List<string>();
        foreach (var selection in resolution.Packages)
        {
            if (BundledModulePath(selection.Id) is { } bundled)
            {
                skipped.Add($"{selection.Id}: bundled at {bundled}");
                continue;
            }

            if (installed.TryGetValue(selection.Id, out var installedVersion)
                && string.Equals(installedVersion, selection.Version, StringComparison.Ordinal)
                && !input.Replace)
            {
                skipped.Add($"{selection.Id}: already installed at {installedVersion}");
                continue;
            }

            var download = await loader.DownloadAsync(load.Registry, selection.Entry, ct)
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
                    || !string.Equals(manifest.Version, selection.Version, StringComparison.Ordinal))
                {
                    return ProductCommandResult.Failure(
                        $"Registry entry '{selection.Id}' {selection.Version} contains manifest "
                        + $"'{manifest.Id}' {manifest.Version}; refusing the package.");
                }

                var installedResult = InstallPackage(
                    packageDirectory,
                    replace: input.Replace
                        || (installed.TryGetValue(selection.Id, out var current)
                            && !string.Equals(current, selection.Version, StringComparison.Ordinal)),
                    requireInstalled: false,
                    revocations: feed.List);
                if (!installedResult.Succeeded)
                    return installedResult;

                var view = installedResult.Payload as ModuleInstallView;
                packages.Add(new ModuleRegistryInstalledView(
                    selection.Id,
                    selection.Version,
                    view?.Path ?? Path.Combine(RootPath(), selection.Id),
                    view?.Replaced ?? false,
                    view?.Backup));
            }
            finally
            {
                TryDeleteDirectory(extractionRoot);
            }
        }

        if (packages.Count == 0)
        {
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Registry", load.Registry.Document.Name),
                    new ResultField("Requested", input.Id),
                    new ResultField("Installed", "none"),
                    .. skipped.Select(note => new ResultField("Skipped", note)),
                    new ResultField(
                        "Revocation",
                        feed.List is null
                            ? feed.State
                            : feed.List.Stale ? "stale" : "fresh"),
                    .. feed.Warning is null
                        ? Array.Empty<ResultField>()
                        : [new ResultField("Warning", feed.Warning)],
                    .. load.Warning is null
                        ? Array.Empty<ResultField>()
                        : [new ResultField("Warning", load.Warning)],
                    new ResultField("Next", RestartAdvice),
                ],
                new ModuleRegistryInstallView(input.Id, load.Source, resolution.Stale, []));
        }

        return new ProductCommandResult(
            true,
            [
                new ResultField("Registry", load.Registry.Document.Name),
                new ResultField("Requested", input.Id),
                new ResultField("Installed", packages.Count.ToString(CultureInfo.InvariantCulture)),
                .. packages.Select(package => new ResultField(
                    package.Id,
                    package.Version
                    + (package.Replaced ? "  (replaced)" : string.Empty))),
                .. skipped.Select(note => new ResultField("Skipped", note)),
                new ResultField("Freshness", resolution.Stale ? "stale-within-grace" : "fresh"),
                new ResultField(
                    "Revocation",
                    feed.List is null
                        ? feed.State
                        : feed.List.Stale ? "stale" : "fresh"),
                .. feed.Warning is null
                    ? Array.Empty<ResultField>()
                    : [new ResultField("Warning", feed.Warning)],
                .. load.Warning is null
                    ? Array.Empty<ResultField>()
                    : [new ResultField("Warning", load.Warning)],
                new ResultField("Next", RestartAdvice),
            ],
            new ModuleRegistryInstallView(input.Id, load.Source, resolution.Stale, packages));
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

    private ProductCommandResult InstallIndex(ModuleIndexInstallInput input)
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
            if (BundledModulePath(package.Id) is { } bundled)
            {
                return ProductCommandResult.Failure(
                    $"Module '{package.Id}' is bundled with the launcher at '{bundled}'. "
                    + "Install a launcher update for it; the signed index cannot shadow it.");
            }
        }

        var root = RootPath();
        var known = InstalledModuleIds();
        foreach (var package in resolution.Packages)
            known.Add(package.Id);
        Directory.CreateDirectory(root);
        var stagingRoot = Path.Combine(
            root,
            StagingDirectoryName,
            Guid.NewGuid().ToString("N"));
        var moved = new List<(string Id, string Target, string? Backup)>();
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
                known);
            if (validationError is not null)
                return ProductCommandResult.Failure(validationError);

            var audit = ModuleTrustAudit.Inspect(stagingRoot, deployment.TrustPolicy);
            var signer = ModuleTrustStore.ComputeSigner(deployment.TrustPolicy);
            var entries = resolution.Packages.ToDictionary(package => package.Id, StringComparer.Ordinal);

            foreach (var package in resolution.Packages)
            {
                var staged = Path.Combine(stagingRoot, package.Id);
                var target = Path.Combine(root, package.Id);
                var backup = PathExists(target) ? MoveToBackup(root, package.Id, target) : null;
                try
                {
                    Directory.Move(staged, target);
                    moved.Add((package.Id, target, backup));
                }
                catch
                {
                    if (backup is not null)
                        Restore(backup, target);
                    throw;
                }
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

            var installed = moved.Select(item => new ModuleIndexPackageView(
                item.Id,
                entries[item.Id].Version,
                item.Target,
                item.Backup)).ToArray();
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
                    installed));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            foreach (var item in moved.AsEnumerable().Reverse())
            {
                TryDeletePath(item.Target);
                if (item.Backup is not null)
                    Restore(item.Backup, item.Target);
            }

            return ProductCommandResult.Failure(exception.Message);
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
        var target = Path.Combine(root, input.Id);
        if (!IsUnder(root, target))
        {
            return ProductCommandResult.Failure(
                $"Refusing to delete '{target}': it is not under the module root '{root}'.");
        }

        if (!PathExists(target))
            return ProductCommandResult.Failure($"Module '{input.Id}' is not installed at '{target}'.");

        var dependents = ModuleTrustAudit.Dependents(input.Id, deployment.LoadRoots);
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
            Directory.Delete(target, recursive: true);
        else
            File.Delete(target);

        TryDeletePath(Path.Combine(root, BackupDirectoryName, input.Id));
        TryDeleteEmptyDirectory(Path.Combine(root, BackupDirectoryName));

        return new ProductCommandResult(
            true,
            [
                new ResultField("Module", input.Id),
                new ResultField("Removed", target),
                new ResultField("Next", RestartAdvice),
            ]);
    }

    /// <summary>Runs the production loader over a staging root. A package that produced any
    /// diagnostic, or did not load under the manifest id, never becomes an installed module.</summary>
    private string? ValidatePackage(
        string stagingRoot,
        string id,
        IReadOnlySet<string>? availableModuleIds = null,
        ModuleRevocationList? revocations = null)
    {
        // Validation executes package code. Give it a fork so a package that calls Provide cannot
        // leave a service object in the live bag, and unload the staging context before returning.
        using var loaded = LauncherModuleLoader.Load(
            stagingRoot,
            services.Fork(),
            deployment.TrustPolicy,
            availableModuleIds: availableModuleIds,
            revocations: revocations);
        if (loaded.Errors.Count > 0)
            return string.Join(Environment.NewLine, loaded.Errors);

        return loaded.Modules.Any(
            candidate => string.Equals(candidate.Module.Id, id, StringComparison.Ordinal))
            ? null
            : $"Module package '{id}' did not load as a module; the manifest and the assembly "
              + "must agree.";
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
    private static bool IsSafeModuleId(string id) =>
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

}

internal sealed record ModuleInstallView(
    string Id,
    string Version,
    string Path,
    bool Replaced,
    string? Backup);

/// <summary>The typed payload of a successful <c>module rollback</c>.</summary>
internal sealed record ModuleRollbackView(
    string Id,
    string Version,
    string Path,
    string RestoredFrom,
    string Previous);

/// <summary>The typed payload of a verified signed index.</summary>
internal sealed record ModuleIndexView(
    string Index,
    int Entries,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    bool Stale);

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
    IReadOnlyList<ModuleIndexPackageView> Packages);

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
    IReadOnlyList<ModuleRegistryInstalledView> Packages);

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
    IReadOnlyList<ModuleRegistryUpdateRow> Modules);

/// <summary>The typed payload of a successful <c>module new</c>.</summary>
internal sealed record ModuleNewView(
    string Root,
    string Project,
    string TestProject,
    string ModuleId,
    string EntryType,
    string Group,
    IReadOnlyList<string> Files);
