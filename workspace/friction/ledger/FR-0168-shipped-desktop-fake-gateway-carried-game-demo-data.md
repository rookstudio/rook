# FR-0168: Shipped desktop fake gateway carried game demo data
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-15 · **Fixed:** 2026-12-15
- **Guard:** check: rook/scripts/check-architecture.sh
- **Guard:** gate: rook/gate.sh
- **Source:** `rook/docs/gui-contract.md`
- **Symptom:** `rook/apps/desktop/lib/src/backend/fake_launcher_gateway.dart` shipped game-specific command branches and seeded overview data for Minecraft, Sunrise and Terraria, plus provider-specific `steam` facts and `eco:` ids.
- **Cause:** The in-process fake used for widget tests accumulated demo fixtures directly in production `lib/` code as more game modules were added, and the empty fallback reused those fixtures.
- **Resolution:** `FakeLauncherGateway` now defaults to an empty neutral overview and accepts generic injected overview, command catalog, modules, registry and library data.
- **Prevention:** The legacy desktop shell and its fake gateway were removed in the desktop cutover; a future C# desktop client uses the typed daemon client and explicit test doubles.
