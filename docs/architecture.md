# Architecture

Status: current · Owner: rook · Read next: [app-invariants.md](app-invariants.md), [activation and budgets](sandbox-performance.md)

Rook is a modular platform, not a single launcher binary with game branches. The base artifact
contains the host, the kernel, durable product services, the CLI and the typed daemon. Games,
account providers and other capabilities arrive as startup modules.

The full public component table lives here rather than in the root README so a first-time reader
meets the product before the C# assembly list.

## Layers

| Layer | Responsibility |
|---|---|
| Kernel | Neutral effect execution: journal, capabilities, realms, content store, recovery, bounded fetch and process supervision. It stores and interprets no game word. |
| Host | Extension-point broker: plugin registration, policy and trust, component migrations, diagnostics, command registry and dispatcher. |
| Product | Surface-neutral command contracts, product models, workflows, reconciliation, supervised launch, progress and operation submission. Domain runtime implementations stay with their owning modules. |
| Surfaces | The terminal CLI (`Re.Cli`/`Re.Cli.App`), the typed daemon protocol/client library (`Re.Daemon.Protocol`/`Re.Daemon.Client`), and the in-tree Avalonia desktop shell (`apps/desktop/Rook.Desktop.App` over toolkit-neutral `Rook.Desktop.Core`). Payloads and command groups are generated from module declarations, not hardcoded per game. Desktop packaging is not yet available. |
| Modules | Admission-controlled packages. Every game module — official and third-party — uses one authoring and integration model; official status changes admission, trust and placement only, never the API surface. Host placement policy `modules.placement` (`RL_MODULE_PLACEMENT`) selects `official-guest` (default: official with grants -> guest when the guest runtime is available, otherwise in-process; official without grants -> in-process; an explicit per-module unsandboxed grant overrides guest placement for that exact identity), `official-in-process` (official -> trusted in-process even with grants; a valid unsandboxed grant also authorizes an eligible publisher/third-party registry module in-process) or `force-guest` (all official and publisher-registry modules must run guest; packages without grants are refused with no in-process fallback; unsandboxed grants are ignored). Publisher/third-party registry modules are guest-only by default; an explicit per-module unsandboxed grant (CLI/API/backend; desktop UI pending) is the sole exception outside `force-guest`. Protected release members stay in-process and are not grant-eligible; guest placement is Linux x86-64 only, and platforms without a guest runtime resolve official add-ons in-process while publisher modules require a valid unsandboxed grant or refuse with `module.placement.guest-unavailable`. The generic contract extension-point lane, guest contribution proxies (share, server-browser, netplay, attachments, launch extensions), `IExternalHandoff` and `ISelectedFileAccess` are wired for both placements. A game module adds one game's commands, status, adapters and launch behavior. The base archive bundles `library`, `library.local` and `sharing`, plus `proton` on Linux. `library` is a read model over every game contribution plus the user overlay; `library.local` contributes local recipes and their launchable subject. Optional registry providers add accounts, Steam, netplay, Discord presence and family game packs. |

## Repositories

| Repository | Purpose |
|---|---|
| `rook` (this repository) | Launcher host, CLI, typed daemon, sharing and bundled platform modules. |
| [`rook-core`](https://github.com/rookstudio/rook-core) | Contract and SDK packages: ABI, command, kernel, vocabulary, game contracts and the conformance bench. Never references `rook`. |
| [`rook-games`](https://github.com/rookstudio/rook-games) | First-party game modules, one self-contained directory per compiled game. |
| [`rook-modules`](https://github.com/rookstudio/rook-modules) | Official non-game modules: account providers, Steam, netplay, Discord, family game packs, and the bundled platform modules (`library`, `library.local`, Linux-only `proton`). |
| [`rook-registry`](https://github.com/rookstudio/rook-registry) | Signed discovery documents and release scripts. |
| [`ReLib`](https://github.com/rookstudio/ReLib) | Standalone Minecraft Java metadata, install, launch, Java and auth libraries. |

The direction rule is strict: `rook-core` never references `rook`; the launcher may reference core
contracts; a game name does not appear in core or in the launcher's shared composition.

## Projects in this repository

| Project | Kind | Purpose |
|---|---|---|
| `src/Re.Host` | internal, bundled in SDK | Extension-point broker: plugin registration, policy and trust, component migrations, diagnostics, command registry and dispatcher. Product plugins do not reference it; trusted module authors get host workflows through the SDK package. |
| `src/Re.Cli.UiKit` | library, not a standalone package | Composable Spectre primitives, bounded raster previews, renderers, fallback presentation and theme tokens. |
| `src/Re.Cli` | library, not a standalone package | Dynamic `Respect.CommandLine` surface over a live host, including platform and diagnostic command declarations and the launcher help renderer; game declarations arrive from modules. |
| `src/Re.LauncherHost` | internal, not a standalone package | Composition root: bootstrap/global options, the data-only passive router and read-model stores, active CLI composition, daemon generations, catalog/read-model publication and the one surface build/capture. Exposes composed runtime services to CLI adapters. |
| `src/Re.Daemon.Protocol` | internal, not a standalone package | Typed daemon wire protocol: framed header, source-generated DTO unions, handshake, limits, error codes and private endpoint/pid/lock primitives. |
| `src/Re.Daemon` | internal, not a standalone package | Typed daemon process host: per-run authentication and handshake, session dispatch over the application core and generation manager, bounded streams and daemon control. |
| `src/Re.Daemon.Client` | internal, not a standalone package | Typed daemon client: connection/reconnect, operation handles, `IApplicationApi` proxy, control lifecycle and detached process launcher. |
| `src/Re.Cli.App` | executable (`rl`) | Thin entrypoint: runs `Re.LauncherHost` and contributes the CLI platform product plugin set; references no game. |
| `src/Re.Modules` | internal | Host-side module loader, manifest trust verification, release-inventory and signed official-add-on admission authority, content-addressed add-on store, local deployment, registry client and the `rl module *` management surface. The module contract itself lives in `Re.Module.Contracts`. |
| `src/Re.Module.Contracts` | packable | Module contract assembly and thin package: entry contract, conformance, product/account/share seams, progress and operation contracts. No host or native dependencies. |
| `src/Re.Module.Testing` | packable test host | Deterministic test host and contract-dispatch surface over an in-memory platform for a module's own acceptance suite. The package carries its private host/CLI/test assemblies and depends on `Re.Module.Contracts`; it is not a second launcher and not a sandbox. |
| `src/Re.Module.Sdk` | packable authoring facade | Thin authoring package: contract facade plus manifest schema. It carries no host, kernel, application, UI, rendering, database or native implementation dependency. |
| `src/Re.Product` | internal host/product assembly | Surface-neutral product command contracts, presentation helpers and operation helpers shared by modules; not bundled in the thin SDK. |
| `src/Re.Sharing` | internal | Game-neutral shared profiles: portable codes, revisions, attachment custody, durable follows, feeds and synchronisation. |
| `src/Re.Application` | internal host assembly | Product workflows for reconciliation, supervised launch, background operations, progress models and diagnostics; not bundled in the thin SDK. |
| `src/Re.Platform.Local` | internal host assembly | XDG-aware SQLite state, local jobs, Linux Secret Service credentials, and the Linux sandbox host probe, grant planner, native-helper executor and confined process-session factory; not bundled in the thin SDK. |
| `src/Re.Sandbox.Guest` | internal guest runtime | Guest-side module runtime, host-call transport, capability proxies, bounded HTTP handler, atomic guest store and account session-file projection client loaded only inside the module worker. |
| `src/Re.Sandbox.ModuleWorker` | release-owned worker bootstrap | Minimal module worker executable that runs guest module registration/command/status operations over the framed host channel; it references no host/product/module project. |
| `src/Re.Kernel` | internal host assembly | Neutral effect execution: journal, capabilities, realms, content store, recovery, bounded fetch, archive projection and process supervision; not bundled in the thin SDK. |
| `src/Re.Accounts` | internal | Provider-neutral account records, capabilities, credential bundles, selectors and session broker. |
| `modules/Re.Module.Accounts` | optional registry module | Offline identity, durable account storage, per-consumer selection and the global `rl account` surface; not bundled in the base archive. |
| `modules/Re.Module.Sharing` | module | The global `rl share` surface: shared game profiles, codes, feeds and synchronisation. |

## Startup and trust

1. The host discovers modules from bundled, user and registry roots.
2. The loader verifies the manifest, the declared host API generation, the assembly stamp, the file
   digests and, under pinned trust, the signature and revocation state. Bundled release members
   are admitted by the protected release inventory; optional first-party official add-ons are
   admitted only from the host-owned content-addressed store under `<user-modules>/.official/`
   when an exact update-key-signed snapshot entry approves them. Host placement policy
   `modules.placement` then places modules: `sandbox.grants.json` is a signed capability
   declaration for guest execution, not a module-selected mode or authority grant; official
   packages are accepted with or without it. Publisher/third-party registry modules are guest-only
   by default, with an explicit per-module unsandboxed grant (backend/CLI/API; desktop UI pending)
   as the sole exception outside `force-guest`, where every grant is ignored; protected release
   members stay in-process and are not grant-eligible. Guest placement is qualified on Linux
   x86-64 only. On platforms without a guest runtime, `official-guest` resolves admitted official
   add-ons in-process, publisher/third-party modules require a valid per-module unsandboxed grant
   or refuse with `module.placement.guest-unavailable`, and `force-guest` refuses grants-bearing
   modules with no in-process fallback. Missing guest controls on Linux fail closed
   (`sandbox.unavailable`), never falling back in-process. Official packages without grants are accepted in
   transition in-process only (not `force-guest` eligible); all new or migrated official games must
   ship signed grants and pass guest acceptance. Sunrise, SS14, the HoYo family (Genshin, Honkai,
   HSR, ZZZ), RimWorld, Terraria, Minecraft, Hytale and DRG are guest-migrated. DRG's required
   `drg-codec` pak codec is a host-trusted component inside the single `drg` package
   (`components.json`), reached through generic contract lanes and `ExtensionOperationScope`;
   `force-guest` refuses/skips it, so DRG pak operations fail closed there while the main guest
   module still loads. `drg-mint` is a separate optional package contributing through
   `drg/integration@2` without modifying DRG source. Other
   external executable packages are refused.
3. An in-process module's `Configure` runs in the launcher process and contributes commands,
   product plugins, game status and adapters; this is a host placement adapter, not a second
   module model, and in-process official code remains trusted. A guest module is registered through a fresh confined
   worker and a host-side shim; its commands, status, supported contributions (game/status,
   doctor probes, content-sort, share, netplay, server-browser+join, attachments, vocabulary, fixed
   plugin exports), host-held `usage: http` credential header injection, host-proxied
   `IAccountLaunchWorkflow` account materials (only explicit non-secret visible facts returned) and
   contract extension points call the host through the bounded host-call bridge or validated
   proxies, and no guest assembly loads into the launcher. Legacy CLR generic
   extension points are rejected for guests (`guest.legacy-extension-point`). A typed
   module install is planned under a reviewed consent grant for its applicable network,
   store-write and in-process execution effects; after a durable install the host swaps
   generations while the previous generation keeps serving until its leases drain.
4. The kernel executes declared filesystem, network and process effects with a journal and
   capability handles. A module that performs its own effects owns their recovery. Host
   `LaunchWorkflow` remains the only approved game launch path; guest tool process sessions require
   per-dispatch host consent and run in native-helper command mode.

Signatures are admission control, not a sandbox. The authoritative boundary, including guest
placement and its current limits, is [`security.md`](security.md).

## Further reading

- Module contract and versioning: [`module-sdk.md`](module-sdk.md),
  [`rook-core/docs/versioning.md`](https://github.com/rookstudio/rook-core/blob/main/docs/versioning.md).
- Game module checklist: [`game-module.md`](game-module.md).
- Kernel invariants and structural rules: [`app-invariants.md`](app-invariants.md).
- Release and delivery: [`releasing.md`](releasing.md), [`delivery.md`](delivery.md).
