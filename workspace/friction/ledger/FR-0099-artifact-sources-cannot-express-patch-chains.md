# FR-0099: Artifact sources cannot express patch chains
- **Status:** fixed · **Severity:** p2 · **Area:** sdk/artifacts · **Found:** 2026-12-13 · **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.GameKit.Tests/ArtifactPatchSourceTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleDifferentialUpdateTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleMirrorTests.cs
- **Source:** `rook/src/Re.GameKit/Artifacts/ArtifactSource.cs`, `rook-games/games/hytale/src/Re.Eco.Hytale/HytaleMirrorResolver.cs`, `rook-games/games/hytale/src/Re.Eco.Hytale/HytalePatches.cs`
- **Symptom:** Hytale's official update path is a differential patch chain: a baseline build plus ordered patch archives, applied through Butler and verified per block.
- **Cause:** `IArtifactSource`/`ArtifactBuild` model one full download per build. There is no patch-plan or patch-step contract, no way to declare a baseline prerequisite, and no shared verification shape for a chain…
- **Resolution:** `ArtifactPatchSource.cs` adds `ArtifactPatchStep` (From/To, URL, provider digest, headers, optional detached signature URL/digest), `ArtifactPatchPlan` (baseline, ordered steps, target, target digest, shared headers)…
- **Prevention:** `ArtifactPatchSourceTests` covers priority ordering, fallback, invalid-plan skipping and chain validation; `HytaleDifferentialUpdateTests` covers the official patch plan and a patch-only mirror update plus ArtifactPolicy acceptance…
