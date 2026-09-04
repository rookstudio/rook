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

The interesting surface here is the trust model: capabilities a plugin may obtain, effect
refusal and containment, secrets scoping, and the launch path. The kernel enforces these
invariants by test (`docs/canon.md` §7.1) — a report that an invariant does not hold is a
kernel bug regardless of which plugin exercised it.

Third-party plugin loading is not implemented yet (see `docs/known-gaps.md`); reports that
assume unvetted plugin code runs are about a mechanism that does not exist.

## Supported versions

Only the latest published release receives security fixes. Pre-release (`-preview`) versions
are not supported.
