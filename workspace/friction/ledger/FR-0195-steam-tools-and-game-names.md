# FR-0195: Steam runtime manifests appeared as games
- **Status:** fixed · **Severity:** p2 · **Area:** module/proton · **Found:** 2026-12-23 · **Fixed:** 2026-12-23
- **Guard:** test: rook-modules/tests/Re.Module.Proton.Tests/ProtonModuleTests.cs
- **Source:** `rook-modules/libs/Re.Steam/SteamModels.cs`
- **Symptom:** The game list in Proton included Steam Linux Runtime. Installed compatibility tools with a permanent Latest folder name showed no update despite an older version file.
- **Cause:** The game filter compared localized titles to folder names. The update lookup assumed a folder named after a pinned release.
- **Resolution:** Use the same install-directory classification in import, Steam and Proton. Compare an external tool's release tag only within a matching family, architecture, channel and tag format.
- **Prevention:** Exercise a localized runtime beside a real game whose name starts with Proton. Check older, equal, newer and different-flavor versions in an unchanged folder.
