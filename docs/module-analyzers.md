# Module analyzers

Status: current · Owner: rook · Read next: [module-sdk.md](module-sdk.md)

`Re.Module.Analyzers` is an **opt-in** package. It is not a dependency of
`Re.Module.Contracts`, `Re.Module.Sdk` or `Re.Module.Testing`, so adding or removing it never
changes the contract surface and a module that does not reference it keeps building exactly as
before. It carries no `lib/` assets: the package installs a Roslyn analyzer and an MSBuild target
only.

```xml
<PackageReference Include="Re.Module.Analyzers" Version="0.1.0-pre"
                  PrivateAssets="all"
                  IncludeAssets="runtime; build; native; contentfiles; analyzers" />
```

A source checkout can use the project instead of the package, which is what `rl module new
--contracts-project` does:

```xml
<ProjectReference Include="../Re.Module.Analyzers/Re.Module.Analyzers.csproj"
                  OutputItemType="Analyzer"
                  ReferenceOutputAssembly="false" />
```

The generated module scaffolds add this reference build-only. The generated test project does not:
the rules describe module source, not test doubles.

## Rules

| ID | Severity | Trigger | Why the host cares |
|---|---|---|---|
| `ROOK0001` | Error (MSBuild) | A direct `ProjectReference`, `PackageReference` or `Reference` to `Re.Cli`, `Re.Host`, `Re.Modules`, `Re.Application`, `Re.Product`, `Re.Platform.Local` or `Re.Kernel`. | A module compiles against the contract packages. Host implementation assemblies are supplied by the loader at run time; a direct reference is a copy that will drift. Exact matching keeps `Re.Kernel.Contracts`, `Re.Module.Sdk`, `Re.Module.Contracts`, `Re.GameKit` and provider toolkits such as `Re.Steam` allowed. |
| `ROOK1001` | Error | `IPluginBuilder.AddCommand<TCommand, TIn, TOut>()` where `TCommand` has no `[Command]`. | `PluginBuilder.AddCommand` throws during registration, so the whole module fails to load. |
| `ROOK1002` | Error | `[Command]` id fails the host's `CommandIdRules` grammar. | The host rejects the malformed id while building the command declaration, before the command can route. |
| `ROOK1010` | Error | The assembly defines an `ILauncherModule` implementation but has no `[assembly: LauncherModuleContract(ModuleContract.Version)]`, or the stamped constant differs. | The loader refuses the assembly after loading it, before any module type is constructed. |
| `ROOK2001` | Error (opt-in) | A sandboxed guest module (`RookSandboxGuest=true`) references an ambient filesystem, network, process or registry API. | Ambient calls bypass host-issued noun scopes; declare `sandbox.grants.json` and use the host broker instead. |

### ROOK0001

`ROOK0001` is an MSBuild target because Roslyn sees only the final reference set: it cannot tell a
direct `Re.Host` reference from one that `Re.Module.Sdk` flows in transitively. The target runs
before `PrepareForBuild`, so the failure is the first build error rather than a later audit. A
`ProjectReference` is matched by file stem, a `PackageReference` by package id, and a `Reference` by
assembly name.

### ROOK1001

`IPluginBuilder.AddCommand<TCommand, TIn, TOut>()` is the registration seam. A `TCommand` without
`[Command]` makes `PluginBuilder.AddCommand` throw, which fails the whole module load; the analyzer
moves that failure to the compiler. A generic type parameter is skipped because its attribute set
is not knowable at the call site.

### ROOK1002

The grammar is the host's `Re.Abi.CommandIdRules`: at most one `/` between a namespace and a local
path, dot-separated lower-case segments, and each segment starts with a lower-case ASCII letter or
digit. The analyzer keeps a copy of the rule because it cannot reference a host assembly;
`CommandRulesTests` compares the copy with the host rule over the same valid and invalid corpus.

### ROOK1010

The loader refuses an assembly with no contract stamp after loading it. The analyzer reports a
missing stamp when the assembly defines an `ILauncherModule`, and a mismatch when the stamped
integer differs from `ModuleContract.Version` in the referenced contract assembly.

The analyzer uses the contract symbols by metadata name and never references a host assembly. It
stays silent when the relevant symbol is unavailable (for example a project that references only
`Re.Module.Analyzers` and not the contracts) and bails instead of guessing on type parameters or
unresolved types.

### ROOK2001

The ambient API rule is opt-in so trusted in-process modules keep building unchanged. It is active
only when the project supplies the MSBuild property `RookSandboxGuest=true`:

```xml
<PropertyGroup>
  <RookSandboxGuest>true</RookSandboxGuest>
</PropertyGroup>
```

MSBuild exposes that property to Roslyn as the global analyzer option
`build_property.RookSandboxGuest`. `true` (case-insensitive) and `1` enable the rule; a missing
property, `false` and `0` leave it disabled while the analyzer still loads and its other rules run.

For a sandboxed guest module the analyzer reports object creation, invocation, property or field
access and `typeof` whose target is one of these ambient types:

- `System.IO`: `File`, `FileStream`, `Directory`, `FileInfo`, `DirectoryInfo`,
  `FileSystemWatcher`
- `System.Net.Http`: `HttpClient`, `HttpRequestMessage`, `HttpResponseMessage`
- `System.Net.Sockets`: `Socket`, `TcpClient`, `UdpClient`, `NetworkStream`
- `System.Diagnostics`: `Process`, `ProcessStartInfo`
- `Microsoft.Win32`: `Registry`

These APIs bypass host-issued noun scopes. Declare the needed grants in `sandbox.grants.json` and
route filesystem, network, process or registry operations through the host broker instead. The
rule reports at most once per source location and skips generated code.

## What is deliberately not here

The manifest, capability, secret, absolute-path and content-consent checks remain the job of
`rl module check`, `rl module verify`, the loader's manifest reader and the tree-wide dev audit.
They need the complete module tree, not one compilation, and a second parser would drift from the
authoritative reader. Cancellation and async advisories are also deferred: the generated
`ActivateAsync`, `DeactivateAsync` and `IGameStatus.InspectAsync` stubs legitimately ignore their
cancellation token, and the scaffold builds with `TreatWarningsAsErrors`.

## Suppressing a rule

Fix the declaration first. If a specific line is a deliberate exception, suppress that rule only,
and in the narrowest scope:

```ini
# .editorconfig
dotnet_diagnostic.ROOK1001.severity = none
```

Prefer a `#pragma warning disable ROOK1001` around one declaration over a project-wide
`<NoWarn>`. Do not disable `RunAnalyzers` or remove the package to silence one finding: the other
rules would stop protecting the module. `ROOK0001` is an MSBuild error and has no `#pragma`
equivalent; remove the direct host reference or use the contract package.
