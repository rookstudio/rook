Status: current protocol for Linux x86-64 guest runtime; some sections remain requirements for future targets · Owner: rook · Read next: [Platform profiles](sandbox-platforms.md), [Module isolation](module-sandbox.md)

# Guest interface and authority

Guest side of [module isolation](module-sandbox.md). Implementation lives in `src/Re.Sandbox.Guest`,
`src/Re.Sandbox.ModuleWorker`, `src/Re.LauncherHost/Sandbox` and `native/rook-sandbox`. The running
security boundary is [`security.md`](security.md); this page fixes the protocol and authority model.

## Current implementation notes

Placement is host policy (`modules.placement`/`RL_MODULE_PLACEMENT`, ladder and fail-closed rules
in [`security.md`](security.md)). A grants-bearing module placed in the guest runs a fresh confined
worker per invocation through the native helper and `Re.Sandbox.ModuleWorker`; guest dispatch has
no unconfined fallback. The per-module unsandboxed opt-in is durable/profile-scoped, bound to exact
identity, double-confirmed, ignored by `force-guest` and fail-closed. Official packages without
grants are transition in-process only; guest-migrated games are listed in [`security.md`](security.md).
`drg-codec` is a host-trusted component inside the `drg` package; `force-guest` refuses/skips it.
`drg-mint` is a separate optional `drg/integration@2` package.

- **Managed installation.** An `IReconcilable` export can propose up to 32,768 steps (16 MiB staged). The host checks reads against signed origins, kernel-store and filesystem grants. World-relative targets require a kernel-world root; the kernel remains responsible for applying the plan.
- **Worker deadlines.** The supervisor counts worker time separately from waits for host services. The default 30-second execution budget excludes host calls for staged transfers, commands and supervised process starts. The outer wall limit is 10 minutes for staged transfers and 24 hours for commands and supervised game sessions.
- **Synthetic DNS on Linux.** Named HTTPS origins on port 443 can use a synthetic `198.18.0.0/15` answer only through a matching TUN interface, outside its on-link subnet. The socket is bound to the tunnel, not routed through the LAN. Literal addresses in this block remain blocked.
- **HTTP.** Host follows redirects (≤5 hops), revalidating scheme, user info, fragment, granted origin/path and public routable address each hop; no ambient proxy/cookies; strips `Authorization`/`Cookie` across origins. `usage: http` credential grants bind a host-resolved secret-looking setting to `header` + optional `prefix` + origins; injected per hop for matching origins, never exposed to guest, guest same-name header refused, invalid/overlapping bindings fail closed (`optional: true` skips missing). `launch`/`tool` grants bind secret settings to distinct placeholders (launch injects `LaunchSecretMaterial` into approved workflows; tool substitutes/censors at `process-session.start` with post-substitution bounds; `launchable.process-start` injects none). Guest HTTP streams via `http.request`/`http.read`/`http.close`: 2 GiB cumulative response cap, per-chunk idle timeout, 24 KiB request cap.
- **Per-dispatch consent.** Host derives path/process authority from the command declaration and parsed values: `ParamControl.File|Directory` grants read for the exact selected path and write only with `ParamEffect.Write|Delete`; no parent/child/prefix widening. A `ParamEffect.Process` flag must be present and non-empty before launch/handoff/process-session; each process/handoff capability is consumed once per dispatch. CLI resolves relative path controls against host cwd; daemon-originated relative invocations lack client-cwd consent. Guest cannot mint/widen/reuse consent.
- **Generic seams.** Launch requests carry bounded `Arguments`; `IExternalHandoff` validates declared `store-app`/`external-uri` launchables and consumes one-shot consent; `ISelectedFileAccess` stages/exports one exact selected regular file (2 GiB, no links/special files); `IImportStaging` handles directories. Share adapters, server browsers (incl. join), netplay adapters and attachments cross host proxies with bounded DTOs and fresh workers per operation; netplay join uses one-shot consent. Large share payloads/documents use host chunked blob staging under 48 KiB inner / 64 KiB host-call envelopes; share apply gets one-shot consent only for declared prefixes/launchables; preview gets none.
- **Contract extension points.** Bounded opaque strict JSON over host-mediated `extension.resolve`/`extension.invoke` (descriptor ≤16 KiB, request/reply ≤48 KiB, host-call envelope ≤64 KiB). Host broker owns ordering/priority/conflict/trust/ownership/status; no fixed allowlist. Guest provider ops run a fresh worker with outer consent forwarded (never minted). Legacy CLR extension points are rejected (`guest.legacy-extension-point`); ContractGen schema v2 emits typed adapters for named operations while generic lane stays strict JSON. `grants.exports` is not generic enforcement. When a guest consumer calls an in-process provider, host enters `ExtensionOperationScope`; handlers resolve paths via `ExtensionOperationScope.Current` confined to caller's granted roots, symlink-safe (null for trusted in-process callers). Guest provider ops do not receive the host scope; large payloads stay on disk.
- **Process sessions.** `process-session.start` is not game launch: requires dispatch consent, validates executable/working directory inside granted roots without symlinks and runs helper command mode under the same namespaces/mount/Landlock/seccomp/cgroup/rlimits with restricted allowlist (no sockets, `kill(2)`, namespaces/mount or W^X; local AF_UNIX socketpairs allowed; writable roots may execute in command mode). Host `LaunchWorkflow` remains the only approved game launch path; approved game processes are trusted as the user.
- **Accounts.** Session material never crosses the seam: guest gets capability checks, a host-owned session-file projection (path + lease id), and host-proxied `IAccountLaunchWorkflow`. Launch requires a selected/authorized account, manifest-declared capability, broker support and one-shot consent; host acquires material, injects placeholders at process boundary, returns only `Secret: false` visible facts and disposes the lease after every outcome. Direct guest broker material/token calls and raw `LaunchSecretMaterial` are refused. Import staging, Java home inspection and atomic guest store are host-owned/proxied as described in [`security.md`](security.md).
- **Limits.** No OS filesystem/cgroup quota; storage budgets checked before dispatch, periodically (30 s default), at host-call boundaries and after dispatch/failure (overrun cancels with `sandbox.storage-limit`, concurrent writes can overshoot). Restricted command allowlist may fail some JVM/tool features. `accountProvider`, `storeIntegration`, `daemonHandler` unsupported and recorded. Relative daemon-selected-file invocations uncovered. Persistent guest roots need explicit settings (RimWorld `RL_RIMWORLD_DIR`/`_CONFIG`; Terraria `RL_TERRARIA_DATA`; Minecraft `RL_PRISM_INSTANCES` + `RL_KERNEL_STORE_ROOTS` under `kernel-store`; Hytale `RL_HYTALE_ROOT`/`_GAME_DIR`/`_USER_DATA`; HoYo `RL_GENSHIN_DIR`/`RL_HONKAI_DIR`/`RL_HSR_DIR`/`RL_ZZZ_DIR`/`RL_HOYOPLAY_DIR`; Steam handoff `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`). Pre-release state is clean-slate. Legacy CLR extension points are in-process only.

## Author experience

An author writes one module and declares capabilities; the host chooses placement. The author never
sees a second API: `IModuleConfiguration` is identical for in-process and guest modules, with
unsupported guest families rejected at registration. Guest calls are ordinary typed service
interfaces; the host-call bridge serializes bounded requests, validates inputs, derives consent and
returns bounded results. Error codes are stable and machine-readable; secrets never appear in
requests, logs or replies.

## Batch work inside one invocation

| Export mode | Inputs and imports | Output |
|---|---|---|
| Pure | Bounded projected values, no imports | Computed result with inherited sensitivity |
| PublicLookup | Public input, fixed host-selected source/parameters | Validated public fields, no ambient network |
| PrivateOffline | Selected private objects, no external calls/shared writes | Private result returned to authorized host view |
| Draft | Scoped snapshots and bounded host queries consistent with labels | Proposed changes for independent host review |

One invocation may batch multiple selected items for one provider; a fresh worker per invocation and
per nested provider. No long-lived worker holds state across calls; coarse requests amortize startup.

## Three operations at the host seam

| Interface | Owner and invariant |
|---|---|
| `Inspect(snapshot)` → catalog entry or refusal | `Re.Modules` returns inert verified descriptors; no live object or grant |
| `Invoke(entry, export, input, cancellation)` → result or refusal | `Re.Application` binds caller, target and deadlines; only supervisor creates a guest channel |
| `Request(import, resource, arguments)` → value, receipt or denial | Broker accepts only negotiated operations from this live channel; checked at use |

### Composition

Resolve the selected provider set from the current catalog as data before starting any worker; name
providers in the request plan, freeze inputs once and batch items per provider. Register host-owned
adapters at Re.Host points. Reserve platform routes/ids/aliases and security UI; shared roots need
explicit subroutes. A caller needs a pinned import, matching export, allowed data transfer and live
session. Record ancestor principal, domain, revision, invocation, policy epoch, grant and expiry;
validate at every use. Cap provider fan-out and concurrent workers; unbounded fan-out is a DoS.

## Broker decision

The host broker resolves the effective decision (export imports ∩ deployment/runtime/profile
ceilings ∩ invocation scope ∩ delegation), issues opaque resource ids and single-use plan-bound
approval tickets, checks data-flow labels, and maintains policy epoch, operation ledger and
cross-profile canonical lock order. Per-domain signed revocation metadata enforces sequence and
watermark rules outside guest storage. Plan approval is bound to exact inputs/target; a changed plan
requires new consent.

| Operation | Default | Person sees |
|---|---|---|
| Sort supplied list | No prompt, zero imports | Preview with conflicts/source |
| Look up public metadata | Remember grant for source/public field | Destination and exact data sent |
| Read selected save | One invocation, offline | Selected object, reader, lifetime |
| Apply validated edits | Single approval for whole diff | Changed objects, backups, conflicts, recovery |
| Install executable content | Separate code decision, never implicit in edit | Publisher, digests, program, exposure |
| Launch | Fresh approval for resolved plan (trusted Play action may bind exact plan) | Effective target, changes since review, external ownership |

### Data flow matters

Every value carries sensitivity labels from source to sink. Private input cannot flow to network,
logs, diagnostics or shared state without an explicit allowed transfer. Host validates output
labels; secrets are never projected into reusable caches. Cross-principal reuse is forbidden.

### Privileged operations

| Need | Guest receives or proposes | Host enforcement |
|---|---|---|
| Settings/state | Declared non-secret values, scoped records | Per-principal quota, schema/revision; no profile enumeration; migration host-mediated |
| Files/saves/captures | Selected object ids, paged reads, drafts, content hashes | Bind roots to directory identities; handle-relative traversal; regular files only; no links/reparse/device paths/hard-link writes; stage/validate/recheck parent+target, journal, atomic replace/refuse |
| Download/artwork | Catalog source/item/version, bounded blob handle | Fixed HTTPS origins/methods/routes/ports/params; resolve/pin public address at connect with TLS name verify; deny local/private/link-local/metadata/mapped variants; no ambient proxy/cookies; host redirects ≤5 revalidating scheme/origin/path/address, strip auth/cookies cross-origin; `usage: http` headers injected per matching hop, never guest-visible; cap time/bytes/expansion; bounds above |
| Accounts | Pseudonymous selection, supported action, success status | Trusted login/refresh/audience-specific credential use; no token/raw refresh/prompt/authenticated response/secret log to guest; session-file projection path+lease only; `IAccountLaunchWorkflow` placeholders + non-secret facts |
| Netplay/sharing | Session intent, invitation, structured listing | Host owns sockets, relay credentials, peer policy, expiry/rate limits; join uses launch checks; never pass daemon token or generic socket |
| Prompts/UI/diagnostics | Structured progress, choices, bounded plain data | Host labels origin, escapes terminal controls/markup/bidi/links, disables automatic remote content; never treats output as command or trusted consent |
| Installation/launch | Typed draft with approved object refs | Separate code trust and single-use handoff; only `LaunchWorkflow` launches games; no arbitrary host process/shell/URI/unrestricted writer/network tunnel; guest tool sessions use consented command mode |

## Crossing into executable content

Installing executable content is a separate consent from data edits. The host shows publisher,
digests, affected program and exposure outside confinement; guest code cannot self-promote trust or
grant placement.

### Prepare, freeze, approve, commit

1. **Prepare** a side-effect-free plan: resolve inputs/objects, compute effects, identifiers and
   previews; no mutation.
2. **Freeze** the plan: hash canonical inputs, targets, tool/runner identity, policy epoch and
   grants; reject stale handles/versions.
3. **Approve**: host shows the frozen diff and obtains consent bound to plan digest (single-use
   ticket); approval is invalidated by any change in plan, policy epoch or target.
4. **Commit**: host journals intent, applies through kernel/writer, verifies result and closes with
   one typed outcome; failures restore checkpoint or refuse; interrupted commits reconcile at next
   start (never replay indeterminate effects).

## Channel and lifetime

- Each invocation gets a dedicated inherited pipe pair with strict length-prefixed framing,
  version/profile handshake, descriptor hash check, request/reply size caps, duplicate-key
  validation, depth/count bounds and one terminal result. No host reflection, product store or
  plugin host in the worker.
- Fresh worker per invocation (and nested provider); no tenant reuse. The optional [reserved worker](sandbox-platforms.md#optional-reserved-worker) is disabled until measured evidence supports it.
- Cancellation, close, timeout, parent loss, revocation or policy epoch change terminates the
  worker from outside; close channels, reap, remove scratch/temp identities. No long-lived guest in
  the daemon; no dispatch after revocation wins.
- Cap frame/stream sizes and concurrent channels; backpressure and bounded retries; no worker
  self-report is trusted as proof of controls.

## Evidence

Protocol/limits are enforced by the Linux x86-64 qualification suite, hostile-worker/netns tests,
crash/fencing matrix and fuzz cases; see [`sandbox-platforms.md`](sandbox-platforms.md#qualification-suite)
and [`sandbox-roadmap.md`](sandbox-roadmap.md). Design decisions: [ADR 0002](adr/0002-module-isolation.md),
[ADR 0003](adr/0003-generated-contract-and-descriptors.md), [ADR 0004](adr/0004-protected-release-inventory.md),
[ADR 0006](adr/0006-host-owned-authority-and-broker.md), [launch is a handoff](../../rook-core/docs/adr/0007-launch-is-a-handoff-of-trust.md).
Implementation references: [ContentUpdateWorkflow](../src/Re.Application/ContentUpdates/ContentUpdateWorkflow.cs),
[ContentDeploymentRecoveryGate](../src/Re.Application/Launching/ContentDeploymentRecoveryGate.cs),
[LaunchWorkflow](../src/Re.Application/Launching/LaunchWorkflow.cs),
[LauncherLaunchGate](../src/Re.Application/Launching/LauncherLaunchGate.cs),
[ProviderRegistry](../src/Re.Module.Contracts/Providers/ProviderRegistry.cs),
[MetadataLibraryModule](../../rook-modules/modules/Re.Module.Library.Metadata/MetadataLibraryModule.cs).
