# FR-0065: A paused download could be started by `run`
- **Status:** fixed · **Severity:** p2 · **Area:** game/content · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.GameKit.Tests/ContentDownloadQueueTests.cs
- **Commit:** rook@718e988
- **Source:** `src/Re.GameKit/ContentDownloadQueue.cs`
- **Symptom:** `rl content download run <id>` accepted a paused item, persisted it as running and completed it. The status contract says a paused item must not start until it is resumed.
- **Cause:** The per-id branch accepted `Queued` or `Paused`, while the run-all branch only selected `Queued`. The two paths disagreed about the pause invariant.
- **Resolution:** An explicit run accepts only `Queued`; a paused item is refused with a typed message that tells the caller to resume it first. `ResumeAsync` remains the one transition back to eligibility.
- **Prevention:** `RunRefusesAPausedItemUntilItIsResumed` pauses an item, requires the typed refusal and the durable paused status, then resumes it.
