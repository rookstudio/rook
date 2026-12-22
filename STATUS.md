# Project status

Status: current · Owner: rook · Read next: [docs/README.md](docs/README.md)

Rook is pre-release. There is no supported public release; build from source. The architecture,
extension contracts, storage formats and integration boundaries are still being stabilized, so
breaking changes are expected. This page is the source of truth for maturity.

## Version `0.2.0-pre`

- Workspace contract mode is `stabilizing` (`workspace/workspace.json`). Public surface changes
  update the approval baseline and `contracts.lock.json` with a recorded reason; a decision also
  gets an ADR. Freezing is a later, explicit step.
- `ModuleContract.Version` is `5`, the current host API generation. A module built against another
  generation is refused before load and must be rebuilt.
- The launcher version is `0.2.0-pre`. `Re.Module.Contracts` and `Re.Module.Sdk` remain on the
  separate `0.1.0-pre` package line with assembly version `5.0.0.0`. Package version and host API
  generation are different numbers on purpose.

## Platforms

| Platform | Status |
|---|---|
| Linux x86-64 CLI | Primary source build target and supported interface. Built and gated. |
| Desktop client | In-tree Avalonia source under `apps/desktop/` with headless and real-daemon integration tests; runnable from source, not yet packaged or distributed. |
| Windows x86-64 | Experimental: native builds, CI and a per-user CLI installer; no signed public installer, no full live game journey. |
| macOS | Experimental: native CLI/daemon build and smoke CI; live game journey, Keychain and notarization are unverified. |

A build or a green CI run is not a supported-platform claim.

## Evidence

Build, contract and hermetic integration checks run in the gates. Production readiness is partial:
several live game and desktop paths remain manual or unverified. See
[`docs/known-gaps.md`](docs/known-gaps.md) and [`docs/integration-matrix.md`](docs/integration-matrix.md).

## Extension status

External module development is **supported** through the same contract and workflow:

- External module development uses the same contract, SDK, scaffold, test host and packaging
  workflow as official modules; official status changes admission, trust and placement only.
- Bundled release members and ungranted modules run in-process as trusted code by default.
  Signed `sandbox.grants.json` opts a module into the Linux x86-64 guest runtime when its controls
  and per-profile grant approval are present; `modules.placement=in-process` disables the guest
  sandbox for every admitted module, while `force-guest` requires signed grants and the guest
  runtime with no in-process fallback. Third-party packages without grants are not guest-only by
  default. Signatures are admission control, not isolation; residual guest limits are in
  [`docs/known-gaps.md`](docs/known-gaps.md). See [`docs/security.md`](docs/security.md).

First-party integrations and the external scaffold/sample exercise the same contracts; guest placement and sandboxing remain opt-in for early third-party deployments.
