# FR-0058: Internal update settings were absent from the settings service

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/settings
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.Cli.Tests/SettingsTests.cs
- **Commit:** rook@f51d778
- **Source:** `src/Re.LauncherHost/ProductSettingsService.cs`; `ContentUpdateWorkflow`; `GameUpdateWorkflow`

## Symptom

`rl content update list --check` failed with `SETTINGS_UNKNOWN_KEY`, automatic on-launch checks
never ran, a successful adapter apply could not invalidate its cached check, and the strict game
update policy could not be read or written. The workflows were wired to the real settings service,
but every call for `updates.check-cache` or `game-updates.strict` was refused.

## Cause

The settings service only knew the seven user-facing definitions. The two durable keys the update
workflows own were never registered, so the normal unknown-key guard rejected them.

## Resolution

Both keys are internal definitions with defaults (`{}` and `false`) and fixed allowed values where
appropriate. They are readable and writable through the settings seam but omitted from the
user-facing `settings list`; an empty environment variable name is skipped rather than queried.

## Prevention

`SettingsTests.Internal_update_settings_round_trip_without_appearing_in_the_user_list` reads the
defaults, writes both keys, reopens the store, and asserts they do not appear in the user list.
