# FR-0101: Game conflict codes reach neutral content plans without a shared kind mapper or validation

- **Status:** open
- **Severity:** p2
- **Area:** game/rimworld
- **Found:** 2026-12-13
- **Source:** `rook-games/games/rimworld/modules/Re.Module.RimWorld/RimWorldContentGame.cs`; `rook/src/Re.Module.Contracts/Product/ContentContracts.cs`; `rook-games/games/drg/modules/Re.Module.Drg/DrgContentGame.cs`

## Symptom

`ContentConflict.Kind` is an unvalidated string. RimWorld publishes `missing-dependency`,
`missing-reference`, `duplicate-package-id`, `cycle` and `incompatible`; DRG publishes `missing`
and its own resolution tokens. Before this slice's mapping, a GUI grouping on the documented
`ContentSortConflictKinds` tokens silently dropped every RimWorld finding. Even with a mapping in
one game there is no shared rule, so the next game repeats the mistake.

## Cause

The content and sort contracts document a small kind vocabulary but define no mapper, no validation
and no conformance assertion. Each game passes its own diagnostic code through, and the neutral
surface has no way to reject an unknown token or require the documented one.

## Next

Add a shared mapper/validation from game codes to `ContentSortConflictKinds` (or a richer kind
record) and assert it in module conformance. RimWorld's mapping should move out of
`RimWorldContentGame` once the platform owns it.
