# Project status

Status: current · Owner: rook · Read next: [docs/README.md](docs/README.md)

Rook is pre-release. There is no supported public release; build from source. The architecture,
extension contracts, storage formats and integration boundaries are still being stabilized, so
breaking changes are expected. This page is the source of truth for maturity.

## Version `0.1.0-pre`

- Workspace contract mode is `stabilizing` (`workspace/workspace.json`). Public surface changes
  update the approval baseline and `contracts.lock.json` with a recorded reason; a decision also
  gets an ADR. Freezing is a later, explicit step.
- `ModuleContract.Version` is `4`, the current host API generation. A module built against another
  generation is refused before load and must be rebuilt.
- `Re.Module.Contracts` and `Re.Module.Sdk` are `0.1.0-pre` with assembly version `4.0.0.0`.
  Package version and host API generation are different numbers on purpose.

## Platforms

| Platform | Status |
|---|---|
| Linux x86-64 CLI | Primary source build target and supported interface. Built and gated. |
| Desktop client | No client in this tree. The typed daemon API is ready for a separate C# client to be added later. |
| Windows x86-64 | Experimental: native builds, CI and a per-user CLI installer; no signed public installer, no full live game journey. |
| macOS | Experimental: native CLI/daemon build and smoke CI; live game journey, Keychain and notarization are unverified. |

A build or a green CI run is not a supported-platform claim.

## Evidence

Build, contract and hermetic integration checks run in the gates. Production readiness is partial:
several live game and desktop paths remain manual or unverified. See
[`docs/known-gaps.md`](docs/known-gaps.md) and [`docs/integration-matrix.md`](docs/integration-matrix.md).

## Extension status

External module development is **experimental, not supported**:

- The host contract is stabilizing; breaking changes should be expected.
- There is no compatibility, migration or official-registry guarantee for third-party modules.
- Modules are trusted executable code, not a sandbox. See [`docs/security.md`](docs/security.md).

First-party integrations are the path that stabilizes the contracts.
