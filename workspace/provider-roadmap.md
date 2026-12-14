# Provider roadmap — recipes and plugin ownership

Status: **published through the signed `registry` branch**. The public pack contract, provider
contract admission, neutral loader defaults, module ownership admission, provider
withdrawal/restore integration and the signed child/root set are published as
`registry-v2026-12-14.12`. New public installs resolve the provider set from that branch. Owner:
`registry-v2026-12-14.13`. New public installs resolve the provider set from that branch. Owner:
workspace. Read next: [`extension-model.md`](extension-model.md),
[`../docs/module-sdk.md`](../docs/module-sdk.md),
[`../../rook-modules/README.md`](../../rook-modules/README.md).

This is the continuation point for the 2026-12-14 provider slice. The published `index.json`,
child `registry.json` files and `recipe-packs/` are generated and signed; package archives are
immutable release assets. A source gate alone never proves a branch publication, so the public
install evidence below is the release proof.

## Slice baseline

| Repository | Slice commit | State |
|---|---|---|
| `rook-core` | `61df003` | `IPluginAttachment` / `IActivationContext.Attach` ABI |
| `rook` | `9e9c06f` | plugin ownership, module attach, game-status owners, baselines |
| `rook-modules` | `44edb09` | recipes provider-driven; `loaders`, `thunderstore`, `Re.GameFamilies.Content` |
| `rook-games` | `3e296e1` | game status and netplay/browser owners |
| `rook-registry` | `ab90045` | separate `loaders` / `thunderstore` staging namespaces |

## 2026-12-14 loader-provider slice

This layer is now built, signed and published as `loaders` 0.6.1-pre and `recipes` 0.9.0-pre:

- `LoaderFamily` carries a compiled `InstallRules` chain, a `SupportsLoadOrder` capability and an
  `ActivationWrites` callback. The legacy `Map` stays as a fallback for an older provider.
- `LoaderInstallPlan` names a rule and mod type, returns exact files or explicit headless choice
  groups, and is path-checked before Recipes writes. `recipe mods install --choices` answers the
  groups; the profile records `installRule`, `modType`, sorted `installChoices` and `installPlanHash`.
- `ProviderInstallRules` compiles FOMOD and manual archive dialects over the neutral GameKit
  planner. A provider can add either without a Recipes edit.
- Profile schema 2 adds an explicit `loadOrder`. `SetLoadOrder` validates completeness; disable,
  remove and package apply reconcile it. `recipe mods order` and the platform reorder/sort edits
  work only for a family that declares the capability.
- Activation writers are applied atomically with every profile document, so a family can render
  its own order file without Recipes knowing the format.
- `CustomLoaderProviderTests` proves a non-BepInEx provider, a choice-required plan, an answered
  install, persisted metadata and an activation order file through the real package service.
- Classic MelonLoader, UnityModManager, Northstar, GDWeave and Shimloader have first-party
  descriptors and install rules. Curated packs now cover Backpack Hero (classic MelonLoader),
  A Dance of Fire and Ice (UMM), Palworld (Shimloader), WEBFISHING (GDWeave) and Titanfall 2
  (Northstar). Northstar uses `launch.default: loader` and merged profile deployment.
- The generic deployment engine has an opt-in highest-priority-wins policy with a journaled
  backup when the winner changes. Recipes profiles shadow the loser and restore it when the
  winner is disabled or removed.
- The provider guide is [`rook-modules/docs/loader-provider.md`](../../rook-modules/docs/loader-provider.md).

The pack schema is unchanged. FOMOD/manual source selection is provider code.
`recipe mods plan` now exposes the install rows, files, metadata and unresolved choice groups as
data; no GUI renders those groups yet, and the named catalog-only games still need verified pins.

## What is implemented

- `Re.Module.Recipes` production code names no `BepInEx`, `MelonLoader`, `Thunderstore`,
  `LoaderFamilies.Find|Require|All` or source-family switch.
- `libs/Re.GameFamilies.Recipes` is a public data-only contract: `GamePack`, its nested records,
  `PackVocabulary` and `GamePackJson`. The generator references it directly; the
  `InternalsVisibleTo` grant for `Re.Tool.EcosystemSync` is gone. A contract-only test project
  builds, validates and round-trips a pack without referencing `Re.Module.Recipes`.
- `LoaderFamily` owns the family, profile shape, preloader, roots, log paths and config seed.
  `ILoaderFamilyProvider` and `IPackageSourceProvider` carry a contract version; the registries
  refuse an unknown version and keep a typed `LoaderFamilyRejection` /
  `PackageSourceRejection`. Accepted entries carry owner, contract name and version in
  `ProviderMetadata`.
- The shared loader engine no longer defaults to BepInEx: `LoaderOptions` requires declared roots
  and an explicit preloader/config, `ContentProfileOptions` defaults empty, `LoaderArchive.Read`
  requires the preloader, and `LoaderFamily` has no BepInEx profile defaults. First-party providers
  declare the old values explicitly.
- `LauncherModuleLoader` admits an `AddGame(owner)` or `Attach` only when the owner plugin was
  accepted for the same module. A rejected owner leaves the game generation-scoped, drops the
  attachment without disposing it, and emits a module error. `ModuleConformance` reports
  `game.owner-undeclared` and `attachment.plugin-undeclared`.
- The full provider set composes in `ModuleTestHost`; its test asserts real registry ownership and
  contract metadata for `loaders` and `thunderstore`.
- A running Recipes host can withdraw every loader family and the package source, keep the pack
  cards, report provider diagnostics, refuse an effectful loader install, then re-register the
  providers and validate again. `PackageSourceRegistry` now exposes the symmetric `Remove(kind)`.

Evidence after the implementation:

- `rook-modules/gate.sh`: **744 tests, 13 manifests, 12 projects**.
- `rook/gate.sh`: **2172 passed, 0 skipped**; the launcher anchors are a separate rotation commit.
- `scripts/package-module.sh loaders thunderstore recipes`: three archives built; provenance
  manifests agree on shared assembly bytes.
- `rl module registry check registries/{loaders,thunderstore,recipes} --allow-unsigned`: all three
  passed with ABI **3.0.0.0**. This is unsigned package proof, not a release.

## Remaining gaps

### P0 — signed registry release — done

**Published on 2026-12-14 as `registry-v2026-12-14.13`.** All 17 enabled registries have staged
signed archives, including `dev`, `drg`, `hytale`, `loaders`, `thunderstore` and `recipes`.
The public branch carries the signed root index, every child registry, the relay documents and the
signed recipe-pack feed. The new feed release is `feed-v2026-12-14.6`; the previous branch is
preserved as `registry-backup-2026-12-14` before the clean-line cutover.

Acceptance evidence:

- `RL_BINARY=... verify-packages.sh --require-all --trust-key keys/official-module-public.pem`:
  17 registry sets checked, every package signed.
- `RL_BINARY=... rook-registry/scripts/gate.sh`: `REGISTRY GATE GREEN`; quality 17 registries,
  20 modules, 0 errors, 0 warnings.
- `rl --root <fresh> module registry install recipes --registry
  https://raw.githubusercontent.com/rookstudio/rook-registry/registry/index.json`: installed
  `loaders 0.6.1-pre`, `thunderstore 0.2.0-pre` and `recipes 0.9.0-pre`; freshness and revocation
  both `fresh`.
- `rl --root <fresh> recipe packs validate`: every published pack valid; the new curated cards
  report `gdweave/v1` with Steam handoff and `northstar/v1` with `launch: loader`.
- `rl --root <fresh> recipe status northstar` and `... webfishing`: live Steam discovery returns
  `steamFound: true`, `installed: false`; the loader install and launch paths are therefore not
  claimed live.
- Reviewed pins were checked against the downloaded archives: Northstar 1.31.16 SHA-256
  `7df1015a...c7e3`, GDWeave 2.0.14 SHA-256 `8a6d060b...f4da`; every `allowedPaths` entry equals
  the archive after wrapper and root-document filtering.
- `recipe mods order repo`: `RECIPE_EDIT_UNSUPPORTED`, because BepInEx does not consume explicit
  order.

### P3 — provider withdrawal coverage — done

`RecipeModuleTests.WithdrawingAndRestoringProvidersKeepsCardsAndRestoresEffects` starts the full
`loaders + thunderstore + recipes` host, removes every loader family and the package source, asserts
the cards remain, `packs validate` reports both missing-provider diagnostics, and an effectful
`loader install` is refused before network or file access. Re-registering the first-party providers
restores a valid vocabulary. `PackageSourceRegistry.Remove` is the symmetric withdrawal API.

`RecipeDoctorProbe` already reports loader/source provider conflicts; `module list --health` stays
base-only because the launcher base does not reference the optional provider libraries. That is a
deliberate dependency boundary, not a silent omission. Plugin suspend/resume for a contribution
handle is covered by `ProviderAttachmentLifecycleTests`.

## Decisions to preserve

- Loader families and package sources are **compiled providers**, not pack install-rule JSON.
- There is no `IExtensionPoint<T>` for recipes loader/source in this slice. A broker point without a
  generator-visible provider would be a dead declaration.
- The pack schema stays data-only. A new family requires a compiled provider and a pack that names
  its primitive; do not widen the schema into scripts or arbitrary install rules.
- `loaders` and `thunderstore` own separate registry namespaces. Do not put their entries under
  `registries/recipes`.
- Account/share contributions without an owning plugin stay module-generation scoped. Do not invent
  a plugin owner to make the lifecycle look uniform.
- Do not run two `dotnet` gates in the same tree concurrently; the workspace build lock is
  mandatory across sibling repositories.

## Verification commands

Run the owning gate once after the last edit, never in parallel with another gate:

```bash
./rook-modules/gate.sh
./rook/gate.sh
./rook/workspace/verify.sh
python3 rook-registry/scripts/check-quality.py
# After staging packages:
RL_BINARY=../rook/artifacts/rl-publish/rl ./rook-registry/scripts/gate.sh
```

A green source gate is not a green registry release. Record both results separately.
