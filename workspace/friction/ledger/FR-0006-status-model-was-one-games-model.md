# FR-0006: The overview model was one game's model

- **Status:** fixed
- **Severity:** p1
- **Area:** sdk/presentation
- **Found:** 2026-12-04
- **Fixed:** 2026-12-04
- **Guard:** test: rook/tests/Re.Application.Tests/Product/GameStatusRegistryTests.cs
- **Guard:** contract: rook/contracts.lock.json
- **Commit:** rook@5dac8e1
- **Source:** `reports/ss14-integration-2026-12-05.md` §1.6; `reports/hytale-integration-2026-12-04.md` §2.1, §2.2

## Symptom

The overview only understood `LauncherInstanceView`, which carries `GameVersion`, a loader and a
Java policy. SS14 has no instances; Hytale has no Java or loader. Both set
`ContributesInstances = false` and lost their card. Readiness and the launcher card also duplicated
the same summary, steps and install evidence in two types.

## Cause

The instance and status vocabulary was derived from the first game instead of the platform's
neutral concepts.

## Resolution

One `IGameStatus`/`GameStatus` carries `SelectedSubject` and stable `Facts`; `AddGame` replaced the
readiness and launcher-card contributions. Game-specific detail is a fact or a typed payload, not a
required Java field.

## Prevention

`GameStatusRegistryTests` covers provider merging, selection and the neutral projection; the
desktop payload schema and the contract lock moved with it.
