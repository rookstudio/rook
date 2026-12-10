# FR-0017: An existing install had to be rediscovered by hand

- **Status:** fixed
- **Severity:** p1
- **Area:** sdk/install
- **Found:** 2026-12-04
- **Fixed:** 2026-12-10
- **Guard:** test: rook/tests/Re.GameKit.Tests/ExternalInstallTests.cs
- **Source:** `reports/hytale-integration-2026-12-04.md` §2.8

## Symptom

A user who already had Hytale installed through the official launcher, Flatpak, HyPrism or hrs
still had to teach `rl` where it was. `HytaleDiscovery` grew to 647 lines covering those providers,
path inference and Windows `LocalAppData`; every new provider or path rule was a game-module change.

## Cause

There is no public contract for external installation discovery or import. Each game module
reinvents the providers and the path rules.

## Resolution

`Re.GameKit.Installs` now owns the read-only seam: `IExternalInstallProvider`,
`ILauncherImportSource`, neutral candidate/context records and `ExternalInstallDiscovery`, which
runs providers in order, deduplicates game trees, preserves searched roots and isolates one broken
provider. Hytale discovery is a composition of five providers (official, Flatpak, HyPrism,
hrs-launcher and explicit tree); game-specific layout rules live once in `HytaleDiscoverySupport`.
HyPrism profile import now reads through `HytaleHyprismImportSource`, so it does not own a second
copy of the `Profiles.json` parser.

## Prevention

`ExternalInstallTests` covers provider order, deduplication, searched-root aggregation and failure
isolation. `HytaleDiscoveryTests` exercises every provider and the composed report, including the
official, Flatpak, HyPrism, hrs and explicit-tree paths.
