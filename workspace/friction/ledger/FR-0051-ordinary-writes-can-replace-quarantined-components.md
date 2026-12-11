# FR-0051: ordinary writes can replace quarantined components

- **Status:** open
- **Severity:** p1
- **Area:** contracts/store
- **Found:** 2026-12-11
- **Source:** `src/Re.Host/ComponentStore.cs`

## Symptom

Reads distinguish quarantined component rows from absent rows. Ordinary writes can still replace
an unreadable row and clear its quarantine, including when the reader never saw the old revision.

## Cause

The same unconditional write operation acts as both a routine update and explicit recovery.
The current tests require unconditional replacement after quarantine.

## Next

Separate ordinary updates from explicit, revision-checked recovery. Preserve the original data
before any lossy repair and verify that stale clients, mismatched types and newer stored versions
cannot overwrite or delete an unreadable row by accident.
