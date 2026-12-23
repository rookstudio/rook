# FR-0080: A Valve-documented Steam install deep link was treated as undocumented
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/steam · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** test: rook-modules/tests/Re.Steam.Tests/SteamClientTests.cs
- **Guard:** test: rook-games/games/drg/tests/Re.Module.Drg.Tests/DrgModuleHostTests.cs
- **Source:** `rook-modules/libs/Re.Steam/SteamClient.cs`; `rook-modules/modules/Re.Module.Steam/SteamCatalog.cs`; `rook-games/games/drg/modules/Re.Module.Drg/DrgCommands.cs`
- **Symptom:** A legal review classified `steam://install/<appid>` as an undocumented client URI and a later change replaced it with a bare Steam-client launch.
- **Cause:** The review conflated two different risks: a Steamworks SDK API contract and a user-facing Steam browser-protocol deep link. Valve uses `steam://install/<appid>` in its own Steamworks documentation for the SteamOS Devkit Client…
- **Resolution:** `SteamClient.InstallSpec` and `ValidateSpec` build the deep links again. The generic Steam module, DRG and Terraria keep explicit `--allow-launch` consent and describe the requests as external handoffs.
- **Prevention:** `SteamClientTests.BuildsExactLaunchDeepLinkAndWorkshopArguments` requires `steam://install/<appid>` and `steam://validate/<appid>` in the exact boundary request.
