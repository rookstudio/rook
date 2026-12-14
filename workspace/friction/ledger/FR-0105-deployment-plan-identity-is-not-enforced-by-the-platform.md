# FR-0105: Deployment plan identity is not enforced by the platform

- **Status:** fixed
- **Severity:** p1
- **Area:** game/drg
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.GameKit.Tests/ContentDeploymentIntegrityTests.cs
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftContentDeploymentTests.cs
- **Guard:** gate: rook/gate.sh
- **Source:** `rook/src/Re.GameKit/ContentDeployment/ContentDeploymentEngine.cs`, `rook-games/games/drg/modules/Re.Module.Drg/DrgContentDeployment.cs`

## Symptom

A reviewed deployment plan can be approved and a different effect still run. The DRG adapter always
sends `ContentDeploymentRequest(Confirmed: true)` and never passes `ExpectedPlanHash`, so the engine
replans under its lock and applies whatever the current desired set yields. The same shape is
available to any adapter: nothing in the platform requires the approved plan hash to reach
`ApplyAsync`, and no conformance test catches an adapter that hardcodes its own confirmation.

## Cause

Plan identity lives entirely in `ContentDeploymentRequest.ExpectedPlanHash`, an optional argument.
`IContentDeployment.ApplyAsync` accepts a request the adapter builds itself, and
`ContentDeploymentEngine.ApplyAsync` only compares the hash when the caller supplies one. The
product workflow therefore has no proof that the review and the write used the same plan, and a
game-local adapter can silently weaken the guarantee.

## Resolution

`ContentDeploymentEngine.ApplyAsync` now requires a non-empty `ExpectedPlanHash` and refuses a
missing or mismatched hash with `PlanMismatch` before any effect. The CLI operations, DRG, Hytale,
Minecraft and the archive/FOMOD installers forward the approved plan hash, and internal callers
plan before applying. Recovery stays explicit (`RecoverAsync` or the next apply recovery) so an
approved plan computed before recovery cannot silently authorize post-recovery effects.

## Prevention

`ContentDeploymentIntegrityTests` and the Minecraft deployment tests assert missing and mismatched
hashes cause no writes, and `DeploymentFixture.ApplyConfirmedAsync` requires an approved hash.
The shared conformance tests cover the contract invariant in `rook/gate.sh`.
