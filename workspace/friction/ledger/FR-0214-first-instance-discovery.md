# FR-0214: Instance actions hid discovery before the first instance
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-24 · **Fixed:** 2026-12-24
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftSurfaceTests.cs
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftContentCatalogTests.cs
- **Source:** `rook-games/games/minecraft/modules/Re.Module.Minecraft/MinecraftSurfaceProvider.cs`
- **Symptom:** Add offered no providers in a clean library, and opening a mod catalog without a search term produced no suggestions.
- **Cause:** A game tab without a target invalidated the entire surface. The text search provider also treats a blank query as no request.
- **Resolution:** Publish the discovery surface without instance mounts until a target exists. Browse the ranked catalog with instance compatibility facets for an empty query.
- **Prevention:** Exercise an empty instance registry and a paged blank search alongside existing named search cases.
