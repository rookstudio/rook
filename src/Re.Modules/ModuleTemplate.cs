using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Re.Module.Sdk;

namespace Re.Modules;

/// <summary>One module scaffold request. Paths are resolved against the process working directory;
/// the generated tree is created beneath <see cref="OutputDirectory"/> and is never overwritten.</summary>
public sealed record ModuleTemplateRequest(
    string Name,
    string? Id = null,
    string? Group = null,
    string? OutputDirectory = null,
    string? ContractsProject = null,
    string? ContractsVersion = null,
    string? TestingProject = null,
    string? TestingVersion = null,
    ModuleTemplateKind Template = ModuleTemplateKind.Game,
    string? SdkFeed = null,
    string? AnalyzersProject = null,
    string? AnalyzersVersion = null);

/// <summary>The module shapes the scaffold understands. A game owns one catalog card; an extension
/// contributes commands, providers or another shared capability without inventing a game.</summary>
public enum ModuleTemplateKind
{
    Game,
    Extension,
}

/// <summary>The created tree and the identifiers its tests should assert.</summary>
public sealed record ModuleTemplateResult(
    string Root,
    string Project,
    string TestProject,
    string ModuleId,
    string EntryType,
    string Group,
    IReadOnlyList<string> Files);

/// <summary>Creates a fresh external module from the same SDK shape the in-tree sample uses. The
/// generated project builds and publishes on its own; generated tests run conformance and the real
/// test host, so a scaffold starts with load, command, game status and run coverage.</summary>
public static partial class ModuleTemplate
{
    /// <summary>The host API the generated manifest requires.</summary>
    public const int MinimumHostApi = 5;

    /// <summary>The default contracts package version written when no project reference is supplied.</summary>
    public const string DefaultContractsVersion = "0.1.0-pre";

    /// <summary>Finds a source checkout of <c>Re.Module.Contracts</c> from a launch directory.
    /// A source CLI can use project references even before the SDK package is published; a
    /// packaged release has no checkout and keeps the package path. Roots are searched in order,
    /// then their ancestors, for <c>src/Re.Module.Contracts</c> or
    /// <c>rook-core/src/Re.Module.Contracts</c>.</summary>
    public static string? FindContractsProject(params string[] roots)
    {
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;

            string start;
            try
            {
                start = Path.GetFullPath(root);
            }
            catch (Exception exception) when (exception is ArgumentException
                or NotSupportedException
                or PathTooLongException)
            {
                continue;
            }

            for (var directory = new DirectoryInfo(start); directory is not null;
                 directory = directory.Parent)
            {
                foreach (var candidate in new[]
                {
                    Path.Combine(directory.FullName, "src", "Re.Module.Contracts"),
                    Path.Combine(directory.FullName, "rook-core", "src", "Re.Module.Contracts"),
                })
                {
                    var project = Path.Combine(candidate, "Re.Module.Contracts.csproj");
                    if (File.Exists(project))
                        return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>Finds a local SDK feed beside a launcher or checkout. A packaged release carries
    /// <c>sdk-feed</c> next to <c>rl</c>; a source checkout keeps it under <c>artifacts/sdk-feed</c>.
    /// Returns null when no directory contains a contracts package.</summary>
    public static string? FindSdkFeed(string? version, params string[] roots)
    {
        var pattern = string.IsNullOrWhiteSpace(version)
            ? "Re.Module.Contracts.*.nupkg"
            : $"Re.Module.Contracts.{version}.nupkg";
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;

            string start;
            try
            {
                start = Path.GetFullPath(root);
            }
            catch (Exception exception) when (exception is ArgumentException
                or NotSupportedException
                or PathTooLongException)
            {
                continue;
            }

            for (var directory = new DirectoryInfo(start); directory is not null;
                 directory = directory.Parent)
            {
                foreach (var candidate in new[]
                {
                    Path.Combine(directory.FullName, "sdk-feed"),
                    Path.Combine(directory.FullName, "artifacts", "sdk-feed"),
                })
                {
                    if (!Directory.Exists(candidate))
                        continue;
                    if (Directory.EnumerateFiles(candidate, pattern).Any())
                    {
                        return candidate;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Creates the scaffold. A non-empty target directory is an error rather than a
    /// merge, so a typo cannot overwrite a module.</summary>
    public static ModuleTemplateResult Create(ModuleTemplateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var name = request.Name?.Trim() ?? string.Empty;
        ValidateName(name);
        var id = string.IsNullOrWhiteSpace(request.Id)
            ? DefaultId(name)
            : request.Id.Trim();
        ValidateId(id);

        var group = string.IsNullOrWhiteSpace(request.Group)
            ? DefaultGroup(id)
            : request.Group.Trim();
        ValidateGroup(group);

        var className = ClassName(name[(name.LastIndexOf('.') + 1)..]);
        var entryType = $"{name}.{className}";
        var output = Path.GetFullPath(
            string.IsNullOrWhiteSpace(request.OutputDirectory)
                ? Directory.GetCurrentDirectory()
                : request.OutputDirectory);
        var root = Path.Combine(output, name);
        if (Directory.Exists(root) || File.Exists(root))
        {
            throw new IOException(
                $"Target '{root}' already exists. Choose a different name or remove it first.");
        }

        var contractsReference = Reference(
            "Re.Module.Contracts",
            request.ContractsProject,
            request.ContractsVersion ?? DefaultContractsVersion,
            root);
        var contractReferences = ContractProjectReferences(request.ContractsProject, root);
        // A contracts project in the SDK checkout almost always has its test host beside it. Infer
        // that sibling so the documented --contracts-project path also produces the host test;
        // an explicit package version or testing project still wins.
        var testingProject = request.TestingProject;
        if (string.IsNullOrWhiteSpace(testingProject)
            && string.IsNullOrWhiteSpace(request.TestingVersion))
        {
            testingProject = SiblingProject(request.ContractsProject, "Re.Module.Testing");
        }
        var includeHostTests = !string.IsNullOrWhiteSpace(testingProject)
            || !string.IsNullOrWhiteSpace(request.TestingVersion);
        var testRoot = Path.Combine(root, "tests", $"{name}.Tests");
        var testingReference = includeHostTests
            ? Reference("Re.Module.Testing", testingProject, request.TestingVersion!, testRoot)
            : string.Empty;
        var hostProject = testingProject is null ? null : SiblingProject(testingProject, "Re.Host");
        var hostReference = hostProject is null
            ? string.Empty
            : Reference("Re.Host", hostProject, string.Empty, testRoot);

        var analyzersBlock = AnalyzersBlock(
            request.AnalyzersProject,
            request.ContractsProject,
            request.AnalyzersVersion ?? request.ContractsVersion ?? DefaultContractsVersion,
            root);
        var game = request.Template == ModuleTemplateKind.Game;
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Path.Combine(root, $"{name}.csproj")] =
                ProjectFile(name, contractsReference, contractReferences, analyzersBlock),
            [Path.Combine(root, "module.json")] = game
                ? GameManifest(name, id, entryType, group)
                : ExtensionManifest(name, id, entryType, group),
            [Path.Combine(root, $"{className}.cs")] = game
                ? GameModuleSource(name, className, id, group)
                : ExtensionModuleSource(name, className, id, group),
            [Path.Combine(root, "README.md")] = game
                ? GameReadme(name, id, group)
                : ExtensionReadme(name, className, id, group),
            [Path.Combine(root, "AGENTS.md")] = AgentsContract(name, id, group, game),
            [Path.Combine(root, "tests", $"{name}.Tests", $"{name}.Tests.csproj")] =
                TestProjectFile(
                    name,
                    Path.Combine("..", "..", $"{name}.csproj"),
                    testingReference,
                    hostReference),
            [Path.Combine(root, "tests", $"{name}.Tests", "ModuleTests.cs")] = game
                ? GameTestSource(name, className, id, group)
                : ExtensionTestSource(name, className, id, group),
        };
        if (!game)
        {
            var stem = className[..^"Module".Length];
            files[Path.Combine(root, $"{stem}Contract.cs")] =
                ExtensionContractSource(name, className, id);
        }
        if (includeHostTests)
        {
            files[Path.Combine(root, "tests", $"{name}.Tests", "ModuleHostTests.cs")] = game
                ? GameHostTestSource(name, className, id, group)
                : ExtensionHostTestSource(name, className, id, group);
        }
        if (!string.IsNullOrWhiteSpace(request.SdkFeed))
        {
            files[Path.Combine(root, "nuget.config")] = NuGetConfig(request.SdkFeed!);
        }

        Directory.CreateDirectory(root);
        try
        {
            foreach (var (path, content) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content, new UTF8Encoding(false));
            }
        }
        catch
        {
            TryDelete(root);
            throw;
        }

        return new ModuleTemplateResult(
            root,
            Path.Combine(root, $"{name}.csproj"),
            Path.Combine(root, "tests", $"{name}.Tests", $"{name}.Tests.csproj"),
            id,
            entryType,
            group,
            files.Keys.Order(StringComparer.Ordinal).ToArray());
    }

    private static string AgentsContract(string name, string id, string group, bool game)
    {
        var kind = game ? "game" : "extension";
        return $$"""
        # Agent contract: {{name}}

        This tree is a Rook {{kind}} module (`{{id}}`, command root
        `{{group}}`). It is not a launcher, installer, account store, content database or UI.

        ## Non-negotiables

        - Reuse the host seams in `Re.Module.Contracts`; do not reimplement install, launch,
          account persistence, content deployment or game UI inside this module. Privileged
          effects (launch/process, content deploy, accounts/session material, HTTP and selected
          files) stay host-owned for both in-process and guest placement.
        - Do not add a game name to shared platform code, `rook/`, `rook-core/` or
          `Re.Module.Sdk`. A base change is a separate reviewed change.
        - Keep `distribution: "registry"`, schema 5 and `minHostApi: {{MinimumHostApi}}`.
        - Register commands only under `{{group}}`; do not claim another module's root.
        - Every game module, official or third-party, uses the same `ILauncherModule`,
          `IModuleConfiguration`, `IPluginBuilder` and host seams. Official status changes
          admission, trust and placement only; there is no official-only API model. You have the
          full configuration surface here: `AddPlugin`, `AddGame`, `AddAccountProvider`,
          `AddShareGame`, `AddContentSortProvider`, `AddLaunchExtension`, `AddStoreIntegration`,
          `AddDoctorProbe` and daemon-handler registration (plus contract-lane extension points; see docs/module-sdk.md).
        - Placement is host policy (`modules.placement`, env `RL_MODULE_PLACEMENT`), never a
          module or manifest choice. Default `official-guest` runs modules carrying
          `sandbox.grants.json` in the Linux x86-64 guest when available and all others
          in-process; `official-in-process` runs official add-ons in-process; `in-process`
          disables the guest sandbox for every admitted module; `force-guest` requires signed
          grants for every module and refuses with no in-process fallback. The module is
          shipped without `sandbox.grants.json` on purpose: it starts in-process with the full
          API and no extra approval. Add `sandbox.grants.json` only when you are ready to make
          the module guest-compatible and want guest placement. Keep its nouns explicit
          (`state`, `cache`, `roots`, `origins`, `credentials`, `launchables`, `endpoints`,
          `exports`, no wildcards): it is a signed capability declaration, not an authority
          grant, and the host resolves its values and applies consent. Guest placement supports
          commands, games/status, doctor probes, content-sort, share, netplay, server-browser,
          attachments, launch extensions, vocabulary, plugin exports and bounded contract-lane
          extension points; account providers, store integrations and daemon handlers run only
          in-process (do not ship grants for a module that needs them).
        - Use host seams for privileged effects: bounded launch arguments, host-owned account
          launch handles (`IAccountLaunchWorkflow`), `IExternalHandoff`,
          `ISelectedFileAccess`, `IImportStaging`, HTTP credential bindings and host-owned
          contribution proxies. Define or contribute extension points through the contract lane
          (`DefineExtensionPoint(ExtensionPointContractDeclaration, …)` / `Contribute(...,
          ExtensionContractContribution, …)` with bounded strict JSON operations); legacy CLR
          live extension points (`DefineExtensionPoint<T>`/`Contribute<T>`) remain in-process
          only. See `docs/module-sdk.md` in the Rook repository for the full guide and examples
          (including `samples/Re.Sample.ExternalModule`).
        - A test must prove the conformance surface and at least one host journey. A refusal path
          is part of the behavior, not an afterthought.
        - Never commit a secret or a machine path. A generated `nuget.config` points at the
          local SDK feed for development; replace or exclude it before publishing the source.
        - Keep the build-only `Re.Module.Analyzers` reference. Fix `ROOK1001`, `ROOK1002`,
          `ROOK1010` and the `ROOK0001` host-reference check instead of disabling analyzers; a
          deliberate single-rule suppression belongs in `.editorconfig`.
        - If a seam is missing, record it in `ROOK-FRICTION.md`; do not copy platform code here.

        ## Workflow

        ```bash
        rl module check . --tests --load
        rl module pack . --key publisher.pem
        rl module verify artifacts/modules/{{id}}-1.0.0.tar.gz \
          --trust-key publisher-public.pem --trust-mode pinned
        ```

        With the devkit:

        ```bash
        tools/rook check . --tests --load
        tools/rook dev . -- --json commands
        tools/rook audit . --publish --sign publisher.pem --trust-key publisher-public.pem
        ```

        ## Done means

        - `rl module check --tests --load` passes.
        - `tools/rook audit` reports zero hard failures.
        - The package is signed and `rl module verify` passes pinned.
        - The README names the trust anchor and the install command.
        - No host-owned DLL, PDB, XML, secret or absolute path is in the package.

        """;
    }

    private static string[] ValidateName(string name)
    {
        if (name.Length == 0)
            throw new ArgumentException("A module name is required.", nameof(name));

        var segments = name.Split('.');
        foreach (var segment in segments)
        {
            if (!Identifier().IsMatch(segment) || Keywords.Contains(segment))
            {
                throw new ArgumentException(
                    $"'{name}' is not a valid C# namespace. Use dot-separated identifiers, for "
                    + "example 'Acme.Game'.",
                    nameof(name));
            }
        }
        return segments;
    }

    private static void ValidateId(string id)
    {
        if (!ModuleId().IsMatch(id))
        {
            throw new ArgumentException(
                "Module id must be 1-64 ASCII letters, digits, '-', '_' or '.', starting with a "
                + "letter or digit.",
                nameof(id));
        }
    }

    private static void ValidateGroup(string group)
    {
        if (!GroupId().IsMatch(group))
        {
            throw new ArgumentException(
                "Command group must start with a lowercase letter and contain only lowercase "
                + "letters, digits or '-'.",
                nameof(group));
        }
    }

    private static string DefaultId(string name) =>
        name.Replace('.', '-').Replace('_', '-').ToLowerInvariant();

    /// <summary>A command root owned by this module, not the last namespace segment: every
    /// <c>Vendor.Game</c> scaffold would otherwise claim <c>game</c> and collide with the next
    /// module. The module id is already unique on the host.</summary>
    private static string DefaultGroup(string id)
    {
        var chars = id
            .Select(ch => char.IsAsciiLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : '-')
            .ToArray();
        var value = new string(chars).Trim('-');
        if (value.Length == 0 || !char.IsAsciiLetter(value[0]))
            value = "module-" + value;
        return value;
    }

    /// <summary>Finds <c>Re.Module.Testing</c> beside a supplied contracts project, if present.
    /// The path is only inferred from a local project; a package version stays package-only.</summary>
    private static string? SiblingProject(string? project, string packageId)
    {
        if (string.IsNullOrWhiteSpace(project))
            return null;

        var path = Path.GetFullPath(project);
        var directory = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
            return null;
        var parent = Path.GetDirectoryName(directory);
        if (string.IsNullOrEmpty(parent))
            return null;
        var candidate = Path.Combine(parent, packageId);
        return File.Exists(Path.Combine(candidate, packageId + ".csproj"))
            ? candidate
            : null;
    }

    /// <summary>The opt-in analyzer is build-only. A source checkout uses the sibling project so
    /// the scaffold needs no feed; a package consumer gets one <c>PackageReference</c> whose
    /// assets are analyzers and build only. A contracts project without the analyzer sibling
    /// (an older checkout) omits the reference rather than emitting a package restore that has no
    /// configured feed.</summary>
    private static string AnalyzersBlock(
        string? project,
        string? contractsProject,
        string analyzerVersion,
        string relativeTo)
    {
        var analyzerProject = project;
        if (string.IsNullOrWhiteSpace(analyzerProject)
            && !string.IsNullOrWhiteSpace(contractsProject))
        {
            analyzerProject = SiblingProject(contractsProject, "Re.Module.Analyzers");
        }

        if (!string.IsNullOrWhiteSpace(analyzerProject))
        {
            var path = Path.GetFullPath(analyzerProject);
            if (Directory.Exists(path))
                path = Path.Combine(path, "Re.Module.Analyzers.csproj");
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(
                    "Project reference for Re.Module.Analyzers was not found.", path);
            }

            var relative = Path.GetRelativePath(relativeTo, path).Replace('\\', '/');
            var targets = Path.GetDirectoryName(relative)!
                    .Replace('\\', '/') + "/Re.Module.Analyzers.targets";
            return $$"""
            <ItemGroup>
              <ProjectReference Include="{{Xml(relative)}}"
                                OutputItemType="Analyzer"
                                ReferenceOutputAssembly="false" />
            </ItemGroup>
            <Import Project="{{Xml(targets)}}" Condition="Exists('{{Xml(targets)}}')" />
            """;
        }

        if (!string.IsNullOrWhiteSpace(contractsProject))
            return string.Empty;

        return $$"""
        <ItemGroup>
          <PackageReference Include="Re.Module.Analyzers" Version="{{Xml(analyzerVersion)}}"
                            PrivateAssets="all"
                            IncludeAssets="runtime; build; native; contentfiles; analyzers" />
        </ItemGroup>
        """;
    }

    private static string ClassName(string lastSegment) =>
        lastSegment.EndsWith("Module", StringComparison.Ordinal)
            ? lastSegment
            : lastSegment + "Module";

    private static string ProjectFile(
        string name,
        string contractsReference,
        string contractReferences,
        string analyzersBlock) =>
        $$"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <Nullable>enable</Nullable>
            <ImplicitUsings>enable</ImplicitUsings>
            <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
            <AnalysisLevel>latest</AnalysisLevel>
            <AssemblyName>{{name}}</AssemblyName>
            <RootNamespace>{{name}}</RootNamespace>
            <IsPackable>false</IsPackable>
          </PropertyGroup>
          <ItemGroup>
            {{contractsReference}}
            {{contractReferences}}
          </ItemGroup>
          {{analyzersBlock}}
          <ItemGroup>
            <Compile Remove="tests/**/*.cs" />
            <None Include="module.json" CopyToOutputDirectory="PreserveNewest" />
            <None Include="sandbox.grants.json" Condition="Exists('sandbox.grants.json')"
                  CopyToOutputDirectory="PreserveNewest" />
          </ItemGroup>
        </Project>
        """;

    private static string TestProjectFile(
        string name,
        string moduleReference,
        string testingReference,
        string hostReference) =>
        $$"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <Nullable>enable</Nullable>
            <ImplicitUsings>enable</ImplicitUsings>
            <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
            <AnalysisLevel>latest</AnalysisLevel>
            <IsPackable>false</IsPackable>
          </PropertyGroup>
          <ItemGroup>
            <ProjectReference Include="{{moduleReference}}" />
            {{testingReference}}
            {{hostReference}}
          </ItemGroup>
          <ItemGroup>
            <PackageReference Include="xunit" Version="2.4.2" />
            <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4">
              <PrivateAssets>all</PrivateAssets>
              <IncludeAssets>runtime; build; native; contentfiles; analyzers</IncludeAssets>
            </PackageReference>
            <PackageReference Include="FluentAssertions" Version="7.1.0" />
            <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
            <PackageReference Include="coverlet.collector" Version="6.0.4">
              <PrivateAssets>all</PrivateAssets>
              <IncludeAssets>runtime; build; native; contentfiles; analyzers</IncludeAssets>
            </PackageReference>
          </ItemGroup>
        </Project>
        """;

    private static string GameManifest(string name, string id, string entryType, string group) =>
        $$"""
        {
          "schemaVersion": {{ModuleManifest.CurrentSchemaVersion}},
          "packageFormat": {{ModuleManifest.CurrentPackageFormat}},
          "kind": "game",
          "distribution": "registry",
          "execution": "in-process",
          "id": "{{id}}",
          "version": "1.0.0",
          "assembly": "{{name}}.dll",
          "entry": "{{entryType}}",
          "minHostApi": {{MinimumHostApi}},
          "permissions": [],
          "settings": [],
          "capabilities": ["example:hello"],
          "contributes": {
            "games": [
              { "id": "eco:{{id}}", "name": "{{name}}", "roots": ["{{group}}"] }
            ]
          }
        }
        """;


    private static string ExtensionManifest(string name, string id, string entryType, string group) =>
        $$"""
        {
          "schemaVersion": {{ModuleManifest.CurrentSchemaVersion}},
          "packageFormat": {{ModuleManifest.CurrentPackageFormat}},
          "kind": "extension",
          "distribution": "registry",
          "execution": "in-process",
          "id": "{{id}}",
          "version": "1.0.0",
          "assembly": "{{name}}.dll",
          "entry": "{{entryType}}",
          "minHostApi": {{MinimumHostApi}},
          "contributes": {
            "commandRoots": ["{{group}}"]
          },
          "permissions": [],
          "settings": [],
          "capabilities": ["example:hello"]
        }
        """;

    private static string GameModuleSource(string name, string className, string id, string group)
    {
        var stem = className[..^"Module".Length];
        var operations = $"I{stem}Operations";
        var pluginId = "re." + id;
        return $$"""
        using Re.Abi;
        using Re.Contracts.Commands;
        using Re.Module.Sdk;
        using Re.Product;

        [assembly: LauncherModuleContract(ModuleContract.Version)]

        namespace {{name}};

        /// <summary>A generated external module. Replace the example command with the game's own
        /// use cases; keep the module identity and contract stamp. Use host-owned seams and the
        /// contract extension-point lane instead of performing privileged effects directly.</summary>
        public sealed class {{className}} : ILauncherModule
        {
            /// <inheritdoc />
            public string Id => "{{id}}";

            /// <inheritdoc />
            public IReadOnlyList<ModuleCommandGroup> Groups =>
            [
                new("{{group}}", "{{name}} commands", 500),
            ];

            /// <inheritdoc />
            public void Configure(IModuleConfiguration builder)
            {
                builder.AddGame(new {{stem}}GameStatus());
                builder.AddPlugin(new PluginId("{{pluginId}}"), new {{stem}}Plugin());
            }
        }

        internal sealed class {{stem}}GameStatus : IGameStatus
        {
            public string Id => "eco:{{id}}";

            public string DisplayName => "{{name}}";

            public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
                Task.FromResult(new GameStatus(
                    Id,
                    DisplayName,
                    true,
                    "{{name}} is loaded",
                    [new ReadinessStep("Module loaded", true, null)]));
        }

        internal sealed class {{stem}}Plugin : IPlugin
        {
            public void Configure(IPluginBuilder builder)
            {
                builder.Export<{{operations}}>(_ => new {{stem}}Operations());
                builder.AddCommand<HelloCommand, HelloInput, ProductCommandResult>();
            }

            public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
                Task.CompletedTask;

            public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
        }

        /// <summary>The module's use cases. Replace this example with game-specific operations.</summary>
        internal interface {{operations}} : IProductOperations;

        internal sealed class {{stem}}Operations : {{operations}}
        {
            public Task<ProductCommandResult> ExecuteAsync(
                string operation, object input, IExecutionContext context, CancellationToken ct)
            {
                var request = (HelloInput)input;
                return Task.FromResult(ProductCommandResult.Success(
                    "Greeting",
                    $"Hello, {request.Name} from {{id}}."));
            }
        }

        /// <summary>An example command; remove it when the module has real use cases.</summary>
        [Command("re.product/{{group}}.hello", Summary = "Say hello from {{name}}",
            Examples = new[] { "rl {{group}} hello world" })]
        internal sealed class HelloCommand({{operations}} service)
            : ProductCommand<{{operations}}, HelloInput>(service, "{{group}}.hello");

        /// <summary>Input for the generated hello command.</summary>
        internal sealed record HelloInput(
            [property: Argument("name", help: "Name to greet.")] string Name);
        """;
    }


    private static string ExtensionModuleSource(string name, string className, string id, string group)
    {
        var stem = className[..^"Module".Length];
        var operations = $"I{stem}Operations";
        var pluginId = "re." + id;
        return $$"""
        using Re.Abi;
        using Re.Contracts.Commands;
        using Re.Module.Sdk;
        using Re.Product;

        [assembly: LauncherModuleContract(ModuleContract.Version)]

        namespace {{name}};

        /// <summary>A generated external extension. It contributes one command, one example contract
        /// extension point and no game card; replace the example with the shared capability.</summary>
        public sealed class {{className}} : ILauncherModule
        {
            /// <inheritdoc />
            public string Id => "{{id}}";

            /// <inheritdoc />
            public IReadOnlyList<ModuleCommandGroup> Groups =>
            [
                new("{{group}}", "{{name}} commands", 500),
            ];

            /// <inheritdoc />
            public void Configure(IModuleConfiguration builder)
            {
                builder.AddPlugin(new PluginId("{{pluginId}}"), new {{stem}}Plugin());
            }
        }

        internal sealed class {{stem}}Plugin : IPlugin
        {
            public void Configure(IPluginBuilder builder)
            {
                // Point owner: declare the opaque contract point and policy.
                builder.DefineExtensionPoint(
                    {{stem}}Contract.Declaration,
                    {{stem}}Contract.Policy);
                // Provider: contribute a bounded strict JSON operation handler.
                builder.Contribute(
                    {{stem}}Contract.Id,
                    new ExtensionContractContribution(
                        {{stem}}Contract.Descriptor,
                        {{stem}}Contract.HandleAsync),
                    new ContributionMeta(0, "Example contract provider") { Id = "example-provider" });
                builder.Export<{{operations}}>(_ => new {{stem}}Operations());
                builder.AddCommand<HelloCommand, HelloInput, ProductCommandResult>();
            }

            public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
                Task.CompletedTask;

            public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
        }

        /// <summary>The module's use cases. Replace this example with the shared capability.</summary>
        internal interface {{operations}} : IProductOperations;

        internal sealed class {{stem}}Operations : {{operations}}
        {
            public Task<ProductCommandResult> ExecuteAsync(
                string operation, object input, IExecutionContext context, CancellationToken ct)
            {
                var request = (HelloInput)input;
                return Task.FromResult(ProductCommandResult.Success(
                    "Greeting",
                    $"Hello, {request.Name} from {{id}}."));
            }
        }

        /// <summary>An example command; remove it when the extension has real use cases.</summary>
        [Command("re.product/{{group}}.hello", Summary = "Say hello from {{name}}",
            Examples = new[] { "rl {{group}} hello world" })]
        internal sealed class HelloCommand({{operations}} service)
            : ProductCommand<{{operations}}, HelloInput>(service, "{{group}}.hello");

        /// <summary>Input for the generated hello command.</summary>
        internal sealed record HelloInput(
            [property: Argument("name", help: "Name to greet.")] string Name);
        """;
    }

    /// <summary>The generated contract-lane example: an opaque point declaration plus a bounded
    /// strict JSON operation handler. It uses only the public contracts carried by
    /// <c>Re.Module.Contracts</c> and never references host internals.</summary>
    private static string ExtensionContractSource(string name, string className, string id)
    {
        var stem = className[..^"Module".Length];
        return $$"""
        using System.Text.Json;
        using Re.Abi;

        namespace {{name}};

        /// <summary>The example contract extension point. Point, contract and operation ids are
        /// opaque to the host; keep them stable and versioned when the contract shape changes.
        /// Replace the example declaration and handler with the shared capability.</summary>
        public static class {{stem}}Contract
        {
            /// <summary>Stable point id; the version suffix is part of the contract.</summary>
            public static readonly ExtensionPointId Id = new("{{id}}/example@1");

            /// <summary>The versioned contract this point serves.</summary>
            public static readonly ExtensionPointContract Contract = new(
                Id,
                "{{id}}/example-contract@1",
                Version: 1,
                Digest: null);

            /// <summary>The example operation that echoes one strict JSON object back.</summary>
            public const string EchoOperation = "echo";

            /// <summary>The bounded operation set this point exposes.</summary>
            public static readonly IReadOnlyList<string> Operations = [EchoOperation];

            /// <summary>The declaration the owning plugin registers for this point.</summary>
            public static ExtensionPointContractDeclaration Declaration => new(Contract, Operations);

            /// <summary>Many providers, priority order, unsigned so third-party packages can
            /// contribute. Every operation crosses as bounded strict JSON.</summary>
            public static readonly ExtensionPointPolicy Policy = new(
                Cardinality.Many,
                Ordering.Priority,
                OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Unsigned,
                Wire: WireMode.Serializable);

            /// <summary>The strict JSON object descriptor this contribution advertises.</summary>
            public const string Descriptor = "{\"name\":\"{{id}}\",\"kind\":\"example\"}";

            private static readonly JsonDocumentOptions StrictJson = new()
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 32,
            };

            /// <summary>Handles one declared operation with bounded strict JSON. Replace this
            /// example with the capability's real operations and stable failure codes.</summary>
            public static ValueTask<ExtensionOperationReply> HandleAsync(
                string operation,
                ReadOnlyMemory<byte> request,
                CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                if (!string.Equals(operation, EchoOperation, StringComparison.Ordinal))
                {
                    return ValueTask.FromResult(ExtensionOperationReply.Failure(
                        "extension.operation-unknown",
                        "The operation is not declared by this contract."));
                }
                if (request.Length > ExtensionContractRules.MaxRequestBytes)
                {
                    return ValueTask.FromResult(ExtensionOperationReply.Failure(
                        "example.request-too-large",
                        "The request exceeds the contract byte budget."));
                }
                try
                {
                    using var document = JsonDocument.Parse(request, StrictJson);
                    if (document.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        return ValueTask.FromResult(ExtensionOperationReply.Failure(
                            "example.request-invalid",
                            "The request must be a JSON object."));
                    }
                }
                catch (JsonException)
                {
                    return ValueTask.FromResult(ExtensionOperationReply.Failure(
                        "example.request-invalid",
                        "The request is not valid strict JSON."));
                }
                return ValueTask.FromResult(ExtensionOperationReply.Success(request));
            }
        }
        """;
    }

    private static string GameReadme(string name, string id, string group) =>
        $$"""
        # {{name}}

        Generated external module for Rook. The module id is `{{id}}` and the command root is
        `{{group}}`. It implements `ILauncherModule`, contributes game status and one example product
        command, and has no reference to the launcher app or GUI. The manifest uses schema 5 (package format 2, signature version 6) and
        declares the game catalog entry `eco:{{id}}`; keep those aligned with `GameStatus.Id`.

        All game modules, official and third-party, use one authoring and integration model and
        the same `IModuleConfiguration` API; there is no official-only API model. Official status
        changes admission, trust and placement only. Privileged effects (launch/process, content
        deploy, accounts/session material, HTTP and selected files) stay host-owned through the
        same seams whether the host runs the module in-process or in the guest.

        Placement is host policy (`modules.placement`, overridden by `RL_MODULE_PLACEMENT`):
        `official-guest` (default) runs modules carrying `sandbox.grants.json` in the Linux
        x86-64 guest when available and all others in-process; `official-in-process` runs
        official add-ons in-process; `in-process` disables the guest sandbox for every admitted
        module; `force-guest` requires signed grants for every module and refuses with no
        in-process fallback. This scaffold deliberately ships no `sandbox.grants.json`: it
        starts in-process with the full API and no extra approval. Add `sandbox.grants.json`
        only when the module is ready for guest placement and guest acceptance. It is a signed
        capability declaration (nouns `state`, `cache`, `roots`, `origins`, `credentials`,
        `launchables`, `endpoints`, `exports`, no wildcards), not an authority or placement
        switch. Guest placement supports commands, games/status, doctor probes, content-sort,
        share, netplay, server-browser, attachments, launch extensions, vocabulary, plugin
        exports and bounded contract-lane extension points; account providers, store
        integrations and daemon handlers remain in-process only.

        Use the generic host seams: bounded launch arguments, host-owned account launch material
        handles (`IAccountLaunchWorkflow`), `IExternalHandoff`, `ISelectedFileAccess`,
        `IImportStaging`, HTTP credential bindings and host-owned contribution proxies. Define
        or contribute extension points through the contract lane (`DefineExtensionPoint` /
        `Contribute` with bounded strict JSON operations); legacy CLR live extension points
        remain in-process only. The dangerous per-module unsandboxed opt-in exists only through
        explicit host plan/consent (`rl module unsandboxed plan|grant|revoke`, typed API or the
        desktop Modules screen), is marked UNSANDBOXED, and is not a scaffold default.

        ## Build and test

        ```bash
        dotnet build {{name}}.csproj
        dotnet test tests/{{name}}.Tests/{{name}}.Tests.csproj
        ```

        The test project starts with `ModuleConformance.Inspect`. When `Re.Module.Testing` is
        supplied, or inferred beside a local `Re.Module.Contracts` project, it also adds a host test
        that loads the module, lists commands and runs the example end to end.

        The module project carries the opt-in `Re.Module.Analyzers` reference as a build-only
        analyzer. `ROOK1001` (a registered command without `[Command]`), `ROOK1002` (a malformed
        command id) and `ROOK1010` (a missing or mismatched module contract stamp) are compile
        errors; `ROOK0001` rejects a direct reference to a launcher host assembly. Fix the
        declaration instead of disabling analyzers; a deliberate single-rule suppression belongs
        in `.editorconfig` as `dotnet_diagnostic.ROOK1001.severity = none`.

        ## Publish and install

        ```bash
        dotnet publish {{name}}.csproj -c Release -r linux-x64 --self-contained false -o publish
        rl module verify ./publish
        rl module install ./publish
        ```

        The next `rl` invocation admits the module; a running daemon reloads after the current
        command session. Contract 5 accepts only `in-process` as the manifest execution
        declaration; placement is host policy (`modules.placement`), not a manifest or module
        choice. Without `sandbox.grants.json` the module runs in-process under the default
        policy; add grants for guest placement or set `modules.placement=force-guest` to require
        sandboxing. An explicit per-module unsandboxed opt-in is available through host CLI/API
        (`rl module unsandboxed plan|grant|revoke`), the desktop Modules screen, and is marked
        UNSANDBOXED. The manifest is unsigned by default. To distribute it under pinned trust,
        add the canonical v6 descriptor signature and files as described in
        `docs/module-sdk.md`.

        ## Next steps

        - Replace the example command and service with the game's own product operations.
        - Keep the module id and `[assembly: LauncherModuleContract(ModuleContract.Version)]`.
        - Add real acceptance tests for install, launch and failure paths; conformance proves shape,
          not behavior.
        - Remove the example game status contribution only after contributing real game status.
        """;


    private static string ExtensionReadme(string name, string className, string id, string group)
    {
        var stem = className[..^"Module".Length];
        return $$"""
        # {{name}}

        Generated external extension for Rook. The module id is `{{id}}` and the command root is
        `{{group}}`. It implements `ILauncherModule`, contributes one example product command and
        no game card, and has no reference to the launcher app or GUI. The manifest uses schema 5 (package format 2, signature version 6),
        `kind: "extension"` and no `contributes.games` block.

        Extensions share the module authoring and integration model and the full
        `IModuleConfiguration` API with official modules; there is no official-only API model.
        `AddAccountProvider`, `AddStoreIntegration`, daemon-handler registration, `AddGame`,
        `AddShareGame`, `AddContentSortProvider`, `AddLaunchExtension`, `AddDoctorProbe` and
        plugins all work in-process. Privileged effects (launch/process, content deploy,
        accounts/session material, HTTP and selected files) stay host-owned through the same
        seams whether the host runs in-process or in the guest.

        Placement is host policy (`modules.placement`, overridden by `RL_MODULE_PLACEMENT`):
        `official-guest` (default) runs modules carrying `sandbox.grants.json` in the Linux
        x86-64 guest when available and all others in-process; `official-in-process` runs
        official add-ons in-process; `in-process` disables the guest sandbox for every admitted
        module; `force-guest` requires signed grants for every module and refuses with no
        in-process fallback. This scaffold deliberately ships no `sandbox.grants.json`: it
        starts in-process with the full API and no extra approval. Add `sandbox.grants.json`
        only when the extension is ready for guest placement (commands, plugins, doctor probes,
        content-sort, share, netplay, server-browser, attachments, launch extensions,
        vocabulary, plugin exports and contract-lane points). `accountProvider`,
        `storeIntegration` and `daemonHandler` are in-process-only: do not ship grants for an
        extension that registers them. Grants are a signed capability declaration (nouns
        `state`, `cache`, `roots`, `origins`, `credentials`, `launchables`, `endpoints`,
        `exports`, no wildcards), not an authority or placement switch.

        Use the generic host seams: bounded launch arguments, host-owned account launch material
        handles (`IAccountLaunchWorkflow`), `IExternalHandoff`, `ISelectedFileAccess`,
        `IImportStaging`, HTTP credential bindings and host-owned contribution proxies. Define
        or contribute extension points through the contract lane (`DefineExtensionPoint` /
        `Contribute` with bounded strict JSON operations); legacy CLR live extension points
        remain in-process only. The dangerous per-module unsandboxed opt-in exists only through
        explicit host plan/consent (`rl module unsandboxed plan|grant|revoke`, typed API or the
        desktop Modules screen), is marked UNSANDBOXED, and is not a scaffold default.

        ## Contract extension point

        The generated `{{stem}}Contract.cs` is a minimal example of the generic contract
        extension-point lane. The plugin declares an opaque point with
        `DefineExtensionPoint({{stem}}Contract.Declaration, {{stem}}Contract.Policy)` and
        contributes a handler with `Contribute(pointId, new ExtensionContractContribution(...),
        new ContributionMeta { Id = "example-provider" })`. The handler receives bounded strict
        UTF-8 JSON and returns `ExtensionOperationReply` with a bounded strict JSON object (or a
        stable error code). Point, contract and operation ids are opaque to the host; keep them
        stable and version the contract when the payload changes.

        A consumer resolves the point and invokes a declared operation through
        `IExtensionContractRuntime` (`Resolve` / `TryResolve` / `InvokeAsync(point, contributionId,
        operation, requestBytes)`), as the generated host test does. The contract lane works for
        in-process and guest modules and uses only types carried by `Re.Module.Contracts`; legacy
        CLR `DefineExtensionPoint<T>` / `Contribute<T>` points remain in-process only.

        ## Build and test

        ```bash
        dotnet build {{name}}.csproj
        dotnet test tests/{{name}}.Tests/{{name}}.Tests.csproj
        ```

        The test project starts with `ModuleConformance.Inspect`. When `Re.Module.Testing` is
        supplied, or inferred beside a local `Re.Module.Contracts` project, it also adds a host test
        that loads the module, lists commands, runs the example end to end and invokes the example
        contract point through `IExtensionContractRuntime`.

        The module project carries the opt-in `Re.Module.Analyzers` reference as a build-only
        analyzer. `ROOK1001` (a registered command without `[Command]`), `ROOK1002` (a malformed
        command id) and `ROOK1010` (a missing or mismatched module contract stamp) are compile
        errors; `ROOK0001` rejects a direct reference to a launcher host assembly. Fix the
        declaration instead of disabling analyzers; a deliberate single-rule suppression belongs
        in `.editorconfig` as `dotnet_diagnostic.ROOK1001.severity = none`.

        ## Publish and install

        ```bash
        rl module check . --tests --load
        rl module pack . --key publisher.pem
        rl module install ./artifacts/modules/{{id}}-1.0.0.tar.gz
        ```

        The next `rl` invocation admits the module; a running daemon reloads after the current
        command session. Placement follows host policy (`modules.placement`), not the manifest or
        module code. Without `sandbox.grants.json` the extension runs in-process under the
        default policy, including account providers, store integrations, share/library providers,
        daemon handlers and arbitrary plugins; add grants only for guest-compatible extensions,
        or set `modules.placement=force-guest` to require sandboxing. Do not add a game card
        unless the module is a compiled game.

        ## Next steps

        - Replace the example command and service with the shared capability.
        - Replace the example contract declaration and handler in `{{stem}}Contract.cs` with the
          real operations and refusal paths.
        - Keep the module id and `[assembly: LauncherModuleContract(ModuleContract.Version)]`.
        - Add real acceptance tests for the capability and its refusal paths.
        """;
    }

    private static string GameTestSource(string name, string className, string id, string group) =>
        $$"""
        using FluentAssertions;
        using Re.Module.Sdk;
        using Xunit;
        using {{name}};

        namespace {{name}}.Tests;

        public sealed class ModuleTests
        {
            [Fact]
            public void ModulePassesConformance()
            {
                var report = ModuleConformance.Inspect(new {{className}}(), kind: ModuleKind.Game);

                report.IsValid.Should().BeTrue(
                    string.Join("; ", report.Issues.Select(issue => issue.Message)));
                report.ModuleId.Should().Be("{{id}}");
                report.Commands.Should().ContainSingle();
            }
        }
        """;


    private static string ExtensionTestSource(string name, string className, string id, string group) =>
        $$"""
        using FluentAssertions;
        using Re.Module.Sdk;
        using Xunit;
        using {{name}};

        namespace {{name}}.Tests;

        public sealed class ModuleTests
        {
            [Fact]
            public void ModulePassesConformance()
            {
                var report = ModuleConformance.Inspect(
                    new {{className}}(), kind: ModuleKind.Extension);

                report.IsValid.Should().BeTrue(
                    string.Join("; ", report.Issues.Select(issue => issue.Message)));
                report.ModuleId.Should().Be("{{id}}");
                report.Commands.Should().ContainSingle();
            }
        }
        """;

    private static string GameHostTestSource(string name, string className, string id, string group) =>
        $$"""
        using FluentAssertions;
        using Re.Module.Testing;
        using Xunit;
        using {{name}};

        namespace {{name}}.Tests;

        public sealed class ModuleHostTests
        {
            [Fact]
            public async Task ModuleLoadsRunsAndReportsStatus()
            {
                await using var host = await ModuleTestHost.StartAsync(new {{className}}());

                host.Commands.Should().ContainSingle()
                    .Which.Route.Should().Be("re.product/{{group}}.hello");
                host.Games.Should().ContainSingle()
                    .Which.Id.Should().Be("eco:{{id}}");
                host.Host.State(new Re.Abi.PluginId("re.{{id}}")).Should().Be(Re.Abi.PluginState.Active);

                var report = await host.Games[0].InspectAsync();
                report.Ready.Should().BeTrue();

                var run = await host.RunAsync("{{group}}", "hello", "world");
                run.Succeeded.Should().BeTrue(run.StandardError);
                run.StandardOutput.Should().Contain("Hello, world");
            }
        }
        """;

    /// <summary>Project references that the contracts project carries for a package consumer but
    /// not for a project reference. Only emitted for a workspace scaffold.</summary>

    private static string ExtensionHostTestSource(string name, string className, string id, string group)
    {
        var stem = className[..^"Module".Length];
        return $$"""
        using System.Text;
        using FluentAssertions;
        using Re.Abi;
        using Re.Module.Testing;
        using Xunit;
        using {{name}};

        namespace {{name}}.Tests;

        public sealed class ModuleHostTests
        {
            [Fact]
            public async Task ModuleLoadsRunsAndStaysGameFree()
            {
                await using var host = await ModuleTestHost.StartAsync(new {{className}}());

                host.Commands.Should().ContainSingle()
                    .Which.Route.Should().Be("re.product/{{group}}.hello");
                host.Games.Should().BeEmpty();
                host.Host.State(new Re.Abi.PluginId("re.{{id}}")).Should().Be(Re.Abi.PluginState.Active);

                var run = await host.RunAsync("{{group}}", "hello", "world");
                run.Succeeded.Should().BeTrue(run.StandardError);
                run.StandardOutput.Should().Contain("Hello, world");
            }

            [Fact]
            public async Task ModuleResolvesAndInvokesItsContractPoint()
            {
                await using var host = await ModuleTestHost.StartAsync(new {{className}}());
                var contracts = (IExtensionContractRuntime)host.Host;

                var point = contracts.Resolve({{stem}}Contract.Id);
                point.Contract.Should().Be({{stem}}Contract.Contract);
                point.Operations.Should().Equal({{stem}}Contract.Operations);
                point.Status.Should().Be(ExtensionPointStatus.Ready);
                point.TryGetSingle(out var contribution).Should().BeTrue();

                var request = Encoding.UTF8.GetBytes("{\"name\":\"world\"}");
                var reply = await contracts.InvokeAsync(
                    {{stem}}Contract.Id,
                    contribution!.ContributionId,
                    {{stem}}Contract.EchoOperation,
                    request);
                reply.Ok.Should().BeTrue(reply.ErrorMessage ?? "contract operation failed");
                Encoding.UTF8.GetString(reply.Value.Span).Should().Be("{\"name\":\"world\"}");
            }
        }
        """;
    }


    private static string NuGetConfig(string feed) =>
        $$"""
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <packageSources>
            <add key="rook-sdk" value="{{Xml(Path.GetFullPath(feed))}}" />
          </packageSources>
        </configuration>
        """;


    private static string ContractProjectReferences(string? contractsProject, string relativeTo)
    {
        if (string.IsNullOrWhiteSpace(contractsProject))
            return string.Empty;

        var path = Path.GetFullPath(contractsProject);
        var directory = Directory.Exists(path) ? path : Path.GetDirectoryName(path)!;
        var coreRoot = Path.GetFullPath(Path.Combine(directory, "..", "..", "..", "rook-core"));
        var references = new (string Id, string Directory)[]
        {
            ("Re.Abi", Path.Combine(coreRoot, "src", "Re.Abi")),
            ("Re.Contracts.Commands", Path.Combine(coreRoot, "src", "Re.Contracts.Commands")),
        };
        return string.Join(
            "\n            ",
            references.Select(reference =>
                Reference(reference.Id, reference.Directory, string.Empty, relativeTo)));
    }

    private static string Reference(
        string packageId,
        string? projectPath,
        string packageVersion,
        string relativeTo)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
            return $"<PackageReference Include=\"{packageId}\" Version=\"{Xml(packageVersion)}\" />";

        var path = Path.GetFullPath(projectPath);
        if (Directory.Exists(path))
            path = Path.Combine(path, packageId + ".csproj");
        if (!File.Exists(path))
            throw new FileNotFoundException(
                $"Project reference for {packageId} was not found.", path);
        var relative = Path.GetRelativePath(relativeTo, path).Replace('\\', '/');
        return $"<ProjectReference Include=\"{Xml(relative)}\" />";
    }

    private static string Xml(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);

    private static void TryDelete(string root)
    {
        try
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();

    [GeneratedRegex(
        @"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$",
        RegexOptions.CultureInvariant)]
    private static partial Regex ModuleId();

    [GeneratedRegex(@"^[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex GroupId();

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
        "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else",
        "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
        "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
        "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
        "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
        "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual",
        "void", "volatile", "while", "add", "alias", "and", "ascending", "async", "await", "by",
        "descending", "dynamic", "equals", "file", "from", "get", "global", "group", "init", "into",
        "join", "let", "managed", "nameof", "not", "notnull", "on", "or", "orderby", "partial",
        "record", "remove", "required", "scoped", "select", "set", "unmanaged", "value", "var",
        "when", "where", "with", "yield",
    };
}
