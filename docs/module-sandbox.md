# Module isolation and trust

Status: implemented for Linux x86-64 guest placement; Windows/macOS isolation and residual gaps open; see [known-gaps.md](known-gaps.md) · Owner: rook · Read next: [Implementation roadmap](sandbox-roadmap.md), [Activation and budgets](sandbox-performance.md), [guest protocol](sandbox-protocol.md), [platform profiles](sandbox-platforms.md)

[ADR 0002](adr/0002-module-isolation.md) and the [product ADR index](adr/README.md) own decisions;
[Vocabulary](../CONTEXT.md) owns terms; [Security](security.md) describes the running product and
placement/grants implementation status. This page owns the requirements and design rules.

**Installing a package must never execute it.** Listing a command must be safe even if its handler
would read the home, impersonate the daemon or exit. Calling it exposes only selected inputs and
approved operations across CLI, desktop, daemon and dependencies. **Installing more modules must
not add startup callbacks.** Declarations publish at installation; passive requests read a
host-owned index, including base features delivered as modules; a release member is executable only
when its operation is needed. Read path/invalidation/scale: [sandbox-performance.md](sandbox-performance.md).

## Implementation status

Linux x86-64 guest runtime is wired into startup and daemon generations: fresh confined workers via
`native/rook-sandbox` and `Re.Sandbox.ModuleWorker`; noun-scoped signed grants with per-profile
fingerprint approval; host-call bridge/proxies; bounded HTTP streaming; per-dispatch path/process
consent; confined command-mode process sessions; host-owned account file projection; import staging;
host-proxied Java inspection; atomic guest store; launch `Arguments`; handoff/selected-file seams;
`usage: http` header injection per hop and `usage: launch|tool` placeholders; `IAccountLaunchWorkflow`;
forwarded share/server-browser/netplay/attachment/launch-extension contributions; host-staged share
blobs with apply consent; bounded-JSON contract extension points; ContractGen v2 `extensionPoints`.
Unsandboxed opt-in and the placement ladder are implemented in CLI/API/backend/desktop; detailed
semantics and current migration list live in [`security.md`](security.md) and [ADR 0009](adr/0009-unified-game-module-contract.md).

Deliberately open/limited: no OS filesystem/cgroup quota (storage budgets checked before dispatch,
periodically every 30 s by default, at host-call boundaries incl. `process-session.wait`, and after
dispatch/failure; overrun cancels with `sandbox.storage-limit`, concurrent writes can overshoot); no
background grant/revocation scheduler (daemon optionally refreshes add-on inventory, default 6 h,
disabled if non-positive/absent); no Windows/macOS qualification; legacy CLR extension points
rejected in guests (`guest.legacy-extension-point`); CLI resolves relative selected-file paths
against host cwd while daemon-originated relative invocations remain uncovered; guest direct
`IAccountSessionBroker` material/token calls refused. Pre-release state is clean-slate; old
in-process SQLite and guest state are not migrated. Unsupported guest families (`accountProvider`,
`storeIntegration`, `daemonHandler`) are recorded/unavailable.

### What must change in Rook

| Existing path | Risk | Replacement |
|---|---|---|
| [ModuleManagementOperations](../src/Re.Modules/Management/ModuleManagementOperations.cs) uses data-only `ModulePackageInspector` | Active commands still compose full host; some passive budgets unmet | One inspector shared with startup; passive reads from catalog snapshots; meet budgets or revise plan |
| [LauncherModuleLoader](../src/Re.Modules/LauncherModuleLoader.cs) builds one resolver before entries/Configure | Filtering leaves resolution/initializers exposed | Partition before identity caching/conflict/CLR probing; only host-placed in-process modules reach host resolver |
| [LauncherHost](../src/Re.LauncherHost/LauncherHost.cs) loads on startup/reload | Routing covers part of execution | Share catalog/supervisor; passive reads from snapshots; help cost pending CLI rewrite |
| [Builder/services](../src/Re.Module.Contracts/ModuleContracts.cs), [commands](../src/Re.Module.Contracts/CommandRegistration.cs), activation pass live objects | Filtering cannot constrain code | Generate descriptors at build time; register host-owned adapters only |
| [PlatformTrust](../src/Re.Cli/PlatformTrust.cs) point minimum trust | Trust level says nothing about effect | Separate contribution eligibility from execution authority |
| [Account sessions](../src/Re.Accounts/Directory.cs), [provider contracts](../src/Re.Module.Contracts/Accounts/ProviderContracts.cs) carry credentials | Mechanical RPC exports secrets | Host-owned credential use with fixed recipient/purpose |
| [Kernel capabilities](../src/Re.Kernel/Capabilities.cs) authorize realms | Guest-selected realm grants itself access | Only host opens realms, derives effects and issues handles |
| [Extension points](../workspace/extension-model.md), [provider registries](../src/Re.Module.Contracts/Providers/ProviderRegistry.cs) pass live handles/callbacks | Surviving guest retains authority/state | Static point/provider declarations; host-owned ordering/conflict/lifecycle; generated ops and per-invocation opaque ids |

## Threat model

Assume malicious package author, compromised signing key/registry, hostile dependency, archive,
cache, provider response, game metadata and worker. Treat every message (including typed results
and isolation claims) as attacker-controlled. Protect home/profile files, other modules, saves,
tokens, daemon sockets, release integrity, consent, availability and post-approval plan integrity;
include colluding guests and delayed execution via generated content. Trust only the installed
launcher/update root, explicitly reviewed release members, policy store, broker, supervisor,
OS/hypervisor controls and selected runtime's enforcement. Keep format-specific parsers and guest
compilers outside the launcher.

## Decide independently

| Host decision | Required evidence | Maximum execution | Default authority |
|---|---|---|---|
| Refused | Invalid, ambiguous, revoked, stale beyond policy, legacy executable or missing evidence | None; inert diagnostic | None |
| Passive | Closed data schema with bounded interpreter and accepted origin | Host reads validated values | No independent effects |
| Local guest | Local developer import in separate disposable profile, unsigned/self-signed | Confined guest | Supplied fixtures and pure computation |
| Publisher guest | Verified publisher for namespace/package incl. third-party registry | Confined guest by default; explicit profile-scoped unsandboxed grant outside `force-guest` is the dangerous in-process exception | Public input + bounded result; full user rights when unsandboxed |
| Official add-on | Exact signed official-addon snapshot approval | In-process under `official-in-process`; guest under `official-guest` with grants or `force-guest`; transition in-process without grants | Full user rights in-process; public input/result in guest |
| Release member | Exact protected release inventory match, authorized for host execution | In-process | Full launcher privileges |

**Publisher identity:** registry-role signed enrollment binds namespace to publisher key; revocation
domains never share sequence state. **Release identity:** protected release inventory (generated
into the verified launcher artifact, bound to update-role key) is sole exact-match authority for
in-process release members; manifest `distribution`, directory, prefix or publisher signature never
grants that role. It includes release id, RID, module id/version, descriptor digest, tree, entry,
dependencies, runner and policy versions.

**One inspection path:** one bounded data-only inspector handles manifests/descriptors, archives, PE
metadata, file trees, dependencies, digest, signature and revocation in install/update/rollback/
verify/check/registry/startup. Cap compressed/expanded bytes, file count, path depth and per-file
size before allocation; treat decoders as hostile (only archive input + bounded output). Replace
executable manifest + signature together; sign domain-separated canonical descriptor binding
declarations, graph, platforms, routes/exports and every file. Pin dependency graph by publisher/
id/revision/schema digest; refuse cycles/conflicts. Publish by atomic pointer after validation;
recheck selected snapshot/graph on use.

**Offline/update:** offline keeps installed modules usable under trust policy; fetches never happen
at startup; stale evidence refuses only its branch; rollback/update fail closed before swapping;
pre-release state is not imported.

## Transition between launcher generations

New format gets its own package store outside legacy discovery roots with distinct schema/snapshot/
protocol versions; refuse overlapping roots; never write guest payloads under directories older
CLIs scan; stop/drain legacy daemon before enabling the new store; require matching host generation/
API/module contract and daemon protocol; keep old installations as inert migration candidates; test
upgrade, failed upgrade, concurrent older clients and rollback with sentinel packages.

## What survives the contract break

| Integration | Guest-owned | Host-owned |
|---|---|---|
| [Sort provider](../src/Re.Module.Contracts/Product/ContentSortContracts.cs) | Compute ordering offline | Project items, verify membership/order |
| [Library metadata](../../rook-modules/modules/Re.Module.Library.Metadata/MetadataLibraryModule.cs) | Combine records, propose typed fields | [Recipe authority](../src/Re.Product/Library/LibraryRecipeAuthority.cs) owns writes/merge |
| [Extension points](../workspace/extension-model.md) | Publish/consume versioned ops | Resolve conflicts, pin providers, enforce delegation, withdraw adapters |
| Game engines/loaders | Resolve versions/strategies/drafts, execute guest hooks | Quarantine, commit, credentials, process start, recovery |
| Account providers | Describe login flow/capabilities | Validate issuer/audience, trusted UI, secret exchange; bespoke code needs review |
| [Daemon jobs](../src/Re.Module.Contracts/Application/SubmitContracts.cs) | Resumable op + checkpoint | Persist, reauthorize, supervise, attach, cancel |

## Extension points and one implementation contract

Generic contract extension points (additive) let modules define/contribute bounded opaque strict-JSON
operations without a host allowlist; host owns ordering/priority/conflict/trust/ownership/status and
mediates `extension.resolve`/`extension.invoke`; limits 16 KiB descriptor, 48 KiB request/reply,
64 KiB host-call envelope. ContractGen schema v2 emits typed adapters from declarations; guest
provider ops run fresh workers with forwarded consent. Legacy CLR generic points
(`DefineExtensionPoint<T>`/`Contribute<T>`) stay in-process only (`guest.legacy-extension-point`).
`grants.exports` is a declaration, not generic enforcement. Details: [`sandbox-protocol.md`](sandbox-protocol.md),
[`security.md`](security.md).

## Implementation order and release criteria

| Stage | Owners/deliverable | Evidence to advance |
|---|---|---|
| 1. Read path | Re.Modules, release tooling, CLI: static descriptors, release inventory, shared data-only inspector, indexed views | Run [scale matrix](sandbox-performance.md#evidence-before-changing-the-sdk) on production CLI/daemon; sentinel inert through install/verify/update/rollback/help/completion/list/status/reload/refusal; no guest dep resolves in launcher; passive budgets met or plan revised |
| 2. Execution | Re.Platform.Local qualifies one Linux x86-64 runner; Re.Host binds descriptors; Re.Application prototypes grants/batches/fan-out | Validate constrained sorter/metadata preview, measure managed tree + multi-provider fan-out, compare fresh/reserved under [qualification suite](sandbox-platforms.md#qualification-suite) incl. W^X/seccomp/Landlock/cgroup v2; unqualified targets stay disabled; qualify Windows LPAC/Job before cross-platform migration |
| 3. Contract | SDK/analyzers/testing/rook-devkit generate descriptors/clients/fixtures/diagnostics; registry checks package/index agreement | One fixture through CLI/daemon/desktop; release-member and guest share generated contract/validation; no host reflection on guest code; prove upgrade/disable/recovery/rollback before opening admission |
| 4. Features | Base modules, rook-modules, rook-games migrate providers/recipes/accounts/deployment/handoff/netplay; kernel stays neutral | Prove offline library, store handoff, managed game through exit; test [privileged operations](sandbox-protocol.md#privileged-operations), interruption, revocation; no game branch in shared code; do not migrate on unqualified profiles |
| 5. More targets | Qualify additional managed/component/VM targets independently | Publish measured combinations, limits, support status, security review, emergency disable; requalify after runtime/kernel/OS/runner changes |

## Declared sandbox grants (noun-scoped v1)

`module.json` caps plus signed `sandbox.grants.json`. Non-empty declarations are fingerprinted with
verified snapshot, summary and resolved roots; interactive approval stores the exact fingerprint;
changes need re-approval.

| List | Fields | Rules |
|---|---|---|
| `state`, `cache` | `name`, `maxBytes` | 1..1073741824 (1 GiB) |
| `roots` | `name`, `role`, `access`, `optional?` | role `game`/`instance`/`library`/`runtime`/`user-config`/`content-store`; access `read`/`write`/`stage` (`stage` reserved/refused). `read` = read-only; `write` = confined read-write, no execute/special files in worker mode, execute from declared writable roots in command mode |
| `origins` | `name`, `host`, `port?`, `pathPrefix?`, `optional?` | implicit https; lowercase DNS host with dot, no wildcard/IP/localhost; port default 443; path default `/`, ≤256 chars, excludes `..`, `?`, `#`, `*`, `\`, whitespace/control |
| `credentials` | `name`, `origins`, `usage`, `header?`, `prefix?`, `setting?`, `placeholder?`, `optional?` | 1–8 unique declared origins; usage `http`/`launch`/`tool`. `http`: required `header` (HTTP token, not transport/framing/`Content-*`) + declared secret-looking `setting`, optional printable-ASCII `prefix` ≤128, `placeholder` refused. `launch`/`tool`: declared secret-looking `setting` + bounded non-whitespace/control `placeholder` ≤128 distinct; `header`/`prefix` refused |
| `launchables` | `name`, `target`, `schemes?`, `optional?` | target `game`/`tool`/`store-app`/`external-uri`; `schemes` only/required for external-uri: 1–8 unique lowercase `[a-z][a-z0-9+.-]{0,31}` excluding `file`, `http(s)`, `javascript`, `data`, `smb`, `ftp`, `ws(s)`, `mailto` |
| `endpoints` | `name`, `access`, `optional?` | read / invoke |
| `exports` | `name`, `kind`, `maxBytes?`, `optional?` | kind `data`/`blob`/`root`; data/blob need `maxBytes` 1..1 GiB; root forbids it |

`usage: http` binds a host-held header to declared origins and injects per hop without exposing it;
`launch`/`tool` substitute placeholders host-side (merged with account material; censored and bounds
revalidated for tool). Account material uses host-proxied `IAccountLaunchWorkflow`; secret tokens
never cross the guest seam. Current details/residual limits: [`security.md`](security.md),
[`known-gaps.md`](known-gaps.md).
