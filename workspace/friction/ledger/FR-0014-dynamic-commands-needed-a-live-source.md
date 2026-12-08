# FR-0014: Recipe commands needed a live source

- **Status:** fixed
- **Severity:** p2
- **Area:** module/commands
- **Found:** 2026-12-07
- **Fixed:** 2026-12-08
- **Guard:** test: rook/tests/Re.Cli.Tests/DynamicCommandTests.cs
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/ModuleUnloadTests.cs
- **Guard:** contract: rook-core/contracts.lock.json
- **Commit:** rook-core@6601790
- **Commit:** rook@ea6e53f
- **Source:** module audit, 2026-12-07; recipe-pack pass, 2026-12-08; no public issue

## Symptom

Recipe packs expose a command per installed pack, but command registration was compile-time. The
first pass added a concrete registry and a fallback in the loader, so a module unload could leave
its sources in the host and a declaration had no single owner.

## Cause

No contract described a live command source: its namespace, lifecycle and execution path.

## Resolution

`IDynamicCommandSource` declares a stable id, the command root it owns, command enumeration,
invocation and completion. The host admits each declaration through the normal validation and the
registry removes sources when a module generation unloads.

## Prevention

`DynamicCommandTests` covers admission and execution; `ModuleUnloadTests` asserts a reload removes
the old sources. The source contract is in the locked ABI.
