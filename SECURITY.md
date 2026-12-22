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
grant declaration is approved per profile. Modules without grants, and granted modules on
platforms without a guest runtime (currently Windows and macOS), run in-process under the default
policy for both official and third-party modules. `modules.placement=in-process` explicitly
disables the guest sandbox for every admitted module; `modules.placement=force-guest` requires
signed grants and the guest runtime and refuses with no in-process fallback (ungranted packages,
missing guest runtime and unsandboxed grants are all refused). On Linux, a missing required
control still refuses with `sandbox.unavailable` and never falls back to in-process loading.
Third-party registry modules are not guest-only by default: ungranted packages run in-process with
the full module API and signed grants opt them into guest placement and acceptance. Third-party
host-trusted package components load when the package runs in-process or holds a valid unsandboxed
grant; a component-bearing third-party package that would run in the guest is refused unless
granted unsandboxed.

The guest boundary has documented limits: no in-flight storage/filesystem quota (post-dispatch
budget checks only; concurrent overrun is possible), a restricted process-helper syscall allowlist
(no network, no `kill(2)`; some JVM features may fail), a 2 GiB guest HTTP streaming cap, guest
contributions not yet supported (`accountProvider`, `storeIntegration`, `daemonHandler`), and
clean-slate pre-release state (old stores and guest state are not migrated). The official game modules are guest-migrated;
game-specific account providers (`accounts.hytale`, `accounts.ss14`) are host-trusted components
inside the single `hytale` and `ss14` packages and are refused/skipped under `force-guest`; DRG's
`drg-codec` is a host-trusted component inside the single `drg` package and is refused/skipped
under `force-guest` while the main guest module still loads. `drg-mint` is an independent
optional package: it is not part of `drg`, contributes through `drg/integration@2` without
modifying DRG source, and follows the host placement policy for its own identity. An approved game
process is trusted as the user. The full model
and residual gaps are in [`rook/docs/security.md`](https://github.com/rookstudio/rook/blob/main/docs/security.md),
[`rook/docs/known-gaps.md`](https://github.com/rookstudio/rook/blob/main/docs/known-gaps.md) and
[`rook/docs/module-sandbox.md`](https://github.com/rookstudio/rook/blob/main/docs/module-sandbox.md).
Reports that assume an isolated runtime for a module not admitted as a guest are about a mechanism
that is not present for that module.

## Supported versions

Rook is pre-release and has no supported public release. Security fixes target the current `main`
source line; a future release becomes supported when published. The version is not a claim that the
platform or its extension contracts are frozen; see [`STATUS.md`](STATUS.md).
