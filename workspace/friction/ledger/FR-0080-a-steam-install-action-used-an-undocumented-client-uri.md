# FR-0080: A Valve-documented Steam install deep link was treated as undocumented

- **Status:** fixed
- **Severity:** p2
- **Area:** launcher/steam
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** test: rook-modules/tests/Re.Steam.Tests/SteamClientTests.cs
- **Guard:** test: rook-games/games/drg/tests/Re.Module.Drg.Tests/DrgModuleHostTests.cs
- **Source:** `rook-modules/libs/Re.Steam/SteamClient.cs`; `rook-modules/modules/Re.Module.Steam/SteamCatalog.cs`; `rook-games/games/drg/modules/Re.Module.Drg/DrgCommands.cs`

## Symptom

A legal review classified `steam://install/<appid>` as an undocumented client URI and a later change
replaced it with a bare Steam-client launch. That removed a working, user-initiated install flow
and made `rl steam install` unable to do what its name promised. The same pass left the verify
deep link in the same bucket without distinguishing a Valve-documented link from a community
browser-protocol one.

## Cause

The review conflated two different risks: a Steamworks SDK API contract and a user-facing Steam
browser-protocol deep link. Valve uses `steam://install/<appid>` in its own Steamworks
documentation for the SteamOS Devkit Client, so install is a documented direct-install link, not a
red or gray workaround. Verify is a browser-protocol deep link rather than an SDK contract, but it
is still a user-initiated URL, not process injection or UI automation.

## Resolution

`SteamClient.InstallSpec` and `ValidateSpec` build the deep links again. The generic Steam module,
DRG and Terraria keep explicit `--allow-launch` consent and describe the requests as external
handoffs. The Workshop `+workshop_download_item` path remains the separate undocumented
convenience; it is not conflated with install/verify any more.

## Prevention

`SteamClientTests.BuildsExactLaunchDeepLinkAndWorkshopArguments` requires
`steam://install/<appid>` and `steam://validate/<appid>` in the exact boundary request.
`DrgModuleHostTests.InstallPreviewsSteamWithoutLaunchConsent` requires the game preview to expose
the install deep link, so a product surface cannot silently replace it with a bare client launch.
