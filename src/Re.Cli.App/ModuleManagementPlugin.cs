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
        builder.AddCommand<ModuleIndexVerifyCommand, ModuleIndexVerifyInput, ProductCommandResult>();
        builder.AddCommand<ModuleIndexInstallCommand, ModuleIndexInstallInput, ProductCommandResult>();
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
    PayloadType = "ModuleListView",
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
    PayloadType = "ModuleAuditView",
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
        Effect = ParamEffect.Write, Control = ParamControl.Directory)]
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

/// <summary>Verifies a signed module index without installing anything.</summary>
[Command("re.modules/module.index.verify", Summary = "Verify a signed module index",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Verify the index signature, freshness, package manifest digests and dependency ranges "
        + "against the configured module trust key. It reads the package manifests but never loads "
        + "an assembly or touches the module root.",
    Examples = new[] { "rl module index verify ./module-index.json" })]
internal sealed class ModuleIndexVerifyCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleIndexVerifyInput>(service, "module.index.verify");

/// <summary>Input for <see cref="ModuleIndexVerifyCommand"/>.</summary>
internal sealed record ModuleIndexVerifyInput(
    [property: Argument("index", help: "Signed module index JSON.")] string Index);

/// <summary>Installs one package and its signed-index dependencies.</summary>
[Command("re.modules/module.index.install", Summary = "Install a module from a signed index",
    Execution = CommandExecution.LongRunning,
    Description =
        "Resolve the package id and its dependency ranges from a signed index, stage every package, "
        + "validate the whole set through the production loader and trust policy, then move it into "
        + "the module root. The highest version in each range wins; existing versions are retained "
        + "as rollback points. Restart rl (and the GUI) to load the change.",
    Examples = new[]
    {
        "rl module index install external-sample --index ./module-index.json",
        "rl module index install game --index ./module-index.json --range '^2.0.0'",
    })]
internal sealed class ModuleIndexInstallCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleIndexInstallInput>(service, "module.index.install");

/// <summary>Input for <see cref="ModuleIndexInstallCommand"/>.</summary>
internal sealed record ModuleIndexInstallInput(
    [property: Argument("id", help: "Package id to install.")] string Id,
    [property: Option("--index", help: "Signed module index JSON.")]
    string Index,
    [property: Option("--range", help: "Optional version range; defaults to any version.")]
    string? Range = null);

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
    string Verification)
{
    /// <summary>What the module is: <c>game</c> or <c>extension</c>. A surface uses it to label a
    /// game without knowing any game id.</summary>
    public string Kind { get; init; } = ModuleKinds.Extension;
}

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
    IReadOnlyList<string> Capabilities)
{
    /// <summary>What the module is: <c>game</c> or <c>extension</c>.</summary>
    public string Kind { get; init; } = ModuleKinds.Extension;
}

/// <summary>The typed payload of <c>module audit</c>.</summary>
internal sealed record ModuleAuditView(
    string TrustMode,
    bool Healthy,
    IReadOnlyList<ModuleAuditEntry> Modules,
    IReadOnlyList<string> Errors,
    string Revocation,
    string TrustStore,
    string TrustStorePath,
    int TrustRecords,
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
                "module.index.verify" when input is ModuleIndexVerifyInput verifyIndex =>
                    VerifyIndex(verifyIndex),
                "module.index.install" when input is ModuleIndexInstallInput installIndex =>
                    InstallIndex(installIndex),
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
                VerificationText(module.Verification))
            {
                Kind = module.Kind,
            })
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
                + $"  [{entry.Kind}; {entry.Verification}; {permissions}; {settings}; "
                + $"{capabilities}]"));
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
                module.Capabilities)
            {
                Kind = module.Kind,
            })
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
                $"{module.Kind}; {module.Verification}; "
                + (module.Permissions.Count == 0
                    ? "no declared permissions"
                    : string.Join(", ", module.Permissions))
                + $"; {capabilities}"));
        }
        fields.Add(new ResultField("Revocation", audit.Revocation));
        fields.Add(new ResultField(
            "TrustStore",
            $"{audit.TrustStore} ({audit.TrustRecords} records) {audit.TrustStorePath}"));
        foreach (var error in audit.Errors)
            fields.Add(new ResultField("Finding", error));

        return new ProductCommandResult(
            audit.Healthy,
            fields,
            new ModuleAuditView(
                audit.TrustMode, audit.Healthy, modules, audit.Errors,
                audit.Revocation, audit.TrustStore, audit.TrustStorePath,
                audit.TrustRecords, TrustWarning));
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

            var validationError = ValidatePackage(
                stagingRoot,
                manifest.Id,
                InstalledModuleIds(root).Append(manifest.Id).ToHashSet(StringComparer.Ordinal));
            if (validationError is not null)
                return ProductCommandResult.Failure(validationError);

            var trustEntry = ModuleTrustAudit.Inspect(stagingRoot, deployment.TrustPolicy)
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
            var validationError = ValidatePackage(
                temporaryRoot,
                input.Id,
                InstalledModuleIds(root).Append(input.Id).ToHashSet(StringComparer.Ordinal));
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

            var validationError = ValidatePackage(
                temporaryRoot,
                manifest.Id,
                InstalledModuleIds(root).Append(manifest.Id).ToHashSet(StringComparer.Ordinal));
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
                new ResultField("Execution", TrustWarning),
            ],
            new ModuleIndexView(
                index.Path,
                entries.Count,
                index.Document.IssuedAt,
                index.Document.ExpiresAt,
                index.Stale));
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

        var root = RootPath();
        var known = InstalledModuleIds(root);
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
                    new ResultField("Execution", TrustWarning),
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
    private string? ValidatePackage(
        string stagingRoot,
        string id,
        IReadOnlySet<string>? availableModuleIds = null)
    {
        var loaded = LauncherModuleLoader.Load(
            stagingRoot,
            services,
            deployment.TrustPolicy,
            availableModuleIds: availableModuleIds);
        if (loaded.Errors.Count > 0)
            return string.Join(Environment.NewLine, loaded.Errors);

        return loaded.Modules.Any(
            candidate => string.Equals(candidate.Module.Id, id, StringComparison.Ordinal))
            ? null
            : $"Module package '{id}' did not load as a module; the manifest and the assembly "
              + "must agree.";
    }

    /// <summary>Ids of modules already installed under the real root. A staged candidate with an
    /// <c>after</c> edge to one of these is validated against the installation it will join, not
    /// against the staging directory alone.</summary>
    private static HashSet<string> InstalledModuleIds(string root)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (!Directory.Exists(root))
            return ids;

        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (!ModuleManifestReader.TryRead(directory, out var manifest, out _))
                continue;
            ids.Add(manifest.Id);
        }

        return ids;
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

/// <summary>The typed payload of a successful <c>module new</c>.</summary>
internal sealed record ModuleNewView(
    string Root,
    string Project,
    string TestProject,
    string ModuleId,
    string EntryType,
    string Group,
    IReadOnlyList<string> Files);
