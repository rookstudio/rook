# Provider roadmap — recipes and plugin ownership

Status: **published through the signed `registry` branch**; public pack/provider contracts and the signed child/root set are published as `registry-v2026-12-14.13` · Owner: workspace · Read next: [`extension-model.md`](extension-model.md), [`../docs/module-sdk.md`](../docs/module-sdk.md), [`../../rook-modules/README.md`](../../rook-modules/README.md)

Continuation point for the 2026-12-14 provider slice. Published `index.json`, child `registry.json`
and `recipe-packs/` are generated and signed; package archives are immutable release assets. A
source gate never proves branch publication; the public install evidence below is release proof.

## Baseline and implemented slice

Slice baseline: `rook-core` plugin attachment ABIs; `rook` plugin ownership/module attach/game-status
owners/baselines; `rook-modules` provider-driven recipes; `rook-games` status/netplay/browser owners;
`rook-registry` separate `loaders`/`thunderstore` namespaces.

Built, signed and published as `loaders 0.6.1-pre` and `recipes 0.9.0-pre`:

- `LoaderFamily` carries compiled `InstallRules`, `SupportsLoadOrder` and `ActivationWrites` (legacy `Map` fallback).
- `LoaderInstallPlan` names rule/mod type, returns exact files or explicit headless choice groups, path-checked before Recipes writes; `recipe mods install --choices` answers groups; profile records `installRule`, `modType`, sorted `installChoices`, `installPlanHash`.
- `ProviderInstallRules` compiles FOMOD/manual dialects over the neutral GameKit planner; a provider adds dialects without Recipes edits.
- Profile schema 2 adds explicit `loadOrder`; `SetLoadOrder` validates completeness; disable/remove/apply reconcile; `recipe mods order` and platform reorder/sort work only for declared families.
- Activation writers apply atomically with profile documents so families render order files without Recipes knowing the format.
- `CustomLoaderProviderTests` proves a non-BepInEx provider, choice-required plan, answered install, persisted metadata and activation order through the real package service.
- First-party descriptors/install rules: classic MelonLoader, UnityModManager, Northstar, GDWeave, Shimloader; curated packs cover Backpack Hero, A Dance of Fire and Ice, Palworld, WEBFISHING, Titanfall 2. Northstar uses `launch.default: loader` and merged profile deployment.
- Generic deployment has opt-in highest-priority-wins with journaled backup when the winner changes; Recipes profiles shadow/restore losers.
- Provider guide: [`rook-modules/docs/loader-provider.md`](../../rook-modules/docs/loader-provider.md). Pack schema is unchanged; FOMOD/manual selection is provider code. `recipe mods plan` exposes rows/files/metadata/unresolved choices; no GUI renders them yet; catalog-only games need verified pins.

## What is implemented

- `Re.Module.Recipes` production code names no `BepInEx`, `MelonLoader`, `Thunderstore`, `LoaderFamilies.Find|Require|All` or source-family switch.
- `libs/Re.GameFamilies.Recipes` is a public data-only contract (`GamePack`, records, `PackVocabulary`, `GamePackJson`); generator references it; `InternalsVisibleTo` for `Re.Tool.EcosystemSync` removed; contract-only test project builds/validates/round-trips a pack without `Re.Module.Recipes`.
- `LoaderFamily` owns family, profile shape, preloader, roots, log paths and config seed. `ILoaderFamilyProvider`/`IPackageSourceProvider` have contract versions; registries refuse unknown versions with typed `LoaderFamilyRejection`/`PackageSourceRejection`; accepted entries carry owner/contract/version in `ProviderMetadata`.
- Shared loader engine has no BepInEx defaults (`LoaderOptions` requires roots/preloader/config; `ContentProfileOptions` empty; `LoaderArchive.Read` requires preloader); first-party providers declare old values explicitly.
- `LauncherModuleLoader` admits `AddGame(owner)`/`Attach` only when owner was accepted for the same module; rejected owner leaves game generation-scoped, drops attachment without disposing, emits error; `ModuleConformance` reports `game.owner-undeclared`/`attachment.plugin-undeclared`.
- Full provider set composes in `ModuleTestHost` with real registry ownership/contract metadata tests for `loaders`/`thunderstore`.
- Running host can withdraw all loader families and package source, keep cards, report diagnostics, refuse loader install, then re-register and validate (`PackageSourceRegistry.Remove`).

Evidence: `rook-modules/gate.sh` 744 tests/13 manifests/12 projects; `rook/gate.sh` 2172 passed, 0
skipped; `package-module.sh loaders thunderstore recipes` built 3 archives with matching shared
assembly bytes; `rl module registry check ... --allow-unsigned` passed with ABI 3.0.0.0 (unsigned
package proof, not a release).

## Remaining gaps

- **P0 signed registry release — done.** Published `registry-v2026-12-14.13`: all 17 enabled registries staged signed archives (incl. `dev`, `drg`, `hytale`, `loaders`, `thunderstore`, `recipes`); public branch carries root index, child registries, relay documents and signed recipe-pack feed `feed-v2026-12-14.6`; prior branch preserved as `registry-backup-2026-12-14`. Evidence: `verify-packages.sh --require-all` 17 sets signed; registry gate green (17 registries, 20 modules, 0 errors/warnings); fresh-profile `registry install recipes` installed `loaders 0.6.1-pre`, `thunderstore 0.2.0-pre`, `recipes 0.9.0-pre` with fresh freshness/revocation; `recipe packs validate` valid; `recipe status northstar|webfishing` found Steam library but `installed: false` (loader install/launch not claimed live); reviewed pins Northstar 1.31.16 SHA-256 `7df1015a...c7e3` and GDWeave 2.0.14 SHA-256 `8a6d060b...f4da` matched archives/allowed paths; `recipe mods order repo` returns `RECIPE_EDIT_UNSUPPORTED` (BepInEx has no explicit order).
- **P3 provider withdrawal — done.** `RecipeModuleTests.WithdrawingAndRestoringProvidersKeepsCardsAndRestoresEffects` covers removal/restore and effect refusal; `RecipeDoctorProbe` reports loader/source conflicts; `module list --health` is base-only by dependency boundary; `ProviderAttachmentLifecycleTests` covers suspend/resume.

## Decisions to preserve

- Loader families/package sources are **compiled providers**, not pack install-rule JSON.
- No `IExtensionPoint<T>` for recipes loader/source here; a broker point without a generator-visible provider is a dead declaration.
- Pack schema stays data-only; a new family needs a compiled provider and a pack naming its primitive. No scripts/arbitrary install rules.
- `loaders`/`thunderstore` own separate registry namespaces; do not move entries under `registries/recipes`.
- Account/share contributions without an owning plugin stay module-generation scoped; do not invent an owner.
- Never run two `dotnet` gates concurrently in one tree; the workspace build lock is mandatory.

## Verification commands

Run one owning gate after the last edit, never in parallel:

```bash
./rook-modules/gate.sh
./rook/gate.sh
./rook/workspace/verify.sh
python3 rook-registry/scripts/check-quality.py
RL_BINARY=../rook/artifacts/rl-publish/rl ./rook-registry/scripts/gate.sh
```

A green source gate is not a green registry release; record both separately.
