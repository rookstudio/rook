# FR-0109: Java runtime provisioning is duplicated per game

- **Status:** open
- **Severity:** p2
- **Area:** sdk/java
- **Found:** 2026-12-13
- **Source:** `rook-games/games/sunrise/src/Re.Eco.Sunrise/SunrisePreparation.cs`; `rook-games/games/sunrise/src/Re.Eco.Sunrise/JavaRuntime.cs`; `rook/src/Re.GameKit/JavaRuntimeProvisioner.cs`; `rook-games/games/hytale/src/Re.Eco.Hytale/Runtime/HytaleRuntimeProvisioner.cs`

## Symptom

Sunrise reimplements Java discovery and provisioning: it probes `JAVA_HOME`, `PATH`, distro roots
and its managed `runtime/` folder, queries Adoptium, downloads and extracts a JDK and verifies its
digest. Hytale already routes the same work through `JavaRuntimeProvisioner`, so two games own two
policies and two failure messages for one runtime.

## Cause

There is no single runtime-generation contract. A game that needs a managed Java can either adopt
`JavaRuntimeProvisioner` with its own policy or, as Sunrise does, copy discovery and download logic
because its layout and progress type differ.

## Next

Move Sunrise onto `JavaRuntimeProvisioner` the way `HytaleRuntimeProvisioner` does, keeping only the
pin policy (`research-lock.json`'s `java_major`) and the `--java-home` override in the game. If a
game needs a different progress or discovery seam, add it to the provisioner rather than a second
implementation.
