# FR-0017: An existing install had to be rediscovered by hand

- **Status:** open
- **Severity:** p1
- **Area:** sdk/install
- **Found:** 2026-12-04
- **Source:** `reports/hytale-integration-2026-12-04.md` §2.8

## Symptom

A user who already had Hytale installed through the official launcher, Flatpak, HyPrism or hrs
still had to teach `rl` where it was. `HytaleDiscovery` grew to 647 lines covering those providers,
path inference and Windows `LocalAppData`; every new provider or path rule was a game-module change.

## Cause

There is no public contract for external installation discovery or import. Each game module
reinvents the providers and the path rules.

## Next

Add `IExternalInstallProvider` and `ILauncherImportSource` to the SDK, with official, Flatpak,
HyPrism and hrs as separate providers. A game module should compose providers, not implement
discovery.
