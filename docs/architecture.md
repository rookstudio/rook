# Architecture

Status: current · Owner: rook · Read next: [app-invariants.md](app-invariants.md), [activation and budgets](sandbox-performance.md)

Rook is a modular platform, not a launcher binary with game branches. The base artifact ships the
host, kernel, durable product services, CLI and typed daemon. Games, account providers and other
capabilities arrive as startup modules.

## Layers

| Layer | Responsibility |
|---|---|
| Kernel | Neutral effect execution: journal, capabilities, realms, content store, recovery, bounded fetch, process supervision. No game word. |
| Host | Extension-point broker: plugin registration, policy/trust, component migrations, diagnostics, command registry and dispatcher. |
| Product | Surface-neutral command contracts, product models, workflows, reconciliation, supervised launch, progress, operation submission. Domain runtime stays in modules. |
| Surfaces | CLI (`Re.Cli`/`Re.Cli.App`), typed daemon protocol/client (`Re.Daemon.Protocol`/`Re.Daemon.Client`), in-tree Avalonia desktop (`apps/desktop/Rook.Desktop.App` over `Rook.Desktop.Core`, not packaged). Command groups derive from module declarations. |
| Modules | Admission-controlled packages. One authoring/integration model for official and third-party modules; official status changes admission, trust and placement only. Host policy `modules.placement` (`RL_MODULE_PLACEMENT`): `official-guest` (default), `official-in-process`, `in-process`, `force-guest`. Protected release members stay in-process. See [`security.md`](security.md). |

## Repositories

| Repository | Purpose |
|---|---|
| `rook` (this repo) | Launcher host, CLI, typed daemon, sharing and bundled platform modules |
| [`rook-core`](https://github.com/rookstudio/rook-core) | Contract/SDK packages: ABI, command, kernel, vocabulary, game contracts, conformance bench. Never references `rook`. |
| [`rook-games`](https://github.com/rookstudio/rook-games) | First-party compiled game modules |
| [`rook-modules`](https://github.com/rookstudio/rook-modules) | Non-game modules: accounts, Steam, netplay, Discord, family packs; bundled `library`, `library.local`, Linux-only `proton` |
| [`rook-registry`](https://github.com/rookstudio/rook-registry) | Signed discovery documents and release scripts |
| [`ReLib`](https://github.com/rookstudio/ReLib) | Minecraft Java metadata, install, launch, Java and auth libraries |

Direction rule: `rook-core` never references `rook`; the launcher may reference core; no game name appears in core or shared launcher composition.

## Projects in this repository

| Project | Purpose |
|---|---|
| `src/Re.Host` | Extension-point broker (registration, policy/trust, migrations, diagnostics, commands) |
| `src/Re.Cli.UiKit` | Spectre primitives, bounded raster previews, renderers, fallback presentation, theme tokens |
| `src/Re.Cli` | Dynamic `Respect.CommandLine` surface over a live host, help renderer; game declarations arrive from modules |
| `src/Re.LauncherHost` | Composition root: bootstrap/global options, passive router and read models, active CLI, daemon generations, catalog publication, surface build/capture |
| `src/Re.Daemon.Protocol` | Typed daemon wire protocol: framed header, DTO unions, handshake, limits, errors, endpoint/pid/lock primitives |
| `src/Re.Daemon` | Typed daemon process host: auth/handshake, dispatch, generations, bounded streams and control |
| `src/Re.Daemon.Client` | Typed daemon client: connect/reconnect, operation handles, `IApplicationApi` proxy, lifecycle, detached launcher |
| `src/Re.Cli.App` | Executable `rl`: runs `Re.LauncherHost` and CLI product plugins; no game |
| `src/Re.Modules` | Module loader, manifest trust, release-inventory and official-add-on admission, content-addressed store, deployment, registry client, `rl module *` |
| `src/Re.Module.Contracts` | Packable module contract/package (entry, conformance, product/account/share seams, progress/operations); no host/native deps |
| `src/Re.Module.Testing` | Packable deterministic test host and contract dispatch; carries private host/CLI/test assemblies; not a launcher or sandbox |
| `src/Re.Module.Sdk` | Thin authoring facade plus manifest schema; no host/kernel/UI/DB/native deps |
| `src/Re.Product` | Product command contracts, presentation and operation helpers; not in thin SDK |
| `src/Re.Sharing` | Game-neutral shared profiles: codes, revisions, attachments, follows, feeds, sync |
| `src/Re.Application` | Product workflows: reconciliation, supervised launch, background operations, progress, diagnostics |
| `src/Re.Platform.Local` | XDG SQLite state, jobs, Secret Service credentials, Linux sandbox probe/planner/helper/session factory |
| `src/Re.Sandbox.Guest` | Guest runtime, host-call transport, capability proxies, HTTP handler, guest store and session-file projection |
| `src/Re.Sandbox.ModuleWorker` | Release-owned worker bootstrap over the framed host channel; references no host/product/module project |
| `src/Re.Kernel` | Journal, capabilities, realms, content store, recovery, fetch, archive projection, process supervision |
| `src/Re.Accounts` | Provider-neutral accounts, capabilities, credential bundles, selectors and session broker |
| `modules/Re.Module.Accounts` | Optional registry module: offline identity, account storage, per-consumer selection, `rl account` |
| `modules/Re.Module.Sharing` | Global `rl share` surface: profiles, codes, feeds, sync |

## Startup and trust

1. Discovery from bundled, user and registry roots.
2. Loader verifies manifest, host API generation, assembly stamp, file digests and (pinned trust) signature/revocation. Bundled release members need the protected release inventory; optional official add-ons need an exact update-key-signed snapshot entry and live under `<user-modules>/.official/`. Host placement policy then places modules; see [`security.md`](security.md) for `modules.placement`, grants, fail-closed behavior and guest eligibility.
3. In-process `Configure` contributes commands, product plugins, status and adapters inside the launcher process (trusted). Guest modules run in a fresh confined worker through a host-side shim; supported contributions and host-call proxies are listed in [`security.md`](security.md). No guest assembly loads into the launcher; legacy CLR generic extension points are rejected (`guest.legacy-extension-point`). A typed install is planned under reviewed consent; after a durable install the host swaps generations while the old one drains.
4. Kernel executes declared filesystem/network/process effects with a journal and capability handles. A module's own effects are its own recovery responsibility. Host `LaunchWorkflow` is the only approved launch path; guest tool process sessions require per-dispatch consent in native-helper command mode.

Signatures are admission control, not a sandbox. Authoritative boundary: [`security.md`](security.md).

## Further reading

- Contracts: [`module-sdk.md`](module-sdk.md), [`rook-core/docs/versioning.md`](https://github.com/rookstudio/rook-core/blob/main/docs/versioning.md)
- Games: [`game-module.md`](game-module.md)
- Invariants: [`app-invariants.md`](app-invariants.md)
- Release: [`releasing.md`](releasing.md), [`delivery.md`](delivery.md)
