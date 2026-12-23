# Hytale integration: friction report (condensed)

Date: 2026-12-04. Curated summary of the first Hytale module pass; section numbers match the
original report so ledger citations stay stable. The ledger records the resolved frictions.

| § | Finding | Outcome |
|---|---|---|
| 1.1 | Trust and capability disagreed | FR-0002 fixed: permissive trust contributes subject kinds/launch; pinned trust refuses unsigned; typed `LaunchRefusal`. |
| 1.2 | No pre-load ABI admission | FR-0001 fixed: Contract 2 PE inspection reports launcher, module-contract and contracts-assembly versions. |
| 1.3 | No supervised launch for product modules | Shared launch path and typed refusals replaced the string match; a product-only supervised surface remains a design question. |
| 1.4 | One global trust anchor | Ordered key set with key ids, per-module pinning, verification shown in `module list` and `doctor`. |
| 1.5 | Module state was process-local | FR-0007 fixed: `IStoreAtomic` insert-if-absent/RMW with the SQLite implementation. |
| 2.1, 2.2 | Readiness/card and instance model were one game's | FR-0006 fixed: one `IGameStatus`/`GameStatus` with neutral `SelectedSubject` and `Facts`. |
| 2.3 | Game cards could not appear after startup | FR-0011 fixed: `GameStatusRegistry` queries providers on demand. |
| 2.4, 2.5 | Launch description had no environment; preview lacked the approved plan | FR-0003 fixed: `LaunchPreview` carries the exact `LaunchDescription` including non-secret `Environment`. |
| 2.6 | Offline identity was spread across layers | `IOfflineIdentities` provides per-consumer UUIDs with atomic account writes. |
| 2.7 | Storage, snapshot and presentation had no shared resolver | Shared scope resolution; a richer typed `InstancePaths` model remains optional. |
| 2.8 | External install and import had no seam | FR-0017 fixed: `Re.GameKit.Installs` providers, neutral candidates and deduplicated discovery. |
| 2.9 | Java, process, environment and time were game-local | `IPlatformEnvironment`, `IProcessQuery`, `IJavaRuntimeProbe` and `TimeProvider`. |
| 2.10 | Consent was descriptive metadata | FR-0018 accepted: `Requires` maps to `DependsOn`; `ParamEffect` remains a surface warning. |
| 2.11 | Command registration was hand-written | FR-0019 fixed: assembly scanning, typed handler registration and derived route tests. |
| 2.12, 2.13, 2.14 | Result duplication, doctor detail and error codes | Shared result building, sanitized doctor details and typed `ProductError` preserve codes and remediation. |
| 3.1, 3.2, 3.3 | Test host, conformance and game template | Test host seeds trust/services; template install gate landed; async conformance remains a direction. |
| 3.4 | Shared contract DLL shipped inside modules | FR-0008 fixed: one classifier puts `platform-contract` before `Re.Module.*`; `--strip` removes shared copies. |
| 3.5, 3.6, 3.7 | Packaging, metadata and manifest schema | Portable/per-RID packaging landed; metadata generation and a manifest schema remain desirable. |
| 3.8 | Old install root was abandoned | FR-0016 fixed: explicit profile selection and schema-0 refusal; the old root is not imported. |
| 3.9 | `rl --version` hid the contract version | Prints launcher, module-contract and contracts-assembly versions. |
| 4.1–4.8 | Module overcompensation | Large Hytale classes and duplicate result/launch/readiness paths were reduced as seams landed; splitting debt remains in the module. |
| 4.9 | Module state | FR-0007 fixed: `HytaleState` moved onto `IStoreAtomic`; the bespoke JSON/atomic copy is gone. |

The follow-up platform pass ran the core and launcher gates, all game suites, the Steam and Library
suites, and an isolated published `rl` that loaded the Hytale package. Remaining gaps live in the
ledger and `rook/docs/known-gaps.md`.
