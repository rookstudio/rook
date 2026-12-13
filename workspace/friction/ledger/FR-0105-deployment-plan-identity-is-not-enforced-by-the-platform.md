# FR-0105: Deployment plan identity is not enforced by the platform

- **Status:** open
- **Severity:** p1
- **Area:** game/drg
- **Found:** 2026-12-13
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

## Next

Require plan identity at the seam: let the platform workflow carry the approved `PlanHash` into
`ApplyAsync` (or add an apply token derived from a plan), refuse a mismatch by contract, and add a
shared `IContentDeployment` conformance test that fails an adapter which ignores it. Migrate DRG,
Minecraft and the other deployment adapters once the contract enforces it.
