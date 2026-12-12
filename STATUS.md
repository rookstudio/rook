# Project status

**Rook is an early-stage, actively developed gaming platform.** There is no supported public
release; the early `1.0.0` artifact was withdrawn. The platform architecture, extension contracts,
storage formats and integration boundaries are still being stabilized. Breaking changes should be
expected before a supported release exists.

Approval tests and contract locks exist to make every public-surface change deliberate. They are
change control, not a long-term compatibility guarantee.

This page is the source of truth for project maturity. Other documents link here for the full
position and may repeat only the headline status.

## What version `0.1.0-pre` means

`0.1.0-pre` is the current pre-stabilization source/package line. It is not a claim that the
platform ABI is frozen or that every integration is production-proven.

- The workspace contract mode is `stabilizing` (`workspace/workspace.json`). Public surfaces may
  change; each change updates the approval baseline and `contracts.lock.json` with a recorded
  reason.
- A contract change that is a decision rather than an accident also needs an ADR.
- Freezing the contracts is a later, explicit step (`workspace/freeze-contracts.sh`). It has not
  been taken. Before freezing, require a green workspace train, shared conformance tests for the
  fixture and production brokers, and regression coverage for secret custody, the approved launch
  boundary, dynamic command ownership, and store migration and downgrade behavior.
- `ModuleContract.Version` is `3`, the current host API generation. A module built against another
  generation is refused before load and must be rebuilt.
- `Re.Module.Contracts` and `Re.Module.Sdk` packages are version `0.1.0-pre` with assembly version
  `3.0.0.0`. The package version and the host API generation are different numbers on purpose.

## No supported release

The public `v1.0.0` release and its `v1.0.0`/`sdk-v1.0.0` tags were withdrawn as an early
development mistake. There is currently no downloadable or supported release artifact. `main` is
the only supported source line; a local `rl 1.0.0` is a legacy contract-2 artifact and must not be
targeted by new modules. A future release requires the full workspace gate and an explicit release
decision.

## Evidence levels

| Evidence level | What it proves |
|---|---|
| Build verification | The project compiles with warnings as errors. |
| Contract verification | API baselines and contract locks match the recorded decision. |
| Integration verification | Subsystems interact in hermetic tests and the named opt-in scripts. |
| Production readiness | The product has been exercised by real users on the target platform. |

Rook has evidence for the first three levels in the scenarios named by the gates. The fourth level
is partial: Linux x86-64 is the primary platform, and several live game and desktop paths remain
manual or unverified. See [`docs/known-gaps.md`](docs/known-gaps.md) and
[`docs/integration-matrix.md`](docs/integration-matrix.md).

## Platforms

| Platform | Status |
|---|---|
| Linux x86-64 CLI | Primary source build target and supported interface. Built and gated; no supported public release artifact yet. |
| Linux x86-64 desktop | Early test surface. Built and packaged when Flutter is available; the gate skips the desktop package without it. Not a finished GUI. |
| Windows x86-64 | Experimental. Native `rl`, daemon and desktop builds; the full native suite, desktop analyze/unit tests, real daemon↔edge↔Flutter contract, and a per-user installer package with silent install/uninstall run in Windows CI. No signed public installer or update manifest, no Windows credential vault and no full live game journey. |
| macOS | Experimental. Native CLI/daemon build, endpoint tests and detached-daemon smoke run on Apple-silicon CI; the desktop bundle, live game journey, Keychain and notarization remain unverified. |

A build or a green CI run is not the same claim as a supported end-user platform. The current
platform policy is also in [`docs/install.md`](docs/install.md).

## Extension status

Rook's module architecture and SDK are public so they can be inspected and tested. External module
development is **experimental, not a supported workflow** at this stage:

- The host contract is stabilizing; breaking changes should be expected.
- There is no compatibility or migration guarantee for third-party modules.
- There is no inclusion guarantee in the official registry or support channel.
- Modules are trusted executable code, not a sandbox. See [`docs/security.md`](docs/security.md).

Third-party developers are welcome to experiment with the SDK and report what breaks. First-party
game integrations are the path that stabilizes the contracts.

## Security model

Rook verifies the integrity and provenance of official packages with cryptographic signatures.
Signatures, manifests and scoped services decide admission and accidental sharing. They do not
sandbox a module.

The default trust mode is `permissive`: unsigned local modules can load, while a declared digest or
signature is still verified. `pinned` requires every module to carry a matching digest and
signature. Official packages are signed and verified against the embedded key.

Installing a third-party module is equivalent to installing an application with your current user
privileges. Only install modules from publishers you trust. The authoritative boundary is
[`docs/security.md`](docs/security.md).

## Documentation map

| Question | Document |
|---|---|
| What can Rook do today? | [`README.md`](README.md) |
| Which games and platforms are supported? | [`docs/support-matrix.md`](docs/support-matrix.md) |
| What is deliberately missing? | [`docs/known-gaps.md`](docs/known-gaps.md) |
| How is the launcher built? | [`docs/architecture.md`](docs/architecture.md) |
| How do I install it? | [`docs/install.md`](docs/install.md) |
| How is a module built? | [`docs/module-sdk.md`](docs/module-sdk.md) |
| What is the project trying to be? | [`docs/vision.md`](docs/vision.md) |
