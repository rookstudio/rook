# Provider roadmap — recipes and plugin ownership

Status: **implemented through source and a signed local registry set**. The public pack contract,
provider contract admission, neutral loader defaults, module ownership admission, provider
withdrawal/restore integration and the signed child/root set are verified locally. Publishing the
generated set to the registry branch remains a release operation. Owner:
workspace. Read next: [`extension-model.md`](extension-model.md),
[`../docs/module-sdk.md`](../docs/module-sdk.md),
[`../../rook-modules/README.md`](../../rook-modules/README.md).

This is the continuation point for the 2026-12-14 provider slice. The local release set is signed
and installable; the generated `index.json` and child `registry.json` files are gitignored and are
rebuilt by the release workflow. Do not treat a green source gate alone as proof that the registry
branch was republished.

## Slice baseline

| Repository | Slice commit | State |
|---|---|---|
| `rook-core` | `61df003` | `IPluginAttachment` / `IActivationContext.Attach` ABI |
| `rook` | `9e9c06f` | plugin ownership, module attach, game-status owners, baselines |
| `rook-modules` | `44edb09` | recipes provider-driven; `loaders`, `thunderstore`, `Re.GameFamilies.Content` |
| `rook-games` | `3e296e1` | game status and netplay/browser owners |
| `rook-registry` | `ab90045` | separate `loaders` / `thunderstore` staging namespaces |

## 2026-12-14 loader-provider slice

The next provider layer is in the tree but its module packages are not yet rebuilt or signed:

- `LoaderFamily` carries a compiled `InstallRules` chain, a `SupportsLoadOrder` capability and an
  `ActivationWrites` callback. The legacy `Map` stays as a fallback for an older provider.
- `LoaderInstallPlan` names a rule and mod type, returns exact files or explicit headless choice
  groups, and is path-checked before Recipes writes. `recipe mods install --choices` answers the
  groups; the profile records `installRule`, `modType` and sorted `installChoices`.
- Profile schema 2 adds an explicit `loadOrder`. `SetLoadOrder` validates completeness; disable,
  remove and package apply reconcile it. `recipe mods order` and the platform reorder/sort edits
  work only for a family that declares the capability.
- Activation writers are applied atomically with every profile document, so a family can render
  its own order file without Recipes knowing the format.
- `CustomLoaderProviderTests` proves a non-BepInEx provider, a choice-required plan, an answered
  install, persisted metadata and an activation order file through the real package service.
- The provider guide is [`rook-modules/docs/loader-provider.md`](../../rook-modules/docs/loader-provider.md).

The pack schema is unchanged. FOMOD/manual mapping and per-file conflict winners remain provider
or future-engine work; classic MelonLoader and the catalog-only families still need providers.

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

### P0 — signed registry release

**Closed locally on 2026-12-14.** All 17 enabled registries have staged signed archives, including
`dev`, `drg`, `hytale`, `loaders`, `thunderstore` and `recipes`. `rook-registry/index.json` and every
child registry are signed with the registry key; `revocations.json` is re-signed with the revocation
key. The staged packages pass the native gate with the module public key, and a fresh-root install
of `recipes` resolves `loaders 0.2.0-pre`, `thunderstore 0.1.0-pre` and `recipes 0.5.0-pre` from
`rook-registry/index.json` with a fresh local revocation list.

Acceptance evidence:

- `RL_BINARY=... verify-packages.sh --require-all --trust-key keys/official-module-public.pem`:
  17 registry sets checked, every package signed.
- `RL_BINARY=... rook-registry/scripts/gate.sh`: `REGISTRY GATE GREEN`; quality 17 registries,
  20 modules, 0 errors, 0 warnings.
- `rl --root <fresh> module registry install recipes --registry <index>`: three signed modules
  installed, no dependency error.
- `rl --root <fresh> recipe packs validate`: every embedded pack valid.

Publication to `rook-registry`'s `registry` branch is deliberately not performed by the local
proof; it requires the release tag, the feed pin and the operator's protected environment.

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
