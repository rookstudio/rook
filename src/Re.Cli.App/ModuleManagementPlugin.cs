using System.Globalization;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Modules;
using Re.Module.Sdk;
using Re.Vocab.Core;
using Re.Product;

namespace Re.Cli.App;

/// <summary>Surfaces the module installation directory: what is installed, and how to add, check or
/// remove a package without editing files by hand. Validation runs the same loader startup uses, so
/// a package that installs is a package the next start can load. Nothing here hot-loads code.</summary>
public sealed class ModuleManagementPlugin(ModuleDeployment deployment, ModuleServices services)
    : IPlugin
{
    /// <summary>The plugin identity this surface registers under.</summary>
    public static readonly PluginId Id = new("re.modules.management");

    /// <summary>Registers the module list, install, verify and remove commands.</summary>
    public void Configure(IPluginBuilder builder)
    {
        var operations = new ModuleManagementOperations(deployment, services);

        // The command constructors resolve this export from the plugin's own container, so every
        // command sees the same root and trust policy the composition root computed.
        builder.Export<IModuleManagement>(_ => operations);
        builder.AddCommand<ModuleListCommand, ModuleListInput, ProductCommandResult>();
        builder.AddCommand<ModuleAuditCommand, ModuleAuditInput, ProductCommandResult>();
        builder.AddCommand<ModuleNewCommand, ModuleNewInput, ProductCommandResult>();
        builder.AddCommand<ModuleInstallCommand, ModuleInstallInput, ProductCommandResult>();
        builder.AddCommand<ModuleUpdateCommand, ModuleUpdateInput, ProductCommandResult>();
        builder.AddCommand<ModuleRollbackCommand, ModuleRollbackInput, ProductCommandResult>();
        builder.AddCommand<ModuleVerifyCommand, ModuleVerifyInput, ProductCommandResult>();
        builder.AddCommand<ModuleRemoveCommand, ModuleRemoveInput, ProductCommandResult>();
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Lists every installed module manifest without loading module code.</summary>
[Command("re.modules/module.list", Summary = "List installed launcher modules",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Read each installed module.json under the module root and report its id, version, entry "
        + "type and assembly. No module code is loaded; use --json for the typed payload.",
    Examples = new[] { "rl module list", "rl --json module list" })]
internal sealed class ModuleListCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleListInput>(service, "module.list");

/// <summary>Input for <see cref="ModuleListCommand"/>: it takes none.</summary>
internal sealed record ModuleListInput();

/// <summary>Verifies every installed module against the deployment trust policy.</summary>
[Command("re.modules/module.audit", Summary = "Verify installed modules against the trust policy",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Verify every installed module's manifest digest and signature against the deployment "
        + "trust policy without loading module code or calling Register. Report the evidence "
        + "actually verified: unsigned, digest-only or signed, plus declared permissions. A "
        + "finding means the next startup will refuse that module; use 'rl doctor' for loadability "
        + "and startup diagnostics.",
    Examples = new[] { "rl module audit", "rl --json module audit" })]
internal sealed class ModuleAuditCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleAuditInput>(service, "module.audit");

/// <summary>Input for <see cref="ModuleAuditCommand"/>: it takes none.</summary>
internal sealed record ModuleAuditInput();

/// <summary>Creates a fresh external module from the public SDK shape.</summary>
[Command("re.modules/module.new", Summary = "Create a new external module from the template",
    Description =
        "Write a loadable module project, manifest, generated tests and README. The template "
        + "targets the current SDK contract and includes conformance plus a real ModuleTestHost "
        + "journey. It never overwrites an existing target.",
    Examples = new[]
    {
        "rl module new Acme.Game --output ~/src",
        "rl module new Acme.Game --output ~/src --sdk-project ./src/Re.Module.Sdk",
    })]
internal sealed class ModuleNewCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleNewInput>(service, "module.new");

/// <summary>Input for <see cref="ModuleNewCommand"/>.</summary>
/// <param name="Name">The project and namespace name, for example <c>Acme.Game</c>.</param>
/// <param name="Output">Parent directory for the generated project. Defaults to the current
/// directory.</param>
/// <param name="Id">Module id; defaults to a lowercase hyphenated name.</param>
/// <param name="Group">Command root; defaults from the last name segment.</param>
/// <param name="SdkProject">A local <c>Re.Module.Sdk</c> project reference instead of a package.</param>
/// <param name="SdkVersion">SDK package version when no project reference is supplied.</param>
/// <param name="TestingProject">A local <c>Re.Module.Testing</c> project reference.</param>
/// <param name="TestingVersion">Testing package version when no project reference is supplied.</param>
internal sealed record ModuleNewInput(
    [property: Argument("name", help: "Project and namespace name, for example Acme.Game.")]
    string Name,
    [property: Option("--output", help: "Parent directory for the generated project.",
        Effect = ParamEffect.Write)]
    string? Output = null,
    [property: Option("--id", help: "Module id; defaults to a lowercase hyphenated name.")]
    string? Id = null,
    [property: Option("--group", help: "Command root; defaults from the last name segment.")]
    string? Group = null,
    [property: Option("--sdk-project", help: "Local Re.Module.Sdk project reference.")]
    string? SdkProject = null,
    [property: Option("--sdk-version", help: "Re.Module.Sdk package version.")]
    string? SdkVersion = null,
    [property: Option("--testing-project", help: "Local Re.Module.Testing project reference.")]
    string? TestingProject = null,
    [property: Option("--testing-version", help: "Re.Module.Testing package version.")]
    string? TestingVersion = null);

/// <summary>Installs a module package from a directory and validates it with the startup loader.</summary>
[Command("re.modules/module.install", Summary = "Install a module package from a directory",
    Execution = CommandExecution.LongRunning,
    Description =
        "Copy a directory containing module.json into the module root. The package is staged and "
        + "validated by the same loader and trust policy startup uses; only a package that loads "
        + "becomes an installed module. Restart rl (and the GUI) to load it.",
    Examples = new[]
    {
        "rl module install ./Re.Sample.ExternalModule",
        "rl module install ./my-module --replace",
    })]
internal sealed class ModuleInstallCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleInstallInput>(service, "module.install");

/// <summary>Input for <see cref="ModuleInstallCommand"/>.</summary>
/// <param name="Source">The package directory containing module.json and its assembly.</param>
/// <param name="Replace">Whether an already installed module with the same id may be replaced.</param>
internal sealed record ModuleInstallInput(
    [property: Argument("source", help: "Directory containing module.json and its assembly.")]
    string Source,
    [property: Flag("--replace", help:
        "Replace an already installed module with the same id.", Effect = ParamEffect.Write)]
    bool Replace = false);

/// <summary>Updates an installed module from a package directory.</summary>
[Command("re.modules/module.update", Summary = "Update an installed module from a package",
    Execution = CommandExecution.LongRunning,
    Description =
        "Validate and install a package over the currently installed module with the same id. "
        + "The previous directory is retained as a rollback point. The update is atomic: a "
        + "package that fails the startup loader leaves the old module bootable. Restart rl (and "
        + "the GUI) to load the change.",
    Examples = new[]
    {
        "rl module update ./Re.Sample.ExternalModule",
        "rl module rollback external-sample",
    })]
internal sealed class ModuleUpdateCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleUpdateInput>(service, "module.update");

/// <summary>Input for <see cref="ModuleUpdateCommand"/>.</summary>
/// <param name="Source">The package directory containing module.json and its assembly.</param>
internal sealed record ModuleUpdateInput(
    [property: Argument("source", help: "Directory containing module.json and its assembly.")]
    string Source);

/// <summary>Restores the most recent retained module directory.</summary>
[Command("re.modules/module.rollback", Summary = "Roll back an installed module",
    Execution = CommandExecution.LongRunning,
    Description =
        "Validate and restore the most recent directory retained by update or install --replace. "
        + "The current directory becomes a new rollback point. Restart rl (and the GUI) to load "
        + "the restored module.",
    Examples = new[] { "rl module rollback external-sample" })]
internal sealed class ModuleRollbackCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleRollbackInput>(service, "module.rollback");

/// <summary>Input for <see cref="ModuleRollbackCommand"/>.</summary>
/// <param name="Id">The installed module id to restore.</param>
internal sealed record ModuleRollbackInput(
    [property: Argument("id", help: "The installed module id to roll back.")] string Id);

/// <summary>Validates a module package without installing it.</summary>
[Command("re.modules/module.verify", Summary = "Validate a module package without installing it",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Run a package through the startup loader and trust policy exactly as install would, then "
        + "leave the module root untouched.",
    Examples = new[] { "rl module verify ./Re.Sample.ExternalModule" })]
internal sealed class ModuleVerifyCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleVerifyInput>(service, "module.verify");

/// <summary>Input for <see cref="ModuleVerifyCommand"/>.</summary>
/// <param name="Source">The package directory containing module.json and its assembly.</param>
internal sealed record ModuleVerifyInput(
    [property: Argument("source", help: "Directory containing module.json and its assembly.")]
    string Source);

/// <summary>Removes an installed module after explicit confirmation.</summary>
[Command("re.modules/module.remove", Summary = "Remove an installed module",
    Execution = CommandExecution.LongRunning,
    Description =
        "Delete an installed module directory. The id must be a safe module id and the directory "
        + "must live directly under the module root; deletion requires --yes. Restart rl (and the "
        + "GUI) afterwards.",
    Examples = new[]
    {
        "rl module remove external-sample",
        "rl module remove external-sample --yes",
    })]
internal sealed class ModuleRemoveCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleRemoveInput>(service, "module.remove");

/// <summary>Input for <see cref="ModuleRemoveCommand"/>.</summary>
/// <param name="Id">The installed module id to delete.</param>
/// <param name="Yes">Explicit consent to delete the module directory.</param>
internal sealed record ModuleRemoveInput(
    [property: Argument("id", help: "The installed module id to remove.")] string Id,
    [property: Flag("--yes", help:
        "Confirm deleting the installed module directory.", Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>One installed module as a surface reports it.</summary>
internal sealed record ModuleListEntry(
    string Id,
    string Version,
    string Entry,
    string Assembly,
    string Directory,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> Settings,
    IReadOnlyList<string> Capabilities,
    bool Signed,
    string Verification);

/// <summary>The typed payload of <c>module list</c>. <c>verification</c> is the evidence the
/// non-executing manifest audit actually established; <c>diagnostics</c> carries manifests the
/// audit skipped or rejected.</summary>
internal sealed record ModuleListView(
    IReadOnlyList<ModuleListEntry> Modules,
    string TrustMode,
    string Root,
    IReadOnlyList<string> Diagnostics,
    string Warning);

/// <summary>One module as the trust audit loaded it.</summary>
internal sealed record ModuleAuditEntry(
    string Id,
    string Verification,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> Capabilities);

/// <summary>The typed payload of <c>module audit</c>.</summary>
internal sealed record ModuleAuditView(
    string TrustMode,
    bool Healthy,
    IReadOnlyList<ModuleAuditEntry> Modules,
    IReadOnlyList<string> Errors,
    string Warning);

/// <summary>Implements module installation operations over one deployment root.</summary>
internal sealed class ModuleManagementOperations(
    ModuleDeployment deployment,
    ModuleServices services) : IModuleManagement
{
    private const string StagingDirectoryName = ".staging";
    private const string BackupDirectoryName = ".backups";
    private const int MaximumBackups = 3;
    private const int MaximumIdLength = 64;

    private const string RestartAdvice =
        "Restart rl (and the GUI) to load the change; modules are never hot-loaded.";

    internal const string TrustWarning =
        "Modules run as trusted code in the launcher process. Signatures are admission control, "
        + "not a sandbox; a module can reach the launcher's filesystem and environment.";

    /// <inheritdoc />
    public Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(operation switch
            {
                "module.list" => List(),
                "module.audit" => Audit(),
                "module.new" when input is ModuleNewInput create => New(create),
                "module.install" when input is ModuleInstallInput install => Install(install),
                "module.update" when input is ModuleUpdateInput update => Update(update),
                "module.rollback" when input is ModuleRollbackInput rollback => Rollback(rollback),
                "module.verify" when input is ModuleVerifyInput verify => Verify(verify),
                "module.remove" when input is ModuleRemoveInput remove => Remove(remove),
                _ => ProductCommandResult.Failure(
                    $"Module operation '{operation}' is not available in this build."),
            });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Task.FromResult(ProductCommandResult.Failure(exception.Message));
        }
    }

    private ProductCommandResult List()
    {
        var root = RootPath();
        var audit = ModuleTrustAudit.Inspect(root, deployment.TrustPolicy);
        var entries = audit.Modules
            .Select(module => new ModuleListEntry(
                module.Id,
                module.Version,
                module.Entry,
                module.Assembly,
                module.Directory,
                module.Permissions,
                module.Settings,
                module.Capabilities,
                module.Verification == ModuleVerification.Signed,
                VerificationText(module.Verification)))
            .ToList();
        var diagnostics = audit.Errors.ToList();

        var fields = new List<ResultField>
        {
            new("Modules", entries.Count == 0
                ? "none"
                : entries.Count.ToString(CultureInfo.InvariantCulture)),
            new("Trust", audit.TrustMode),
            new("Root", root),
            new("Execution", TrustWarning),
        };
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
                + $"  [{entry.Verification}; {permissions}; {settings}; {capabilities}]"));
        }
        foreach (var diagnostic in diagnostics)
            fields.Add(new ResultField("Warning", diagnostic));

        return new ProductCommandResult(
            true,
            fields,
            new ModuleListView(entries, audit.TrustMode, root, diagnostics, TrustWarning));
    }

    private ProductCommandResult Audit()
    {
        var root = RootPath();
        var audit = ModuleTrustAudit.Inspect(root, deployment.TrustPolicy);
        var modules = audit.Modules
            .Select(module => new ModuleAuditEntry(
                module.Id,
                VerificationText(module.Verification),
                module.Permissions,
                module.Capabilities))
            .ToArray();
        var fields = new List<ResultField>
        {
            new("Trust", audit.TrustMode),
            new("Modules", modules.Length.ToString(CultureInfo.InvariantCulture)),
            new("Healthy", audit.Healthy ? "yes" : "no"),
            new("Execution", TrustWarning),
        };
        foreach (var module in modules)
        {
            var capabilities = module.Capabilities.Count == 0
                ? "no declared capabilities"
                : "capabilities: " + string.Join(", ", module.Capabilities);
            fields.Add(new ResultField(
                module.Id,
                $"{module.Verification}; "
                + (module.Permissions.Count == 0
                    ? "no declared permissions"
                    : string.Join(", ", module.Permissions))
                + $"; {capabilities}"));
        }
        foreach (var error in audit.Errors)
            fields.Add(new ResultField("Finding", error));

        return new ProductCommandResult(
            audit.Healthy,
            fields,
            new ModuleAuditView(
                audit.TrustMode, audit.Healthy, modules, audit.Errors, TrustWarning));
    }

    private ProductCommandResult New(ModuleNewInput input)
    {
        var result = ModuleTemplate.Create(new ModuleTemplateRequest(
            input.Name,
            input.Id,
            input.Group,
            input.Output,
            input.SdkProject,
            input.SdkVersion,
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
                new ResultField("Execution", TrustWarning),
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
        ModuleVerification.DigestOnly => "digest-only",
        _ => "unsigned",
    };

    private ProductCommandResult Install(ModuleInstallInput input) =>
        InstallPackage(input.Source, replace: input.Replace, requireInstalled: false);

    private ProductCommandResult Update(ModuleUpdateInput input) =>
        InstallPackage(input.Source, replace: true, requireInstalled: true);

    private ProductCommandResult InstallPackage(
        string sourceText,
        bool replace,
        bool requireInstalled)
    {
        var root = RootPath();
        var source = ResolveSource(sourceText, root, out var sourceError);
        if (source is null)
            return ProductCommandResult.Failure(sourceError!);

        if (!ModuleManifestReader.TryRead(source, out var manifest, out var manifestError))
            return ProductCommandResult.Failure(manifestError!);

        if (!IsSafeModuleId(manifest.Id))
        {
            return ProductCommandResult.Failure(
                $"Module manifest declares id '{manifest.Id}', which is not a safe module id "
                + $"(1-{MaximumIdLength} ASCII letters, digits, '-', '_' or '.', starting with a "
                + "letter or digit).");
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
            CopyPackage(source, staged);

            var validationError = ValidatePackage(stagingRoot, manifest.Id);
            if (validationError is not null)
                return ProductCommandResult.Failure(validationError);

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
                    new ResultField("Next", RestartAdvice),
                    new ResultField("Execution", TrustWarning),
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

    private ProductCommandResult Rollback(ModuleRollbackInput input)
    {
        if (!IsSafeModuleId(input.Id))
        {
            return ProductCommandResult.Failure(
                $"'{input.Id}' is not a safe module id; nothing was restored.");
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
            var validationError = ValidatePackage(temporaryRoot, input.Id);
            if (validationError is not null)
                return ProductCommandResult.Failure(validationError);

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
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Module", input.Id),
                    new ResultField("Version", manifest.Version),
                    new ResultField("Path", target),
                    new ResultField("RestoredFrom", backup),
                    new ResultField("Previous", aside),
                    new ResultField("Next", RestartAdvice),
                ],
                new ModuleRollbackView(input.Id, manifest.Version, target, backup, aside));
        }
        finally
        {
            TryDeleteDirectory(temporaryRoot);
        }
    }

    private ProductCommandResult Verify(ModuleVerifyInput input)
    {
        var root = RootPath();
        var source = ResolveSource(input.Source, root, out var sourceError);
        if (source is null)
            return ProductCommandResult.Failure(sourceError!);

        if (!ModuleManifestReader.TryRead(source, out var manifest, out var manifestError))
            return ProductCommandResult.Failure(manifestError!);

        if (!IsSafeModuleId(manifest.Id))
        {
            return ProductCommandResult.Failure(
                $"Module manifest declares id '{manifest.Id}', which is not a safe module id.");
        }

        // A temporary root outside the deployment: the loader scans child directories, so a link
        // (or, where links are unavailable, a copy) presents the package as one without touching
        // the module root.
        var temporaryRoot = Path.Combine(
            Path.GetTempPath(),
            "rl-module-verify-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temporaryRoot);
            var staged = Path.Combine(temporaryRoot, manifest.Id);
            if (!TryLinkPackage(source, staged))
                CopyPackage(source, staged);

            var validationError = ValidatePackage(temporaryRoot, manifest.Id);
            if (validationError is not null)
                return ProductCommandResult.Failure(validationError);

            return new ProductCommandResult(
                true,
                [
                    new ResultField("Module", manifest.Id),
                    new ResultField("Version", manifest.Version),
                    new ResultField("Package", source),
                    new ResultField("Validation", "passed"),
                    new ResultField("Execution", TrustWarning),
                ]);
        }
        finally
        {
            TryDeleteDirectory(temporaryRoot);
        }
    }

    private ProductCommandResult Remove(ModuleRemoveInput input)
    {
        if (!IsSafeModuleId(input.Id))
        {
            return ProductCommandResult.Failure(
                $"'{input.Id}' is not a safe module id; nothing was deleted.");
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
    private string? ValidatePackage(string stagingRoot, string id)
    {
        var loaded = LauncherModuleLoader.Load(stagingRoot, services, deployment.TrustPolicy);
        if (loaded.Errors.Count > 0)
            return string.Join(Environment.NewLine, loaded.Errors);

        return loaded.Modules.Any(
            candidate => string.Equals(candidate.Module.Id, id, StringComparison.Ordinal))
            ? null
            : $"Module package '{id}' did not load as a module; the manifest and the assembly "
              + "must agree.";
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
            error = $"Source directory '{source}' does not exist.";
            return null;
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

    private static void CopyPackage(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException(
                    $"Package entry '{entry}' is a symbolic link or junction; module packages must "
                    + "carry their own files.");
            }

            var target = Path.Combine(destination, Path.GetFileName(entry));
            if ((attributes & FileAttributes.Directory) != 0)
                CopyPackage(entry, target);
            else
                File.Copy(entry, target, overwrite: true);
        }
    }

    private static bool TryLinkPackage(string source, string link)
    {
        try
        {
            Directory.CreateSymbolicLink(link, source);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException
            or NotSupportedException)
        {
            return false;
        }
    }

    private static void MoveAside(string target, string aside)
    {
        var attributes = File.GetAttributes(target);
        if ((attributes & FileAttributes.Directory) != 0)
            Directory.Move(target, aside);
        else
            File.Move(target, aside);
    }

    private static void Restore(string aside, string target)
    {
        if (Directory.Exists(aside))
            Directory.Move(aside, target);
        else if (File.Exists(aside))
            File.Move(aside, target);
    }

    /// <summary>Moves the current module directory into the hidden rollback area and returns the
    /// retained path. A timestamp plus a numeric suffix keeps concurrent or same-millisecond
    /// operations distinct.</summary>
    private static string MoveToBackup(string root, string id, string target)
    {
        var directory = Path.Combine(root, BackupDirectoryName, id);
        Directory.CreateDirectory(directory);
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        var backup = Path.Combine(directory, stamp);
        var suffix = 1;
        while (PathExists(backup))
        {
            backup = Path.Combine(directory, $"{stamp}-{suffix.ToString(CultureInfo.InvariantCulture)}");
            suffix++;
        }

        MoveAside(target, backup);
        return backup;
    }

    private static void PruneBackups(string root, string id)
    {
        var directory = Path.Combine(root, BackupDirectoryName, id);
        if (!Directory.Exists(directory))
            return;

        var backups = Directory.EnumerateFileSystemEntries(directory)
            .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
            .ToArray();
        foreach (var backup in backups.Take(Math.Max(0, backups.Length - MaximumBackups)))
            TryDeletePath(backup);
    }

    private static void TryDeletePath(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
            else if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover rollback directory is recoverable; it must not fail the operation that
            // already succeeded.
        }
    }

    private static bool PathExists(string path) => Directory.Exists(path) || File.Exists(path);

    /// <summary>Whether <paramref name="path"/> is strictly below <paramref name="root"/>.</summary>
    private static bool IsUnder(string root, string path)
    {
        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
            // A failed cleanup must not turn a completed install into a reported failure; the
            // staging name is unique and a later install never reuses it.
        }
    }

    /// <summary>Removes the staging parent once nothing else is using it; a concurrent install's
    /// directory keeps it alive.</summary>
    private static void TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
            // Same reasoning as the staging cleanup: an empty leftover is harmless.
        }
    }


}

/// <summary>The typed payload of a successful <c>module install</c>.</summary>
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

/// <summary>The typed payload of a successful <c>module new</c>.</summary>
internal sealed record ModuleNewView(
    string Root,
    string Project,
    string TestProject,
    string ModuleId,
    string EntryType,
    string Group,
    IReadOnlyList<string> Files);
