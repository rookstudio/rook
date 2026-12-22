using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Serialization;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;

namespace Re.Modules.Management;

/// <summary>Surfaces the module installation directory: what is installed, and how to add, check or
/// remove a package without editing files by hand. Package mutation validates staged manifests,
/// trust, ABI, entry metadata, dependencies and sealed file trees data-only; module code executes
/// only on a later launcher startup/load. A successful change asks a running daemon to reload its
/// generation through the typed control. The optional
/// <paramref name="startupRevocations"/> is the verified revocation snapshot startup already
/// loaded; read-only inventory reuses it instead of fetching the feed or reporting it missing.</summary>
public sealed class ModuleManagementPlugin(
    ModuleDeployment deployment,
    ModuleServices services,
    ModuleRevocationList? startupRevocations = null,
    bool readOnly = false)
    : IPlugin
{
    /// <summary>The plugin identity this surface registers under.</summary>
    public static readonly PluginId Id = new("re.modules.management");

    /// <summary>Release-authority refusals observed when this generation loaded modules. Only
    /// refusals directly below the user module root become cleanup candidates.</summary>
    internal IReadOnlyList<ModuleReleaseRefusal> ReleaseRefusals { get; init; } = [];

    /// <summary>The verified host release authority, when composed, so unsandboxed grant planning
    /// refuses reserved host-release ids instead of offering an ineffective grant.</summary>
    internal ModuleReleaseAuthority? ReleaseAuthority { get; init; }

    /// <summary>Registers the module list, install, verify and remove commands.</summary>
    public void Configure(IPluginBuilder builder)
    {
        PayloadMetadata.Register(ModulesJsonContext.Default);
        var operations = new ModuleManagementOperations(
            deployment,
            services,
            startupRevocations,
            readOnly,
            ReleaseRefusals,
            ReleaseAuthority);

        // The command constructors resolve this export from the plugin's own container, so every
        // command sees the same root and trust policy the composition root computed.
        builder.Export<IModuleManagement>(_ => operations);
        builder.AddCommand<ModuleListCommand, ModuleListInput, ProductCommandResult>();
        builder.AddCommand<ModuleShowCommand, ModuleShowInput, ProductCommandResult>();
        builder.AddCommand<ModuleAuditCommand, ModuleAuditInput, ProductCommandResult>();
        builder.AddCommand<ModuleNewCommand, ModuleNewInput, ProductCommandResult>();
        builder.AddCommand<ModuleSchemaCommand, ModuleSchemaInput, ProductCommandResult>();
        builder.AddCommand<ModuleGrantsCommand, ModuleGrantsInput, ProductCommandResult>();
        builder.AddCommand<ModuleInstallCommand, ModuleInstallInput, ProductCommandResult>();
        builder.AddCommand<ModuleUpdateCommand, ModuleUpdateInput, ProductCommandResult>();
        builder.AddCommand<ModuleRollbackCommand, ModuleRollbackInput, ProductCommandResult>();
        builder.AddCommand<ModuleVerifyCommand, ModuleVerifyInput, ProductCommandResult>();
        builder.AddCommand<ModulePackCommand, ModulePackInput, ProductCommandResult>();
        builder.AddCommand<ModuleCheckCommand, ModuleCheckInput, ProductCommandResult>();
        builder.AddCommand<ModuleIndexVerifyCommand, ModuleIndexVerifyInput, ProductCommandResult>();
        builder.AddCommand<ModuleIndexInstallCommand, ModuleIndexInstallInput, ProductCommandResult>();
        builder.AddCommand<ModuleRegistryListCommand, ModuleRegistryListInput, ProductCommandResult>();
        builder.AddCommand<ModuleRegistryVerifyCommand, ModuleRegistryVerifyInput, ProductCommandResult>();
        builder.AddCommand<ModuleRegistryCheckCommand, ModuleRegistryCheckInput, ProductCommandResult>();
        builder.AddCommand<ModuleRegistryInstallCommand, ModuleRegistryInstallInput, ProductCommandResult>();
        builder.AddCommand<ModuleRegistryUpdateCommand, ModuleRegistryUpdateInput, ProductCommandResult>();
        builder.AddCommand<ModuleRemoveCommand, ModuleRemoveInput, ProductCommandResult>();
        builder.AddCommand<ModuleCleanupCommand, ModuleCleanupInput, ProductCommandResult>();
        builder.AddCommand<ModuleCachePruneCommand, ModuleCachePruneInput, ProductCommandResult>();
        builder.AddCommand<ModuleLockCommand, ModuleLockInput, ProductCommandResult>();
        builder.AddCommand<ModuleRestoreCommand, ModuleRestoreInput, ProductCommandResult>();
        builder.AddCommand<ModuleTrustAcceptCommand, ModuleTrustAcceptInput, ProductCommandResult>();
        builder.AddCommand<ModuleOfficialRefreshCommand, ModuleOfficialRefreshInput, ProductCommandResult>();
        builder.AddCommand<ModuleUnsandboxedPlanCommand, ModuleUnsandboxedPlanInput, ProductCommandResult>();
        builder.AddCommand<ModuleUnsandboxedGrantCommand, ModuleUnsandboxedGrantInput, ProductCommandResult>();
        builder.AddCommand<ModuleUnsandboxedRevokeCommand, ModuleUnsandboxedRevokeInput, ProductCommandResult>();
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Lists every installed module manifest without loading module code.</summary>
[Payload(typeof(ModuleListView))]
[Command("re.modules/module.list", Summary = "List installed launcher modules",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Show installed modules and their trust evidence. Use --details for manifest data, "
        + "execution modes and file locations, or --json for the complete typed payload.",
    Examples = new[] { "rl module list", "rl module list --details", "rl --json module list" })]
internal sealed class ModuleListCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleListInput>(service, "module.list");

/// <summary>Input for the module inventory.</summary>
internal sealed record ModuleListInput(
    [property: Flag("--details", help: "Show module roots, entry assemblies and manifest details.")]
    bool Details = false,
    [property: Flag("--health", help:
        "Show load and plugin activation health observed by this process.")]
    bool Health = false);

/// <summary>Shows one installed module's manifest catalog without loading its assembly.</summary>
[Payload(typeof(ModuleShowView))]
[Command("re.modules/module.show", Summary = "Show one installed module",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Read one installed module's manifest, trust evidence and declared games. The audit path "
        + "does not load the module assembly or call Configure.",
    Examples = new[] { "rl module show example-game", "rl --json module show example-provider" })]
internal sealed class ModuleShowCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleShowInput>(service, "module.show");

/// <summary>One installed module id.</summary>
internal sealed record ModuleShowInput(
    [property: Argument("id", help: "Installed module id to show.")] string Id);

/// <summary>Verifies every installed module against the deployment trust policy.</summary>
[Payload(typeof(ModuleAuditView))]
[Command("re.modules/module.audit", Summary = "Verify installed modules against the trust policy",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Verify every installed module's manifest digest and signature against the deployment "
        + "trust policy without loading module code or calling Configure. Report the evidence "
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
        "rl module new Acme.Plugin --output ~/src --template extension",
        "rl module new Acme.Game --output ~/src --contracts-project ./src/Re.Module.Contracts --template game",
    })]
internal sealed class ModuleNewCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleNewInput>(service, "module.new");

/// <summary>Input for <see cref="ModuleNewCommand"/>.</summary>
/// <param name="Name">The project and namespace name, for example <c>Acme.Game</c>.</param>
/// <param name="Output">Parent directory for the generated project. Defaults to the current
/// directory.</param>
/// <param name="Id">Module id; defaults to a lowercase hyphenated name.</param>
/// <param name="Group">Command root; defaults to the module id so sibling games cannot collide.</param>
/// <param name="ContractsProject">A local <c>Re.Module.Contracts</c> project reference instead of a package.</param>
/// <param name="ContractsVersion">Contracts package version when no project reference is supplied.</param>
/// <param name="TestingProject">A local <c>Re.Module.Testing</c> project reference; inferred beside a supplied contracts project when present.</param>
/// <param name="TestingVersion">Testing package version when no project reference is supplied.</param>
/// <param name="Template">The generated shape: <c>game</c> or <c>extension</c>.</param>
/// <param name="SdkFeed">A local NuGet feed carrying the Rook SDK packages.</param>
internal sealed record ModuleNewInput(
    [property: Argument("name", help: "Project and namespace name, for example Acme.Game.")]
    string Name,
    [property: Option("--output", help: "Parent directory for the generated project.",
        Effect = ParamEffect.Write, Control = ParamControl.Directory)]
    string? Output = null,
    [property: Option("--id", help: "Module id; defaults to a lowercase hyphenated name.")]
    string? Id = null,
    [property: Option("--group", help: "Command root; defaults to the module id.")]
    string? Group = null,
    [property: Option("--contracts-project", help: "Local Re.Module.Contracts project reference.")]
    string? ContractsProject = null,
    [property: Option("--contracts-version", help: "Re.Module.Contracts package version.")]
    string? ContractsVersion = null,
    [property: Option("--testing-project", help: "Local Re.Module.Testing project reference; inferred beside --contracts-project when present.")]
    string? TestingProject = null,
    [property: Option("--testing-version", help: "Re.Module.Testing package version.")]
    string? TestingVersion = null,
    [property: Option("--template", help: "game (default) or extension.")]
    string? Template = null,
    [property: Option("--sdk-feed", help: "Local NuGet feed containing the Rook SDK packages.")]
    string? SdkFeed = null);

/// <summary>Prints the embedded module.json JSON Schema so an editor or agent can validate a
/// manifest without the launcher or a hand-maintained copy of the contract.</summary>
[Payload(typeof(ModuleSchemaView))]
[Command("re.modules/module.schema", Summary = "Print the module.json JSON Schema",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Print the embedded module.json JSON Schema (draft 2020-12) to stdout, or write the same "
        + "bytes with --output. The document describes manifest schema 5 exactly, including "
        + "fields, required-versus-optional behavior, enums and token patterns. Use --json for "
        + "the typed payload carrying the manifest schema version, dialect and path.",
    Examples = new[]
    {
        "rl module schema",
        "rl module schema --output module.schema.json",
        "rl --json module schema",
    })]
internal sealed class ModuleSchemaCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleSchemaInput>(service, "module.schema");

/// <summary>Input for <see cref="ModuleSchemaCommand"/>.</summary>
internal sealed record ModuleSchemaInput(
    [property: Option("--output", help: "Write the schema document to this file instead of stdout.",
        Effect = ParamEffect.Write)]
    string? Output = null);

/// <summary>Shows or prints the noun-scoped sandbox.grants.json declaration schema without
/// loading module code. The declaration is not self-granted authority: the host resolves its
/// values and applies its consent policy, and registry modules declaring grants run in the
/// Linux x86-64 guest runtime when available.</summary>
[Payload(typeof(ModuleGrantsView))]
[Command("re.modules/module.grants", Summary = "Show a module's declared sandbox grants",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Read one module's optional sandbox.grants.json declaration without loading its assembly. "
        + "Report the declared grant count and noun-scoped summary lines, or use --schema to print "
        + "the embedded module-grants JSON Schema (draft 2020-12) to stdout or write the same bytes "
        + "with --schema --output. The declaration is not self-granted authority: the host resolves "
        + "declared paths, targets and origins and asks for approval where required. Modules "
        + "carrying the declaration run in the Linux x86-64 guest runtime when available; modules "
        + "without it and granted modules on platforms without a guest runtime run in-process "
        + "under the default policy for both official and third-party modules. The explicit "
        + "modules.placement=in-process policy disables the sandbox for every admitted module, "
        + "while force-guest requires signed grants and the guest runtime.",
    Examples = new[]
    {
        "rl module grants ./Acme.Game",
        "rl module grants --schema",
        "rl module grants --schema --output sandbox.grants.schema.json",
        "rl --json module grants ./Acme.Game",
    })]
internal sealed class ModuleGrantsCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleGrantsInput>(service, "module.grants");

/// <summary>Input for <see cref="ModuleGrantsCommand"/>.</summary>
internal sealed record ModuleGrantsInput(
    [property: Argument("module", required: false, help: "Module directory or .csproj.")]
    string? Module = null,
    [property: Flag("--schema", help: "Print the embedded sandbox.grants.json JSON Schema.")]
    bool Schema = false,
    [property: Option("--output", help: "Write the schema document to this file instead of stdout.",
        Effect = ParamEffect.Write)]
    string? Output = null);

/// <summary>Installs a module package from a directory after data-only inspection.</summary>
[Payload(typeof(ModuleInstallView))]
[Command("re.modules/module.install", Summary = "Install a module package",
    Execution = CommandExecution.LongRunning,
    Description =
        "Install a directory or .zip/.tar/.tar.gz/.tgz package containing module.json into the "
        + "writable user module root. The package is staged and validated data-only: manifest, "
        + "trust policy, revocation, assembly ABI, entry metadata, declared dependencies and "
        + "sealed file tree. No package code executes during installation. Only a package that "
        + "passes inspection becomes installed; the next launcher startup places it according to "
        + "host placement policy. Registry modules carrying sandbox.grants.json run in the Linux "
        + "x86-64 guest runtime when available; modules without grants, and granted modules on "
        + "platforms without a guest runtime, run in-process alike for official and third-party "
        + "modules. modules.placement=in-process disables the guest sandbox for every admitted "
        + "module, while modules.placement=force-guest requires signed grants and the guest "
        + "runtime with no in-process fallback. Bundled release members and approved official "
        + "add-ons run as trusted in-process code, and bundled modules cannot be replaced this way.",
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
        + "Validation is data-only: manifest, trust policy, revocation, assembly ABI, entry "
        + "metadata, declared dependencies and sealed file tree are inspected without executing "
        + "package code. The previous directory is retained as a rollback point. The update is "
        + "atomic: a package that fails inspection leaves the old module bootable. Use "
        + "'rl module verify' before updating when you want a separate check.",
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
[Payload(typeof(ModuleRollbackView))]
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
[Payload(typeof(ModuleVerifyView))]
[Command("re.modules/module.verify", Summary = "Validate a module package without installing it",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Verify a directory or archive without executing any package code: read the manifest, "
        + "check its schema and host API, verify the assembly digest and manifest signature "
        + "against the deployment trust policy, inspect the entry metadata and dependencies, "
        + "seal the file tree and check declared dependencies against the installation it would "
        + "join. Report the evidence actually established (unsigned, digest-only or signed). "
        + "--load performs the same structural entry check and explicitly records that no "
        + "assembly was loaded or module code executed.",
    Examples = new[]
    {
        "rl module verify ./Re.Sample.ExternalModule",
        "rl module verify example-game-1.0.0.tar.gz --load",
    })]
internal sealed class ModuleVerifyCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleVerifyInput>(service, "module.verify");

/// <summary>Input for <see cref="ModuleVerifyCommand"/>.</summary>
/// <param name="Source">The package directory containing module.json and its assembly.</param>
/// <param name="Load">Request the structural entry-binding check. No assembly is loaded.</param>
/// <param name="Tests">Run the module test project before the data-only checks.</param>
/// <param name="TrustKey">Publisher public key for this verification, overriding the deployment key.</param>
/// <param name="TrustMode">Trust mode for this verification, overriding the deployment mode.</param>
internal sealed record ModuleVerifyInput(
    [property: Argument("source", help: "Module directory or package archive.",
        Control = ParamControl.File)]
    string Source,
    [property: Flag("--load", help: "Perform the structural entry-binding check; no assembly is loaded.")]
    bool Load = false,
    [property: Flag("--tests", help: "Run the module test project before the trust/load checks.")]
    bool Tests = false,
    [property: Option("--trust-key", help: "Publisher public key (PEM) for this package.")]
    string? TrustKey = null,
    [property: Option("--trust-mode", help: "permissive (default) or pinned for this package.")]
    string? TrustMode = null);

/// <summary>Checks a module source tree before packaging.</summary>
[Payload(typeof(ModuleCheckView))]
[Command("re.modules/module.check", Summary = "Build and check a module source tree",
    Execution = CommandExecution.LongRunning,
    Description =
        "Read the manifest with the host reader, run dotnet build or dotnet test, and inspect the "
        + "built assembly's contract reference without loading it. This is the source-tree gate; "
        + "use module verify for an already-built package.",
    Examples = new[]
    {
        "rl module check ./Acme.Game",
        "rl module check ./Acme.Game --tests",
    })]
internal sealed class ModuleCheckCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleCheckInput>(service, "module.check");

/// <summary>Input for <see cref="ModuleCheckCommand"/>.</summary>
/// <param name="Project">Module directory or .csproj.</param>
/// <param name="Tests">Run the test project instead of a plain build.</param>
/// <param name="Load">Perform the structural entry metadata check after the ABI check.</param>
internal sealed record ModuleCheckInput(
    [property: Argument("project", help: "Module directory or .csproj.")]
    string Project,
    [property: Flag("--tests", help: "Run the generated test project instead of a plain build.",
        Effect = ParamEffect.Process)]
    bool Tests = false,
    [property: Flag("--load", help: "Perform the structural entry metadata check; no assembly is loaded.",
        Effect = ParamEffect.Process)]
    bool Load = false);

/// <summary>Builds, strips, signs and archives one module package.</summary>
[Payload(typeof(ModulePackView))]
[Command("re.modules/module.pack", Summary = "Build and package a module",
    Execution = CommandExecution.LongRunning,
    Description =
        "Publish a module project for a runtime identifier, strip host-owned assemblies, write "
        + "provenance.json, optionally sign the manifest with a canonical version-6 ECDSA "
        + "descriptor signature, and write a deterministic module archive. This is the authoring "
        + "path: it invokes dotnet publish, but never loads the module or installs the package.",
    Examples = new[]
    {
        "rl module pack ./Acme.Game",
        "rl module pack ./Acme.Game --rid win-x64 --key publisher.pem",
    })]
internal sealed class ModulePackCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModulePackInput>(service, "module.pack");

/// <summary>Input for <see cref="ModulePackCommand"/>.</summary>
/// <param name="Project">Module directory or .csproj.</param>
/// <param name="FromPublish">Existing published package directory; skips dotnet publish.</param>
/// <param name="Output">Archive directory; defaults to the module's artifacts/modules.</param>
/// <param name="Rid">Runtime identifier; defaults to the host runtime.</param>
/// <param name="Portable">Publish without a runtime identifier.</param>
/// <param name="Key">ECDSA P-256 private key PEM; defaults to RL_MODULE_SIGNING_KEY.</param>
internal sealed record ModulePackInput(
    [property: Argument("project", required: false, help: "Module directory or .csproj.")]
    string? Project = null,
    [property: Option("--from-publish", help: "Package an already-published directory; skips dotnet publish.",
        Control = ParamControl.Directory)]
    string? FromPublish = null,
    [property: Option("--output", help: "Archive directory; defaults to <module>/artifacts/modules.",
        Effect = ParamEffect.Write)]
    string? Output = null,
    [property: Option("--rid", help: "Runtime identifier; defaults to the host runtime.")]
    string? Rid = null,
    [property: Flag("--portable", help: "Publish without a runtime identifier.")]
    bool Portable = false,
    [property: Option("--key", help: "ECDSA P-256 private key PEM; defaults to RL_MODULE_SIGNING_KEY.",
        Control = ParamControl.File)]
    string? Key = null);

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
[Payload(typeof(ModuleIndexInstallView))]
[Command("re.modules/module.index.install", Summary = "Install a module from a signed index",
    Execution = CommandExecution.LongRunning,
    Description =
        "Resolve the package id and its dependency ranges from a signed index, stage every package, "
        + "inspect the whole set data-only (manifest, trust, revocation, ABI, entry metadata, "
        + "dependencies and file tree) and then move it into the module root. No package code "
        + "executes during the mutation. The highest version in each range wins; existing versions "
        + "are retained as rollback points. The next rl invocation loads the change; a running "
        + "daemon reloads after the current command session.",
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
[Payload(typeof(ModuleRegistryView))]
[Command("re.modules/module.registry.list", Summary = "List modules offered by a registry",
    Execution = CommandExecution.ReadOnly,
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
[Payload(typeof(ModuleRegistryView))]
[Command("re.modules/module.registry.verify", Summary = "Verify a signed module registry",
    Execution = CommandExecution.ReadOnly,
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

/// <summary>Checks every package in one registry source before publication.</summary>
[Payload(typeof(ModuleRegistryCheckView))]
[Command("re.modules/module.registry.check", Summary = "Check registry source packages",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Validate one child registry source before signing or publishing it: every modules/*.json "
        + "entry must have a local package archive whose sha256, manifest id/version/kind, host API, "
        + "dependencies, ABI, provenance and version-6 signature agree. Host-owned assemblies, PDBs, "
        + "XML files and unlisted archives are refused. No package code is loaded.",
    Examples = new[]
    {
        "rl module registry check registries/acme --trust-key keys/publisher-public.pem",
        "rl module registry check ./draft-registry --allow-unsigned",
    })]
internal sealed class ModuleRegistryCheckCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleRegistryCheckInput>(service, "module.registry.check");

/// <summary>Input for <see cref="ModuleRegistryCheckCommand"/>.</summary>
internal sealed record ModuleRegistryCheckInput(
    [property: Argument("directory", help: "Child registry directory with modules/ and packages/.")]
    string Directory,
    [property: Option("--trust-key", help: "Publisher public key (PEM) for package signatures.")]
    string? TrustKey = null,
    [property: Flag("--allow-unsigned", help:
        "Allow unsigned packages for a local draft that will never be published.")]
    bool AllowUnsigned = false);

/// <summary>Installs one registry offer plus required dependencies.</summary>
[Payload(typeof(ModuleRegistryInstallView))]
[Command("re.modules/module.registry.install", Summary = "Install a module from a signed registry",
    Execution = CommandExecution.LongRunning,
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
[Payload(typeof(ModuleRegistryUpdateView))]
[Command("re.modules/module.registry.update", Summary = "Update registry modules to the newest offer",
    Execution = CommandExecution.LongRunning,
    Description =
        "Resolve the newest signed offer for one installed registry-distributed module, or for "
        + "every such module with --all, and run it through the same download, validation, "
        + "backup and rollback path as a registry install. Bundled modules and modules installed "
        + "from a local directory are never replaced; a module already at the newest satisfying "
        + "version is reported as up-to-date. With --all, every installed registry root is "
        + "resolved together and the whole plan commits as one transaction; a conflict or failure "
        + "leaves the profile unchanged.",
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

/// <summary>Writes the current receipt set to the writable root's lockfile.</summary>
[Payload(typeof(ModuleLockView))]
[Command("re.modules/module.lock", Summary = "Write the installed module lockfile",
    Execution = CommandExecution.LongRunning,
    Description =
        "Write modules.lock.json from the receipts under the writable module root, in "
        + "dependency-first order. The lock records exact versions, archive URLs and archive "
        + "SHA-256 values. It is a local, unsigned snapshot; use `rl module restore` to reinstall "
        + "the same archives. Local directory installs remain in the lock but cannot be restored "
        + "until reinstalled from their original path.",
    Examples = new[] { "rl module lock", "rl --json module lock" })]
internal sealed class ModuleLockCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleLockInput>(service, "module.lock");

/// <summary>Input for <see cref="ModuleLockCommand"/>: it takes none.</summary>
internal sealed record ModuleLockInput();

/// <summary>Refreshes the signed official add-on inventory in the foreground. Startup never
/// fetches; this explicit surface verifies the update-key signature and accepts the snapshot
/// through the independent monotonic watermark before a later generation can admit add-ons.</summary>
[Command("re.modules/module.official.refresh", Summary = "Refresh the signed official add-on inventory",
    Execution = CommandExecution.LongRunning,
    Description =
        "Fetch or read the configured signed official add-on snapshot, verify it with the update "
        + "role anchor and accept it into the profile trust cache through the monotonic watermark. "
        + "Startup itself never fetches; missing, corrupt or expired evidence keeps official add-ons "
        + "disabled while bundled modules continue.",
    Examples = new[] { "rl module official refresh" })]
internal sealed class ModuleOfficialRefreshCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleOfficialRefreshInput>(
        service, "module.official.refresh");

/// <summary>Input for <see cref="ModuleOfficialRefreshCommand"/>: it takes none.</summary>
internal sealed record ModuleOfficialRefreshInput();

/// <summary>Restores the exact module set named by a lockfile.</summary>
[Command("re.modules/module.restore", Summary = "Restore modules from a lockfile",
    Execution = CommandExecution.LongRunning,
    Description =
        "Download every archive named by modules.lock.json, verify its whole-archive SHA-256, "
        + "inspect the package set data-only (manifest, trust, revocation, ABI, entry metadata, "
        + "dependencies and file tree), and replace the installed copies in one journaled "
        + "transaction. No package code executes during the mutation. Local directory installs are "
        + "refused because they have no portable archive.",
    Examples = new[]
    {
        "rl module restore",
        "rl module restore --lock ./modules.lock.json",
    })]
internal sealed class ModuleRestoreCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleRestoreInput>(service, "module.restore");

/// <summary>Input for <see cref="ModuleRestoreCommand"/>.</summary>
internal sealed record ModuleRestoreInput(
    [property: Option("--lock", help: "Lockfile path; defaults to <module-root>/modules.lock.json.")]
    string? Lock = null);

/// <summary>Explicitly accepts the current signer for installed module digests after a key
/// rotation. This changes trust history only; it cannot make an invalid signature load.</summary>
[Payload(typeof(ModuleTrustAcceptView))]
[Command("re.modules/module.trust.accept", Summary = "Accept the current signer after a key rotation",
    Execution = CommandExecution.LongRunning,
    Description =
        "Record the current configured module signer against each installed module's actual "
        + "assembly digest in the local trust history. Required after an intentional key rotation; "
        + "an invalid signature or digest is still refused by the loader and audit. Needs --yes.",
    Examples = new[] { "rl module trust accept --yes" })]
internal sealed class ModuleTrustAcceptCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleTrustAcceptInput>(service, "module.trust.accept");

/// <summary>Input for <see cref="ModuleTrustAcceptCommand"/>.</summary>
internal sealed record ModuleTrustAcceptInput(
    [property: Flag("--yes", help: "Confirm the signer change for installed module digests.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

/// <summary>Plans an explicit per-module, per-profile unsandboxed execution grant. The plan binds
/// the exact module identity, digests, signer evidence, platform, profile, current placement policy
/// and grant state; nothing is written until <c>grant --plan-hash ... --yes</c>.</summary>
[Payload(typeof(ModuleUnsandboxedPlanView))]
[Command("re.modules/module.unsandboxed.plan", Summary = "Plan an unsandboxed execution grant",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Read the installed module package data-only and print a deterministic unsandboxed grant "
        + "plan: module id/version, descriptor/tree/package digests, signer evidence, host platform "
        + "RID, profile scope, current modules.placement policy, grant state and current placement, "
        + "risks, plan id/hash and CanApply. force-guest produces a non-applicable plan; host "
        + "release/bundled modules are not eligible. Use 'rl module unsandboxed grant <id> "
        + "--plan-hash <hash> --yes' to apply the reviewed plan.",
    Examples = new[]
    {
        "rl module unsandboxed plan example-game",
        "rl --json module unsandboxed plan example-game",
    })]
internal sealed class ModuleUnsandboxedPlanCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleUnsandboxedPlanInput>(
        service, "module.unsandboxed.plan");

/// <summary>Input for <see cref="ModuleUnsandboxedPlanCommand"/>.</summary>
internal sealed record ModuleUnsandboxedPlanInput(
    [property: Argument("id", help: "Installed module id to plan.")] string Id);

/// <summary>Grants unsandboxed in-process execution after double confirmation with the exact
/// reviewed plan hash and --yes. The grant binds the exact package identity and profile scope; it
/// never bypasses trust, revocation, ABI, platform or admission checks.</summary>
[Payload(typeof(ModuleUnsandboxedMutationView))]
[Command("re.modules/module.unsandboxed.grant", Summary = "Grant explicit unsandboxed execution",
    Execution = CommandExecution.LongRunning,
    Description =
        "Write a durable per-module, per-profile unsandboxed grant after re-planning under the "
        + "mutation lock. Requires the exact --plan-hash printed by 'rl module unsandboxed plan' "
        + "and --yes. A stale plan, mismatched module identity, malformed grant store or "
        + "modules.placement=force-guest is refused with a typed error. A running daemon reloads "
        + "after the command; a new grant is rolled back if that reload fails.",
    Examples = new[]
    {
        "rl module unsandboxed grant example-game --plan-hash <hash> --yes",
    })]
internal sealed class ModuleUnsandboxedGrantCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleUnsandboxedGrantInput>(
        service, "module.unsandboxed.grant");

/// <summary>Input for <see cref="ModuleUnsandboxedGrantCommand"/>.</summary>
internal sealed record ModuleUnsandboxedGrantInput(
    [property: Argument("id", help: "Installed module id to grant.")] string Id,
    [property: Option("--plan-hash", required: true, help:
        "Exact plan hash printed by 'rl module unsandboxed plan'.")]
    string PlanHash,
    [property: Flag("--yes", help:
        "Confirm granting in-process execution to this exact module identity.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

/// <summary>Revokes the active unsandboxed grant for a module id durably and publishes a tombstone;
/// requires --yes and reloads a running daemon.</summary>
[Payload(typeof(ModuleUnsandboxedMutationView))]
[Command("re.modules/module.unsandboxed.revoke", Summary = "Revoke an unsandboxed execution grant",
    Execution = CommandExecution.LongRunning,
    Description =
        "Mark the active unsandboxed grant for a module id revoked, keeping an audited durable "
        + "tombstone in the profile's product store. Requires --yes. A running daemon reloads to "
        + "drop the in-process placement; the revocation stays durable even when the reload is "
        + "deferred.",
    Examples = new[]
    {
        "rl module unsandboxed revoke example-game --yes",
    })]
internal sealed class ModuleUnsandboxedRevokeCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleUnsandboxedRevokeInput>(
        service, "module.unsandboxed.revoke");

/// <summary>Input for <see cref="ModuleUnsandboxedRevokeCommand"/>.</summary>
internal sealed record ModuleUnsandboxedRevokeInput(
    [property: Argument("id", help: "Installed module id whose grant is revoked.")] string Id,
    [property: Flag("--yes", help: "Confirm revoking the unsandboxed grant.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

/// <summary>Prunes rebuildable registry downloads without touching installed modules.</summary>
[Payload(typeof(ModuleCachePruneView))]
[Command("re.modules/module.cache.prune", Summary = "Prune cached module downloads",
    Execution = CommandExecution.LongRunning,
    Description =
        "Remove registry documents and package archives older than --days, retaining the newest "
        + "--keep package archives for offline reinstall. Installed modules, receipts and "
        + "rollback backups are never touched. A deletion needs --yes; --dry-run previews it.",
    Examples = new[]
    {
        "rl module cache prune --dry-run",
        "rl module cache prune --days 30 --keep 10 --yes",
    })]
internal sealed class ModuleCachePruneCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleCachePruneInput>(service, "module.cache.prune");

/// <summary>Input for <see cref="ModuleCachePruneCommand"/>.</summary>
internal sealed record ModuleCachePruneInput(
    [property: Option("--days", help: "Delete cache files older than this many days.")]
    int Days = 30,
    [property: Option("--keep", help: "Always retain the newest N package archives.")]
    int Keep = 20,
    [property: Flag("--dry-run", help: "Report what would be removed without deleting.")]
    bool DryRun = false,
    [property: Flag("--yes", help: "Confirm deleting cached downloads.",
        Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Reviews ignored legacy module folders and moves them out of discovery after explicit
/// confirmation.</summary>
[Payload(typeof(ModuleCleanupView))]
[Command("re.modules/module.cleanup", Summary = "Move ignored legacy module folders out of the user module root",
    Execution = CommandExecution.LongRunning,
    Description =
        "Show module folders the launcher ignored because they are not admitted by the protected "
        + "release inventory or are incompatible. Nothing is changed without --yes. With --yes "
        + "the folders are moved to the hidden .stale backup directory below the module root and "
        + "their receipts are removed; a running daemon reloads after the command session.",
    Examples = new[]
    {
        "rl module cleanup",
        "rl module cleanup --yes",
    })]
internal sealed class ModuleCleanupCommand(IModuleManagement service)
    : ProductCommand<IModuleManagement, ModuleCleanupInput>(service, "module.cleanup");

/// <summary>Input for <see cref="ModuleCleanupCommand"/>.</summary>
internal sealed record ModuleCleanupInput(
    [property: Flag("--yes", help:
        "Confirm moving the ignored module folders to the hidden .stale backup directory.",
        Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Removes an installed module after explicit confirmation.</summary>
[Payload(typeof(ModuleRemoveView))]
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

    /// <summary>Current unsandboxed grant state for this module id when one is recorded, or null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UnsandboxedGrant { get; init; }
}

/// <summary>One module's observed process health, as <c>module list --health</c> reads it.</summary>
internal sealed record ModuleHealthView(
    string ModuleId,
    string State,
    IReadOnlyList<string> Errors,
    IReadOnlyDictionary<string, string> Plugins);

/// <summary>One provider or game-card ownership conflict observed while listing health.</summary>
internal sealed record ModuleConflictView(
    string Source,
    string Key,
    string? Policy,
    string? ExistingOwner,
    string? IncomingOwner,
    string? Reason);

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

    /// <summary>Observed module/plugin health when <c>--health</c> asked for it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ModuleHealthView>? Health { get; init; }

    /// <summary>Provider and game-card ownership conflicts observed for the health snapshot.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ModuleConflictView>? Conflicts { get; init; }

    /// <summary>Why health could not be observed, when no live registry exists or the snapshot
    /// is passive/empty; null when health entries were observed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HealthUnavailable { get; init; }
}

/// <summary>The typed payload of <c>module show</c>. The catalog comes from the manifest audit;
/// no assembly was loaded.</summary>
internal sealed record ModuleShowView(
    ModuleListEntry Module,
    IReadOnlyList<ModuleGameContribution> Games);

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

    /// <summary>Current unsandboxed grant state for this module id when one is recorded, or null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UnsandboxedGrant { get; init; }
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

    /// <summary>All audit warnings, including the trust warning and feed/revocation warnings.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Non-error receipt and lock observations the audit inspected.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}
