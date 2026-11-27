# Trusted extensions, not a sandbox

ReLauncher modules are trusted startup code. This page is the authoritative boundary; signatures,
manifests and scoped services do not add process isolation.

## What is enforced

- A module assembly must match the contract stamp the host speaks and the manifest's assembly
  digest. Under `RL_MODULE_TRUST_MODE=pinned`, it must also carry an ECDSA P-256/SHA-256 signature
  from the configured key.
- A configured signed revocation list is verified before load and can refuse an id, a version or an
  assembly digest. A missing, tampered or expired-beyond-grace list refuses pinned startup.
- The loader records what it actually verified (`unsigned`, `digest-only`, `signed`, `revoked`) and
  does not call an invalid package "signed" because a field says so.
- `ModuleOptions.Configuration` exposes only names declared in the manifest's `settings` list.
  A plugin's activation context gets its own scoped secret vault; the raw `ISecretVault` is not in
  `ModuleServices`.
- Host-owned services are sealed before module `Register` runs. A module may add a service for a
  later module but cannot replace paths, the product store, jobs or account providers. A registration
  failure is a load diagnostic, not a platform crash.
- `module install`/`update`/`rollback` stage and validate through the production loader and record
  accepted digests in a local trust history. The history is audit evidence, not an execution grant.

## What is not enforced

- Modules run in the launcher process with the launcher's filesystem, network, environment and
  process permissions. They can call `Environment.GetEnvironmentVariable`, open any readable file,
  or start a process. No in-process API can hide those BCL calls.
- `permissions` in a manifest are advisory metadata, not a capability grant. `capabilities` describe
  what a module contributes; they do not constrain it.
- The account broker can hand a module an access token for an account it can resolve. Consumer
  bindings are selection convenience, not authorization against hostile in-process code.
- Hooks, kernel steps and module code are not storage-confined by this page. Child games crossing
  the process boundary are not plugin isolation.
- There is no hot unload: a loaded module stays in the process until restart.

## Consequences

A third-party module is equivalent to installing a program with the launcher's user account. Install
only code you trust. A real sandbox requires an out-of-process executor with a typed capability RPC;
that is intentionally future work and must not be described as present.

The signed revocation and trust-history surfaces reduce accidental and stale admissions. They do not
turn a trusted extension into a sandbox.
