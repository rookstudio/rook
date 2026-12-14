# Trusted extensions, not a sandbox

Rook modules are trusted startup code. This page is the authoritative boundary. Signatures,
manifests and scoped services decide admission and accidental sharing; they are not a sandbox.
A module may execute its command handlers in a worker process, but that worker has the same user,
filesystem, network and process permissions, and the module's registration still runs in the host.

Private-key custody and CI-only release signing are covered in [key-custody.md](key-custody.md).

## What is enforced

- A module assembly must match the contract stamp the host speaks. In the default `permissive`
  trust mode an unsigned module can load; a digest or signature that is declared is still verified,
  so a tampered claim fails closed. Under `RL_MODULE_TRUST_MODE=pinned`, every module must carry a
  matching digest and an ECDSA P-256/SHA-256 signature from the configured key.
- A signed revocation list — configured by path or fetched from the official feed with a 15-minute
  cache — is verified before use and can refuse an id, a version or an assembly digest. The feed
  verifies against the current revocation anchor `RL_REVOCATION_TRUST_KEY` or, during a rotation
  window, the one previous anchor in `RL_REVOCATION_PREVIOUS_TRUST_KEY`; a signature from either
  anchor accepts the document, while a third key never does. Both are deployment configuration, no
  previous key ships by default, and removing `RL_REVOCATION_PREVIOUS_TRUST_KEY` ends the window.
  Without a separate revocation anchor the list verifies with the module trust set. A malformed or
  unreadable configured anchor fails closed before any entry is trusted. A missing, tampered or
  expired-beyond-grace list refuses pinned startup. Startup itself never fetches; audit, verify and
  registry install do.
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
- Host-owned services are sealed before module `Register` runs. A module may add a service for a
  later module but cannot replace paths, the product store, jobs or account providers. A registration
  failure is a load diagnostic, not a platform crash.
- A lazy command root narrows which modules are composed, never which checks an active module
  passes. Only roots declared by `contributes.games[].roots` or the reserved
  `command:<root>` capability are eligible; platform roots, home, help, completion and unknown
  roots compose the full set. The capability is honored only for unsigned modules or signature
  version 3+ (which binds capabilities); an unbound version-1/2 capability is ignored for routing.
  Every admitted module still gets the full trust, revocation, ABI and dependency checks, the
  declared root must be registered as a command group, and `module list`, `doctor` and other
  diagnostics always load everything. Skipped modules are never executed for that invocation.
- `module install`/`update`/`rollback` stage and validate through the production loader, which
  executes the package's module code (`Register`/`Configure`) before the tree is moved into place.
  That is an intentional part of installation, not a verification-only step; `module verify` is the
  trust-only path that never loads the assembly. Accepted digests are recorded in a local trust
  history, which is audit evidence, not an execution grant.
- A pinned host requires `signatureVersion: 4` and refuses versions 1, 2 and 3. Versions 2, 3 and 4 cover
  the manifest identity, the entry digest and every regular file in the module directory; the loader
  refuses a file that is not listed and refuses a listed file whose digest changed. Versions 3 and
  4 bind the manifest declarations the loader acts on (entry point, kind, distribution, execution,
  `after` ordering, settings and capabilities); version 4 also binds the normalized dependency
  graph, so changing either requires re-signing. Version 2 is
  accepted outside pinned trust as whole-file integrity; version 1 (or absent) covers only the entry
  assembly, is accepted only outside pinned trust and is reported as `signed-entry-only`. Registry
  installs also verify a whole-archive SHA-256; a local directory install has no archive digest, so
  versions 2 and 3 bind sibling files.
- To migrate a v1 package to pinned trust, re-sign it with `scripts/sign-module.sh` (its default is
  v3, which lists every file and binds the declarations) and reinstall it; a re-signed package keeps
  its id and version.

## Local daemon

The Rust `rookd` adapter listens on loopback TCP and has no TLS. On every start it writes 32
random bytes as 64 lowercase hex characters to the first of `ROOKD_TOKEN_FILE`,
`$XDG_RUNTIME_DIR/rook/daemon.token`, `$XDG_STATE_HOME/rook/daemon.token` or
`$HOME/.local/state/rook/daemon.token`, with mode `0600` in a `0700` directory, and writes
`rookd.pid` beside it. Every RPC must present that token in the `x-rook-token` metadata
header; a missing or wrong value is `UNAUTHENTICATED`. The token is regenerated on every start, so
a restarted daemon invalidates old connections. The token file is the credential: any process that
can read it can drive the daemon.

## What is not enforced

- Module registration and product contributions run in the launcher process. Even an `isolated`
  module's worker runs with the launcher user's filesystem, network, environment and process
  permissions. A module can call `Environment.GetEnvironmentVariable`, open any readable file, or
  start a process. No in-process API can hide those BCL calls, and a separate process without an OS
  sandbox does not change the privilege.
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
only code you trust. The isolated execution mode separates command lifetime and output, not
privilege: a real sandbox still requires an OS-confined worker with a typed capability RPC and must
not be described as present.

The signed revocation and trust-history surfaces reduce accidental and stale admissions. They do not
turn a trusted extension into a sandbox.
