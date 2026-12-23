# FR-0076: An empty rules file broke every RimWorld rules consumer
- **Status:** fixed · **Severity:** p1 · **Area:** game/rimworld · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** test: rook-games/games/rimworld/tests/Re.Eco.RimWorld.Tests/RimWorldWorkspaceTests.cs
- **Source:** `rook-games/games/rimworld/src/Re.Eco.RimWorld/RimWorldRules.cs`
- **Symptom:** A zero-byte or whitespace-only JSON file in `<data>/rimworld/rules` made `status`, `mods sort`, `mods validate`, the content plan and game-status inspection fail.
- **Cause:** `RimWorldRules.Parse` used `ArgumentException.ThrowIfNullOrWhiteSpace`, while `RimWorldRules.LoadDirectory` caught only `IOException`, `UnauthorizedAccessException` and `InvalidOperationException`.
- **Resolution:** `Parse` now reports an empty rules document as `InvalidOperationException` with an actionable message. `LoadDirectory` already catches that type, so the empty file becomes a warning and the remaining files still parse. `rules import` refuses the same file before writing anything.
- **Prevention:** `AnEmptyRulesFileIsSkippedWithAWarningInsteadOfBreakingStatus` puts an empty community file beside a valid user file and requires the rules to apply with an `unreadable-rules` diagnostic.
