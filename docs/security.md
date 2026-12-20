# Trusted extensions, not a sandbox

Status: current · Owner: rook · Read next: [key-custody.md](key-custody.md), [proposed isolation boundary](module-sandbox.md)

Rook modules are trusted startup code. This page is the authoritative boundary. Signatures,
manifests, the protected release inventory, the signed official add-on allowlist and scoped
services decide admission and accidental sharing; they are not a sandbox. Contract 5 accepts only
`in-process` execution: the legacy `ModuleExecution.Isolated` / `RL_MODULE_WORKER` self-hosted
worker path is removed. In production, only exact members of the protected release inventory or
exact store members approved by the update-key-signed official add-on snapshot may enter the
in-process host; other external executable packages are guest-only and remain unopened until a
qualified sandbox runner admits them.

Private-key custody and CI-only release signing are covered in [key-custody.md](key-custody.md).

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
  refused. The feed
  verifies against the current revocation anchor `RL_REVOCATION_TRUST_KEY` or, during a rotation
  window, the one previous anchor in `RL_REVOCATION_PREVIOUS_TRUST_KEY`; a signature from either
  anchor accepts the document, while a third key never does. Both are deployment configuration, no
  previous key ships by default, and removing `RL_REVOCATION_PREVIOUS_TRUST_KEY` ends the window.
  Without a separate revocation anchor the list verifies with the module trust set. A malformed or
  unreadable configured anchor fails closed before any entry is trusted. A missing, tampered or
  expired-beyond-grace list refuses pinned startup. Startup itself never fetches; audit, verify and
  registry install do.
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
  host can still apply an explicit detach policy, and this boundary does not sandbox module code.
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
  launcher startup loads an admitted module as trusted in-process code, and `module verify` uses the
  same data-only inspection without loading the assembly. Accepted digests are recorded in a local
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

- Module configuration and product contributions run in the launcher process. A module can call
  `Environment.GetEnvironmentVariable`, open any readable file, or start a process. No in-process
  API can hide those BCL calls; only a qualified OS-confined guest runner can change the privilege,
  and guest admission is not open at this cut.
- `permissions` in a manifest are advisory metadata, not a capability grant. `capabilities` describe
  what a module contributes; they do not constrain it.
- The account broker can hand a module an access token for an account it can resolve. Consumer
  bindings are selection convenience, not authorization against hostile in-process code.
- Hooks, kernel steps and module code are not storage-confined by this page. Child games crossing
  the process boundary are not plugin isolation.
- A running daemon swaps its module generation in-process: it drains command and operation
  sessions, activates a fresh generation, and unloads the previous collectible load context. A
  one-shot command process exits instead. This is lifetime management, not a security boundary: an
  external object root can keep the old generation alive past the unload call, and the OS has not
  revoked any permission the module already had.

## Consequences

A third-party module is equivalent to installing a program with the launcher's user account. Install
only code you trust. Contract 5 has no isolated-mode label or self-hosted worker path: a real
sandbox still requires an OS-confined worker with a typed capability RPC and must not be described
as present; external executable packages stay guest-only.

The signed revocation, official add-on allowlist and trust-history surfaces reduce accidental and
stale admissions. They do not turn a trusted extension into a sandbox; a withdrawn official
add-on is refused on the next generation/startup, not revoked from already-running code.
