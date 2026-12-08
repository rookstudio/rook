# Security Policy

## Reporting a vulnerability

Please report security vulnerabilities **privately** — do not open a public issue.

Email the maintainers, or use GitHub's private vulnerability reporting
(Repository → Security → *Report a vulnerability*) if the repository is configured for it.

Please include:

- The `rl` version and the platform.
- A description of the vulnerability and its impact.
- Reproduction steps or a minimal proof of concept.
- Any suggested mitigation.

We will acknowledge reports within 5 business days and keep you informed of progress.

## Scope

The interesting surface here is the trust model for kernel-mediated effects: declared-effect
refusal, secrets scoping, and the launch path. The kernel enforces those invariants by test
(`docs/canon.md`, "Kernel invariants") — a report that an invariant does not hold is a kernel bug
regardless of which plugin exercised it. OS-level confinement is not enforced: a module runs with
the launcher user's filesystem, network and process privileges.

Third-party modules can be installed and loaded. They are trusted in-process code: manifest
signatures and digests are admission control, but there is no sandbox and no per-module hot unload.
A running daemon can swap a whole module generation and unload the previous collectible context;
that is lifetime management and best-effort GC, not revocation. Reports that assume an isolated
plugin runtime are about a mechanism that does not exist.

## Supported versions

Only the latest published release receives security fixes. This tree is the first `1.0.0` release
line; a later release becomes supported when published. The version is not a claim that the
platform or its extension contracts are frozen; see
[`STATUS.md`](STATUS.md) for the current project stage.
