# Security Policy

## Reporting a vulnerability

Please report security vulnerabilities **privately** — do not open a public issue.

Use GitHub's private vulnerability reporting: **Repository → Security → Report a vulnerability**.
The repository is configured for it.

Please include:

- The `rl` version and the platform.
- A description of the vulnerability and its impact.
- Reproduction steps or a minimal proof of concept.
- Any suggested mitigation.

We will acknowledge reports within 5 business days and keep you informed of progress.

## Scope

The interesting surface here is module admission, the guest sandbox boundary, host-owned
capabilities, secrets scoping and the launch path. Admission is enforced by exact manifest schema
5, package format 2, signature version 6 descriptors, the protected release inventory, the signed
official add-on snapshot, per-domain revocation and the data-only package inspector; a report that
one of those invariants does not hold is a security bug regardless of which module exercised it.

Bundled release members and approved official add-ons admitted without guest placement run
in-process with the launcher user's filesystem, network and process privileges. Manifest signatures
and digests are admission control, not isolation, and there is no per-module hot unload. A running
daemon can swap a whole module generation and unload the previous collectible context; that is
lifetime management and best-effort GC, not revocation.

Registry modules carrying `sandbox.grants.json` are placed in the Linux x86-64 guest runtime
(fresh confined worker through the native helper, private mount root, namespaces, Landlock,
seccomp, delegated cgroup v2 limits and rlimits) when the host controls are available and the
grant declaration is approved per profile. On unqualified platforms (including Windows and macOS)
or when a required control is unavailable, guest placement is refused with `sandbox.unavailable`
and never falls back to in-process loading. Registry modules without accepted placement are
refused.

The guest boundary has documented limits: no in-flight storage/filesystem quota (post-dispatch
budget checks only; concurrent overrun is possible), a restricted process-helper syscall allowlist
(no network, no `kill(2)`; some JVM features may fail), a 2 GiB guest HTTP streaming cap, guest
contributions not yet supported (`accountProvider`, `shareGame`, `launchExtension`,
`storeIntegration`, `attachment`, `daemonHandler`), and no migration of old in-process SQLite
module state. Game modules not yet guest-migrated (`minecraft`, `terraria`, `rimworld`, `hytale`,
`drg`, `drg-mint`) and approved official add-ons without grants continue under existing
official-add-on/in-process rules. An approved game process is trusted as the user. The full model
and residual gaps are in [`rook/docs/security.md`](https://github.com/rookstudio/rook/blob/main/docs/security.md),
[`rook/docs/known-gaps.md`](https://github.com/rookstudio/rook/blob/main/docs/known-gaps.md) and
[`rook/docs/module-sandbox.md`](https://github.com/rookstudio/rook/blob/main/docs/module-sandbox.md).
Reports that assume an isolated runtime for a module not admitted as a guest are about a mechanism
that is not present for that module.

## Supported versions

Rook is pre-release and has no supported public release. Security fixes target the current `main`
source line; a future release becomes supported when published. The version is not a claim that the
platform or its extension contracts are frozen; see [`STATUS.md`](STATUS.md).
