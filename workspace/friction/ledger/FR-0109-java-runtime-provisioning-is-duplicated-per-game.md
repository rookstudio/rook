# FR-0109: Java runtime provisioning is duplicated per game

- **Status:** fixed
- **Severity:** p2
- **Area:** sdk/java
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook-games/games/sunrise/tests/Re.Eco.Sunrise.Tests/SunrisePreparationTests.cs
- **Guard:** test: rook-games/games/sunrise/tests/Re.Eco.Sunrise.Tests/JavaDiscoveryTests.cs
- **Guard:** test: rook/tests/Re.GameKit.Tests/JavaRuntimeProvisionerTests.cs
- **Source:** `rook-games/games/sunrise/src/Re.Eco.Sunrise/SunrisePreparation.cs`; `rook/src/Re.GameKit/JavaRuntimeProvisioner.cs`; `rook-games/games/hytale/src/Re.Eco.Hytale/Runtime/HytaleRuntimeProvisioner.cs`

## Symptom

Sunrise reimplements Java discovery and provisioning: it probes `JAVA_HOME`, `PATH`, distro roots
and its managed `runtime/` folder, queries Adoptium, downloads and extracts a JDK and verifies its
digest. Hytale already routes the same work through `JavaRuntimeProvisioner`, so two games own two
policies and two failure messages for one runtime.

## Cause

There is no single runtime-generation contract. A game that needs a managed Java can either adopt
`JavaRuntimeProvisioner` with its own policy or, as Sunrise does, copy discovery and download logic
because its layout and progress type differ.

## Resolution

`SunrisePreparation` now owns a shared `JavaRuntimeProvisioner` over the host environment and
`IJavaRuntimeProbe`, builds a `JavaRuntimeRequest` from its required `java_major`, managed
`runtime` root and the two Adoptium `SourceDeclaration` prefixes, and delegates discovery,
download, archive extraction, checksum verification and progress mapping to the provisioner. The
`--java-home` override is validated through the same `JavaHomes`/probe path, and only the pin and
override policy remain game-specific. The duplicated Sunrise `JavaRuntime` discovery/download
implementation is deleted.

## Prevention

`SunrisePreparationTests` covers the managed Adoptium install using its SHA-256 checksum and
cancellation; `JavaDiscoveryTests` covers `--java-home` validation and managed/system JDK
selection; `JavaRuntimeProvisionerTests` locks the shared provisioner's discovery, install and
progress behavior.
