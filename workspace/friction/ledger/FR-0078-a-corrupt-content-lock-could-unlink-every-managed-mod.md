# FR-0078: A corrupt content lock could unlink every managed mod

- **Status:** fixed
- **Severity:** p1
- **Area:** game/hytale
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/Catalog/HytaleModsServiceTests.cs
- **Source:** `rook-games/games/hytale/src/Re.Eco.Hytale/Catalog/HytaleContentState.cs`; `HytaleModsService.cs`; `HytaleContentDeployment.cs`

## Symptom

A malformed, newer-schema or unreadable `content/<instance-id>.json` read as an empty lock. The
next catalog install or update then handed the deployment engine an empty desired set, and the
engine unlinked every file it had previously owned under `UserData/Mods`.

## Cause

Reads used the tolerant `HytaleContentState.Read`, which deliberately maps Corrupt and Unsupported
to an empty document for listing. The mutation paths reused it instead of the status-aware read, and
`Write` refused only Unsupported, so the empty intent could also be written back over the corrupt
file.

## Resolution

Every mutation now reads through `ReadIntent`, which refuses Corrupt and Unsupported with the lock
path and the two read-only commands that explain it. `Write` refuses Corrupt as well as Unsupported.
Missing remains an empty intent for a fresh instance. The engine adapter still refuses a corrupt
lock at its own status boundary.

## Prevention

`CorruptLockRefusesMutationBeforeNetwork` and `WriteRefusesACorruptLock` require the refusal and
prove the mod file and lock bytes remain untouched. `WriteReplacesAMissingLock` keeps the fresh
instance path working.
