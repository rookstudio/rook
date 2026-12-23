# Module isolation and trust

Status: implemented for Linux x86-64 guest placement; generic guest seams (host-resolved `usage: http` header, `usage: launch`/`tool` placeholder credentials and `IAccountLaunchWorkflow`, periodic dispatch storage-budget checks, contract extension points, host-staged share blobs with share-apply dispatch consent, and CLI/API/desktop per-module unsandboxed opt-in) are implemented; Windows/macOS guest isolation and residual gaps remain open; see [known-gaps.md](known-gaps.md) · Owner: rook · Read next: [Implementation roadmap](sandbox-roadmap.md), [Activation and budgets](sandbox-performance.md), [guest protocol](sandbox-protocol.md), [platform profiles](sandbox-platforms.md)

[ADR 0002](adr/0002-module-isolation.md) and the [product ADR index](adr/README.md) define the
decisions. [Vocabulary](../CONTEXT.md)
defines the terms. [Security](security.md) describes the running product. All rules below are
implementation requirements, including those written in the present tense; see the implementation
status below for what is wired today and what remains a requirement.

## Implementation status

The Linux x86-64 guest runtime is wired into launcher startup and daemon generations. Every game
module — official and third-party — uses one authoring and integration model: declarative
commands and descriptors plus typed host-owned capabilities and operations, and the same code must
pass guest-runtime registration and acceptance. Official status changes admission, trust and
placement only, never the module API surface; in-process official execution is a host placement
adapter, not a second module model ([ADR 0009](adr/0009-unified-game-module-contract.md)).

Host placement is policy, not a module choice (`modules.placement`, overridden by
`RL_MODULE_PLACEMENT`):

| Value | Behavior |
|---|---|
| `official-guest` (default) | Modules with grants are placed in the guest when the guest runtime is available; modules without grants, and granted modules on platforms without a guest runtime, run in-process. A valid per-module unsandboxed grant overrides guest placement for that exact module identity. |
| `official-in-process` | Official modules run trusted in-process even with grants (fast path); third-party modules keep the same grant/no-grant ladder as `official-guest`. |
| `in-process` | Compatibility escape hatch: the guest sandbox is disabled and every admitted module runs in-process, ignoring grants for placement; host-trusted components are allowed. |
| `force-guest` | Emergency/strict: all official and third-party modules must carry signed grants and run in the guest; packages without grants, missing guest runtime and unsandboxed grants are refused with no in-process fallback. |

The placement ladder is the same for official add-ons and third-party registry modules:
ungranted third-party packages run in-process with the full module API by default, while signed
grants opt them into guest placement and acceptance. Protected release members stay in-process and
are not grant-eligible. Guest placement is qualified on Linux x86-64 only, so on Windows/macOS
granted packages fall back in-process under the non-strict policies; `force-guest` refuses there
with no in-process fallback. Missing guest controls on Linux fail closed
(`sandbox.unavailable`), and a guest dispatch failure never falls back in-process. Policy is
host-owned; no module or guest can toggle placement, and changes apply on startup or the next
generation, never per invocation.

The dangerous per-module unsandboxed opt-in is implemented in the backend, CLI, typed API and
desktop UI: `rl module unsandboxed plan|grant|revoke` and `IModulesApi.Plan/Grant/RevokeModuleUnsandboxed*`.
The grant is profile-scoped and durable in the product store, bound to the exact module
id/version/descriptor/tree/package digest/verification/signer/platform/profile; any change
invalidates it. Grant requires a reviewed plan hash plus explicit confirmation (`--yes`; API
`ConsentGrant` with `Write` + `Execute`). `force-guest` ignores all grants and fails closed;
malformed store rows fail closed; there is no automatic fallback on guest failure; revocation keeps
a durable audited tombstone. `module list/show/audit` show grant state and warnings. The desktop
Modules screen implements reviewed plan, grant and revoke flows with plan facts, raw plan and exact
plan-hash acknowledgement. An unsandboxed in-process module has the launcher user's full rights; a
signature is admission control, not a sandbox.

Guest modules are dispatched as fresh confined workers through the release-owned native helper and
`Re.Sandbox.ModuleWorker`; privileged effects (launch/process, content deploy, accounts/session
material, HTTP and selected files) stay host-owned for both placements. Platforms without a guest
runtime resolve placement before dispatch as above; missing controls on Linux refuse with
`sandbox.unavailable` and never fall back in-process. Official packages are accepted with or without a signed `sandbox.grants.json`
(grants is a capability declaration, not a placement mode). Official packages without grants are
accepted in transition (in-process only, not force-guest eligible), but all new or migrated official
games must ship signed grants and pass guest acceptance; CI exercises both placements for
grants-bearing official games. Sunrise, SS14, the HoYo family (Genshin, Honkai, HSR, ZZZ), RimWorld,
Terraria, Minecraft, Hytale and DRG carry signed grants and guest tests. DRG's required `drg-codec`
pak codec is a host-trusted component inside the single `drg` package (`components.json`) reached
through the generic contract lane and `ExtensionOperationScope`; `force-guest` refuses/skips it, so
DRG pak operations fail closed there while the main guest module still loads. `drg-mint` is an
independent optional package contributing through `drg/integration@2` without modifying DRG source.
The official `accounts.hytale` and `accounts.ss14` account providers are host-trusted components
inside the single `hytale` and `ss14` game packages (`components.json`), not separate add-ons;
they are skipped under `force-guest` and account providers are not a guest contribution. Implemented pieces include noun-scoped grants with
per-profile fingerprint approval, the host-call service bridge and capability proxies, bounded HTTP
streaming, host-derived per-dispatch path/process consent, confined command-mode process sessions,
host-owned account session-file projection, import staging, host-proxied Java home inspection, an
atomic guest store, request-carried launch `Arguments`, generic `IExternalHandoff`,
`ISelectedFileAccess`, host-resolved credential grants (`usage: http` header injection per
request/redirect hop; `usage: launch`/`tool` secret-looking host settings with bounded distinct
placeholders), the generic host-owned account launch-material seam
(`IAccountLaunchWorkflow`), forwarded share/server-browser(+join)/netplay/attachment/launch-extension
contributions, host-staged share blobs with share-apply dispatch consent, and the generic
bounded-JSON contract extension-point lane. ContractGen schema v2 accepts optional
`extensionPoints` declarations and generates typed provider/client adapters with payload validation
for their named operations. Deliberately open or limited: no OS filesystem or cgroup quota
(dispatch storage budgets are accounted before dispatch, periodically during dispatch every 30 s
by default and at host-call boundaries including `process-session.wait`, and after dispatch or
failure; an overrun cancels the in-flight dispatch with `sandbox.storage-limit`, though concurrent
writes between checks can still overshoot), no background grant/revocation scheduler (the daemon
optionally refreshes the official add-on inventory periodically; default 6 h, disabled when the
interval is non-positive or the service is absent), no Windows/macOS
qualification, legacy CLR generic extension points are rejected for guests
(`guest.legacy-extension-point`), CLI resolves relative `ParamControl.File`/`Directory` values to
absolute paths against host cwd while daemon-originated relative invocations remain uncovered by
selected-file consent, and guest direct `IAccountSessionBroker` material/token calls remain refused.
Pre-release state is clean-slate: old in-process stores and guest state are not migrated or
imported. Unsupported guest contributions (`accountProvider`, `storeIntegration`,
`daemonHandler`) are recorded and left unavailable; see
[known-gaps.md](known-gaps.md) for the operator-facing list.

**Installing a package must never execute it.** Listing a command must be safe even if its handler
would immediately read the user's home, impersonate the daemon or exit the process. Calling it must
expose only the selected inputs and approved operations. The same rules apply to CLI, desktop,
headless use, daemon jobs and every dependency.

**Installing more modules must not add startup callbacks.** Publish declarations at installation
and serve passive requests from a host-owned index. This includes core launcher features delivered
as modules. A release member is eligible for privileged execution only when its operation is needed.
[Activation and budgets](sandbox-performance.md) owns the read path, invalidation and scale tests.

## What must change in Rook

| Existing path | Risk | Replacement |
|---|---|---|
| [ModuleManagementOperations](../src/Re.Modules/Management/ModuleManagementOperations.cs) validates staged packages through the data-only inspector (`ModulePackageInspector`) for install, update, rollback, verify and registry paths | Data-only mutation holds; active commands still compose the full trusted host; passive reads cover help, module list/show/audit/schema, library list/show, status, cache status, completion scripts and snapshot queries. Module list/show/audit now read the catalog-bound inventory projection (no package-root scan); quick first-50 `module list` p95 passes, while `module audit` grows at large scale and `--help` with the full snapshot misses its 100 ms budget pending CLI rewrite | Keep one data-only inspector shared with startup, catalog generation and registry checks; finish passive scale evidence and shrink active composition |
| [LauncherModuleLoader](../src/Re.Modules/LauncherModuleLoader.cs) builds one resolver over admitted paths before constructing entries and calling Configure | Filtering callbacks leaves dependency resolution and initializers exposed | Partition before identity caching, conflict resolution or any CLR probing. Only host-placed in-process modules (protected release members and policy-selected official modules) reach the host resolver |
| [LauncherHost](../src/Re.LauncherHost/LauncherHost.cs) loads modules on startup and daemon reload, builds the host before serving isolated commands | Command routing covers only part of execution | Share a catalog and supervisor; passive module list/show/audit now read the catalog-bound inventory snapshot; help snapshot remains a known CLI cost awaiting rewrite |
| [Builder and services](../src/Re.Module.Contracts/ModuleContracts.cs), [command scanning](../src/Re.Module.Contracts/CommandRegistration.cs) and plugin activation pass live objects | Settings filtering and service forks cannot constrain arbitrary code | Generate descriptors at build time. Register host-owned adapters only |
| [PlatformTrust](../src/Re.Cli/PlatformTrust.cs) and point minimum trust restrict contributions | A signature level says nothing about a particular effect | Keep contribution eligibility separate from execution and authority |
| [Account sessions](../src/Re.Accounts/Directory.cs) and [provider refresh](../src/Re.Module.Contracts/Accounts/ProviderContracts.cs) can carry credentials | A mechanical RPC wrapper would export secrets | Host-owned credential use with a fixed recipient and purpose |
| [Kernel capabilities](../src/Re.Kernel/Capabilities.cs) can authorize a declared realm | A guest-selected realm would grant itself access | Only the host opens realms, derives effects and issues kernel handles |
| [Extension points](../workspace/extension-model.md), [provider registries](../src/Re.Module.Contracts/Providers/ProviderRegistry.cs) and provider state pass live handles, callbacks, caches and factory closures | A guest object that survived an invocation would retain authority or private state; `WireMode.Serializable` is a policy label without a schema | Emit static point/provider declarations; keep ownership, conflict, priority and lifecycle host-owned; expose generated operations and per-invocation opaque resource ids, with host-owned state and explicit refresh snapshots |

## Threat model

Assume a malicious package author, compromised signing key or registry, hostile dependency,
archive, cache, provider response, game metadata and worker. Treat every message, including a
well-typed result and a worker's assertion of isolation, as attacker-controlled. Protect home and
profile files, other modules, saves, tokens, daemon sockets, release integrity, user consent,
availability and the integrity of plans after approval. Include colluding guests and delayed
execution through generated content.

Trust the installed launcher and update root, explicitly reviewed release members, policy store,
broker, supervisor, required OS or hypervisor controls and the selected runtime's enforcement.
Reduce that set by keeping format-specific parsers and guest compilers outside the launcher.
A malicious release member has the launcher's full rights. A compromised OS, arbitrary existing
malware under the user's account, a compromised launcher installation, physical rollback of all
local state and covert timing channels are outside the guarantee. Treat an approved game running
as the user as equally powerful. Confining its module cannot protect the host from that game.

## Decide independently

1. **Admission** verifies bytes, publisher, revocation, source, namespace and compatibility.
2. **Execution** chooses which code can run and where. A package can specify supported targets,
   never select its own privilege.
3. **Authority** decides which operations on which objects are permitted now.
4. **Approval** binds a sensitive effect to the exact plan the host presented.

| Host decision | Required evidence | Maximum execution | Default authority |
|---|---|---|---|
| Refused | Invalid, ambiguous, revoked, stale beyond policy, legacy executable or missing required evidence | None, inert diagnostic only | None |
| Passive | Closed data schema with a bounded interpreter and accepted origin | Host reads validated values only | No independent effects |
| Local guest | Explicit local developer import in a separate disposable profile, unsigned or self-signed | Confined guest | Supplied fixtures and pure computation |
| Publisher guest | Verified publisher for this namespace and package, including third-party registry installs | Confined guest by default; explicit profile-scoped unsandboxed grant outside `force-guest` is the dangerous in-process exception | Public invocation input and bounded result; full launcher privileges when explicitly unsandboxed |
| Official add-on | Exact signed official-addon snapshot approval | In-process under `official-in-process`; confined guest under `official-guest` with grants or `force-guest`; in-process transition without grants | Full launcher privileges when in-process; public input and bounded result in guest |
| Release member | Exact match against the launcher's protected release inventory, authorized for host execution | In-process | Full launcher privileges |

Apply refusal first. The inspector assigns the origin from the verified installation transaction.
Classify origin, payload kind and authorized release role independently. A verified release may
ship passive data or an ordinary publisher guest. Explicitly record each role in its inventory.
Check the designated role before placement. A mismatching or missing release entry is refused,
including an attempted downgrade from host to guest. Apply publisher checks to shipped guests.

Placement is a separate host policy decision after admission. Official modules are admitted through
the protected release inventory or the signed official-addon snapshot; third-party modules are
admitted through the registry/package trust policy and the same placement seam. Both follow
`modules.placement`: a grants-bearing package can run in-process under `in-process` or
`official-in-process`, or in the guest under `official-guest`/`force-guest`, with the same
descriptors and host-owned privileged operations. Ungranted modules run in-process with the full
API, so sandboxing is opt-in through signed grants rather than a blanket third-party restriction.
The explicit per-module unsandboxed grant is the dangerous override for a granted package outside
`force-guest` (backend/CLI/API/desktop UI), while `force-guest` ignores every grant and fails
closed. In-process code remains trusted and can technically bypass API conventions; guest placement
is the enforced boundary.

A passive recipe containing a launch instruction still needs the same host checks as a guest
proposal. Never interpret scripts, expressions with
I/O, native libraries or Wasm as passive data. Local development uses the same runner, limits and
broker with synthetic accounts and a separate daemon. Explicit fixture grants may enable test
effects. Building a source project runs the author's build tools outside this model. Rook never
builds downloaded projects during installation.

### Publisher identity

Pin a trust domain and publisher key fingerprint to a namespace at enrollment. Reserve launcher
names globally. A registry can distribute an enrollment statement signed by a separately trusted
namespace authority. A user can also enroll a community key after verifying its fingerprint.
Record the decision outside the package tree. A directory name, a registry row and a package's
self-description cannot enroll a key. Resolve identifiers within the pinned domain and refuse
ambiguous short names. Keep verification and revocation policy per domain. Adding a community
domain cannot authorize official replacements. Never let an environment override or guest request
alter the host role, disable mandatory checks or consume production credentials in a dev profile.

### Release identity

Embed an inventory or its digest in the verified launcher artifact under the
[update role](key-custody.md). Bind release id, RID, module id, exact descriptor and file tree,
allowed entry, transitive managed and native dependencies, runners and policy versions. Require
both an inventory entry marked for in-process execution and origin in this install's verified
release image. Keep the inventory small and review changes like launcher code. Never derive it
from a directory scan at startup. No registry key, module signer, id prefix, manifest field,
profile setting, environment override, portable root, cached receipt or copied file can add a member.

Resolve from the verified release image and pinned runtime only. Block probing from current
directory, user roots, shared caches and guest paths, including native search and startup hooks.
Bind verification to the bytes actually opened. If that cannot be guaranteed, disable the member.
A mismatching member never falls through to another package with the same id. Reserve its names
even when disabled. Replace release members by launcher update and restart. On known compromise
stop the affected host and require a clean restart. In-process revocation cannot recall executed code.

### One inspection path

```text
untrusted archive / directory
    -> bounded staging -> immutable snapshot -> inspect -> catalog revision
                                                 |          |
                                         refused reason     +-- passive values
                                                            +-- verified release composition
passive request -> authorized page from one generation -> display only
explicit operation -> current policy + catalog + profile -> selected implementation
                                                            | confined guest if required
                                                            | typed requests
                                    host approval <- broker -> kernel -> receipt
```

- Cap compressed and expanded bytes, file count, path depth and per-file size before allocation.
  Reject links, devices, special files, alternate streams, path escapes, duplicate or colliding
  names under target filesystem rules and unlisted files. Copy by opened handles to fresh private
  storage. Parse only bounded metadata in the host. Confine complex archive decoding and binary
  inspection, including PE or component validation. Never instantiate to discover features.
- Treat the isolated decoder as hostile. Give it only the archive input and a bounded output
  channel. The trusted inspector creates staging objects, counts actual output, hashes the bytes
  it stores and checks the complete tree against the signed descriptor. Only the inspector can
  assign provenance, verify signatures, decide placement or publish. A decoder verdict cannot
  grant admission. Qualify decoding independently of guest execution. Without a safe decoder
  refuse new complex inputs and retain inspection of already published inert metadata.
- Replace the executable manifest and signature together. Sign a domain-separated
  [canonical JSON](https://www.rfc-editor.org/rfc/rfc8785.html) descriptor with the existing
  module role. Exclude only the detached signature. Bind publisher, id, version, host generation,
  targets, entry, all file sizes and SHA-256 values, dependencies, schemas, routes, imports,
  exports, requested scopes, optionality and limits. Reject duplicate keys, unknown fields,
  noncanonical identifiers and ambiguous encodings. Require exact schema and protocol versions.
  Validate registry archive digest separately. A broken signature cannot become an unsigned import.
- Pin the resolved dependency graph by publisher, id, revision and schema digest. Refuse cycles,
  missing required edges, owner conflicts and substitution. Optional absence disables the related
  feature. Private libraries belong to one package closure. Cross-package calls use typed exports.
  Neither dependency order nor a shared publisher transfers authority.
- Publish by atomic pointer change after validation. Recheck the selected snapshot and dependency
  digests before each activation. Execute only from sealed bytes or protected read-only images
  held for that generation. Never verify by path and later reopen a mutable original. Caches,
  completion data, receipts and history are hints. A failure leaves the prior valid revision intact
  unless it too is denied. Removal and viewing published metadata remain possible with all
  runners disabled.

### Offline and update semantics

Keep separate update, registry, module and revocation roles. For publisher guests require verified
revocation metadata for their trust domain, with signed sequence, issue and expiry times. Persist
the highest accepted sequence and digest outside guest storage. Reject rollback, same-sequence
changes and implausible clock regressions. Use a valid local copy offline until its signed deadline
or the shorter deployment limit. No implicit grace. Block new guest starts and effects on expiry,
including queued jobs. Refresh separately from help and startup. An invalid refresh cannot erase a
valid copy or extend its deadline. Record the last check and next required refresh. Offline use
cannot detect a newly published revocation until refresh. Ship a signed initial list with a release.
Keep base recovery, policy management and passive local inspection available.

A change of signer, package bytes, dependency graph, target runtime, policy or profile invalidates
active grants. Show a host-computed diff before activation. By default require a new decision for
sensitive access on each revision. An explicit subscription can renew only low-risk grants for
the same publisher, namespace, schemas, destinations and equal or smaller scope. A key rotation
requires verified continuity and fresh consent. Rollback re-enters inspection under today's policy.
Never restore grants from backups or migrate private state to a different principal implicitly.

## Transition between launcher generations

- Give the new format its own package store outside every legacy discovery root, with distinct
  catalog, snapshot and daemon protocol versions. Never write guest payloads into a directory
  that an older CLI or daemon scans for startup assemblies. Refuse overlapping configured roots.
- Stop and drain the legacy daemon before enabling the new store. Require matching host generation
  and profile identity on attach, reload and queued work. Refuse mixed generations. An older
  launcher cannot enforce the new policy. Keep its discovery roots separate across rollback.
- Keep existing installations visible as inert migration candidates. Import only replacements
  that pass the new inspector. Move user data through explicit, schema-checked imports. Never
  translate old trust history, prompts, cached routes or settings into grants. Preserve originals.
- Test upgrade, failed upgrade, concurrent older clients and launcher rollback with sentinel
  packages. A failed cut leaves the new store closed. Never recover by executing a legacy entry.

## What survives the contract break

| Integration | Guest-owned behavior | Host-owned behavior |
|---|---|---|
| [Sort provider](../src/Re.Module.Contracts/Product/ContentSortContracts.cs) | Compute an ordering offline | Project items and verify all membership and ordering constraints |
| [Library metadata](../../rook-modules/modules/Re.Module.Library.Metadata/MetadataLibraryModule.cs) | Combine records, propose typed fields | [Recipe authority](../src/Re.Product/Library/LibraryRecipeAuthority.cs) retains write ownership and merge policy |
| [Extension points](../workspace/extension-model.md) | Publish and consume versioned operations | Resolve conflicts, pin provider identities, enforce delegation and withdraw adapters |
| Game engines and loaders | Resolve versions, choose strategies, prepare deployment drafts, execute guest hooks | Own artifact quarantine, commit, credential delivery, process start and recovery |
| Account providers | Describe a supported login flow and display capabilities | Validate issuer and audience independently, own trusted UI and exchange secrets. Bespoke credential code needs release review |
| [Daemon jobs](../src/Re.Module.Contracts/Application/SubmitContracts.cs) | Export a resumable operation and validated checkpoint | Persist work, reauthorize, supervise, attach and cancel |

## Extension points and one implementation contract

The descriptor is the wire form of the existing [extension model](../workspace/extension-model.md).
Single-slot points (`Cardinality.One` with conflict policy) and keyed provider chains
([ProviderRegistry](../src/Re.Module.Contracts/Providers/ProviderRegistry.cs) keys, priority,
owner and eligibility) keep their policy and attribution. Do not add a second generic provider or
hook API. Only points backed by static declarations can be read passively or selected from the
catalog. Runtime contributions stay generation-scoped host state or publish a bounded validated
snapshot through an explicit refresh; withdrawal is atomic with the generation.

Two extension-point lanes exist:

- **Generic contract extension points (implemented, additive).** A plugin declares an arbitrary
  contract point with `DefineExtensionPoint(ExtensionPointContractDeclaration, ExtensionPointPolicy)`
  (bounded point id, contract id/version/digest and operation names) and contributes a descriptor
  plus bounded-JSON operation handler with `Contribute(ExtensionPointId,
  ExtensionContractContribution, ContributionMeta)`. There is no host allowlist of point or
  operation ids. The host broker owns cardinality/ordering/priority/conflict/trust/ownership and
  status verdicts, assigns stable contribution ids (`<pluginId>/<key>`), and exposes
  `IExtensionContractRuntime` (`Resolve`, `TryResolve`, `InvokeAsync`) to in-process and guest
  consumers. A guest consumer uses host-mediated `extension.resolve`/`extension.invoke`; a guest
  provider contribution is replayed as a host-owned proxy and each operation runs in a fresh
  confined worker with the current outer dispatch consent forwarded (never minted). Payloads are
  opaque strict UTF-8 JSON with duplicate-property rejection and bounds: descriptors <=16 KiB,
  request/reply <=48 KiB, host-call envelope <=64 KiB. When a guest consumer invokes an in-process
  provider, the host enters an `ExtensionOperationScope` around the handler; provider handlers
  resolve on-disk file arguments through `ExtensionOperationScope.Current`, which validates paths
  against the calling guest module's granted read/write roots and rejects symlink escapes (the
  scope is null for trusted in-process callers). Guest provider operations do not receive the host
  scope. ContractGen schema v2 accepts optional `extensionPoints` declarations and generates typed
  provider/client adapters with payload validation for their named operations; the generic lane
  still carries bounded opaque strict JSON, and `sandbox.grants.json` `exports` remains a
  declaration surface, not generic contract enforcement.
- **Legacy CLR generic extension points (`DefineExtensionPoint<T>`/`Contribute<T>`).** Remain
  in-process only. Guest registration rejects a legacy CLR extension point explicitly with
  `guest.legacy-extension-point`; guest modules must use the contract lane. An `InProcessOnly` point
  remains release-member-only until its contract is redesigned.

Every operation a guest may perform has one generated descriptor and schema. A release member
that implements the same feature uses the same generated handler interface and host
request/validation path; only transport changes, and in-process official execution is a placement
adapter rather than a second module model. Privileged effects (launch/process, content deploy,
accounts/session material, HTTP and selected files) stay host-owned for both placements. Host-owned primitives that cannot cross the
boundary—kernel handles, credential delivery, approval, process start and recovery—stay host code
rather than module interfaces. A separate rich in-process API for release members would let
first-party tests bypass the guest contract; keep first-party and third-party implementations on
one schema. Official status changes admission, trust and placement only, never the module API
surface.

Keep the release-member set small. Host-owned generic workflows (routing, validation, merge,
credential exchange, launch and recovery) belong in compiled host code with static descriptors.
Audit every currently bundled module; `distribution: bundled`, a directory name or a manifest flag
is not release authority. Features that ship as base modules still need passive descriptors and
read models so they sleep when not invoked. A guest invocation holds no state between calls:
durable state, caches, open clients, credentials and long-lived handles stay with the host, and a
provider that relies on object callbacks or warm state today must split into host-owned state plus
invocation-scoped code before migration.

Migration is by capability family, not by package. Extract embedded recipe pack declarations into
descriptors before passive listing; move raw credential and token exchange, native engine or hook
loading, and direct process starts behind host-owned adapters before those paths become guests. Do
not wrap an existing rich interface mechanically: `WireMode` is not a schema, and credentials,
vault projections, live handles, callbacks and provider memory must not cross the channel.

## Implementation order and release criteria

Start with prototypes behind closed admission. Keep the public SDK unchanged until the first
two stages have evidence. No stage exposes external packages through trusted legacy adapters.

| Stage | Owners and deliverable | Evidence required to advance |
|---|---|---|
| 1. Read path | Re.Modules, release tooling and CLI prototype static descriptors, release inventory, one data-only inspector shared by startup, install, update, rollback, verify and registry, and indexed views | Run the [scale matrix](sandbox-performance.md#evidence-before-changing-the-sdk) on the production one-shot CLI and daemon, not only the lab reader. A sentinel stays inert through install, verify, update, rollback, help, completion, list, status, reload and refusal, and installing a package whose entry would act never executes it. No guest dependency resolves in the launcher. The production passive path meets the measured budgets or the plan revises them |
| 2. Execution | Re.Platform.Local qualifies one Linux x86-64 runner with the real control stack. Re.Host binds descriptors. Re.Application prototypes grants, batched operations and provider fan-out | Validate the constrained sorter and metadata preview, measure a real managed dependency tree and a multi-provider fan-out, and evaluate the component target for pure work. Compare fresh and reserved workers under the [platform suite](sandbox-platforms.md#qualification-suite), including W^X/seccomp/Landlock/cgroup v2; the separate `tools/Re.SandboxLab` fixture uses namespaces only, while the production Linux x86-64 helper qualification covers the full control stack. Keep unqualified targets disabled. Qualify the Windows LPAC/Job managed candidate before stage 4 migrates features shipped on Windows |
| 3. Contract | SDK, analyzers, testing package and rook-devkit generate descriptors, clients, fixtures and diagnostics. rook-registry checks package and index agreement | One fixture through CLI, daemon and desktop; a release-member adapter and a guest exercise the same generated operation contract and host validation path. No host reflection on guest code. Prove upgrade, disable, recovery and rollback before opening admission |
| 4. Features | Base modules, rook-modules and rook-games migrate providers, recipes, accounts, deployment, external handoff and netplay. Re.Kernel stays domain-neutral | Prove offline library reads, a store handoff and a managed game through exit. Test each [privileged operation](sandbox-protocol.md#privileged-operations), interrupted steps and revocation. No game-specific branch in shared code. Do not migrate a feature on a platform without a qualified profile or an explicit narrowed support decision |
| 5. More targets | Qualify additional managed, component and VM targets independently | Publish measured combinations with limits, support status, security review and a tested emergency disable path. Requalify after runtime, kernel, OS or runner patch changes |

The cross-repository cut sequence, owners and mutable progress live in the
[implementation roadmap](sandbox-roadmap.md). Stages describe proof order. Before merging the breaking contract, follow
[versioning](../../rook-core/docs/versioning.md), rebuild all consumers and regenerate approvals
and locks with recorded reasons in the same change. Replace current assumptions in security,
vision, invariants, schema, compatibility, developer and release docs when behavior changes.
Keep unported features explicitly unavailable.

Run the [executable policy model](../workspace/sandbox-model.py) with
`python3 workspace/sandbox-model.py` from rook. The workspace verifier runs it too. It checks
finite examples of placement, passive requests, one-use workers, delegation and recovery. It
assumes verified inputs and serialized transitions. Only the production inspector, broker, OS
suite and measurements can establish real isolation and performance.

## Declared sandbox grants (noun-scoped v1)

A module may ship a signed, data-only `sandbox.grants.json` capability declaration for guest
execution beside its manifest. The file declares least privilege; it is not a module-selected
mode. Host consent, admission and placement policy decide whether the module runs in the guest and
which declared grants, if any, become authority. It cannot grant itself access, name secret values
or use wildcard, IP literal or localhost origins.

The v1 contract is `ModuleSandboxGrants.TryParse` in
[`src/Re.Module.Contracts/Sandbox/SandboxGrants.cs`](../src/Re.Module.Contracts/Sandbox/SandboxGrants.cs)
and the matching draft 2020-12 schema
[`protocol/module-grants.schema.json`](../protocol/module-grants.schema.json). The SDK package
ships the schema at `contentFiles/any/any/sandbox.grants.schema.json`.

The root requires exact `schemaVersion` `1`; unknown or duplicate JSON properties anywhere are
refused. Every list is optional (default empty), names are unique lowercase tokens
`[a-z][a-z0-9-]{0,47}` within their list, each list holds at most 32 grants and all lists
together at most 96. The parser enforces a 64 KiB file limit, strict JSON (no comments or
trailing commas, depth at most 8, no non-integer numbers) and returns a concise bounded error
without echoing untrusted content.

| List | Fields | Rules |
|---|---|---|
| `state`, `cache` | `name`, `maxBytes` | `maxBytes` is 1 to 1073741824 (1 GiB). |
| `roots` | `name`, `role`, `access`, `optional?` | `role`: `game`, `instance`, `library`, `runtime`, `user-config`, `content-store`; `access`: `read`, `write`, `stage`. `read` binds a read-only root; `write` binds a confined read-write root with no execute or special-file creation in worker mode (process command mode allows execution from declared writable roots); `stage` is reserved and refused by current profiles. |
| `origins` | `name`, `host`, `port?`, `pathPrefix?`, `optional?` | Implicit `https`. `host` is a lowercase DNS hostname with at least one dot and no wildcard, IP literal or `localhost` label; `port` defaults to 443; `pathPrefix` defaults to `/`, is at most 256 characters and excludes `..`, `?`, `#`, `*`, backslash, whitespace and control characters. |
| `credentials` | `name`, `origins`, `usage`, `header?`, `prefix?`, `setting?`, `placeholder?`, `optional?` | `origins` is 1 to 8 unique names that exist in this document's `origins` list; `usage`: `http`, `launch`, `tool`. For `usage: http`, `header` (HTTP token header, excluding transport/framing and `Content-*` headers) and a declared secret-looking `setting` (from manifest `settings`) are required; optional `prefix` is printable ASCII <=128; `placeholder` is refused. For `usage: launch` and `usage: tool`, a declared secret-looking `setting` and bounded non-whitespace/control `placeholder` (<=128 chars, distinct across credentials) are required; `header`/`prefix` are refused. |
| `launchables` | `name`, `target`, `schemes?`, `optional?` | `target`: `game`, `tool`, `store-app`, `external-uri`. `schemes` is allowed only for `external-uri` and is then required: 1 to 8 unique lowercase scheme tokens `[a-z][a-z0-9+.-]{0,31}`, excluding `file`, `http`, `https`, `javascript`, `data`, `smb`, `ftp`, `ws`, `wss` and `mailto`. |
| `endpoints` | `name`, `access`, `optional?` | `access`: `read`, `invoke`. |
| `exports` | `name`, `kind`, `maxBytes?`, `optional?` | `kind`: `data`, `blob`, `root`. `data` and `blob` require `maxBytes` in 1 to 1073741824; `root` forbids it. |

`ModuleSandboxGrants.Summarize()` returns deterministic, bounded noun-only lines for passive
inspection, such as `state settings (1048576 bytes)`, `origin api -> https://example.com:443/v1`
or `export install-root -> root`, appending `(optional)` when declared optional.

**HTTP credential grants (`usage: http`).** A grant binds a host-held header value to one declared
origin set without naming the secret value. At guest session creation the host resolves each
`usage: http` grant against the module manifest's declared `settings` and the host deployment
configuration (`RELIB_*`/`RL_*` environment values): the named setting must be declared, must be a
secret-looking name (`*_TOKEN`, `*_SECRET`, `*_PASSWORD`, `*_API_KEY`, `*_KEY`, etc.;
`*_PUBLIC_KEY` is rejected, as are non-secret names), and must have a valid bounded value (<=4096
bytes, no control characters). A missing required setting, unknown origin, invalid header/prefix,
or overlapping same-header bindings on intersecting origin host/port/path prefixes fails closed at
session creation. A missing `optional: true` setting skips injection. The secret value never enters
the guest bootstrap, configuration, environment, request JSON, logs or replies; secret-looking
module settings are withheld from the guest configuration and only non-secret declared settings
are passed through. On each `http.request` (and each redirect hop) the host selects bindings for
that exact granted origin/path, rejects a guest-supplied header with a case-insensitive name
conflict before any network call, and injects `prefix + value` only for that matching hop. Origin
grant changes and missing/ambiguous bindings fail closed (`host.grant-denied`).

**Launch and tool credential grants (`usage: launch`, `usage: tool`).** Each grant names a
declared secret-looking host `setting` and a distinct bounded `placeholder` (<=128 non-whitespace/
non-control characters). At guest session creation the host resolves the setting from its own
configuration; undeclared/non-secret-looking/invalid settings, unknown origins, invalid or repeated
placeholders and missing required values fail closed, while `optional: true` skips a missing value.
The secret is withheld from guest bootstrap/configuration/environment/request JSON/logs/replies.
`usage: launch` supplies `LaunchSecretMaterial` entries to approved `ILaunchWorkflow` calls and is
merged with account launch material (requiring distinct placeholders); the process boundary
substitutes them. `usage: tool` substitutes placeholders in `process-session.start` arguments and
environment host-side, adds resolved values to the output censor map and validates the
post-substitution request bounds. `launchable.process-start` does not inject credentials, so the
approved description remains exact. Origin grant changes and unavailable bindings fail closed with
`host.grant-denied`.

**Account launch material.** Guest modules that need account-derived launch secrets use the host
`IAccountLaunchWorkflow` seam rather than the account broker directly. The module supplies a
bounded account id, a capability declared in its manifest `capabilities`, bounded parameters and a
material-name to launch-placeholder map; the host requires a host-selected/authorized account,
checks broker support and launch dispatch consent, acquires the provider material host-side,
injects secret `LaunchSecretMaterial` handle placeholders at the process boundary, returns only
material values the provider explicitly marked non-secret, and disposes the lease after every
outcome (success, refusal, failure or preview). Direct guest `IAccountSessionBroker.AcquireAsync`,
`AcquireMaterialAsync` and `ReadAccessTokenAsync` calls remain refused; the session-file projection
remains available separately.

Guest admission does not treat the declaration as authority, and the declaration does not itself
select the guest. Host placement policy decides guest versus in-process; when the module is placed
in the guest, every non-empty declaration is fingerprinted with the verified package snapshot,
resolved read-only and read-write root paths and host-owned storage roots; an interactive session
asks the operator to approve that exact fingerprint and stores the decision under the profile's
`data/rook/sandbox/grant-approvals.json` with owner-only permissions. A granted `kernel-store`
root resolves to the primary content store plus host-configured `RL_KERNEL_STORE_ROOTS` additional
roots; each validated additional root is included in the consent question/fingerprint and in
host/worker/process path scopes under the same grant role and access. Under
`official-in-process`, official grants-bearing packages run in-process and their declared grants
are not exercised. Non-interactive and daemon runs fail closed until the same
fingerprint was approved, and any package, grant, access mode or resolved-path change requires a
new approval. `state` and `cache` grants resolve to the host-owned `module-state/<id>` and
`module-cache/<id>` directories; pre-release `<data>/<id>` and in-process SQLite state are not
migrated or imported into the guest store (clean slate). Write roots are mounted read-write only
inside the worker mount
namespace and remain constrained by Landlock (no execute and no device/socket/FIFO/symlink
creation in worker mode; process command mode adds execute for declared writable roots) and the
seccomp allowlist. There is no OS filesystem quota: declared state/cache byte budgets are
accounting checks before dispatch, periodically during dispatch (30 s default, injectable), at
host-call boundaries including `process-session.wait`, and after dispatch/failure. An overrun
cancels the in-flight dispatch with `sandbox.storage-limit`; concurrent writes between checks can
still overrun until the next check.
