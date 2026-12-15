# FR-0169: Steam vocabulary and duplicated game auth flows leaked across boundaries

- **Status:** fixed
- **Severity:** p2
- **Area:** contracts/vocabulary
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook/tests/Re.Cli.Tests/FetchRendererTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Steam.Tests/SteamModuleTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleInstallerTests.cs
- **Guard:** test: rook-games/games/ss14/tests/Re.Eco.SS14.Tests/SS14AuthTests.cs
- **Guard:** gate: rook/gate.sh
- **Guard:** gate: rook-modules/gate.sh
- **Guard:** gate: rook-games/gate.sh
- **Source:** `rook/src/Re.Module.Contracts/Product/LauncherContract.cs`

## Symptom

The shared contract exported `GameExternalIdentityKinds.SteamApp` and its presentation enum had
`FetchIcon.Steam`, so the base launcher API named one store. Separately, the Hytale installer
carried its own device-code OAuth endpoints and polling loop, and SS14's direct sign-in re-ran the
auth client and result mapping instead of using the SS14 provider login path.

## Cause

Provider-owned vocabulary leaked into base contracts because games needed a convenient constant
for the Steam external identity kind and icon. Game auth protocol code was placed where the first
caller lived (the Hytale installer or SS14 account facade) instead of staying in the first-party
provider layer.

## Resolution

Removed `GameExternalIdentityKinds` from base contracts; the provider-owned kind token is now
`Re.Steam.SteamIdentity.AppKind`. Replaced `FetchIcon.Steam` with generic `FetchIcon.Store` while
preserving the existing glyph/tone behavior. Hytale device-code OAuth moved to the Hytale account
layer (`HytaleDownloaderAuth`/`IHytaleInstallerAuth`) and is injected into the installer by
`HytaleModule`; `HytaleAccountProvider` reuses the single provider id constant. SS14 gained one
provider-owned `AuthenticateAsync` path used by both interactive login and direct `account add`
sign-in. No unofficial-module or launch-extension traces were added to either game module.

## Prevention

Contract/CLI/Steam tests use the provider-owned identity constant or generic test tokens;
`FetchRendererTests` covers the generic Store icon. Hytale installer account tests still exercise
the extracted device-flow port and selected-account callback; SS14 auth/provider tests cover
interactive and direct sign-in through the shared provider method.
