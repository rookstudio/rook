# FR-0168: Shipped desktop fake gateway carried game demo data

- **Status:** fixed
- **Severity:** p2
- **Area:** launcher/desktop
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook/apps/desktop/test/fake_launcher_gateway_test.dart
- **Guard:** test: rook/apps/desktop/test/widget_test.dart
- **Guard:** gate: rook/gate.sh
- **Source:** `rook/apps/desktop/lib/src/backend/fake_launcher_gateway.dart`

## Symptom

`rook/apps/desktop/lib/src/backend/fake_launcher_gateway.dart` shipped game-specific command
branches and seeded overview data for Minecraft, Sunrise and Terraria, plus provider-specific
`steam` facts and `eco:` ids. The base desktop library therefore named games even when the real
daemon was game-neutral.

## Cause

The in-process fake used for widget tests accumulated demo fixtures directly in production `lib/`
code as more game modules were added, and the empty fallback reused those fixtures.

## Resolution

`FakeLauncherGateway` now defaults to an empty neutral overview and accepts generic injected
overview, command catalog, modules, registry and library data. All game-specific demo seeds,
commands and fixtures moved to `rook/apps/desktop/test/support/demo_launcher_gateway.dart`, which
widget tests opt into; generic tests use the neutral fake. The backend resolver and lib callers
keep working without a game dependency.

## Prevention

`fake_launcher_gateway_test.dart` exercises both the generic protocol fake and the test-only demo
gateway, and the shipped `fake_launcher_gateway.dart` contains no game/provider names (checked by
the cleanup sweep and `flutter analyze`/`flutter test` in the launcher gate).
