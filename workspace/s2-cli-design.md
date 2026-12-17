**Summary**

Read-only scout of `/home/hoshi/Projects/_NEW_NEW_NEW_/dev/_rookstudio/rook` (plus sibling references where needed). No files edited; no builds/tests run.

After W1/W2 the old CLI-contract layer is still almost entirely intact:

- W1 moved composition/passive routing into `Re.LauncherHost`; `src/Re.Cli.App/Program.cs` is now 9 lines delegating to `LauncherHost.RunAsync` with `PlatformComposition.Register`. Deleted passive files are gone from `Re.Cli.App` (no `PassiveCliRead`, `PassiveLibraryRead`, `CommandSurfaceReadModel`, `PlatformStatusReadModel`, `CompletionQueryFastPath`, `ProductSettingsReadModel`, `SandboxBrokerWorkerDispatcher`). W1 left a transitional `Re.LauncherHost → Re.Cli` dependency (`Re.LauncherHost.csproj:22`, 11 host source files use `Re.Cli`).
- W2 added `src/Re.Product/Api/**` (~5 files: `ApplicationApiContracts.cs`, `OverviewAndGamesContracts.cs`, `ContentContracts.cs`, `AccountsOperationsSettingsContracts.cs`, `ApplicationApiJsonContext.cs`) and `src/Re.Application/Api/**` (~10 files), with 45 API tests. It is **not wired into production composition**: `IApplicationApi`/`ApplicationRuntime` occur only in API/API-tests (`src/Re.Application/Api/ApplicationRuntime.cs:75,100,106`). `GameStatusProjection` moved to `src/Re.Application/Product/GameStatusProjection.cs`, but CLI still projects to `LauncherGameView`/`Next`.
- Old contract remains: **58 source files in `src/`** match old result/presentation symbols (grep count; 26 in `Re.Cli.App`, 14 in `Re.Cli`, 11 in `Re.Modules`, 3 old-result files in `Re.LauncherHost`, plus `Re.Application/Operations`, `Re.Module.Contracts`, `Re.Product`). Tests: **19 test files** directly reference old result/presentation symbols; **34 files in `Re.Cli.Tests`** pin old JSON/field/Next shapes; broader shape pins reach 103 test files. Sibling official repos: **53 files in `rook-modules`** and **89 files in `rook-games`** use old module contracts; Minecraft still references `Re.Cli.UiKit`.
- `Respect.CommandLine` is still pinned at **1.0.0** (`Directory.Packages.props:17-20`), so Respect 1.1 `StructuredInvocation`, `Diagnostic.Details`, and `CommandCatalogSnapshot` are not consumable yet.

Target S2 design in one line: make `Re.Cli` an argv/presenter adapter over one typed CLI result boundary using `Re.Product.Api` `ApiDiagnostic`/`ApiError`/`NextAction` + typed payload data; move all terminal rendering into command presenters; emit the Respect 1.1 envelope (`contractVersion`, `status`, `exitCode`, typed `data`, structured `nextCommands`, `diagnostics` with `details`); delete field-label scraping, prose/argv parsing, and dual renderer paths; keep only a named, removable `LegacyModuleResultPresenter` for contract-4 module handlers until B2/Stage 3. Do not touch `Re.Product/Api/**` or `Re.Application/Api/**` while `S4Cut1Ledger` is editing them.

---

# 1. What remains after W1/W2

## 1.1 Old result/presentation contract

| Item | Exact locations | Callers/notes |
|---|---|---|
| `IProductOperations.ExecuteAsync(string, object, ...)` | `src/Re.Module.Contracts/Product/ProductContracts.cs:8-15` | Implemented/dispatched by `ModuleManagementOperations` (`:42-132`), `ContentOperationsAdapter` (`Re.Cli.App/ContentProductPlugin.cs:232`), `GameUpdateOperations` (`GameUpdateProductPlugin.cs:145+`), `DaemonOperationsAdapter` (`DaemonProductPlugin.cs:40-43`), `CaptureOperationsAdapter` (`CaptureProductPlugin.cs:107`), etc.; `ProductCommand<TService,TInput>` at `ProductContracts.cs:145-151` |
| `ProductCommandResult` flat `Fields`/`Payload`/optional `Error` | `ProductContracts.cs:69-120`; `Succeeded`/`Fields` ctor `:69`; `Error` `:83`; `SchemaVersion`; `Describe()` | Returned by 26 `Re.Cli.App` files, `Re.Modules` plugins, `Re.LauncherHost/PassiveHost.cs`, `CompletionReadModelPlugin.cs`, `Re.Cli/Commands/PlatformStatusCommand.cs`, `DoctorCommand.cs`, `Re.Application/Operations/DaemonBackground.cs` |
| `ProductError` with prose `Next` + `Details` | `ProductContracts.cs:123-129` | Used across CLI/app; `Next` is prose/argv and parsed by `RespectAdapter.TryNextCommand` and `CommandEnvelope.ParseArgv` |
| `RichProductResult`/`PresentationView` | `ProductContracts.cs:133-143`; presentation vocabulary `PresentationView`/`IPresentableResult`/`IRichlyPresentable`/`ResultField` in sibling `rook-core/src/Re.Vocab.Core/Presentation.cs:11-19` and `Verbs.cs:275-305` | Returned by `OverviewProductPlugin.cs:147`, `PlatformStatusCommand.cs:48,124`, `SettingsProductPlugin.cs:81`, `BackupProductPlugin.cs:503`, `ContentProductPlugin.cs:323,370,427,496,547`, `ModuleInventoryPresentation.cs:126,197`, `ModuleManagementOperations.cs:392-780`, `AccountOperationsAdapter.cs:167,313`, `ShareOperations.cs:189`, etc. |
| `FetchView`/`IFetchPresentable`/`FetchProductResult`/`ProductPresentation` | `src/Re.Module.Contracts/Product/FetchPresentation.cs:16,20,36,212,221`; `ProductPresentation.cs:11-52` | `FetchView`/`FetchProductResult` used by `Re.Sample.Game/GameModule.cs:115-132`, `Re.Module.Library` (`LibraryPresentation.cs:76`), `PassiveLibraryRead.cs:146`, `PlatformStatusCommand`?; `ProductPresentation` used by `Re.Cli.App`, `Re.Modules`, `Re.Module.Accounts`, `Re.Module.Sharing`, `Re.Cli/Commands/SessionCommands.cs:69` |
| Old type forwards / bundle | `src/Re.Product/TypeForwards.cs:1-209` (forwards `Launcher*`, `FetchView`, `ProductPresentation`, `ProductCommandResult`, `ProductError`, `RichProductResult`, `ProductCommand<,>`, etc. at `:13-193`); `src/Re.Module.Sdk/TypeForwards.cs:1-15` | Compatibility shims for pre-move module layout; live until contract-5 cut (B2) |
| `Re.Cli.UiKit` in SDK/module-facing packages | `src/Re.Module.Sdk/Re.Module.Sdk.csproj:27` ref, `:37` Spectre, `:69` bundles `Re.Cli.UiKit.dll`; `Re.Module.Testing.csproj:21-22,31,37` refs/bundles `Re.Cli`/`UiKit`; `scripts/check-sdk-consumer.sh:87`; `scripts/check-module-provenance.sh:35`; `tests/Re.Module.Sdk.Tests/Re.Module.Sdk.Tests.csproj:18`; `PublicApi.Re.Cli.UiKit.txt`; `BundledContractApiTests.cs:22` | In-repo `modules/Re.Module.Accounts`/`Sharing` do not directly reference UiKit, but consume `Re.Module.Sdk`; external Minecraft does (`rook-games/games/minecraft/modules/Re.Module.Minecraft/Re.Module.Minecraft.csproj:19`, `InstanceIconStore.cs:2`); `AGENTS.md:90`, `CONTRIBUTING.md:87`, `docs/app-invariants.md:23`, `docs/known-gaps.md:157` document exception |
| Unused UiKit using in CLI app | `src/Re.Cli.App/PlayStatsProductPlugin.cs:6` `using Re.Cli.UiKit;` | No UiKit symbol (`Theme`/`PageChrome`/`ResultLayout`/`Fallback`/`Pixels`/`Procedural`/`Ui`/`DirectoryLayout`) occurs in the file — safe immediate delete |

## 1.2 CLI-shaped records in `Re.Product`/module contracts

- `src/Re.Module.Contracts/Product/LauncherContract.cs`:
  - `LauncherStepView(string Label, bool Done, string? Command)` `:59`
  - `LauncherNextCommand(string Route, IReadOnlyList<string> Arguments)` `:112`
  - `LauncherGameView` `:169` (`Next` `:174`, `Steps` `:175`, `NextCommand` `:210`)
  - `LauncherGameList` `:236`
  - `LauncherPlayView` `:405` (`Next` `:423`) — **no in-repo producer** (only contract/type-forward/docs/Dart generated); external games may use
  - `LauncherOverview` `:575`
- `src/Re.Module.Contracts/Product/GameStatus.cs`: `Next` `:111`, `NextCommand` `:156`, `ReadinessStep.Command` `:184`
- `ContentContracts.cs`: `ContentResolution.Next` `:419`, `ContentApplyResult.Next` `:456`, `NextCommand` `:460`
- `GameUpdateContracts.cs`: `GameUpdateCheck.ExternalCommand` `:85`, `GameUpdateResult? Next` `:227`
- `ServerBrowserContracts.cs`: `LauncherServerBrowserList.Next` `:33`, `LauncherServerJoin.Command` (`LauncherNextCommand`) `:74`
- `GameVersionContracts.cs:41` `Next`; `DiagnosticContracts.cs:127` `Next`; `Accounts/AccountModels.cs:93` `Next`; `NetplayContracts.cs:33` `Next`
- `src/Re.Product/LauncherSurfacePayloads.cs:5-213`: 28 CLI/game payload records (`LauncherJavaRuntime*`, `LauncherPack*`, `LauncherSnapshot*`, `LauncherContentProfileList`, `LauncherContentPackageList`, `LauncherContentDeploymentVerification`, `LauncherSaveSet*`, `LauncherCapture*`, `LauncherContentUpdate*`, `LauncherGameUpdate*`, `LauncherStoreCollectionView`, `LauncherOperation*`). Still used by `Re.Cli.App` plugins, W2 API (`ContentApi.cs:643,665`, `ApplicationApiJsonContext.cs:64`), and Flutter generated models.
- `src/Re.Product/SharingPayloads.cs:6-169`: `LauncherShare*View` records; used by `modules/Re.Module.Sharing/ShareOperations.cs` and Flutter.
- `src/Re.Product/LauncherCommandCatalog.cs:6-37`: `LauncherCommandCatalog`/`LauncherCommandView`/`LauncherCommandParamView`; used by `CommandCatalogPlugin.cs:14,48`, `RespectAdapter.cs:341`, `CommandManual.cs:125`, tests, Flutter.
- `src/Re.Product/AccountListing.cs:7,16`: `IAccountListing`/`AccountCompleter` — **live completion seam**, used by `modules/Re.Module.Accounts/AccountListing.cs:11` and `AccountProductPlugin.cs:25`; do not delete with CLI payloads.
- Producers/consumers of prose/argv next fields:
  - `PlatformStatusCommand.cs:254` (`Next(GameStatus)`), `:277` (`CommandLine(LauncherNextCommand)`), `:216` (`ProjectView` copies `NextCommand`/`Steps[].Command`)
  - `OverviewProductPlugin.cs:56,88,105` (prose `game.Next` in fields/cards)
  - `ContentProductPlugin.cs:501,521-524` (`result.Next` / `result.NextCommand`)
  - `ContentCollectionProductPlugin.cs:259` (`result.Next`)
  - `ServerBrowserProductPlugin.cs:63` (`result.Next`)
  - `GameUpdateWorkflow.cs:143` (`Next = check.ExternalCommand`), `:213` (`Next = $"rl game update check ..."`)
  - `LaunchModels.cs:35` / `LaunchWorkflow.cs:789` / `SubjectRouter.cs:11,45` (`Next` on launch refusals)
  - `AccountHealth.Next` in `AccountModels.cs:93`; `DiagnosticFinding.Next` in `DiagnosticContracts.cs:127`

## 1.3 `CommandEnvelope` heuristics and old daemon seam

- `src/Re.Application/Operations/CommandEnvelope.cs`:
  - `Parse` `:17`; requires old `status == Success` and `data.succeeded == true`; reads `fields`/`payload`/`data`/`error`/`diagnostics`
  - `ReadDiagnostics` `:106-133`: reconstructs diagnostics from English field labels `"Error code"`, `"Code"`, `"Error"`, `"Refusal"`, `"Reason"`, `"Finding"`, `"Next"`, `"Hint"`
  - `StructuredError` `:136-162`: parses `error.next` via `ParseArgv`
  - `ReadDiagnosticArray` `:173-215`: reads legacy `next` argv arrays
  - `ParseArgv` `:219-269`: tokenizes prose/Next command line, strips `rl`, rejects `<...>` placeholders
  - field helpers `Field`/`ReadFields`/`CommandError` `:271-320`
- Callers: `src/Re.Application/Operations/CommandSessionHost.cs:863`, `src/Re.Application/Operations/DaemonServer.cs:483`.
- Old wire/result records: `DaemonProtocol.cs:163` `DaemonCommandDiagnostic`, `:179` `DaemonCommandResult` (`PayloadJson`/`DataJson` strings, `Fields`, `PayloadType`, `SchemaVersion`), `:205` `DaemonFrame.Command`; public API baseline `tests/Re.Module.Sdk.Tests/PublicApi.Re.Application.txt:548-550,554,600-611`.
- `DaemonBackground.cs:14-107` returns `ProductCommandResult`/`ResultField`; used by `DaemonProductPlugin.cs:56`; S4 design explicitly deletes/replaces it (`workspace/s4-daemon-design.md:59,307`).
- Tests pinning the old parser: `tests/Re.Application.Tests/DaemonCommandTests.cs:443-515` (success/refusal/explicit diagnostics/structured error/not-JSON/no-data); public baseline above.

## 1.4 `RespectAdapter` binding/reflection and presentation coupling

`src/Re.Cli/RespectAdapter.cs` (775 lines):

- Descriptor conversion: `ToContributions`/`ToContribution` `:59-101`; maps `CommandDeclaration` to Respect `CommandDescriptor` (payload type, execution, effects, args/options/flags) — this part is reusable for argv descriptor binding.
- Machine output: `MachineJson` reflection options `:28-31`; `RenderMachineResult` `:311-322` uses `JsonSerializer.SerializeToNode(result, result.GetType(), MachineJson)`, injects `payloadType` `:317` and `schemaVersion` `:318-319` into `data`; calls `WriteMachineFailure`.
- Text output: `RenderResultAsync` `:325-368` switches on `IFetchPresentable` (`FetchRenderer`), `ProductCommandResult { Payload: LauncherCommandCatalog }` (`CommandManual.Catalog`), `IRichlyPresentable` (`RichRenderer`), `IPresentableResult` (`Fallback.RenderFields` + field-label lookups for `"Next"`/`"Advice"`/`"Consent"`), and `Fallback.RenderAsync`.
- Exit/next mapping: `CompleteResult` `:371-383`; `TryNextCommand` `:385-408` tokenizes `ProductError.Next` prose into Respect `NextCommand`; `WriteMachineFailure` `:412-431` picks `"Error"`/`"Finding"`/`"Refusal"`/`"Reason"` field labels for stderr.
- Reflection input binding: `PluginHandler` `:499-548`; `BuildInput` `:554-590` uses `GetConstructors().Single()`, `GetProperty`, attributes; `Resolve` `:592-614`; `ToEnum` `:616-629` (`Enum.TryParse`); `ToId` `:631-646` uses `Type.GetType` + `Activator.CreateInstance`.
- Dynamic handler `:433-493` builds a dictionary from `IParsedValues` (already closer to structured invocation).
- `ReCliApplication.cs:129-198` registers `PluginHandler`/`DynamicCommandHandler`; group synthesis `:482-570`; `CreateIsolatedWorker`/isolated invoker paths (`:203` in `ActiveComposition.cs`, `WorkerPrompt.cs`) are Stage 3/S5 legacy worker code.
- Passive rendering uses the same adapter: `Re.LauncherHost/PassiveHost.cs:630-652,716-728`; `CommandSurfaceReadModel.cs:112-130` constructs a Respect app via `RespectAdapter`/`ReCliApplication.SynthesizeGroups`; `StaticReadModelStore.cs:630,673,680` validates declarations via `RespectAdapter`.

## 1.5 Dual output/envelope paths

1. `RespectAdapter.RenderMachineResult` vs `RenderResultAsync` (machine/rich/plain switches).
2. `RichRenderer.cs:16-18`, `FetchRenderer.cs:39-70`, `UiKit/Fallback.cs:9-88` (reflection property rendering), `CommandManual.cs:1-125`, `LauncherGuide.cs:1-123` — multiple rendering paths consuming old presentation types.
3. Built-in `Re.Cli/Commands` use `IPresentableResult`/`IRichlyPresentable` instead of `ProductCommandResult`: `ContainCommand.cs:57,78`, `EnumerateCommand.cs:43`, `KernelCommands.cs:93,228`, `KindsCommand.cs:56`, `PluginListCommand.cs:53`, `PresentCommand.cs:53`, `SessionCommands.cs:62,135,207`, `SnapshotDescribeCommand.cs:69`, plus `DoctorCommand.cs:29` (`DoctorResult : ProductCommandResult`) and `PlatformStatusCommand.cs:22`.
4. Passive path: `PassiveHost.cs:339,361,383,404,419,428` builds `ProductCommandResult`/`RichProductResult` and calls `ModuleInventoryPresentation`; `PassiveLibraryRead.cs:60-146` builds `RichProductResult`/`FetchProductResult`; `CompletionReadModelPlugin.cs:20-117` builds `ProductCommandResult`/`RichProductResult`; `PlatformStatusReadModel.cs:2` / `PlatformStatusReadModelCapture.cs:2` depend on `Re.Cli.Commands.PlatformStatusSource` (`PlatformStatusCommand.cs:316`).
5. Active module presentation duplicate: `ModuleInventoryPresentation.cs:11-380` (passive) vs `ModuleManagementOperations.cs:392-780` (active list/show/audit presentation) + payload records `ModuleManagementPlugin.cs:674-758`.
6. `OverviewProductPlugin.cs:22-147` and `PlatformStatusCommand.cs:38-128` both project the same `GameStatusProjection` to `LauncherGameView` and build fields/cards; `PlatformStatusCommand.ProjectView`/`Next`/`CommandLine` remain CLI wire projection after W2 moved `GameStatusProjection` into `Re.Application/Product`.
7. Old daemon envelope: `DaemonProtocol`/`DaemonCommandResult`/`CommandEnvelope` and `DaemonBackground` return old result shapes; separate from CLI presenters.

## 1.6 God files

| File | Size / structure | Presentation/contract debt | Proposed ownership |
|---|---|---|---|
| `src/Re.Modules/Management/ModuleManagementOperations.cs` | **2881 lines** main partial + `.Check.cs`, `.Pack.cs`, `.Registry.cs`, `.RegistryCheck.cs`, `.Schema.cs` | `ExecuteAsync(string, object, ...)` string switch `:42-132`; `AcceptTrustRotationAsync` `:134-185`; `RefreshLock` mutates `result.Fields` `:193-208`; `Show`/`List`/`Audit` presentation `:392-780`; payload DTOs `ModuleManagementPlugin.cs:674-758`; `ModuleInventoryPresentation.cs:11-380` duplicate | Split typed service (list/show/audit/install/update/remove/registry/verify) from CLI authoring/presenters; B1 can move list/show/audit + presenter and delete `ModuleInventoryPresentation`; full split with typed service / `IModulesApi` in S3/S5; do not touch `ModuleManagementOperations.Pack.cs`/Cut 3b files without owner |
| `src/Re.Cli.App/ProductUpdateService.cs` | **1535 lines** | Returns `LauncherUpdateView`/`DesktopUpdateView`/`LauncherUpdateApplyView`/rollback views (`:47-75`, `:106,137,177,262,304`); no direct `ProductCommandResult`/`PresentationView` (presentation is in `UpdateProductPlugin.cs:17-78+`); uses `DaemonGateway` for status/restart (`:634-687`) and `Re.LauncherHost` using `:1` | Split by responsibility: manifest/verification (`:398-616`), install/staging/rollback (`:687-1120`), archive/download (`:1158-1330`), daemon integration (`:634-680`); move orchestration to `Re.Application` when update API exists; B1 migrates `UpdateProductPlugin` to typed result/presenter; S4 swaps daemon control to `Re.Daemon.Client` |
| `src/Re.Cli.App/ContentProductPlugin.cs` | **920 lines** | Command declarations `:15-195`; plugin `:197`; `ContentOperationsAdapter` `:221`; `ExecuteAsync` `:232-270`; presentation/fields/Next `:272-548` (`:301-323` list, `:349-370` search, `:403-427` plan, `:496-547` install/NextCommand) | Split declarations/presenter from `ContentOperationsAdapter`; migrate to W2 `IContentApi`; move domain glue to `Re.Application`; keep archive/collection/download CLI-only until API coverage |
| `src/Re.Cli.App/ContentDeploymentOperations.cs` | **550 lines** | `ProductCommandResult` methods `:11,25,40,98,127,190,204`; `DeploymentStateResult` `:362`; `ProductPresentation` `:377-379` | Fold into `ContentApi`-backed CLI presenter; delete old result/presentation construction |
| `src/Re.Modules/ModuleTemplate.cs` | template strings `:619-724` | Generates `IProductOperations`/`ProductCommandResult`/`ProductCommand` module templates | B2/S5 template migration with SDK/testing cut |
| `src/Re.Module.Testing/ModuleTestHost.cs` | **1187 lines** | `ReCliApplication.Create` at `:958`; `using Re.Cli`/`Spectre.Console` at `:11,21`; `Re.Module.Testing.csproj:21-22,31` | Stage 3 replaces with generated dispatcher/test broker; B1 must at least keep it compiling against new `ReCliApplication` signature or inject adapter |

## 1.7 Host → `Re.Cli` transitional seam

`Re.LauncherHost` references `Re.Cli` in `Re.LauncherHost.csproj:22`; 11 host files use it:

- `ActiveComposition.cs:9-10` (`Re.Cli`, `Re.Cli.Commands`), `:197` `LauncherApplicationOptions`, `:203` `ReCliApplication.CreateIsolatedWorker`, `:211` `ReCliGroup`, `:215` `CreateWithSurface`, `:292,298,301` `WorkerPromptProtocol`/`IsolatedWorkerName`.
- `ActiveCompositionCapture.cs:1,18-19,68-69`: takes `ReCliSurface`/`ReCliGroup` and converts to data-only snapshot.
- `CommandSurfaceReadModel.cs:2,112-130,170`: `LauncherApplicationOptions`, `RespectAdapter.CommandRoute/TryRoute/ToContribution`, `ReCliGroup`, `ReCliApplication.SynthesizeGroups`.
- `DaemonComposition.cs:9-10`: only `using Re.Cli; using Re.Cli.Commands;` — no `Re.Cli` symbol found; safe immediate removal.
- `HostRuntime.cs:13-14,103-106,152-153,160-161`: `WorkerPrompt`, `JsonPrompt`, `TerminalPrompt`, `JsonOperationProgress`, `ConsoleOperationProgress`, `ReCliPlugin`.
- `LauncherApplicationOptions.cs:1-2,19-20,30`: `PlatformStatusCommand.ApplicationSummary/ApplicationDescription`, `LauncherGuide.CreateRenderer`.
- `LauncherComposition.cs:6,110,115`: `ReCliSurface`.
- `PassiveHost.cs:4-5,284,307,635-660,726`: `PlatformStatusCommand`/`PlatformStatusSource`, `LauncherApplicationOptions`, `RespectAdapter`, `ReCliApplication.SynthesizeGroups`, `RespectAdapter.RenderResultAsync`.
- `PlatformStatusReadModel.cs:2`, `PlatformStatusReadModelCapture.cs:2`: `Re.Cli.Commands.PlatformStatusSource`.
- `StaticReadModelStore.cs:5,630,673,680`: `RespectAdapter` route/contribution validation.
- `Re.Cli.csproj` itself references `Re.Cli.UiKit` and `Respect.CommandLine*`; host also directly references Respect packages (`Re.LauncherHost.csproj:35-38`).

Target architecture says host must not reference `Re.Cli`, `Re.Cli.UiKit`, `Re.Cli.App`, `Re.Daemon`, Avalonia; this seam is owned by S2 (per `workspace/host-wave1-review.md` summary in roadmap).

## 1.8 Tests pinning old shapes

Key test files and anchors (not exhaustive):

- `tests/Re.Cli.Tests/AccountListPresentationTests.cs:40-84` — `data.fields`, `AccountNext`, text/JSON old result.
- `tests/Re.Cli.Tests/PassiveHostTests.cs:182-183,307-310,370-378` — `payloadType`, `schemaVersion`, `payload`, `fields` for module schema/status.
- `tests/Re.Cli.Tests/PassiveLibraryReadTests.cs:269-290,303-314,346-353,393` — `payloadType`/`payload`/`fields`.
- `tests/Re.Cli.Tests/PlatformStatusCommandTests.cs:113-121,155-175,192-205,226-244,357` — `schemaVersion`, `payload`, `fields`, `LauncherNextCommand`.
- `tests/Re.Cli.Tests/PlatformStatusReadModelTests.cs:75-76,435` — `NextCommand` route/args in snapshot.
- `tests/Re.Cli.Tests/ModuleManagementTests.cs:292-300` — `data.payload` module list shape/diagnostics.
- `tests/Re.Cli.Tests/ModuleShowTests.cs:27,75`; `ModuleRegistryTests.cs:1306,1337`; `ModuleIndexTests.cs:312,337` — old payload/schema fixtures.
- `tests/Re.Cli.Tests/ContentCommandTests.cs:100,350` — `NextCommand`.
- `tests/Re.Cli.Tests/ServerBrowserCommandTests.cs:113-198` — `result.Error.Next`, `result.Fields` `"Next"`, `LauncherNextCommand`.
- `tests/Re.Cli.Tests/DaemonStatusPayloadTests.cs:31-65` — `data.fields`/`data.payload`.
- `tests/Re.Cli.Tests/OutputConfinementTests.cs:143,218` — `schemaVersion`/`fields`.
- `tests/Re.Cli.Tests/StorageCommandTests.cs:51,78,160,165,221,318,353`; `PlayStatsCommandTests.cs:37`; `ContentCollectionCommandTests.cs:23,62,109` — `data.payload` shape.
- `tests/Re.Cli.Tests/DynamicCommandTests.cs:112-113` — `payloadType`/`schemaVersion` in machine output.
- `tests/Re.Cli.Tests/CommandCatalogTests.cs:25` — `LauncherCommandCatalog` payload.
- `tests/Re.Cli.Tests/FetchRendererTests.cs:128,149-163` — `FetchView`/`FetchProductResult` JSON keeps `fields` and hides view.
- `tests/Re.Cli.Tests/RichRendererTests.cs:18-244` — `PresentationView` rendering; `TerminalPresentationTests.cs:70-90` — `FetchView`/`PresentationView`.
- `tests/Re.Cli.Tests/UiTests.cs:144-163` — `Fallback.RenderAsync` reflection rendering; `PixelsTests.cs:2`, `RasterImageTests.cs:2` — UiKit.
- `tests/Re.Cli.Tests/CliAppTests.cs:70,163-175,249` — Respect 1.0 envelope `data.diagnostics`, `nextCommands`, `diagnostics`; includes prose `Next` → malformed next assertions.
- `tests/Re.Cli.Tests/ExitCodeTests.cs:70-75` — envelope `status == "Failure"`, `data.failed`; exit codes 0/1/2 semantics.
- `tests/Re.Cli.Tests/SurfaceFixture.cs:43,115-122` — `ProductCommandResult`/`ProductError` failed-outcome fixture.
- `tests/Re.Cli.Tests/ContributedCodeIsSurfaceAgnosticTests.cs:14-...` — surface assembly list includes `Re.Cli.UiKit`/`Re.Cli`/`Re.Host`/Spectre; only sample plugin checked, not modules/SDK.
- `tests/Re.Application.Tests/DaemonCommandTests.cs:443-515` — `CommandEnvelope` old fields/payloadType/Next parsing.
- `tests/Re.Application.Tests/Api/ApiTestSupport.cs:220-227` — old `LauncherNextCommand` fixture (W2 tests in flux; coordinate).
- `tests/Re.Module.Sdk.Tests/PublicApi.Re.Module.Contracts.txt:1089,2371-2401,2906`; `PublicApi.Re.Product.txt:102-108,468+`; `PublicApi.Re.Cli.UiKit.txt`; `BundledContractApiTests.cs:22`; `ModuleConformanceTests.cs:477-567`; `CommandRegistrationTests.cs:45-62` — contract baselines/old result types.
- `tests/Re.Modules.Tests/PartyJoinTests.cs:39-62`, `PartyRollbackTests.cs:49-56`, `ProviderLifecycleTests.cs:395-402` — `ProductCommandResult` fakes.
- Scripts: `scripts/check-sdk-consumer.sh:87,169-170,341-374`; `scripts/check-sdk-template.sh:120-132`; `scripts/check-analyzer-package.sh:85-152`.
- Docs: `docs/gui-contract.md:15-80,101,135-170,227-236,336-341`; `docs/cli.md:80-87` exit table; `docs/game-module.md:485-519`; `docs/module-sdk.md:15,90,236-244,290,314`; `docs/known-gaps.md:157`.

---

# 2. Target CLI result boundary (required design #1)

## 2.1 One typed result/diagnostic/error contract

Use the W2 `Re.Product.Api` canonical records as the single contract at the CLI adapter boundary — do not create `CliDiagnostic`/`CliError` twins:

- `ApiDiagnostic` (`src/Re.Product/Api/ApplicationApiContracts.cs:118-126`: `Code`, `Severity`, `Message`, `Hint`, `Details`, `Actions`, `Path`)
- `ApiError` (`:128-133`: stable `Code`, `Message`, `Details`, `Diagnostics`)
- `NextAction` (`:111-116`: `Kind`, `Subject`, `OperationId`, `Parameters`; never prose/argv)
- `EffectPlanView`/`ConsentGrant`/`Effect` (`:150-177`), `OperationStatus`/`OperationOutcome<T>` (`:184-194`), `ApiRedaction` (`:196+`).

CLI adapter-local wrapper (in `Re.Cli`, internal; presentation-free and JSON-only at the outer boundary):

```csharp
// Re.Cli/CliResult.cs — internal adapter boundary
public enum CliOutcome { Success, Failure, UsageError }

public interface ICliResult
{
    CliOutcome Outcome { get; }
    object? Data { get; }                    // typed payload/result; no fields bag
    IReadOnlyList<ApiDiagnostic> Diagnostics { get; }
    IReadOnlyList<NextAction> NextActions { get; }
    ApiError? Error { get; }                 // structured refusal only; no duplicated diagnostics
}

public sealed record CliResult<T>(
    CliOutcome Outcome,
    T? Data,
    IReadOnlyList<ApiDiagnostic> Diagnostics,
    IReadOnlyList<NextAction> NextActions,
    ApiError? Error = null) : ICliResult
{
    object? ICliResult.Data => Data;
}
```

- Success/normal domain outcomes return `CliResult<T>` with `Data`; refusals either throw `ApiException` (mapped to `ApiError` once at adapter) or return `CliResult<T>` with `Outcome=Failure` and `Error`/`Diagnostics`. Do not duplicate the same failure in `Error` and `Diagnostics`; envelope diagnostic mapping reads `Error` if present, otherwise `Diagnostics`.
- `OperationDiagnostic` (`src/Re.Module.Contracts/Application/OperationModels.cs:32-38`) is the only module-facing diagnostic shape left. In B1 add **one** mapper at the application/CLI boundary (`OperationDiagnostic` → `ApiDiagnostic`, preserving `Code`, `Message`, severity, `Item`/`Recoverable` into `Details`; `Hint`/`Path`/`Actions` when present). Do not extend contract-4 positional records unless the Stage 3 owner approves an additive API-baseline change; move the canonical diagnostic/next-action records into `Re.Module.Contracts`/`rook-core` in B2/S5 per target ownership and delete the mapper then. No third diagnostic type.
- Machine serialization: use descriptor `PayloadType`/registered source-generated `JsonTypeInfo` (a CLI `JsonSerializerContext` for CLI-local payloads, `ApplicationApiJsonContext` for API records) rather than `JsonSerializer.SerializeToNode(result, result.GetType(), MachineJson)` at `RespectAdapter.cs:314`. `data` is the typed payload/result directly; no `fields`, `succeeded`, `payload` wrapper, `payloadType`, `schemaVersion`, or duplicate `data.error`.

## 2.2 Terminal presentation lives in command presenters

- Add `Re.Cli/Presentation/` with:
  - `ICliPresenter` / `PresenterRegistry` keyed by command id/result type/descriptor (registered alongside command declarations; no implicit reflection lookup).
  - Presenters for built-in/platform commands: `StatusPresenter`, `OverviewPresenter`, `DoctorPresenter`, `SettingsPresenter`, `ContentPresenter`, `ModuleInventoryPresenter`, `SessionPresenter`, `KernelPlanPresenter`, etc.
  - `LegacyModuleResultPresenter` — the **only** compatibility adapter for contract-4 module handlers still returning `ProductCommandResult`/`RichProductResult`/`FetchProductResult`/`IPresentableResult`/`IRichlyPresentable`. Owner: `ResultCut`. Removal condition: B2/Stage 3 contract-5 cut (all modules migrated).
  - Presenter-owned terminal renderers that absorb `RichRenderer`/`FetchRenderer` drawing code (`Re.Cli/Presentation/FetchPageRenderer.cs`, `CardListRenderer.cs`, `FactsRenderer.cs`) and use UiKit/Spectre primitives directly. Delete `RichRenderer.cs`, `FetchRenderer.cs`, and `UiKit/Fallback.cs` as adapter-level dispatch/reflection paths; delete `Fallback.RenderAsync` reflection property walk (`Fallback.cs:12-88`). `Fallback.RenderFields` can be replaced by presenter helpers; no generic object-property scraping.
- Handlers return typed data + diagnostics/actions only; presenters build all human labels/tables/cards/fetch pages. `Fields`/`ResultField`/`PresentationView`/`FetchView` are not part of the result contract. Presenters may use typed `GameCard`, `DoctorReport`, `ContentProfile`, `ModuleSummary`, etc. directly or CLI-local view models in `Re.Cli.Presentation` (never in `Re.Product`/module contracts).
- Built-in `Re.Cli/Commands` (`ContainCommand`, `EnumerateCommand`, `KernelCommands`, `KindsCommand`, `PluginListCommand`, `PresentCommand`, `SessionCommands`, `SnapshotDescribeCommand`, `DoctorCommand`) migrate from `IPresentableResult`/`IRichlyPresentable`/`ProductCommandResult` to typed result records + presenters. `DoctorCommand` uses W2 `IOverviewApi.GetDoctorReportAsync`/`DoctorReport` rather than `DoctorResult` root fields (`DoctorCommand.cs:29-47`).
- `ProductPresentation.cs`/`FetchPresentation.cs`/`ProductContracts.cs` remain only for legacy module adapter until B2; internal `Re.Cli.App`/`Re.Cli`/`Re.Modules` must stop using them flow-by-flow (no new uses; guard test).

## 2.3 `--json`, envelope, exit codes, diagnostics, next commands

Target `--json` output is the Respect 1.1 envelope only:

```json
{
  "contractVersion": "...",
  "status": "success|failure|usage...",
  "exitCode": 0,
  "data": { /* typed payload/result, serialized once */ },
  "nextCommands": [ { "command": "...", "arguments": ["..."] } ],
  "diagnostics": [
    { "code": "...", "severity": "error|warning|info", "message": "...", "hint": "...", "details": { } }
  ]
}
```

- `data` is typed payload/result, never a fields/label bag. No `payloadType`/`schemaVersion` inside `data`; payload shape is named by descriptor/output schema/catalog.
- `diagnostics` are built from `ApiError`/`ApiDiagnostic`; `Details` map to Respect 1.1 `Diagnostic.Details`; redact recursively through `ApiRedaction` and Respect's redaction before writing. `Path`/`Actions` either map to Respect diagnostic metadata/details or `nextCommands`; never prose.
- `nextCommands` are produced only from typed `NextAction` + descriptor route resolution (`NextActionResolver` in `Re.Cli`): map `(Kind, Subject, OperationId, Parameters)` to descriptor command id + bound arguments using descriptor metadata; terminal presenter renders the human `Next: rl ...` line from the same resolved command. Never tokenize/parse prose or old `ProductError.Next`; `RespectAdapter.TryNextCommand` (`:385-408`) and `CommandEnvelope.ParseArgv` (`:219-269`) are deleted. For CLI-only commands that need an exact route, emit a typed `NextAction` with command id/operation id + parameters, not a raw argv string.
- `--json` compatibility: **delete `fields`, `data.succeeded`, `data.payload`, `payloadType`, `schemaVersion`, `data.error` duplicate, and prose-derived `nextCommands` in one cut (B1b)**. No compatibility flag/second envelope path. Rewrite `docs/gui-contract.md`, `docs/cli.md`, and all in-repo tests/scripts. Legacy module results through `LegacyModuleResultPresenter` use `ProductCommandResult.Payload` as `data` if present; `Fields` are ignored for JSON (terminal legacy rendering only); structured `Error` maps to `ApiError`/diagnostic; `Error.Next` is dropped. Modules without typed payloads lose `data` until B2 migration; this is the deliberate clean cut (coordinate Flutter/S6, see risks).
- Exit codes: one mapping `CliExitCodes.Map` in `Re.Cli`: success/normal domain outcome (including consent declined/no-op) → `0`; failure/refusal (`ApiError`, `OperationStatus.Failed/Canceled/RecoveryRequired`, legacy failed outcome) → `1`; usage/binding/descriptor validation (Respect `InvalidValueException`, unknown command, missing subcommand) → `2`. Keep documented table `docs/cli.md:80-87`; preserve `ExitCodeTests` semantics (declined launch 0, consent refusal apply 1, unknown command 2, process nonzero exit maps to 1 not child code). No second status/exit derivation in `CompleteResult`/`WriteMachineFailure`.
- Stderr failure line: derive from typed `ApiError.Message`/first error diagnostic, not field labels; `WriteMachineFailure` field-label switch deleted.
- Prompt/event mapping: update `Re.Cli/JsonPrompt.cs` mapping to typed `OperationPrompt`/`PromptAnswer` where API operations flow through CLI; `IPrompt` module interface stays until Stage 3. Secrets redacted across errors/diagnostics/events/logs.

## 2.4 Module-facing contract and UiKit cut (B2, atomic with S5/Stage 3)

B2 lands in the Stage 3 contract-5/manifest-5/package-2/signature-6 train, not B1:

- Remove from `Re.Module.Contracts`: `ProductCommandResult`/`ProductError`/`RichProductResult`/`ProductCommand`/`IProductOperations` and subtypes where replaced by generated operation handlers; `ProductPresentation.cs`; `FetchPresentation.cs` (`FetchView`/`FetchArt`/`IFetchPresentable`/`FetchProductResult`); presentation/argv fields from `LauncherContract.cs` (`LauncherNextCommand`, `LauncherStepView.Command`, `LauncherGameView.Next/NextCommand`, `LauncherPlayView`, etc.), `GameStatus.Next/NextCommand`/`ReadinessStep.Command`, `ContentResolution.Next`/`ContentApplyResult.Next/NextCommand`, `GameUpdateCheck.ExternalCommand`, `ServerBrowserJoin.Command`, `GameVersionContracts.Next`, `DiagnosticContracts.Next`, `AccountModels.Next`, `NetplayContracts.Next`.
- Remove from `Re.Product`: `LauncherSurfacePayloads.cs` (or move reusable domain DTOs to `Re.Product.Api`/domain contracts first), `LauncherCommandCatalog.cs`, `SharingPayloads.cs` duplicates, old `TypeForwards.cs` shims; remove `Re.Module.Sdk` UiKit/Spectre/SkiaSharp project/package/bundle refs (`Re.Module.Sdk.csproj:27,37,69`) and `Re.Module.Sdk/TypeForwards.cs`; remove `Re.Module.Testing` Re.Cli/UiKit/Spectre refs and replace `ModuleTestHost` with generated dispatcher/test broker (Stage 3); remove UiKit from bundled modules/samples/templates (`ModuleTemplate.cs:619-724`, `scripts/check-sdk-*`, `check-analyzer-package.sh`).
- `Re.Vocab.Core` presentation types (`rook-core/src/Re.Vocab.Core/Presentation.cs`, `Verbs.cs:275-305`) are public in rook-core and referenced by `Re.Module.Contracts`; B2/Stage 3 must move them out of the module-facing dependency graph (CLI-only assembly) or split `Re.Vocab.Core`, coordinate with `rook-core` owner and regenerate approval baselines.
- Official module migration: `rook-modules` 53 files, `rook-games` 89 files (plus Minecraft UiKit exception `Re.Module.Minecraft.csproj:19`, `InstanceIconStore.cs:2`); `Re.Module.Accounts`/`Re.Module.Sharing` in this repo; `Re.Module.Sdk.Tests` baselines and `BundledContractApiTests.cs`; `docs/game-module.md`, `docs/module-sdk.md`, `docs/app-invariants.md`, `AGENTS.md`/`CONTRIBUTING.md`; sibling gates.
- `Re.Cli.UiKit` remains the internal CLI terminal library for presenters/tests (target table); it is no longer packable/bundled for modules. `Re.Cli.UiKit` tests (`PixelsTests`, `RasterImageTests`, `UiTests`) stay CLI-owned; `PublicApi.Re.Cli.UiKit.txt`/`BundledContractApiTests.cs` remove it from the SDK contract baseline.

---

# 3. Ordered S2 sub-slices (deletion-first)

No slice may add a parallel truth or temporary adapter without an owner and removal condition. Sub-slices are small vertical cuts; each deletes old paths it replaces.

| Slice | Owner | Files / deletions | Migration order / acceptance |
|---|---|---|---|
| **S2-0 Preconditions & immediate dead cleanup** | ResultCut + Respect/Rook release | Remove unused `using Re.Cli.UiKit;` `Re.Cli.App/PlayStatsProductPlugin.cs:6`; unused `using Re.Cli;`/`Re.Cli.Commands;` `Re.LauncherHost/DaemonComposition.cs:9-10`; bump Respect pin in `Directory.Packages.props:17-20` to 1.1 package (after Respect release/feed; `RespectFinalReview` pending); add initial architecture/source guards | No behavior change; scoped builds/tests for touched projects; guard `Re.Product.Api`/`Re.Application.Api` presentation-free already exists (`SettingsContractsAndGuardsTests.cs:309-360`); do not edit API files owned by `S4Cut1Ledger` |
| **S2-1 Host→CLI seam removal** | CliHost / S2 | Move non-presentation descriptor/route/group conversion out of `Re.Cli`: `RespectAdapter.TryRoute`/`ToContribution`/`CommandRoute`/`ProviderName` (`RespectAdapter.cs:59-198`) and `ReCliApplication.SynthesizeGroups` (`ReCliApplication.cs:482-570`) into host/neutral surface; move `PlatformStatusSource`/`ApplicationSummary`/`ApplicationDescription`/projection (`PlatformStatusCommand.cs:25-35,216-316`) to `Re.Application`/host; move host-used prompt/progress primitives (`TerminalPrompt`, `JsonPrompt`, `WorkerPrompt`, `ConsoleOperationProgress`, `JsonOperationProgress` in `Re.Cli`) to host or inject via `LauncherHostOptions`; move `ReCliPlugin` registration (`HostRuntime.cs:160-161`) to `Re.Cli.App/PlatformComposition` callback; move passive help/manual application construction out of host (`CommandSurfaceReadModel.CreateApplication/RunHelpAsync`, `LauncherApplicationOptions.cs`, `LauncherGuide.cs`) behind a host callback/CLI-owned renderer; remove `ReCliSurface`/`ReCliGroup` from host DTOs (`ActiveCompositionCapture.cs:18-19,68-69`, `LauncherComposition.cs:110-115`); drop `Re.LauncherHost.csproj:22` Re.Cli reference; keep `WorkerPrompt`/isolated worker out of new seam (S5 deletes) | Host compiles without Re.Cli/UiKit; active/passive parity: `LauncherHostTests`, `PassiveHostTests`, `PassiveCommandSurfaceTests`, `PlatformStatusReadModelTests`, `TerminalPresentationTests`; add architecture guard (`Re.LauncherHost` no Re.Cli/UiKit/Daemon/Avalonia) |
| **S2-2 CLI result + presenter kernel (B1a)** | ResultCut | Add `Re.Cli/CliResult.cs`, `Re.Cli/Presentation/*` (`ICliPresenter`, `PresenterRegistry`, `CliExitCodes`, `CliJsonContext`, `LegacyModuleResultPresenter`, presenter renderers); rework `RespectAdapter.RenderResultAsync` to one path; delete `RespectAdapter.RenderMachineResult` reflection/payloadType injection `:311-322`, `CompleteResult`/`TryNextCommand` `:371-408`, `WriteMachineFailure` field switch `:412-431`; delete `Re.Cli/RichRenderer.cs`, `Re.Cli/FetchRenderer.cs`, `Re.Cli.UiKit/Fallback.cs` as adapter paths; migrate built-in `Re.Cli/Commands/*` from `IPresentableResult`/`IRichlyPresentable`/`ProductCommandResult` to typed records + presenters (`ContainCommand`, `EnumerateCommand`, `KernelCommands`, `KindsCommand`, `PluginListCommand`, `PresentCommand`, `SessionCommands`, `SnapshotDescribeCommand`, `DoctorCommand`); add `OperationDiagnostic`→`ApiDiagnostic` mapper (one place) | Build kernel first; migrate built-ins; presenter unit tests (`RichRendererTests`/`FetchRendererTests`/`TerminalPresentationTests`/`UiTests` rewritten for presenter renderers); `BindingTests` unchanged; `CommandPayloadTypeTests`; guard: no `Fields`/`ProductPresentation`/`PresentationView`/`FetchView` in internal commands; `LegacyModuleResultPresenter` owner ResultCut/removal B2 |
| **S2-3 Machine envelope cut + CommandEnvelope seam (B1b)** | ResultCut (coordinate S4a) | Respect 1.1 envelope rendering in `RespectAdapter`; remove `MachineJson` reflection serialization `:28-31,314`; remove `payloadType`/`schemaVersion` injection `:317-319`; map `ApiDiagnostic`/`ApiError`/`NextAction` to `diagnostics.details`/`nextCommands`; one exit-code map; replace `CommandEnvelope.cs` with minimal `RespectEnvelopeReader` (no field labels, no `ParseArgv`, no prose Next) for old daemon callers `CommandSessionHost.cs:863`, `DaemonServer.cs:483`, owner ResultCut/removal S4; update `DaemonCommandTests`; rewrite docs `docs/gui-contract.md`, `docs/cli.md`, `docs/game-module.md`, `docs/module-sdk.md`; rewrite/delete tests pinning fields/payloadType/schemaVersion/prose Next (`AccountListPresentationTests`, `PassiveHostTests`, `PassiveLibraryReadTests`, `PlatformStatusCommandTests`, `PlatformStatusReadModelTests`, `ModuleManagementTests`, `ContentCommandTests`, `ServerBrowserCommandTests`, `DynamicCommandTests`, `DaemonStatusPayloadTests`, `OutputConfinementTests`, `StorageCommandTests`, `PlayStatsCommandTests`, `CliAppTests`, `ExitCodeTests`, `CommandCatalogTests`, `ModuleShowTests`, `ContentCollectionCommandTests`, `DaemonCommandTests`, etc.) | **Sequencing blocker:** old daemon spawns `rl --json` and Flutter/Rust expect old `payload_json`/`data_json`/`payloadType`/`schemaVersion`; either land after S4a removes child `rl` execution, or keep `RespectEnvelopeReader` + old daemon mapping with explicit S4 removal (see risks). Golden envelope tests: success/refusal/usage/long-running/operation; exit 0/1/2; typed `data`; no `fields`/`payloadType`/`schemaVersion`; `diagnostics.details`; structured `nextCommands`; secret redaction; no label/prose parser guard |
| **S2-4 Structured invocation binding** | ResultCut / CLI | Replace `RespectAdapter.PluginHandler.BuildInput`/`Resolve`/`ToEnum`/`ToId` reflection (`RespectAdapter.cs:554-646`) with Respect 1.1 `StructuredInvocation.Bind` + descriptor metadata/cached binders; dynamic handler `:433-493` uses same binder; remove `GetConstructors`/`GetProperties`/`Type.GetType`/`Activator` from adapter; keep typed input records and descriptor wire-name/enum/id metadata | Requires Respect pin bump; tests `BindingTests`, `DynamicCommandTests`, `CommandInputWireTypeTests`, `CommandDeclarationBuilderTests`, `SurfaceAdmissionTests`, `CatalogAdmissionTests`; add no-reflection source guard |
| **S2-5 Flow slices over `IApplicationApi`** | ResultCut/CLI + Application/ApiV0 (after W2 wiring) | **Prereq:** wire `ApplicationRuntime`/`IApplicationApi` into `Re.LauncherHost` active generation (currently absent); `ProductSettingsService` move from `Re.LauncherHost/ProductSettingsService.cs:32` to `Re.Application`; then ordered vertical cuts: (1) overview/status/doctor (`OverviewProductPlugin.cs`, `PlatformStatusCommand.cs`, `DoctorCommand.cs` → `IOverviewApi`; delete CLI projection/LauncherGameView producers; passive status host returns typed data + CLI presenter); (2) settings/local identity (`SettingsProductPlugin.cs` → `ISettingsApi`; delete `SettingDisplay`/fields/views); (3) accounts (`modules/Re.Module.Accounts/AccountCommands.cs`, `AccountOperationsAdapter.cs` → `IAccountsApi`; keep `IAccountListing` completion seam; delete Rich/ProductPresentation); (4) content/deployment/packs/updates (`ContentProductPlugin.cs` 920, `ContentDeploymentOperations.cs` 550, `ContentDeploymentCommands.cs`, `ContentUpdatePolicyProductPlugin.cs`, `GameUpdateProductPlugin.cs` → `IContentApi`; split declarations/presenters from adapters; keep archive/collection/download CLI-only until API coverage); (5) games/targets/launch (`GameTargetProductPlugin.cs`, `KernelCommands` launch → `IGamesApi`; delete `LauncherNextCommand`/Next producers in CLI); (6) module management/registry (`ModuleManagementOperations.cs` 2881 + partials, `ModuleManagementPlugin.cs`, `ModuleInventoryPresentation.cs` 380, `AssetManagementPlugin.cs` → typed module service + shared presenter; delete `ModuleInventoryPresentation`; passive `PassiveHost.cs:345,367,388` uses shared typed builder/presenter; split authoring tooling); (7) daemon/ops CLI (`DaemonProductPlugin.cs`, `DaemonCommands.cs` → typed presenter; service swap to `Re.Daemon.Client` in S4; don't rewrite old transport in S2); (8) remaining CLI-only tools (`ProductUpdateService.cs` split, `CaptureProductPlugin`, `SaveProductPlugin`, `PlayStatsProductPlugin`, `BackupProductPlugin`, `StorageProductPlugin`, `ServerBrowserProductPlugin`, `RecipeFeedProductPlugin`, `LegacyRootImportProductPlugin`, `TrustProductPlugin`, `PlatformStatusPlugin`) → typed CLI result + presenter; split `ProductUpdateService` along manifest/install/daemon boundaries; delete old result/presentation paths per flow | Each flow deletes its old plugin/payload/presentation in same slice; tests per flow (`PlatformStatusCommandTests`, `SettingsTests`, `AccountListPresentationTests`, `ContentCommandTests`, `ContentDeploymentCommandTests`, `ContentPackCommandTests`, `ContentUpdateCommandTests`, `ContentCollectionCommandTests`, `ContentArchiveCommandTests`, `ContentDownloadCommandTests`, `GameTarget`/`LaunchCommandTests`, `ModuleManagementTests`, `ModuleShowTests`, `ModuleIndexTests`, `ModuleRegistryTests`, `DaemonStatusPayloadTests`, `UpdateTests`, `CaptureCommandTests`, `SaveCommandTests`, `PlayStatsCommandTests`, `BackupTests`, `StorageCommandTests`, `ServerBrowserCommandTests`, `LegacyRootImportTests`, `TrustCommandTests`); parity/API tests; no `ProductCommandResult`/`RichProductResult`/`FetchView`/`ProductPresentation` left in `Re.Cli.App`/`Re.Cli`/`Re.Modules` |
| **S2-6 B2 module-facing cut** | ContractCut + ResultCut + sibling repos; **atomic with S5/Stage 3** | Delete module contracts presentation/argv types (`ProductContracts.cs`, `ProductPresentation.cs`, `FetchPresentation.cs`, `LauncherContract.cs` presentation/next members, `Next`/`NextCommand`/`ExternalCommand` fields listed §1.2); delete `Re.Product/LauncherSurfacePayloads.cs`, `LauncherCommandCatalog.cs`, `SharingPayloads.cs` duplicates, `TypeForwards.cs`; remove UiKit/Spectre/SkiaSharp from `Re.Module.Sdk` (`Re.Module.Sdk.csproj:27,37,69`), `Re.Module.Sdk/TypeForwards.cs`, `Re.Module.Testing` refs; remove UiKit from modules/samples/templates/scripts (`ModuleTemplate.cs:619-724`, `check-sdk-*`, `check-analyzer-package.sh`); move/delete `Re.Vocab.Core` presentation types; migrate `rook-modules` 53 files, `rook-games` 89 files (Minecraft UiKit `Re.Module.Minecraft.csproj:19`, `InstanceIconStore.cs:2`), in-repo `modules/Re.Module.Accounts`/`Sharing`, samples; update API baselines via scripts; update docs/AGENTS/CONTRIBUTING/app-invariants | Never land before contract-5/manifest-5/package-2/signature-6 train; coordinate with S6 Flutter deletion (payload schemas/Dart models reference old records); gates: sibling repo builds, `BundledContractApiTests`, `PublicApi.*` regenerated, `check-sdk-consumer.sh`, `check-sdk-template.sh`, `check-analyzer-package.sh`, `check-module-provenance.sh`, no presentation/UiKit/argv in module/SDK packages, generated fixture end-to-end |

---

# 4. Risks, blockers, dependencies, skip list

## 4.1 Blockers / ordering

1. **Respect pin upgrade is a hard prerequisite** for S2-3/S2-4: `Directory.Packages.props:17-20` pins 1.0.0; Respect 1.1 `StructuredInvocation.Bind`, `Diagnostic.Details`, `CommandCatalogSnapshot` are uncommitted/under final review in Respect repo (`RespectFinalReview` running; `RespectReviewFix` done). Release/feed + pin bump + baseline regeneration must land before using those APIs. Do not build a parallel invocation/diagnostics mechanism.
2. **W2 API is in flux and unwired**: `S4Cut1Ledger` owns `src/Re.Application/Api/**` and `src/Re.Product/Api/**`; do not edit them concurrently. `IApplicationApi`/`ApplicationRuntime` have no production caller yet; `ProductSettingsService` is still in `Re.LauncherHost/ProductSettingsService.cs:32` (226 lines). S2-5 flow slices depend on a host wiring slice (`LauncherHost` creates `ApplicationRuntime` and exposes `IApplicationApi`) and on API owner adding missing operations (`IModulesApi`, sharing, updates, captures/saves/playstats, backup/storage/server browser, generic module operations). `ApplicationRuntime` is process-scoped in v0; daemon ledger is S4.
3. **Host→Re.Cli seam**: `Re.LauncherHost.csproj:22` references Re.Cli; 11 host files use `ReCliApplication`/`RespectAdapter`/`LauncherGuide`/`PlatformStatusCommand`/prompts/progress/`ReCliPlugin`/`ReCliSurface`. S2-1 must remove it (or explicitly track with guard/removal); passive help rendering and isolated-worker paths make this non-trivial. Stage 3/S5 removes isolated worker/`WorkerPrompt`; don't move worker protocol into the new seam.
4. **Old daemon/Flutter/Rust compatibility vs B1b envelope cut**: old `CommandSessionHost` spawns `rl --json --no-color` (`CommandSessionHost.cs:863` parses stdout) and Rust `rookd`/Dart clients consume `DaemonCommandResult` with `payload_json`/`data_json`/`payloadType`/`schemaVersion`/`fields` (`DaemonProtocol.cs:163-205`; `apps/desktop/lib/src/domain/payloads.g.dart`; `protocol/rook/v1/launcher.proto:69-85`; `daemon/src/backend.rs:697-745`). Changing `rl --json` in B1b breaks that path unless S4a has already removed child `rl` execution or a temporary reader/mapping exists. Recommended order: land **B1a** (S2-2 result/presenter kernel, internal) now; land **S4a** in-process daemon command execution; then land **B1b** (S2-3 envelope cut) before S6, deleting `CommandEnvelope`/old daemon parser. If S2 must stay strictly before S4, keep `RespectEnvelopeReader` + old daemon mapping with owner ResultCut and explicit removal condition S4, and do not claim Flutter payload compatibility.
5. **Flutter/payload codegen deletion coupling**: `Re.PayloadGen`, `protocol/payload-schemas.json`, `apps/desktop/lib/src/domain/payloads.g.dart`, `scripts/check-gui-payloads.sh` reference `Launcher*`/`ProductCommandResult`/`fields`/`payloadType`/`schemaVersion`. B2 deleting `LauncherSurfacePayloads`/`SharingPayloads`/`LauncherCommandCatalog`/`LauncherPlayView` and B1b deleting envelope fields break Flutter; follow S5/S6 landing order (S5 generator/Stage 3 prep, S6 Avalonia + Flutter/Rust deletion, S5 contract cut/B2, or delete Flutter in same train before B2). Do not port Flutter.
6. **Stage 3/contract-4 safety**: `Re.Module.Contracts` is contract 4 (`ModuleContracts.cs:21`); `Re.Module.Contracts` loader refuses other versions before constructing module types. Do not remove presentation/CLI result types from contract 4 in B1; do not change `ModuleManifest.cs`/`ModuleTrust.cs`/`ModuleManagementOperations.Pack.cs`/`protocol/module.schema.json`/`scripts/check-module-schema.sh`/`docs/module-schema.md`/`docs/sandbox-roadmap.md` Cut 3b-owned files. B2 must be atomic with Stage 3 contract 5/manifest 5/package 2/signature 6 and W3's canonical emitter; do not add a second descriptor/snapshot format in S2. Respect 1.1 `CommandCatalogSnapshot` vs existing `CommandSurfaceSnapshot` seam stays S1/S5-owned; don't add fields/validators.
7. **W2 contracts still reference legacy DTOs**: `Re.Product/Api/OverviewAndGamesContracts.cs:38-48` uses `LauncherGameInstallEvidence`, `GameCapabilities`, `LauncherIdentityView`, `LauncherInstanceView`, `LauncherPlayGameStatsView`; `AccountsOperationsSettingsContracts.cs:14` uses `LauncherAccountProvider`; `ContentContracts.cs:279`/`ContentApi.cs:643,665` use `LauncherContentDeploymentVerification`; `ApplicationApiJsonContext.cs:64,136`. B2 must move reusable domain DTOs into `Re.Product.Api`/domain contracts before deleting/moving old records, and update `ApplicationApiJsonContext`/API baselines. W2 `OverviewApi.ProjectCard` (`OverviewApi.cs:160`) currently derives coarse `NextAction` (`game.launch`/`game.ready`/`game.setup`) without command/route params; CLI `NextActionResolver` needs richer typed intent/parameters from API owner for exact terminal `Next`/`nextCommands`.
8. **Module coverage gaps**: W2 API has overview/games/targets/launch/content/deployment/packs/updates/accounts/settings/operations/state, but no `IModulesApi`, sharing, captures/saves/playstats, backup/storage/server browser/recipe feed/legacy import, launcher update check/apply/rollback, or generic module operation registry. Do not force CLI-only maintenance/authoring tools into the GUI API; keep them as typed CLI handlers/presenters until S3/S5. `IProductOperations` subtypes `IInstanceOperations`/`IVersionOperations`/`IJavaOperations`/`IModOperations`/`IPackOperations`/`ISnapshotOperations` have no in-repo implementations (`ProductContracts.cs:16-38`); external modules may implement — cross-repo audit before B2 deletion.
9. **`ProductSettingsService` / host composition**: moving `ProductSettingsService` to `Re.Application` is a prerequisite for clean API wiring; S2 should not edit `Re.LauncherHost` composition in a way that conflicts with W1 fixes or S4Cut1Ledger. Coordinate with `HostWave1Fix`/ApiV0 owner.
10. **Public API baselines**: B1 changes to `Re.Application`/`Re.Product`/`Re.Cli.UiKit`/`Re.Module.Contracts` require regenerating `tests/Re.Module.Sdk.Tests/PublicApi.*.txt` via scripts (`contracts.sh update`, `RL_UPDATE_SDK_API_BASELINE` only deliberately), never hand-edit; `BundledContractApiTests` covers bundled surfaces. `Re.Product/TypeForwards.cs` (209 lines) and `Re.Module.Sdk/TypeForwards.cs` remain until B2.

## 4.2 Skip as over-engineering

- No new `CliDiagnostic`/`CliError`/`CliNextAction` twins; use `Re.Product.Api` records and one boundary mapper for `OperationDiagnostic`.
- No `--json` compatibility mode or dual `fields` envelope; no legacy renderer dispatch beyond single `LegacyModuleResultPresenter` (owner/removal S5/B2).
- No new snapshot schema/descriptor emitter/validator; no second group/root metadata (S1/S5 own descriptor metadata); no new `CommandCatalogSnapshot` wrapper.
- No generic presenter DSL or schema-driven generic CLI form for platform commands; simple explicit presenters per command/domain. Module-declared operation forms are Stage 3/generic module operations only.
- No rewrite of `DaemonProtocol`/`CommandSessionHost`/Rust/proto/Flutter in S2; S4/S6 own those. No language-neutral wire.
- No arbitrary partial split of `ProductUpdateService` beyond responsibility boundaries; no API surface for maintenance/authoring tools unless a real journey needs it.
- Do not delete `IAccountListing` (live completion), `LauncherInstanceView`/`GameCapabilities`/`LauncherIdentityView` domain DTOs used by W2 API, or `Re.Cli.UiKit` renderer primitives used by CLI presenters/tests.

---

# 5. Dead code / immediate deletions after W1/W2

**Already removed by W1 (keep deleted; no resurrection):** `src/Re.Cli.App/PassiveCliRead.cs`, `PassiveLibraryRead.cs`, `CommandSurfaceReadModel.cs`, `PlatformStatusReadModel.cs`, `CompletionQueryFastPath.cs`, `Completion/CompletionCache.cs`, `CompletionCachePlugin.cs`, `CompletionProfilePaths*.cs`, `ProductSettingsReadModel.cs`, `LauncherGuide.cs` (moved to `Re.Cli`), `PlatformCommandRoots.cs`, `SandboxBrokerWorkerDispatcher.cs`; `src/Re.Modules/ModuleCatalogReadModels.cs` + tests (already deleted); `Program.cs` 1,377 → 9 lines. Evidence: `src/Re.Cli.App` now only contains `Program.cs`, `PlatformComposition.cs`, product plugins/services, `OutputPathGuard.cs`, `Brand/`; `src/Re.LauncherHost` owns `PassiveHost.cs`, `StaticReadModelStore.cs`, `CommandSurfaceReadModel.cs`, etc. Stale docs refs remain in `docs/sandbox-roadmap.md:19` (Cut 3b/other owner) and `workspace/performance-roadmap.md`/`gui-api-design-proposal.md` were updated per roadmap.

**Immediate safe deletions (low risk, no caller):**
- `src/Re.Cli.App/PlayStatsProductPlugin.cs:6` unused `using Re.Cli.UiKit;` — no UiKit symbol in file.
- `src/Re.LauncherHost/DaemonComposition.cs:9-10` unused `using Re.Cli; using Re.Cli.Commands;` — grep finds no `Re.Cli` symbol in file.
- Remove stale doc references when touching docs, but do not edit Cut 3b-owned docs.

**Dead-in-repo but externally consumed (do not delete before B2/S6):**
- `LauncherPlayView` (`LauncherContract.cs:405`) has no in-repo producer; only contract/type-forward/docs/Dart; external games may use.
- `LauncherSurfacePayloads.cs` records: most still consumed by `Re.Cli.App` plugins, W2 API (`LauncherContentDeploymentVerification`), and Flutter `payloads.g.dart`/`payload-schemas.json`; delete per-flow only after API migration and Flutter/S6 coordination.
- `SharingPayloads.cs` live in `modules/Re.Module.Sharing`; `LauncherCommandCatalog.cs` live in `CommandCatalogPlugin`/`CommandManual`/`RespectAdapter`/tests/Flutter.
- `IProductOperations` subtypes `IInstanceOperations`/`IVersionOperations`/`IJavaOperations`/`IModOperations`/`IPackOperations`/`ISnapshotOperations` (`ProductContracts.cs:16-38`) have no in-repo implementations; external modules may implement — B2 audit.
- `Re.Product/TypeForwards.cs` and `Re.Module.Sdk/TypeForwards.cs` still needed for old-layout binary compatibility until B2.
- `Re.Application/Operations/CommandEnvelope.cs` heuristics are obsolete for new typed path but still called by old daemon `CommandSessionHost.cs:863`/`DaemonServer.cs:483`; replace with `RespectEnvelopeReader` in S2-3 or delete with S4.
- `Re.Cli/RichRenderer.cs`/`FetchRenderer.cs` still used by `RespectAdapter` legacy path until S2-2; `ModuleInventoryPresentation.cs` still used by `PassiveHost.cs:345,367,388` until module slice S2-5.
- `Re.Cli/Commands/PlatformStatusCommand.cs` constants `ApplicationSummary`/`ApplicationDescription`/`BrowseGames`/`PackageAdvice`/`Ready` still referenced by `LauncherApplicationOptions.cs:19-20` and `OverviewProductPlugin.cs:39-44,56`; move before deleting the command.
- `Re.Cli/WorkerPrompt.cs`/isolated worker paths still used by `HostRuntime.cs:103` and `ActiveComposition.cs:203,298,301`; Stage 3/S5 deletes; S2-1 must move/remove host reference or explicitly track until S5.

---

# 6. Focused test gates / guards

- **Golden envelope/exit-code**: new golden tests for success, typed refusal, usage error, long-running/operation result; assert Respect 1.1 `contractVersion`/`status`/`exitCode`/`data`/`nextCommands`/`diagnostics[].details`; no `fields`, `payloadType`, `schemaVersion`, `data.error`, prose-derived next; exit codes 0/1/2; redaction across errors/diagnostics/events/logs; update `ExitCodeTests`, `CliAppTests`.
- **Presenter tests**: per-command presenter tests replacing `RichRendererTests`/`FetchRendererTests`/`TerminalPresentationTests`/`UiTests`; active-vs-passive parity (`PassiveHostTests`, `PassiveCommandSurfaceTests`, `PassiveLibraryReadTests`, `PlatformStatusReadModelTests`); zero-work sentinel `scripts/check-passive-zero-work.sh`; passive budgets unchanged.
- **Binding tests**: `BindingTests`, `DynamicCommandTests`, `CommandInputWireTypeTests`, `CommandDeclarationBuilderTests`, `SurfaceAdmissionTests`, `CatalogAdmissionTests`; structured invocation JSON/value map; no-reflection guard on `RespectAdapter`.
- **Contract/architecture guards**: extend `scripts/check-architecture.sh` (currently checks 7 rules only, `:26-40`): host no `Re.Cli`/UiKit/Daemon/Avalonia; `Re.Product`/`Re.Application` no CLI/UiKit/Spectre/Respect; `Re.Module.Contracts`/`Re.Module.Sdk` no UiKit/Spectre/SkiaSharp/host/CLI; `Re.Cli.UiKit` only CLI/tests; source guards no `ProductCommandResult`/`RichProductResult`/`FetchView`/`ProductPresentation`/`Fields`/`ProductError.Next`/`NextCommand` in internal commands/API; no `GetConstructors`/`Activator`/`Type.GetType` in adapter; no `ParseArgv`/field-label scraping in `CommandEnvelope`.
- **API/module contract tests**: `SettingsContractsAndGuardsTests.cs:309-360` pattern extended to module contracts after B2; `BundledContractApiTests`; regenerate `PublicApi.*.txt` via scripts; `check-sdk-consumer.sh`, `check-sdk-template.sh`, `check-analyzer-package.sh`, `check-module-provenance.sh`; sibling gates `rook-modules`/`rook-games`/`rook-core`/`rook-devkit`/`rook-registry` for B2; generated fixture through CLI/daemon/Avalonia in Stage 3.
- **Docs**: rewrite `docs/gui-contract.md` (remove `fields`/`payloadType`/`schemaVersion`/`data.error` contract), `docs/cli.md` (exit table `:80-87` retained; envelope wording), `docs/game-module.md` (`:485-519` old result/FetchView), `docs/module-sdk.md` (`:15,90,236-244,290,314`), `docs/app-invariants.md` (`:23` UiKit exception), `docs/known-gaps.md` (`:157`), `AGENTS.md`/`CONTRIBUTING.md` UiKit notes; keep Cut 3b-owned docs untouched by other owners.

**Bottom line:** S2 should delete the old result/envelope/presentation layer in the CLI/host/local-internal path first (S2-0/1/2/4), split the machine envelope cut (S2-3) around S4a/Flutter compatibility, migrate flows vertically over W2 `IApplicationApi` as API operations and host wiring become available (S2-5), and land module-facing presentation/UiKit removal only in the atomic Stage 3/B2 train with cross-repo module migration (S2-6).