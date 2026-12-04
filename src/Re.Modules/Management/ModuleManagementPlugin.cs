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

/// <summary>Surfaces the module installation directory: what is installed, and how to add, check or
/// remove a package without editing files by hand. Validation runs the same loader startup uses, so
/// a package that installs is a package the next start can load. A successful change asks a running
/// daemon to reload its generation after the current command session ends.</summary>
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
        builder.AddCommand<ModuleRegistryListCommand, ModuleRegistryListInput, ProductCommandResult>();
        builder.AddCommand<ModuleRegistryVerifyCommand, ModuleRegistryVerifyInput, ProductCommandResult>();
        builder.AddCommand<ModuleRegistryInstallCommand, ModuleRegistryInstallInput, ProductCommandResult>();
        builder.AddCommand<ModuleRegistryUpdateCommand, ModuleRegistryUpdateInput, ProductCommandResult>();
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
        "Read each installed module.json under the bundled and user module roots and report its "
        + "id, version, entry type, assembly and origin. No module code is loaded; use --json for "
        + "the typed payload.",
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
        + "targets the current public SDK contract and always includes conformance; pass a "
        + "Module.Testing project reference when a real host journey is wanted. It never "
        + "overwrites an existing target.",
    Examples = new[]
    {
        "rl module new Acme.Game --output ~/src",
        "rl module new Acme.Game --output ~/src --contracts-project ./src/Re.Module.Contracts",
    })]
internal sealed class ModuleNewCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleNewInput>(service, "module.new");

/// <summary>Input for <see cref="ModuleNewCommand"/>.</summary>
/// <param name="Name">The project and namespace name, for example <c>Acme.Game</c>.</param>
/// <param name="Output">Parent directory for the generated project. Defaults to the current
/// directory.</param>
/// <param name="Id">Module id; defaults to a lowercase hyphenated name.</param>
/// <param name="Group">Command root; defaults from the last name segment.</param>
/// <param name="ContractsProject">A local <c>Re.Module.Contracts</c> project reference instead of a package.</param>
/// <param name="ContractsVersion">Contracts package version when no project reference is supplied.</param>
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
    [property: Option("--contracts-project", help: "Local Re.Module.Contracts project reference.")]
    string? ContractsProject = null,
    [property: Option("--contracts-version", help: "Re.Module.Contracts package version.")]
    string? ContractsVersion = null,
    [property: Option("--testing-project", help: "Local Re.Module.Testing project reference.")]
    string? TestingProject = null,
    [property: Option("--testing-version", help: "Re.Module.Testing package version.")]
    string? TestingVersion = null);

/// <summary>Installs a module package from a directory and validates it with the startup loader.</summary>
[Command("re.modules/module.install", Summary = "Install a module package",
    Execution = CommandExecution.LongRunning,
    Description =
        "Install a directory or .zip/.tar/.tar.gz/.tgz package containing module.json into the "
        + "writable user module root. The package is staged and validated by the same loader and "
        + "trust policy startup uses, which means the package's module initialization runs inside "
        + "this process; install only packages you trust. Only a package that loads becomes an "
        + "installed module. Use 'rl module verify' for a trust-only check that does not execute "
        + "package code. Bundled modules cannot be replaced this way.",
    Examples = new[]
    {
        "rl module install ./Re.Sample.ExternalModule",
        "rl module install example-game-1.0.0.tar.gz",
        "rl module install ./my-module --replace",
    })]
internal sealed class ModuleInstallCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleInstallInput>(service, "module.install");

/// <summary>Input for <see cref="ModuleInstallCommand"/>.</summary>
/// <param name="Source">The package directory containing module.json and its assembly.</param>
/// <param name="Replace">Whether an already installed module with the same id may be replaced.</param>
internal sealed record ModuleInstallInput(
    [property: Argument("source", help: "Module directory or package archive.",
        Control = ParamControl.File)]
    string Source,
    [property: Flag("--replace", help:
        "Replace an already installed module with the same id.", Effect = ParamEffect.Write)]
    bool Replace = false);

/// <summary>Updates an installed module from a package directory.</summary>
[Command("re.modules/module.update", Summary = "Update an installed module from a package",
    Execution = CommandExecution.LongRunning,
    Description =
        "Validate and install a package over the currently installed module with the same id. "
        + "Validation runs the package's module initialization inside this process, exactly as "
        + "startup would; update only from sources you trust. The previous directory is retained "
        + "as a rollback point. The update is atomic: a package that fails the startup loader "
        + "leaves the old module bootable. Use 'rl module verify' before updating when you want a "
        + "check that does not execute package code.",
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
    [property: Argument("source", help: "Module directory or package archive.",
        Control = ParamControl.File)]
    string Source);

/// <summary>Restores the most recent retained module directory.</summary>
[Command("re.modules/module.rollback", Summary = "Roll back an installed module",
    Execution = CommandExecution.LongRunning,
    Description =
        "Validate and restore the most recent directory retained by update or install --replace. "
        + "The current directory becomes a new rollback point. The next rl invocation loads the "
        + "restored module; a running daemon reloads after the current command session.",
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
        "Verify a directory or archive without executing any package code: read the manifest, "
        + "check its schema and host API, verify the assembly digest and manifest signature "
        + "against the deployment trust policy, and check declared 'after' dependencies against "
        + "the installation it would join. Report the evidence actually established (unsigned, "
        + "digest-only or signed). Entry-type loadability is not exercised; install runs the "
        + "startup loader for that.",
    Examples = new[]
    {
        "rl module verify ./Re.Sample.ExternalModule",
        "rl module verify example-game-1.0.0.tar.gz",
    })]
internal sealed class ModuleVerifyCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleVerifyInput>(service, "module.verify");

/// <summary>Input for <see cref="ModuleVerifyCommand"/>.</summary>
/// <param name="Source">The package directory containing module.json and its assembly.</param>
internal sealed record ModuleVerifyInput(
    [property: Argument("source", help: "Module directory or package archive.",
        Control = ParamControl.File)]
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
        + "as rollback points. The next rl invocation loads the change; a running daemon reloads "
        + "after the current command session.",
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

/// <summary>Lists official and community modules offered by a signed registry.</summary>
[Command("re.modules/module.registry.list", Summary = "List modules offered by a registry",
    Execution = CommandExecution.ReadOnly,
    PayloadType = "ModuleRegistryView",
    Description =
        "Fetch and verify a signed module registry, then list every offered module with its "
        + "display metadata, optional/default flags, dependencies and installed state. The source "
        + "is --registry, RL_REGISTRY, or a cached copy when the network is unavailable.",
    Examples = new[]
    {
        "rl module registry list --registry https://example.invalid/registry.json",
        "RL_REGISTRY=./registry.json rl module registry list",
    })]
internal sealed class ModuleRegistryListCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleRegistryListInput>(service, "module.registry.list");

/// <summary>Input for <see cref="ModuleRegistryListCommand"/>.</summary>
internal sealed record ModuleRegistryListInput(
    [property: Option("--registry", help: "Registry file or HTTP(S) URL.")]
    string? Registry = null,
    [property: Flag("--refresh", help: "Ignore the cached registry.")]
    bool Refresh = false);

/// <summary>Verifies a registry signature and every offer without installing anything.</summary>
[Command("re.modules/module.registry.verify", Summary = "Verify a signed module registry",
    Execution = CommandExecution.ReadOnly,
    PayloadType = "ModuleRegistryView",
    Description =
        "Verify the registry signature, freshness, package URLs and dependency ranges. No package "
        + "is downloaded and no assembly is loaded.",
    Examples = new[]
    {
        "rl module registry verify --registry https://example.invalid/registry.json",
    })]
internal sealed class ModuleRegistryVerifyCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleRegistryVerifyInput>(service, "module.registry.verify");

/// <summary>Input for <see cref="ModuleRegistryVerifyCommand"/>.</summary>
internal sealed record ModuleRegistryVerifyInput(
    [property: Option("--registry", help: "Registry file or HTTP(S) URL.")]
    string? Registry = null,
    [property: Flag("--refresh", help: "Ignore the cached registry.")]
    bool Refresh = false);

/// <summary>Installs one registry offer plus required dependencies.</summary>
[Command("re.modules/module.registry.install", Summary = "Install a module from a signed registry",
    Execution = CommandExecution.LongRunning,
    PayloadType = "ModuleRegistryInstallView",
    Description =
        "Resolve the requested module and its required dependencies from a signed registry, "
        + "download each package, verify the whole-archive sha256, and run it through the same "
        + "staging, loader and trust gate as a local install. Optional modules are selected only "
        + "with --with; a bundled module is never replaced.",
    Examples = new[]
    {
        "rl module registry install game-id --registry https://example.invalid/registry.json",
        "rl module registry install game-id --with account-provider",
    })]
internal sealed class ModuleRegistryInstallCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleRegistryInstallInput>(
        service, "module.registry.install");

/// <summary>Input for <see cref="ModuleRegistryInstallCommand"/>.</summary>
internal sealed record ModuleRegistryInstallInput(
    [property: Argument("id", help: "Registry module id to install.")] string Id,
    [property: Option("--registry", help: "Registry file or HTTP(S) URL.")]
    string? Registry = null,
    [property: Option("--range", help: "Optional version range; defaults to any version.")]
    string? Range = null,
    [property: Option("--with", help:
        "Comma-separated optional module ids to install with the requested module.")]
    string? With = null,
    [property: Flag("--replace", help:
        "Replace an already installed module with the same id.", Effect = ParamEffect.Write)]
    bool Replace = false,
    [property: Flag("--refresh", help: "Ignore the cached registry.")]
    bool Refresh = false);

/// <summary>Updates installed registry-distributed modules to the newest signed offer.</summary>
[Command("re.modules/module.registry.update", Summary = "Update registry modules to the newest offer",
    Execution = CommandExecution.LongRunning,
    PayloadType = "ModuleRegistryUpdateView",
    Description =
        "Resolve the newest signed offer for one installed registry-distributed module, or for "
        + "every such module with --all, and run it through the same download, validation, "
        + "backup and rollback path as a registry install. Bundled modules and modules installed "
        + "from a local directory are never replaced; a module already at the newest satisfying "
        + "version is reported as up-to-date. With --all, one failure does not stop later modules.",
    Examples = new[]
    {
        "rl module registry update game-id --registry https://example.invalid/registry.json",
        "rl module registry update --all",
    })]
internal sealed class ModuleRegistryUpdateCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleRegistryUpdateInput>(
        service, "module.registry.update");

/// <summary>Input for <see cref="ModuleRegistryUpdateCommand"/>.</summary>
internal sealed record ModuleRegistryUpdateInput(
    [property: Argument("id", required: false, help:
        "Installed registry module id to update; omit when using --all.")]
    string? Id = null,
    [property: Flag("--all", help:
        "Update every installed registry-distributed module with a newer offer.",
        Effect = ParamEffect.Write)]
    bool All = false,
    [property: Option("--registry", help: "Registry file or HTTP(S) URL.")]
    string? Registry = null,
    [property: Option("--range", help: "Optional version range; defaults to any version.")]
    string? Range = null,
    [property: Option("--with", help:
        "Comma-separated optional module ids to update alongside the requested module.")]
    string? With = null,
    [property: Flag("--refresh", help: "Ignore the cached registry.")]
    bool Refresh = false);

/// <summary>Removes an installed module after explicit confirmation.</summary>
[Command("re.modules/module.remove", Summary = "Remove an installed module",
    Execution = CommandExecution.LongRunning,
    Description =
        "Delete an installed module directory. The id must be a safe module id and the directory "
        + "must live directly under the module root; deletion requires --yes. The next rl "
        + "invocation sees the removal; a running daemon reloads after the current command session.",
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

    /// <summary>The root that supplied this module.</summary>
    public string Root { get; init; } = string.Empty;

    /// <summary><c>bundled</c> when the module shipped with the launcher, <c>user</c> when it was
    /// installed into the writable root.</summary>
    public string Origin { get; init; } = "user";

    /// <summary>How the module is published: <c>bundled</c> or <c>registry</c>.</summary>
    public string Distribution { get; init; } = ModuleDistributions.Bundled;

    /// <summary>How the module executes: <c>in-process</c> or <c>isolated</c>.</summary>
    public string Execution { get; init; } = ModuleExecution.InProcess;
}

/// <summary>The typed payload of <c>module list</c>. <c>verification</c> is the evidence the
/// non-executing manifest audit actually established; <c>diagnostics</c> carries manifests the
/// audit skipped or rejected.</summary>
internal sealed record ModuleListView(
    IReadOnlyList<ModuleListEntry> Modules,
    string TrustMode,
    string Root,
    IReadOnlyList<string> Diagnostics,
    string Warning)
{
    /// <summary>Read-only roots that ship with the launcher.</summary>
    public IReadOnlyList<string> BundledRoots { get; init; } = [];
}

/// <summary>One module as the trust audit loaded it.</summary>
internal sealed record ModuleAuditEntry(
    string Id,
    string Verification,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> Capabilities)
{
    /// <summary>What the module is: <c>game</c> or <c>extension</c>.</summary>
    public string Kind { get; init; } = ModuleKinds.Extension;

    /// <summary><c>bundled</c> or <c>user</c>, matching the root that supplied the module.</summary>
    public string Origin { get; init; } = "user";

    /// <summary>How the module is published: <c>bundled</c> or <c>registry</c>.</summary>
    public string Distribution { get; init; } = ModuleDistributions.Bundled;

    /// <summary>How the module executes: <c>in-process</c> or <c>isolated</c>.</summary>
    public string Execution { get; init; } = ModuleExecution.InProcess;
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
    string Warning)
{
    /// <summary>Read-only roots that ship with the launcher.</summary>
    public IReadOnlyList<string> BundledRoots { get; init; } = [];
}

/// <summary>Implements module installation operations over one deployment root.</summary>
internal sealed class ModuleManagementOperations(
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

    internal static void ExtractPackageArchive(string archive, string destination)
    {
        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ExtractZip(archive, destination);
            return;
        }

        ExtractTar(archive, destination);
    }

    private static void ExtractZip(string archive, string destination)
    {
        using var package = ZipFile.OpenRead(archive);
        var entries = 0;
        long total = 0;
        foreach (var entry in package.Entries)
        {
            if (++entries > MaximumArchiveEntries)
                throw new InvalidDataException(
                    $"archive has more than {MaximumArchiveEntries} entries.");

            var target = SafeArchivePath(destination, entry.FullName);
            if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            using var input = entry.Open();
            CopyArchiveEntry(input, target, ref total);
        }
    }

    private static void ExtractTar(string archive, string destination)
    {
        using var file = File.OpenRead(archive);
        // Registry downloads are cached under a digest name, so the original suffix is not
        // available here. Detect gzip from its header instead of trusting the file name.
        using var decompressed = HasGzipHeader(file)
            ? new GZipStream(file, CompressionMode.Decompress)
            : null;
        Stream content = decompressed is null ? file : decompressed;
        using var reader = new TarReader(content);
        var entries = 0;
        long total = 0;
        while (reader.GetNextEntry() is { } entry)
        {
            if (++entries > MaximumArchiveEntries)
                throw new InvalidDataException(
                    $"archive has more than {MaximumArchiveEntries} entries.");

            if (entry.EntryType is TarEntryType.GlobalExtendedAttributes
                or TarEntryType.ExtendedAttributes)
            {
                continue;
            }

            var target = SafeArchivePath(destination, entry.Name);
            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            if (entry.EntryType is not (TarEntryType.RegularFile
                or TarEntryType.V7RegularFile
                or TarEntryType.ContiguousFile)
                || entry.DataStream is null)
            {
                throw new InvalidDataException(
                    $"archive entry '{entry.Name}' is not a regular file or directory.");
            }

            CopyArchiveEntry(entry.DataStream, target, ref total);
        }
    }

    private static bool HasGzipHeader(FileStream file)
    {
        Span<byte> header = stackalloc byte[2];
        var read = file.Read(header);
        file.Position = 0;
        return read == 2 && header[0] == 0x1F && header[1] == 0x8B;
    }

    private static string SafeArchivePath(string destination, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\0'))
            throw new InvalidDataException($"archive contains an invalid path '{name}'.");

        var normalized = name.Replace('\\', '/');
        if (normalized.StartsWith("/", StringComparison.Ordinal))
            throw new InvalidDataException($"archive contains an absolute path '{name}'.");

        var fullDestination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        var target = Path.GetFullPath(Path.Combine(fullDestination, normalized));
        var prefix = fullDestination + Path.DirectorySeparatorChar;
        if (!target.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException($"archive path '{name}' escapes its destination.");
        return target;
    }

    private static void CopyArchiveEntry(Stream input, string target, ref long total)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using var output = new FileStream(
            target,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None);
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > MaximumArchiveBytes)
                throw new InvalidDataException(
                    $"archive expands beyond {MaximumArchiveBytes / (1024 * 1024)} MiB.");

            output.Write(buffer, 0, read);
        }
    }

    private static void CopyPackage(string source, string destination)
    {
        var sourceAttributes = File.GetAttributes(source);
        if ((sourceAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException(
                $"Package root '{source}' is a symbolic link or junction; module packages must "
                + "carry their own files.");
        }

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
