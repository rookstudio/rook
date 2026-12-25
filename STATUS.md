Status: current · Owner: rook · Read next: [docs/README.md](docs/README.md)

# Project status

Rook is pre-release. There is no supported public release; build from source. Architecture,
extension contracts, storage formats and integration boundaries are stabilizing, so breaking
changes are expected. This page owns maturity.

## Version `0.2.0-pre`

- Workspace contract mode is `stabilizing` (`workspace/workspace.json`). Public surface changes update
  the approval baseline and `contracts.lock.json` with a recorded reason; a decision also gets an ADR.
  Freezing is a later explicit step.
- `ModuleContract.Version` is `5`, the current host API generation. A module built against another
  generation is refused before load and must be rebuilt.
- Launcher version is `0.2.0-pre`. `Re.Module.Contracts`/`Re.Module.Sdk` remain on the separate
  `0.1.0-pre` package line with assembly version `5.0.0.0`; package version and host API generation
  are different numbers on purpose.

## Platforms

| Platform | Status |
|---|---|
| Linux x86-64 CLI | Primary source build target and supported interface; built and gated |
| Desktop client | Avalonia with headless and real-daemon integration tests; [local Linux Nightly](docs/install.md#rook-nightly), no supported public distribution |
| Windows x86-64 | Experimental: native builds, CI and per-user CLI installer; no signed public installer or full live game journey |
| macOS | Experimental: native CLI/daemon build and smoke CI; live game journey, Keychain and notarization unverified |

A build or green CI run is not a supported-platform claim.

## Evidence

Build, contract and hermetic integration checks run in gates. Production readiness is partial:
several live game and desktop paths remain manual or unverified. See [`docs/known-gaps.md`](docs/known-gaps.md)
and [`docs/integration-matrix.md`](docs/integration-matrix.md).

## Extension status

External module development is **supported** through the same contract and workflow:

- External modules use the same contract, SDK, scaffold, test host and packaging workflow as official modules; official status changes admission, trust and placement only.
- Bundled release members and ungranted modules run in-process as trusted code by default. Signed `sandbox.grants.json` opts a module into the Linux x86-64 guest runtime when controls and per-profile grant approval are present; `modules.placement=in-process` disables the guest sandbox for every admitted module, while `force-guest` requires signed grants and the guest runtime with no in-process fallback. Third-party packages without grants are not guest-only by default. Signatures are admission control, not isolation; residual limits are in [`docs/known-gaps.md`](docs/known-gaps.md). See [`docs/security.md`](docs/security.md).

First-party integrations and the external scaffold/sample exercise the same contracts; guest
placement and sandboxing remain opt-in for early third-party deployments.
