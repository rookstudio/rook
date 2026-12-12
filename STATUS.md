# Project status

**Rook is an early-stage, actively developed gaming platform.** There is no supported public
release yet; the early `1.0.0` artifact and its tags were withdrawn as a premature development
snapshot. The architecture, extension contracts, storage formats and integration boundaries are
still being stabilized. Breaking changes should be expected.

Approval tests and contract locks make every public-surface change deliberate. They are change
control, not a compatibility guarantee. This page is the source of truth for project maturity;
other documents state the headline and link here.

## What version `0.1.0-pre` means

`0.1.0-pre` is the current pre-stabilization source and package line. It is not a claim that the
platform ABI is frozen or that every integration is production-proven.

- The workspace contract mode is `stabilizing` (`workspace/workspace.json`). Public surfaces may
  change; each change updates the approval baseline and `contracts.lock.json` with a recorded
  reason. A decision, as opposed to an accident, also needs an ADR.
- Freezing the contracts is a later, explicit step (`workspace/freeze-contracts.sh`). It has not
  been taken.
- `ModuleContract.Version` is `3`, the current host API generation. A module built against another
  generation is refused before load and must be rebuilt.
- `Re.Module.Contracts` and `Re.Module.Sdk` are version `0.1.0-pre` with assembly version
  `3.0.0.0`. Package version and host API generation are different numbers on purpose.

## No supported release

`main` is the only supported source line. There is no downloadable or supported release artifact.
A release requires the full workspace gate and an explicit release decision.

## Evidence levels

| Evidence level | What it proves |
|---|---|
| Build verification | The project compiles with warnings as errors. |
| Contract verification | API baselines and contract locks match the recorded decision. |
| Integration verification | Subsystems interact in hermetic tests and the named opt-in scripts. |
| Production readiness | The product has been exercised by real users on the target platform. |

Rook has evidence for the first three levels in the scenarios named by the gates. The fourth level
is partial: several live game and desktop paths remain manual or unverified. See
[`docs/known-gaps.md`](docs/known-gaps.md) and [`docs/integration-matrix.md`](docs/integration-matrix.md).

## Platforms

| Platform | Status |
|---|---|
| Linux x86-64 CLI | Primary source build target and supported interface. Built and gated; no supported public release artifact yet. |
| Linux x86-64 desktop | Early test surface. Built and packaged when Flutter is available; the gate skips the desktop package without it. Not a finished GUI. |
| Windows x86-64 | Experimental. Native CLI, daemon and desktop builds, the full native suite, daemon-edge contract and a per-user installer run in Windows CI. No signed public installer or update manifest, no Windows credential vault and no full live game journey. |
| macOS | Experimental. Native CLI/daemon build, endpoint tests and a detached-daemon smoke run on Apple-silicon CI; the desktop bundle, live game journey, Keychain and notarization remain unverified. |

A build or a green CI run is not the same claim as a supported end-user platform.

## Extension status

The module architecture and SDK are public so they can be inspected and tested. External module
development is **experimental, not a supported workflow**:

- The host contract is stabilizing; breaking changes should be expected.
- There is no compatibility, migration or official-registry guarantee for third-party modules.
- Modules are trusted executable code, not a sandbox. See [`docs/security.md`](docs/security.md).

Third-party developers are welcome to experiment with the SDK and report what breaks. First-party
integrations are the path that stabilizes the contracts.
