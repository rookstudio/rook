# Module trust and the guest sandbox

Status: current · Owner: rook · Read next: [key-custody.md](key-custody.md), [module isolation](module-sandbox.md), [known gaps](known-gaps.md)

This page is the authoritative security boundary for module admission and execution. Admission
(signatures, manifests, the protected release inventory, the signed official add-on allowlist and
scoped services) and execution placement are separate decisions. Contract 5 accepts only the
manifest `execution` value `in-process`; the legacy `ModuleExecution.Isolated` / `RL_MODULE_WORKER`
self-hosted worker path is removed. The host decides placement:

- Bundled release members and exact approved official add-ons without guest grants run in-process
  as trusted startup code under the admission rules below.
- Registry modules carrying `sandbox.grants.json` are placed in the Linux x86-64 guest runtime when
  the host controls are available. On an unqualified platform (currently Windows and macOS), or
  when the helper, profile, cgroups, Landlock, seccomp or user namespaces are unavailable, guest
  placement fails closed with `sandbox.unavailable`; it never falls back to in-process loading.
- Registry modules without an accepted placement are refused before CLR probing. A declared
  `in-process` execution field is not an admission bypass.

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
- An official first-party optional module executes in-process only from the host-owned
  content-addressed store below `<user-modules>/.official/store/<treeDigest>/<id>` and only when
  an exact `official-addon` entry in a verified update-key-signed snapshot approves its id,
  version, package digest, canonical descriptor digest, sealed file tree, host contract/RID,
  host API and full dependency closure. The detached signature verifies with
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
- `ModuleOptions.Configuration` exposes only names declared in the manifest's `settings` list.
  A plugin's activation context gets its own scoped secret vault; the raw `ISecretVault` is not in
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

A registry module with `sandbox.grants.json` is executed by a fresh confined worker per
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

- **Grants are declarations, not authority.** The parsed `sandbox.grants.json` must pass schema
  validation. A non-empty declaration is fingerprinted with the verified package snapshot, the
  declared grant summary and the resolved read-only/read-write roots and host storage roots; an
  interactive session asks the operator to approve that exact fingerprint and stores it in the
  profile's `<data>/sandbox/grant-approvals.json` with owner-only permissions. Non-interactive and
  daemon runs fail closed with `sandbox.grant-consent-required` until the same fingerprint was
  approved. Any package, grant, access mode or resolved-path change requires a new approval.
  Declining refuses with `sandbox.grant-denied`.
- **Storage and roots.** `state` and `cache` grants map to the host-owned
  `<data>/module-state/<id>` and `<cache>/module-cache/<id>` directories. When migrating a module
  that has a legacy `<data>/<id>` directory and no modern state directory, the host preserves the
  legacy directory as its state root; old in-process SQLite records are not migrated into the
  guest store. `roots` grants resolve host-selected paths: `read` roots are mounted read-only;
  `write` roots are mounted read-write inside the worker mount namespace. In worker mode writable
  roots have no execute right and deny special-file/symlink creation; process command mode (below)
  permits execution only from declared writable roots.
- **Bounded host calls.** Guest network access goes through the host `http.request` bridge, not a
  guest socket. Requests are HTTPS-only with no user info or fragment, must match a declared
  origin host, port and path prefix, resolve and connect only to public routable addresses
  (rejecting local, private, link-local, metadata and mapped variants), and use no proxy or cookie
  container. The host follows redirects itself (at most five hops),
  revalidating the scheme, user info, fragment, granted origin/path and public address on every
  hop, and strips `Authorization`/`Cookie` across origins. Responses stream through
  `http.request`/`http.read`/`http.close` with a 2 GiB cumulative cap and a per-chunk idle timeout;
  request bodies are capped at 24 KiB. The legacy non-streaming request path keeps its 4 MiB cap
  and fixed timeout. Headers, URL and continuation state are bounded.
- **Per-dispatch path and process consent.** A guest command receives no standing path or process
  authority. The host derives a one-dispatch `GuestDispatchConsent` from the host command
  declaration and the values the host CLI parsed: a `ParamEffect.Process` flag/option must be
  present and non-empty, and directory/file input controls grant read consent only for the exact
  normalized path the operator supplied. The guest cannot create, widen or reuse this consent.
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
- **Host-owned files and accounts.** Import staging (`import.stage-directory`) copies a
  dispatch-consented or granted-read source directory into a fresh private staging directory under
  a module writable root, rejecting links, reparse points and special files, bounding files and
  bytes and deleting the staging tree on failure; the source tree never enters the worker. Java
  home inspection (`java.inspect-home`) is host-proxied: the path must be dispatch-consented or
  under a granted read root, must not be inside a module writable root and must not traverse
  symlinks; the host reads `release` metadata itself and probes only a non-guest-writable
  executable. Account session material stays host-side: the guest sees capability queries and a
  host-owned session-file projection that returns only a reservation path, lease id and
  materialized path; the host validates the selected/owned account, writes a private file and
  deletes it on lease disposal or expiry. Raw token values never cross the guest host-call seam.
  `account.select` is refused from guests; capability-selected accounts become authorized for that
  guest session.
- **Guest store.** The guest `IStore` is a bounded JSON store under the module state root with
  atomic writes, an OS file lock around mutations and `IStoreAtomic` insert-if-absent and
  read-modify-write semantics, so separate guest invocations do not race.
- **Unsupported contributions.** Guest registration supports commands, game status, doctor probes,
  content-sort providers and plugin exports. Attachments, account providers, share games, launch
  extensions, store integrations and daemon handlers are recorded as unsupported contributions and
  remain unavailable; they are not silently run in the host.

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

- Bundled release members and approved official add-ons still run in the launcher process. They
  can call `Environment.GetEnvironmentVariable`, open any readable file, use the network or start
  a process. No in-process API can hide those BCL calls; only guest placement changes that
  privilege.
- Guest placement is not a complete capability system. There is no in-flight storage quota or
  cgroup filesystem quota: state/cache byte budgets are checked before and after a dispatch (and
  on failure), so concurrent or mid-dispatch writes can overrun the declared limit until the next
  check. The process helper's syscall allowlist is restricted; no network sockets and no `kill(2)` are
  intentional, and some JVM or tool features may fail. Command-mode qualification smoke requires a
  delegated cgroup service. Guest HTTP streaming is capped at 2 GiB per request.
- Guest contributions listed above remain unavailable; universal contribution forwarding and
  background grant/refresh scheduling are not implemented. Old in-process SQLite module state is
  not migrated into the guest store; the legacy data directory is preserved as a state root, but
  users may need to re-create or import records.
- Remaining game modules that are not yet guest-migrated (`minecraft`, `terraria`, `rimworld`,
  `hytale`, `drg`, `drg-mint`) and approved official add-ons without guest grants continue under
  existing in-process rules.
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

A third-party module is either admitted as a Linux x86-64 guest with an approved
`sandbox.grants.json` declaration, or refused; approved bundled and official add-on code remains
equivalent to installing a program with the launcher's user account. Install only code you trust.
Contract 5 has no isolated-mode manifest label or self-hosted worker path; guest placement is a
host decision backed by the helper/profile qualification above.

The signed revocation, official add-on allowlist and trust-history surfaces reduce accidental and
stale admissions. They do not turn a trusted extension into a sandbox; a withdrawn official
add-on is refused on the next generation/startup, not revoked from already-running code.
