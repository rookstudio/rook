# Module analyzers

Status: current · Owner: rook · Read next: [module-sdk.md](module-sdk.md)

`Re.Module.Analyzers` is an **opt-in** package and not a dependency of `Re.Module.Contracts`,
`Re.Module.Sdk` or `Re.Module.Testing`; adding/removing it never changes the contract surface. It
carries no `lib/` assets: only a Roslyn analyzer and MSBuild target.

```xml
<PackageReference Include="Re.Module.Analyzers" Version="0.1.0-pre"
                  PrivateAssets="all"
                  IncludeAssets="runtime; build; native; contentfiles; analyzers" />
<ProjectReference Include="../Re.Module.Analyzers/Re.Module.Analyzers.csproj"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

A source checkout uses the project reference (`rl module new --contracts-project` does this). The
scaffold adds it to the module project only, not the test project.

## Rules

| ID | Severity | Trigger | Why |
|---|---|---|---|
| `ROOK0001` | Error (MSBuild) | Direct `ProjectReference`, `PackageReference` or `Reference` to `Re.Cli`, `Re.Host`, `Re.Modules`, `Re.Application`, `Re.Product`, `Re.Platform.Local` or `Re.Kernel` | Modules compile against contract packages; host assemblies come from the loader and a direct copy drifts. `Re.Kernel.Contracts`, `Re.Module.Sdk`, `Re.Module.Contracts`, `Re.GameKit` and toolkits like `Re.Steam` stay allowed. |
| `ROOK1001` | Error | `IPluginBuilder.AddCommand<TCommand,TIn,TOut>()` where `TCommand` lacks `[Command]` | `AddCommand` throws at registration, failing module load |
| `ROOK1002` | Error | `[Command]` id violates host `CommandIdRules` | Host rejects the id before routing |
| `ROOK1010` | Error | Assembly defines `ILauncherModule` without `[assembly: LauncherModuleContract(ModuleContract.Version)]` or with a different constant | Loader refuses the assembly before constructing types |
| `ROOK2001` | Error (opt-in) | Guest module (`RookSandboxGuest=true`) uses ambient filesystem, network, process or registry APIs | Ambient calls bypass noun scopes; declare `sandbox.grants.json` and use the host broker |

`ROOK0001` runs as an MSBuild target before `PrepareForBuild` (Roslyn cannot distinguish direct from
transitive references); matches `ProjectReference` by file stem, `PackageReference` by id,
`Reference` by assembly name. `ROOK1001` skips generic type parameters. `ROOK1002` mirrors
`Re.Abi.CommandIdRules`: at most one `/`, dot-separated lowercase segments starting with lowercase
ASCII letter/digit (`CommandRulesTests` compares the copies). `ROOK1010` uses contract symbols by
metadata name, stays silent when symbols are unavailable and bails on unresolved/generic types.

`ROOK2001` is active only with `<RookSandboxGuest>true</RookSandboxGuest>` (MSBuild exposes
`build_property.RookSandboxGuest`; `true`/`1` enable, missing/`false`/`0` disable). It reports
object creation, invocation, property/field access and `typeof` for ambient types:

- `System.IO`: `File`, `FileStream`, `Directory`, `FileInfo`, `DirectoryInfo`, `FileSystemWatcher`
- `System.Net.Http`: `HttpClient`, `HttpRequestMessage`, `HttpResponseMessage`
- `System.Net.Sockets`: `Socket`, `TcpClient`, `UdpClient`, `NetworkStream`
- `System.Diagnostics`: `Process`, `ProcessStartInfo`
- `Microsoft.Win32`: `Registry`

Reports at most once per location; skips generated code.

## What is deliberately not here

Manifest, capability, secret, absolute-path and content-consent checks stay in `rl module check`,
`rl module verify`, the manifest reader and the dev audit (they need the whole tree). Cancellation
and async advisories are omitted because generated stubs ignore tokens and the scaffold treats
warnings as errors.

## Suppressing a rule

Fix the declaration first; then suppress narrowly, e.g. `dotnet_diagnostic.ROOK1001.severity = none`
in `.editorconfig` or `#pragma warning disable ROOK1001` around one declaration. Do not disable
`RunAnalyzers` or remove the package. `ROOK0001` is an MSBuild error with no `#pragma` equivalent;
remove the direct host reference.
