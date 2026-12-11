# FR-0054: Absolute seal prefixes did not match realm-relative targets

- **Status:** fixed
- **Severity:** p1
- **Area:** contracts/realm
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.Kernel.Tests/RealmSymlinkRedirectTests.cs
- **Commit:** rook@7df02de
- **Source:** `src/Re.Kernel/LocalRealm.cs`; `src/Re.Kernel/Capabilities.cs`; RimWorld storage declarations

## Symptom

A module could declare a sealed saves directory as an absolute path and the seal never matched.
Realm targets are relative to the selected root, so a write to `Saves/Autosave.rws` passed both
the broker and the realm even though the game named that directory as user-owned.

## Cause

Enforcement compared the declaration prefix verbatim with a realm-relative target. A rooted
prefix, and a Windows declaration using backslashes, could not equal that string. The broker had
the same blind spot because it also validates before a root is selected.

## Resolution

`LocalRealm` normalizes a seal prefix for its own root: separators become `/`, a rooted prefix is
made relative to the realm, a prefix outside the realm is ignored there, and a prefix naming the
whole realm seals everything. Enforcement and diagnostics then use the same relative string as the
write.

## Prevention

`RealmSymlinkRedirectTests.AnAbsoluteSealPrefixIsEnforcedAgainstARealmRelativeWrite` drives an
absolute prefix through a real realm write and asserts the bytes are not created. The broker still
performs its earlier relative check when the declaration is already relative.
