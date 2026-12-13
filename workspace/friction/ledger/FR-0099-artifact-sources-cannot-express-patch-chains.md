# FR-0099: Artifact sources cannot express patch chains

- **Status:** open
- **Severity:** p2
- **Area:** sdk/artifacts
- **Found:** 2026-12-13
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

## Next

Add a patch-plan contract (baseline build, ordered step URLs and digests, final target digest) or an
`IArtifactPatchSource` beside `IArtifactSource`, with the same HTTPS and digest guards. Hytale's
existing chain can then be expressed through it instead of a parallel protocol.
