# FR-0098: Capture roots require an instance

- **Status:** open
- **Severity:** p2
- **Area:** sdk/captures
- **Found:** 2026-12-13
- **Source:** `rook/src/Re.Module.Contracts/Product/CaptureContracts.cs`, `rook-games/games/hytale/modules/Re.Module.Hytale/HytaleCaptureSource.cs`

## Symptom

Hytale's F12 screenshots on Windows land in the user-wide `Pictures/Hytale Screenshots` folder, not
inside one instance. `CaptureRoot.InstanceId` is a non-null string, so the Hytale adapter has to
bind that one global folder to the selected (or only) instance and refuse when several instances
exist with none selected. Choosing another instance does not reveal a different set of Windows
screenshots, and the same folder cannot appear in an "all games/instances" view as an
instance-less source.

## Cause

The capture contract assumes every root belongs to exactly one instance. A platform-global,
user-wide media folder has no representation, so a game either fakes an instance id or hides the
folder. The same shape affects every game that writes screenshots to `Pictures` or another
user-global location.

## Next

Allow a null/global instance binding on `CaptureRoot` plus an explicit "global" view in
`CaptureList`, and keep per-instance roots unchanged. A surface should label the global root once
instead of repeating it under every instance.
