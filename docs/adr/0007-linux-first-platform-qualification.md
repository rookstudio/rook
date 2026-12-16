# ADR 0007 — Qualify Linux x86-64 first and report unavailable profiles honestly

Status: accepted · Owner: rook · Read next: [Platform profiles](../sandbox-platforms.md), [Module isolation](../module-sandbox.md), [Support matrix](../support-matrix.md)

## Decision

1. Linux x86-64 is the first and only execution qualification target for the initial sandbox
   cutover. Passive catalog and read-model surfaces work on every platform without executing
   package code. A feature may move from trusted in-process code to a guest on a platform only
   after that platform has a qualified profile or remains passive, host-owned or explicitly
   narrowed there.
2. Qualify the Windows LPAC/AppContainer plus non-breakaway Job Object managed profile before
   migrating cross-platform official games or providers on Windows. Qualify macOS through
   Virtualization.framework or a separately reviewed non-JIT component profile before migrating
   macOS execution, or record an explicit support-matrix narrowing. Keep unqualified targets
   disabled.
3. Select a profile by enforceable guarantees, intersecting signed targets with deployment
   policy, user minimum, runtime allowlist and qualified platform capabilities, and bind the
   exact selection into the approval. Never switch runtime after approval. Probe controls when
   starting active work and again at spawn, keep probes off the passive path, and bind evidence
   to OS build, architecture, launcher, runner hash, runtime, control versions and policy digest.
   A version string, cached success or worker self-report does not qualify a profile.
4. Run a fresh confined worker per invocation in a minimal environment with a private read-only
   runtime and package view, bounded scratch, no ambient network, credential, desktop or peer
   access, and required CPU, memory, process, descriptor, storage and time limits. Apply controls
   before untrusted input, verify them from host observations and terminate on parent loss,
   deadline or revocation. Never silently omit an unsupported right or downgrade to an
   unconfined runner.
5. When no approved target matches or required controls are missing, return the typed
   `sandbox.unavailable` result with the missing controls and keep the rest of Rook usable.
   Dropping a sandbox requirement, using the legacy in-process path or reporting success from a
   guest assertion is not an available fallback.

## Consequences

Windows and macOS users may lose executable features that are not yet qualified, while passive
catalog, read models, policy management, removal and diagnostics remain available. Each
qualified target keeps its own profile record, qualification evidence, support status and tested
emergency disable path, and is requalified after runtime, kernel, OS, runner or policy changes.
