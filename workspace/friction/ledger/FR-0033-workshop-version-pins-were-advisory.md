# FR-0033: Terraria Workshop version pins were advisory

- **Status:** fixed
- **Severity:** p2
- **Area:** game/content
- **Found:** 2026-12-10
- **Fixed:** 2026-12-10
- **Guard:** test: rook-games/games/terraria/tests/Re.Module.Terraria.Tests/TerrariaContentTests.cs
- **Source:** `rook-games/games/terraria/modules/Re.Module.Terraria/TerrariaContentGame.cs`

## Symptom

A `ContentSelection.Version` for a Terraria Workshop item produced a warning and the install still
proceeded with whatever version Steam currently publishes. A caller that pinned a version could get
a different one while the result claimed success.

## Cause

Steam Workshop has no version-pinned download API. The adapter treated that limitation as a warning
instead of refusing a request it could not satisfy.

## Next

Verify the pin against the current catalog version and refuse a mismatch or an unverifiable item
before any download.

## Resolution

Terraria content resolution now compares a requested Workshop version with the current catalog or
installed item. A mismatch is a `version` conflict; missing metadata is an `unverifiable` conflict.
The plan cannot apply while either conflict exists.

## Prevention

`TerrariaContentTests` resolves a mismatched pin and a current pin, asserting the mismatch is a
conflict and the current version is accepted. Apply reuses the same resolution, so it refuses before
the Steam handoff.
