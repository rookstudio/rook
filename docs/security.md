# Module trust and the guest sandbox

Status: current · Owner: rook · Read next: [key-custody.md](key-custody.md), [module isolation](module-sandbox.md), [known gaps](known-gaps.md)

This page is the authoritative security boundary for module admission and execution. Admission
(signatures, manifests, the protected release inventory, the signed official add-on allowlist and
scoped services) and execution placement are separate decisions. Contract 5 accepts only the
manifest `execution` value `in-process`; the legacy `ModuleExecution.Isolated` / `RL_MODULE_WORKER`
self-hosted worker path is removed.

Every game module — official and third-party — uses one authoring and integration model:
declarative commands/descriptors and typed host-owned capabilities/operations. Ungranted
third-party modules run in-process by default with the same API; signed `sandbox.grants.json` opts
a module into guest placement and acceptance. Official status changes admission, trust and
placement only, never the module API surface; in-process execution is a host placement adapter,
not a second module model ([ADR 0009](adr/0009-unified-game-module-contract.md)).
Privileged effects (launch/process, content deploy, accounts/session material, HTTP and selected
files) stay host-owned for both placements.

Placement is host policy set by `modules.placement` (`RL_MODULE_PLACEMENT` environment override)
and applies one ladder to official and third-party modules:

- `official-guest` (default): modules carrying `sandbox.grants.json` run in the guest when the
  guest runtime is available; modules without grants, and granted modules on platforms without a
  guest runtime, run in-process. A valid per-module unsandboxed grant overrides guest placement for
  that exact module identity.
- `official-in-process`: official modules run as trusted in-process code even when they carry
  grants (fast path); third-party modules keep the same grant/no-grant ladder as `official-guest`.
- `in-process` (compatibility escape hatch): the guest sandbox is disabled for every admitted
  module; every module runs in-process, grants are ignored for placement, and host-trusted package
  components are allowed.
- `force-guest` (emergency/strict): all official and third-party modules must carry signed grants
  and run as guests; missing grants, missing guest runtime and every unsandboxed grant are refused
  with no in-process fallback.

`modules.placement` rules:

- Third-party registry modules are not guest-only by default. An ungranted third-party package is
  admitted and run in-process with the same admission, trust and revocation checks as an official
  add-on; it is not a sandbox bypass because no guest policy was selected. Adding
  `sandbox.grants.json` opts the package into guest placement and acceptance. A declared
  `in-process` execution field is not an admission bypass.
- Third-party packages may carry `components.json` host-trusted components. Components load
  in-process when their package is placed in-process (ungranted default, guest-unavailable fallback
  or `in-process` policy) or when a valid unsandboxed grant authorizes a granted package; a
  third-party package with components that would run in the guest is refused unless granted
  unsandboxed. Under `force-guest`, official components are skipped and third-party components are
  refused.
- Protected release members stay in-process as trusted startup code under the admission rules
  below and are not eligible for an unsandboxed grant.
- `sandbox.grants.json` is a signed capability declaration for guest execution, not a
  module-selected mode and not an authority grant. Official and third-party packages are accepted
  with or without it; it declares least privilege and host consent, admission and placement decide
  whether and how it is used. Unsandboxed grants do not enforce or require it.
- Guest placement is qualified on Linux x86-64 only. On platforms without a guest runtime
  (currently Windows and macOS), placement is resolved before dispatch: under `official-guest`,
  granted and ungranted modules run trusted in-process; under `force-guest`, grants-bearing modules
  are refused with no in-process fallback. On Linux, when the helper, profile, cgroups, Landlock,
  seccomp or user namespaces are unavailable, guest placement fails closed with
  `sandbox.unavailable`; a guest dispatch failure never falls back to in-process loading.
- Policy is host-owned; no module or guest toggles placement. Changes apply on startup or the next
  generation, never per invocation.
- Official packages without grants are accepted in transition (in-process only, not force-guest
  eligible), but all new or migrated official games must ship signed grants and pass guest
  acceptance; CI exercises both placements for grants-bearing official games. In-process official
  code remains trusted and can technically bypass API conventions; the guest placement is the
  enforced boundary.

### Per-module unsandboxed opt-in (dangerous exception)

A per-module, per-profile unsandboxed grant is the explicit, dangerous exception that lets one
admitted module run as trusted in-process launcher code instead of a guest. It is implemented in the
backend, CLI, typed API and desktop UI. Semantics:

- An in-process module has the launcher user's full filesystem, network and process rights and can
  technically bypass module API conventions. Signature/digest admission is not a sandbox;
  `sandbox.grants.json` is not enforced for in-process execution.
- The grant is stored in the profile's product store (never a module directory), scoped to one
  profile, and bound to the exact module id, version, canonical descriptor digest, file-tree
  digest, package/assembly digest, verification/signer evidence, platform RID and profile. Any
  update, repackage, identity, signer, platform or profile change invalidates it. It does not act
  as an automatic fallback when guest execution fails.
- CLI: `rl module unsandboxed plan <id>` (read-only), `rl module unsandboxed grant <id>
  --plan-hash <hash> --yes`, and `rl module unsandboxed revoke <id> --yes`. Grant requires both the
  reviewed plan hash and `--yes` (double confirmation). The plan is re-checked under the mutation
  lock; stale plans, `force-guest`, protected release/bundled modules, malformed grant-store rows,
  and failed admission/trust/revocation/package checks are refused with typed errors.
- Typed API: `IModulesApi.PlanModuleUnsandboxedGrantAsync`,
  `GrantModuleUnsandboxedAsync`, `PlanModuleUnsandboxedRevokeAsync` and
  `RevokeModuleUnsandboxedAsync`. Mutation calls require a `ConsentGrant` matching the plan id/hash
  and explicitly granting both `Write` and `Execute`; a missing/unwired grant source fails closed.
- `force-guest` ignores all grants and fails closed. Malformed grant-store rows fail closed and
  refuse overwrite; there is no automatic in-process fallback. A running daemon reloads after a
  CLI/API mutation; a new grant rolls back if that reload fails, while revocation remains a durable
  audited tombstone. `rl module list`, `show` and `audit` display grant state and warnings.

Private-key custody and CI-only release signing are covered in [key-custody.md](key-custody.md).
Requirements and implementation status for the sandbox are in
[module-sandbox.md](module-sandbox.md); residual limitations are in
[known-gaps.md](known-gaps.md).

## What is enforced

- A module assembly must match contract 5 and the assembly stamp the host speaks. Manifest schema
  is exact 5, package format exact 2 and signature version exact 6. In the default `permissive`
  trust mode a development/unsigned release member can load; a digest or signature that is
  declared is still verified, so a tampered claim fails closed. Under `RL_MODULE_TRUST_MODE=pinned`,
  every module must carry a matching digest and canonical v6 descriptor signature from the
  configured key. Production startup binds in-process release members to the protected
  `release-inventory.json` shipped beside the launcher; unlisted, copied, non-host or mismatched
  directories are refused before dedupe, ordering or CLR probing. A missing default
  `release-inventory.json` fails closed; only an explicit development/test opt-in
  (`RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY=1` or the test-host option) may run an
  authority-free source tree.
- A signed schema-2 per-domain revocation document — configured by path or fetched from the
  official feed with a 15-minute cache — is verified before use and can refuse an id, a version or
  an assembly digest. Schema-1 line-oriented revocation documents are refused. Production startup
  and every daemon generation require the signed enrollment statement and a verified
  schema-2 document behind one fail-closed admission gate; the durable watermark orders each
  domain by sequence and canonical digest, so older or same-sequence conflicting documents are
  refused. The feed verifies against the current revocation anchor `RL_REVOCATION_TRUST_KEY` or,
  during a rotation window, the one previous anchor in `RL_REVOCATION_PREVIOUS_TRUST_KEY`; a
  signature from either anchor accepts the document, while a third key never does. Both are
  deployment configuration, no previous key ships by default, and removing
  `RL_REVOCATION_PREVIOUS_TRUST_KEY` ends the window. Without a separate revocation anchor the
  list verifies with the module trust set. A malformed or unreadable configured anchor fails closed
  before any entry is trusted. A missing, tampered or expired-beyond-grace list refuses pinned
  startup. Startup itself never fetches; audit, verify and registry install do.
- An official first-party optional module is admitted only from the host-owned
  content-addressed store below `<user-modules>/.official/store/<treeDigest>/<id>` and only when
  an exact `official-addon` entry in a verified update-key-signed snapshot approves its id,
  version, package digest, canonical descriptor digest, sealed file tree, host contract/RID,
  host API and full dependency closure; host placement policy then decides guest versus in-process. The detached signature verifies with
  `OfficialTrust.UpdatePublicKeyPem` / `RL_UPDATE_TRUST_KEY` (plus one previous anchor from
  `RL_UPDATE_PREVIOUS_TRUST_KEY` during rotation); module, registry and enrollment keys never
  authorize the snapshot. The verified package signature must also match an enrolled official
  domain (`authority: official`) publisher fingerprint and namespace, and the existing revocation
  gate still clears the manifest. The cached snapshot lives under
  `trust/official-addons/<channel>/inventory.v1.json` with its detached signatures and an
  independent monotonic `watermark.json` (channel, generation, canonical digest); acceptance is
  locked, verified before promotion, rejects rollbacks and same-generation conflicts, reverifies
  the signature on startup and has no embedded seed. The default feed is
  `https://raw.githubusercontent.com/rookstudio/rook-registry/registry/official-addons/stable/linux-x64/inventory.v1.json`
  for `linux-x64`; other platforms or channels set `RL_OFFICIAL_ADDONS_URL` to the published
  per-RID snapshot, which remains bound to the snapshot's `rid` and exact host contract. Missing,
  corrupt or expired add-on evidence disables only the add-on branch while bundled modules
  continue; production requires the protected release inventory and the existing
  revocation/enrollment fail-closed behavior is unchanged. The signed snapshot is never derived
  from directory scanning, registry metadata, manifest distribution, trust history or receipts. Plain `<user-modules>/<id>` copies, symlinks,
  unlisted files, duplicates and reserved bundled-id collisions are refused before CLR probing.
  Registry installs for an approved add-on require a signed registry offer and promote verified
  bytes into the content-addressed store; local installs of an approved add-on id are refused.
  Withdrawal disables admission on the next generation/startup; already-executed in-process code
  is recalled only by process replacement.
- The loader records what it actually verified (`unsigned`, `digest-only`, `signed`, `revoked`) and
  does not call an invalid package "signed" because a field says so.
- `ModuleOptions.Configuration` exposes only names declared in the manifest's `settings` list;
  secret-looking declared settings (for example `*_TOKEN`, `*_SECRET`, `*_PASSWORD`, `*_API_KEY`,
  `*_KEY`) are withheld from the guest bootstrap configuration and environment and are resolved
  only host-side for an HTTP credential binding. A plugin's activation context gets its own scoped
  secret vault; the raw `ISecretVault` is not in
  `ModuleServices`. The vault verifies ownership against the stored record before exposing or
  deleting it. Legacy prefix-only references have no ownership evidence and are refused. Reissue
  them by reconnecting the affected credential; the host does not guess an owner or delete legacy
  records automatically.
- The launch workflow snapshots the approved invocation and refuses a different executable,
  working area, argument list, environment, secret map or process ownership before journalling
  the main process. Child processes inherit only allowlisted environment names by default. The
  host can still apply an explicit detach policy. Approved game processes run as the launcher user
  and are trusted at that level; confining a module cannot protect the host from an approved game.
- Host-owned services are sealed before module `Configure` runs. A module may add a service for a
  later module but cannot replace paths, the product store, jobs or account providers. A registration
  failure is a load diagnostic, not a platform crash.
- A lazy command root narrows which modules are composed, never which checks an active module
  passes. Only roots declared by `contributes.games[].roots` or `contributes.commandRoots` are
  eligible; platform roots, home, help, completion and unknown roots compose the full set.
  `contributes` is bound by the exact signature version 6 descriptor, so adding or changing a root
  requires re-signing. Every admitted module still gets the full trust,
  revocation, ABI and dependency checks, and the declared root must be registered as a command
  group. `--help`/`-h`, `module list`, `module show`, `module audit`, `module schema`,
  `module grants`, `library list`, `library show`, the `completion` shell script commands,
  `cache status`, default
  `status` and fresh-snapshot `completion complete` queries use the passive data-only path before
  product setup and never load module code. `rl status` and passive library queries read only
  host-published snapshots; unknown/stale output never invokes a provider, and explicit `--refresh`
  is the live composition that republishes them. A completion snapshot miss falls through to
  active composition. Snapshots and help surfaces are never authority for launch/apply. `doctor`
  and other diagnostics still compose the active host. Skipped modules are never executed for
  that invocation.
- `module install`/`update`/`rollback` stage a package and inspect it data-only: manifest schema
  and host API, trust evidence and revocation, assembly ABI, entry metadata, declared dependencies
  and the sealed file-tree digest. Package code does not execute during the mutation. The next
  launcher startup places an admitted module according to the rules above, and `module verify` uses
  the same data-only inspection without loading the assembly. Accepted digests are recorded in a local
  trust history, which is audit evidence, not an execution grant.
- The host accepts only canonical descriptor signature version 6. It binds the publisher,
  descriptor identity, schema 5 declarations, dependency graph, platforms, routes, imports/scopes
  and every regular file path, byte size and SHA-256 in one domain-separated canonical JSON body.
  Signature versions 1-5, schema 1-4 manifests and package formats other than 2 are refused; there
  is no legacy signed-entry-only path. Registry installs also verify a whole-archive SHA-256; a
  local directory install has no archive digest, so the v6 descriptor still binds every sibling
  file.
- Re-sign a legacy package with `scripts/sign-module.sh` (`--v6`) and reinstall it under pinned
  trust; an unchanged legacy package is refused.

## Guest runtime (Linux x86-64)

A module with a signed `sandbox.grants.json` declaration is executed in the guest runtime when host
placement policy selects the guest; it runs as a fresh confined worker per
invocation through the release-owned `native/rook-sandbox` helper and
`sandbox/module-worker/Re.Sandbox.ModuleWorker`; no guest assembly enters the launcher load
context. Admission requires the Linux x86-64 managed profile (kernel 5.13 or newer, Landlock ABI 4
or newer, seccomp, compatible user namespaces/AppArmor and a delegated cgroup v2 parent exposing
`cpu`, `memory` and `pids`) and a validated launch plan. The helper applies namespaces, a private
read-only mount root (runtime, module snapshot and granted read-only roots), Landlock, a
seccomp allowlist with no network syscalls and no W^X mappings (the worker bootstrap adds a nested
no-exec filter), delegated cgroup limits and
rlimits, a minimal scrubbed environment and disabled .NET diagnostics. Missing controls or a
failed plan refuse with a typed `sandbox.unavailable` or `sandbox.plan.*` result; there is no
unconfined fallback.

- **Grants are signed declarations, not authority or a placement mode.** `sandbox.grants.json` is
  a signed capability declaration for guest execution declaring least privilege; host consent,
  admission and placement decide whether it is used. When the module is placed in the guest, the
  parsed declaration must pass schema validation. A non-empty declaration is
  fingerprinted with the verified package snapshot, the
  declared grant summary and the resolved read-only/read-write roots and host storage roots; an
  interactive session asks the operator to approve that exact fingerprint and stores it in the
  profile's `<data>/sandbox/grant-approvals.json` with owner-only permissions. Non-interactive and
  daemon runs fail closed with `sandbox.grant-consent-required` until the same fingerprint was
  approved. Any package, grant, access mode or resolved-path change requires a new approval.
  Declining refuses with `sandbox.grant-denied`. Under `official-in-process`, official
  grants-bearing packages run in-process and their declared grants are not exercised.
- **Credential bindings (`usage: http`, `launch`, `tool`).** A credential grant with `usage: http` names a host
  header (`header`), optional non-secret `prefix`, and a host deployment `setting` declared in the
  module manifest's `settings`. At guest session creation the host resolves the declared
  secret-looking setting from its own `RELIB_*`/`RL_*` configuration; undeclared, non-secret-looking
  or invalid settings, unknown origins, invalid headers/prefixes, missing required values and
  overlapping same-header bindings fail closed. `optional: true` skips a missing value. The value
  stays host-side and is never present in the guest bootstrap, configuration, environment, request
  JSON, logs or replies. On each `http.request` and every redirect hop, the host matches bindings to
  the exact granted origin/path, refuses a guest-supplied header with the same name
  case-insensitively before any network call, and injects `prefix + value` only for that matching
  hop; a redirect to another granted origin re-evaluates bindings rather than carrying the previous
  value. `usage: launch` and `usage: tool` grants require a declared secret-looking host `setting`,
  a distinct bounded `placeholder` and a known origin; missing required/invalid/undeclared/duplicate
  values fail closed (`optional: true` skips missing). Launch grants inject secret
  `LaunchSecretMaterial` placeholders into approved launch workflows (merged with account launch
  material, requiring distinct placeholders); tool grants substitute placeholders in
  `process-session.start` arguments/environment, censor resolved values and validate
  post-substitution bounds. Values never enter guest bootstrap/config/env/request JSON/logs/replies,
  and `launchable.process-start` does not inject credentials.
- **Storage and roots.** `state` and `cache` grants map to the host-owned
  `<data>/module-state/<id>` and `<cache>/module-cache/<id>` directories. Pre-release
  `<data>/<id>` directories and old in-process SQLite records are not migrated or imported into
  the guest store (clean slate). `roots` grants resolve host-selected paths: `read` roots are mounted read-only;
  `write` roots are mounted read-write inside the worker mount namespace. In worker mode writable
  roots have no execute right and deny special-file/symlink creation; process command mode (below)
  permits execution only from declared writable roots.
- **Bounded host calls.** Guest network access goes through the host `http.request` bridge, not a
  guest socket. Requests are HTTPS-only with no user info or fragment, must match a declared
  origin host, port and path prefix, resolve and connect only to public routable addresses
  (rejecting local, private, link-local, metadata and mapped variants), and use no proxy or cookie
  container. The host follows redirects itself (at most five hops),
  revalidating the scheme, user info, fragment, granted origin/path and public address on every
  hop, and strips `Authorization`/`Cookie` across origins. Host-held HTTP credential headers from
  declared `usage: http` grants are injected only for a matching granted origin/path on each hop
  and are never exposed to the guest; a guest-supplied header conflicting with an active binding is
  refused. Responses stream through `http.request`/`http.read`/`http.close` with a 2 GiB cumulative
  cap and a per-chunk idle timeout; request bodies are capped at 24 KiB. The legacy non-streaming
  request path keeps its 4 MiB cap and fixed timeout. Headers, URL and continuation state are
  bounded.
- **Per-dispatch path and process consent.** A guest command receives no standing path or process
  authority. The host derives a one-dispatch `GuestDispatchConsent` from the host command
  declaration and the values the host CLI parsed: a `ParamEffect.Process` flag/option must be
  present and non-empty; directory/file input controls (`ParamControl.File`/`Directory`) grant
  read consent only for the exact normalized path the operator supplied, and those same controls
  grant write consent only when their declared effect includes `ParamEffect.Write` or
  `ParamEffect.Delete`. Matching is exact after normalization and never widens to a parent, child
  or prefix. The guest cannot create, widen or reuse this consent. The CLI resolves relative
  `ParamControl.File`/`ParamControl.Directory` values to absolute paths against the host cwd before
  dispatch; daemon-originated relative invocations still lack client-cwd consent and remain
  refused/not covered.
- **Process sessions and launch.** `process-session.start` requires that dispatch consent, checks
  the executable and working directory are inside granted roots without symlink traversal, and
  runs the request through the native helper in command mode: the same namespaces, private mount
  root, Landlock, seccomp, cgroup and rlimit confinement, with a restricted command allowlist
  (fork/vfork/execve/execveat for tool processes; no network sockets, no `kill(2)`, no
  namespaces/mount, no W^X; local AF_UNIX socketpairs are permitted for the runtime).
  Command-mode writable roots allow execution from declared writable
  state/cache roots. Guest modules cannot launch an arbitrary game executable: the host
  `LaunchWorkflow` remains the only approved game launch path, and a guest launch request that
  sets `AllowLaunch` requires host launch consent consumed once. The host `launchable.process-start`
  operation uses a one-shot token bound to the host process starter.
- **Host-owned files and accounts.** Selected-file access (`ISelectedFileAccess`) is host-owned:
  `StageInputAsync` copies one dispatch-consented or granted-read regular host file into a fresh
  private path under a module writable root, and `ExportOutputAsync` copies one guest regular file
  from a writable root to an exact dispatch-consented output path (replace only when requested),
  with 2 GiB file bounds, no symlinks/special files and no parent/child widening. Directory import
  staging (`IImportStaging` / `import.stage-directory`) copies a dispatch-consented or granted-read
  source directory into a fresh private staging directory under a module writable root, rejecting
  links, reparse points and special files, bounding files and bytes and deleting the staging tree
  on failure; the source tree never enters the worker. Java home inspection (`java.inspect-home`)
  is host-proxied: the path must be dispatch-consented or under a granted read root, must not be
  inside a module writable root and must not traverse symlinks; the host reads `release` metadata
  itself and probes only a non-guest-writable executable. Account session material stays host-side:
  the guest sees capability queries and a host-owned session-file projection that returns only a
  reservation path, lease id and materialized path; the host validates the selected/owned account,
  writes a private file and deletes it on lease disposal or expiry. Raw token values never cross
  the guest host-call seam. `account.select` is refused from guests; capability-selected accounts
  become authorized for that guest session. Account-derived launch secrets use the host
  `IAccountLaunchWorkflow` seam: a guest supplies only a bounded account id, a capability declared
  in its manifest `capabilities`, bounded parameters and a material-name to placeholder map; the
  host requires a selected/authorized account, broker support and one-shot launch dispatch consent,
  acquires the session material host-side, injects secret `LaunchSecretMaterial` placeholders at
  the process boundary, returns only values the provider explicitly marked non-secret, and disposes
  the lease after every outcome. Host-resolved `usage: launch` and `usage: tool` credential grants
  bind declared secret-looking settings to distinct bounded placeholders and never expose values to
  the guest; launch grants merge with account material in `LaunchWorkflow`, tool grants substitute
  and censor placeholders at `process-session.start` with post-substitution validation, and
  `launchable.process-start` does not inject credentials. Direct guest
  `IAccountSessionBroker.AcquireAsync`, `AcquireMaterialAsync` and `ReadAccessTokenAsync` calls
  remain refused.
- **Generic guest seams and contributions.** Launch requests carry optional bounded `Arguments`
  through the host launch workflow. `IExternalHandoff` is host-proxied for declared `store-app`
  and `external-uri` launchables; the host validates the concrete target against
  `sandbox.grants.json` `launchables` and consumes one-shot per-dispatch process consent. Guest
  registration supports commands, game status, doctor probes, content-sort providers, vocabulary,
  fixed plugin exports, share adapters, server browsers (including join resolution), netplay
  adapters and plugin attachments. Share, server-browser, netplay and attachment operations cross
  host-owned proxies that validate bounded DTOs and dispatch a fresh confined worker per
  operation/request; attachment suspend/resume is forwarded too. Large share payloads and documents
  use host-owned chunked blob staging under the unchanged 48 KiB inner request and 64 KiB host-call
  envelopes.
- **Contract extension points.** Modules can define and contribute arbitrary contract extension
  points through the additive ABI/runtime: bounded opaque strict JSON operations, stable
  contribution ids, host-owned ordering/priority/conflict/trust/ownership/status, and host-mediated
  `extension.resolve`/`extension.invoke` for in-process and guest consumers/providers. A guest
  provider operation dispatches a fresh confined worker and receives the current outer dispatch
  consent (forwarded, never minted). When a guest consumer invokes an in-process provider, the
  host enters an `ExtensionOperationScope` for the call; provider handlers resolve on-disk paths
  through `ExtensionOperationScope.Current`, which confines them to the calling guest module's
  granted read/write roots and rejects symlink escapes (null for trusted in-process callers).
  Binary/large payloads stay on disk instead of crossing the 48 KiB JSON envelope. There is no
  fixed allowlist of point or operation ids. Legacy
  CLR generic extension points (`DefineExtensionPoint<T>`/`Contribute<T>`) remain in-process only;
  guest registration rejects a legacy CLR extension point with `guest.legacy-extension-point`.
  ContractGen schema v2 accepts optional `extensionPoints` declarations and generates typed
  provider/client adapters with payload validation for their named operations; the generic lane still
  carries bounded opaque strict JSON (descriptor <=16 KiB, operation request/reply <=48 KiB,
  host-call envelope <=64 KiB), and the `sandbox.grants.json` `exports` noun is not a generic
  contract-enforcement mechanism.
- **Guest store.** The guest `IStore` is a bounded JSON store under the module state root with
  atomic writes, an OS file lock around mutations and `IStoreAtomic` insert-if-absent and
  read-modify-write semantics, so separate guest invocations do not race.
- **Unsupported contributions.** Account providers, store integrations and daemon handlers are
  recorded as unsupported contributions and remain unavailable; they are not silently run in the
  host. Supported families above (including launch extensions) are the current matrix. Guest share
  apply derives one-shot host dispatch consent only from declared source prefixes and launchables
  needed by the approved apply; preview never receives process consent.

## Local daemon

The typed daemon listens on a private per-user endpoint: a Unix socket plus a per-run token file
(`daemon.token`) on Unix, or a private loopback endpoint record (`daemon.endpoint`) carrying the
port and token on Windows. On every start it writes 32 random bytes as 64 lowercase hex characters
to the token file with mode `0600` in a `0700` directory, and a verified `daemon.pid` beside it.
Every connection presents the token in its handshake; a missing or wrong token is
`daemon.unauthorized`, and the handshake also checks wire, API and module-contract versions. The
endpoint has no TLS and is not a network service; the token file is the credential, regenerated on
every start, so a restarted daemon invalidates old connections. Any process that can read it can
drive the daemon.

## What is not enforced

- Protected release members, and approved official modules when placement policy selects
  in-process (including `official-in-process`), still run in the launcher process. They can call
  `Environment.GetEnvironmentVariable`, open any readable file, use the network or start a
  process. In-process official code remains trusted and can technically bypass API conventions; no
  in-process API can hide those BCL calls; only guest placement is the enforced boundary.
- Guest placement is not a complete capability system. There is no OS filesystem quota or
  cgroup filesystem quota: state/cache byte budgets are accounting checks before dispatch,
  periodically during dispatch (30 s default, injectable), at host-call boundaries including
  `process-session.wait`, and after dispatch/failure; an overrun cancels the in-flight dispatch
  with `sandbox.storage-limit`, but concurrent or mid-dispatch writes between checks can still
  overrun the declared limit. The process helper's syscall allowlist is restricted; no network
  sockets and no `kill(2)` are
  intentional, and some JVM or tool features may fail. Command-mode qualification smoke requires a
  delegated cgroup service. Guest HTTP streaming is capped at 2 GiB per request.
- Unsupported guest contribution families listed above remain unavailable. Host-resolved
  `usage: launch`/`usage: tool` credential grants are supported through `LaunchWorkflow` and
  `process-session.start` (merged/substituted and censored host-side; never guest-visible) and
  `launchable.process-start` does not inject them. Account launch material is host-proxied and returns
  only explicitly non-secret visible facts; it requires a selected/authorized account and a
  capability declared in the module manifest, and does not change the unsupported `accountProvider`
  contribution status for guest modules. There is no background grant/revocation scheduler; the
  daemon optionally refreshes the official add-on inventory periodically (default 6 h, disabled
  when the interval is non-positive or the service is absent).
  Pre-release in-process SQLite and guest state are not migrated or imported (clean slate).
  The CLI resolves relative selected-file `ParamControl.File`/`Directory` values to absolute paths;
  daemon-originated relative invocations remain uncovered by selected-file consent.
- Official packages without grants are accepted in transition in-process only and are not
  force-guest eligible; all new or migrated official games must ship signed grants and pass guest
  acceptance. Sunrise, SS14, the HoYo family (Genshin, Honkai, HSR, ZZZ), RimWorld, Terraria,
  Minecraft, Hytale and DRG are guest-migrated; their persistent setup roots require explicit
  module settings (RimWorld `RL_RIMWORLD_DIR`, `RL_RIMWORLD_CONFIG`; Terraria `RL_TERRARIA_DATA`;
  Minecraft `RL_PRISM_INSTANCES` for Prism discovery; Hytale `RL_HYTALE_ROOT`, `RL_HYTALE_GAME_DIR`,
  `RL_HYTALE_USER_DATA`; HoYo family `RL_GENSHIN_DIR`, `RL_HONKAI_DIR`, `RL_HSR_DIR`, `RL_ZZZ_DIR`,
  `RL_HOYOPLAY_DIR`; DRG `RL_DRG_DIR`; Steam handoff roots `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`)
  because a guest cannot use ambient home paths. The official `accounts.hytale` and
  `accounts.ss14` account providers are host-trusted components inside the single `hytale` and
  `ss14` game packages (`components.json`); account providers remain non-guest contributions and
  those components are skipped under `force-guest`, while local play remains available. DRG's
  required `drg-codec` pak codec is a host-trusted component inside the
  single `drg` package (`components.json`) invoked through the generic contract lane and
  `ExtensionOperationScope`; `force-guest` refuses/skips it, so DRG pak operations fail closed
  there while the main guest module still loads. `drg-mint` is an independent optional package
  contributing through `drg/integration@2` without modifying DRG source. Guest Minecraft reaches
  additional content-store roots from `RL_KERNEL_STORE_ROOTS` under the approved `kernel-store`
  grant; guest DRG stages local mod files through host `--file` (`ISelectedFileAccess`) into module
  staging, rejects raw local paths in `sources` when that seam is present, and fails closed on
  arbitrary third-party URLs.
- `permissions` in a manifest are advisory metadata, not a capability grant. `capabilities` describe
  what a module contributes; they do not constrain it.
- The account broker can hand an in-process module an access token for an account it can resolve.
  Consumer bindings are selection convenience, not authorization against hostile in-process code.
  For guests, the host session-file projection prevents token values crossing the seam but is not a
  general information-flow guarantee.
- Hooks, kernel steps and module code are not storage-confined by this page. Child games crossing
  the process boundary are not plugin isolation.
- A running daemon swaps its module generation in-process: it drains command and operation
  sessions, activates a fresh generation, and unloads the previous collectible load context. A
  one-shot command process exits instead. This is lifetime management, not a security boundary: an
  external object root can keep the old generation alive past the unload call, and the OS has not
  revoked any permission the module already had.

## Consequences

A third-party module is admitted like an official add-on and placed by the same host policy:
ungranted packages run trusted in-process with full launcher-user rights, packages carrying a
signed `sandbox.grants.json` declaration run as Linux x86-64 guests when the runtime is available,
and a valid per-module, per-profile unsandboxed grant overrides guest placement for that exact
identity outside `force-guest`. An operator can disable the guest sandbox for every admitted
module with `modules.placement=in-process`, or require signature plus guest placement for every
module with `modules.placement=force-guest`. In-process code — official or third-party — is
equivalent to installing a program with the launcher's user account; the guest placement is the
enforced boundary and signatures/grants are admission and consent evidence, not a sandbox. Install
only code you trust.
Contract 5 has no isolated-mode manifest label or self-hosted worker path; guest placement is a
host decision backed by the helper/profile qualification above.

The signed revocation, official add-on allowlist and trust-history surfaces reduce accidental and
stale admissions. They do not turn a trusted extension into a sandbox; a withdrawn official
add-on is refused on the next generation/startup, not revoked from already-running code.
