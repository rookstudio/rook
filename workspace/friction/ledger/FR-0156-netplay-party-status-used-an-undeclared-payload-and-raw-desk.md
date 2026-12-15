# FR-0156: Netplay party status used an undeclared payload and raw desktop parsing

- **Status:** fixed
- **Severity:** p1
- **Area:** module/netplay
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook-modules/tests/Re.Module.Netplay.Tests/NetplayOperationsTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Netplay.Tests/NetplayModuleTests.cs
- **Guard:** test: rook/apps/desktop/test/party_page_test.dart
- **Guard:** check: rook/scripts/check-gui-payloads.sh
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook-modules/modules/Re.Module.Netplay/PartyCommands.cs`

## Symptom

`party status` returned an internal `NetplaySessionsView` that had no `[Payload]` declaration and
was invisible to the generated desktop contract. Host, join, leave and peer-action results carried
no typed payload at all. The desktop panel parsed raw maps, hardcoded the `minecraft` game id and
could miss session lifecycle records: foreground joins did not write a record, stale records could
be mistaken for new sessions, a timed-out background submit leaked its daemon child, a leave whose
daemon cancel threw could retain the local record, and out-of-range telemetry timestamps could
crash status formatting.

## Cause

Module-owned view records were private and used only as an internal serialization shape; commands
returned flat fields without `PayloadType`. The desktop bypassed `typedCommandPayload` for this
module. Lifecycle cleanup was not exception-safe across record write/remove paths.

## Resolution

`NetplayOperations` now makes the view models public, declares `[Payload]` types for host, join,
status, leave and peer actions, and populates them on foreground and background branches. Stale
records are cleared or refused, background timeouts cancel the daemon operation, foreground joins
write and remove their own record, failed launches stop the sidecar, and telemetry timestamps are
range-checked. The desktop decodes generated `NetplaySessionsView`/related models through the typed
decoder and uses a text game-id field instead of a hardcoded value.

## Prevention

`NetplayOperationsTests` asserts payload JSON and field presence across all paths plus lifecycle
edge cases; `NetplayModuleTests` checks the command payload declarations; `party_page_test.dart`
decodes typed payloads in the widget surface. `check-gui-payloads.sh` keeps the generated schema in
sync with module declarations.
