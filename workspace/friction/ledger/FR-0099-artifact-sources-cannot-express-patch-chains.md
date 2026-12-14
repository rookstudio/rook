# FR-0099: Artifact sources cannot express patch chains

- **Status:** fixed
- **Severity:** p2
- **Area:** sdk/artifacts
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.GameKit.Tests/ArtifactPatchSourceTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleDifferentialUpdateTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleMirrorTests.cs
- **Source:** `rook/src/Re.GameKit/Artifacts/ArtifactSource.cs`, `rook-games/games/hytale/src/Re.Eco.Hytale/HytaleMirrorResolver.cs`, `rook-games/games/hytale/src/Re.Eco.Hytale/HytalePatches.cs`

## Symptom

Hytale's official update path is a differential patch chain: a baseline build plus ordered patch
archives, applied through Butler and verified per block. Mirrors publish the same shape (HyPrism's
`DiffPatchUrl` and `DiffBasedBranches`). Rook mirrors only resolve full builds, and
`HytaleClientUpdate` has to grow its own patch protocol beside `IArtifactSource` instead of
declaring patch steps to the platform. A mirror that only publishes patch-only builds is not
usable at all.

## Cause

`IArtifactSource`/`ArtifactBuild` model one full download per build. There is no patch-plan or
patch-step contract, no way to declare a baseline prerequisite, and no shared verification shape for
a chain, so each game vendors its own chain logic and a provider cannot describe its real data.

## Resolution

`ArtifactPatchSource.cs` adds `ArtifactPatchStep` (From/To, URL, provider digest, headers,
optional detached signature URL/digest), `ArtifactPatchPlan` (baseline, ordered steps, target,
target digest, shared headers), `IArtifactPatchSource` and `ArtifactPatchResolver` with the same
priority/enablement/fallback rules and baseline/target pin checks as `ArtifactSourceResolver`.
`ArtifactPolicy.ValidatePatchPlan` enforces a contiguous chain from baseline to target, SHA-256
digest/signature shapes, HTTPS (loopback HTTP only), no URL credentials and single-line headers.
Hytale adapts its official patch endpoint (`HytaleOfficialPatchSource`) and mirror patch metadata
(grouped JSON index and `DiffPatchUrl`) to `IArtifactPatchSource`; `HytaleClientUpdate` resolves
official and mirror sources through the shared resolver and materializes the native plan, so a
patch-only mirror can update without a full build.

## Prevention

`ArtifactPatchSourceTests` covers priority ordering, fallback, invalid-plan skipping and chain
validation; `HytaleDifferentialUpdateTests` covers the official patch plan and a patch-only mirror
update plus ArtifactPolicy acceptance; `HytaleMirrorTests` covers grouped-index and
`DiffPatchUrl` plan resolution and unsafe-URL refusal.
