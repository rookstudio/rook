# FR-0098: Capture roots require an instance

- **Status:** fixed
- **Severity:** p2
- **Area:** sdk/captures
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Application.Tests/Captures/CaptureWorkflowTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/CaptureCommandTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleCaptureSourceTests.cs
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

## Resolution

`CaptureRoot.InstanceId` and `CaptureEntry.InstanceId` are nullable, with null declaring a
user-wide/global root; `CaptureInstanceIds.Global` is the explicit filter token and
`CaptureList.GlobalOnly` marks a global-only scan. `CaptureWorkflow` rejects an empty non-null
instance id, includes a global root once in an unfiltered scan, excludes global roots from a
concrete-instance filter and selects only global roots for `global`; capture ids hash the effective
instance token so global and instance entries stay distinct. The CLI labels null as `global` and
accepts `--instance global`. Hytale's Windows Pictures folder is now declared as a null global root
and needs no instance or selection; Linux roots remain per-instance.

## Prevention

`CaptureWorkflowTests` locks global inclusion, `global` filtering, per-instance exclusion,
`GlobalOnly` and blank-instance refusal; `CaptureCommandTests` covers `--instance global` listing
and opening; `HytaleCaptureSourceTests` covers the Windows global root without an instance or
selection and the per-instance Linux roots.
