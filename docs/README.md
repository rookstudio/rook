Status: current · Owner: rook · Read next: ../STATUS.md

# Rook documentation

One map. Pick one route and stop when the task is clear.

## Routes

| I want to... | Read first | Then |
|---|---|---|
| Evaluate Rook | [`../STATUS.md`](../STATUS.md), [`vision.md`](vision.md) | [`support-matrix.md`](support-matrix.md), [`install.md`](install.md) |
| Install Nightly or use the CLI | [Linux Nightly](install.md#rook-nightly), [CLI installation](install.md), [CLI guide](cli.md) | [`accounts.md`](accounts.md), [`sharing.md`](sharing.md), [`netplay.md`](netplay.md) |
| Understand identity and accounts | [`identity.md`](identity.md) | [`accounts.md`](accounts.md), [`adr/0001-local-first-identity.md`](adr/0001-local-first-identity.md) |
| Add a game module | [`../../rook-games/docs/adding-a-game.md`](../../rook-games/docs/adding-a-game.md) | [`game-module.md`](game-module.md), [`module-sdk.md`](module-sdk.md) |
| Add a module or provider | [`../../rook-devkit/docs/ONBOARDING.md`](../../rook-devkit/docs/ONBOARDING.md) | [`module-sdk.md`](module-sdk.md), [`../../rook-modules/docs/loader-provider.md`](../../rook-modules/docs/loader-provider.md) |
| Add a module GUI surface | [`module-surfaces.md`](module-surfaces.md) | [`module-sdk.md`](module-sdk.md), [ADR 0011](adr/0011-module-surfaces.md) |
| Build a native view or share controls | [Desktop UX checklist](desktop-modules-roadmap.md#desktop-ux-checklist), [DevKit component guide](../../rook-devkit/skills/rook-module-design/references/desktop-reuse.md) | [Bundled views](adr/0012-bundled-desktop-views.md), [Session trust](adr/0013-desktop-session-trust.md), [GUI contract](gui-contract.md), [Module surfaces](module-surfaces.md) |
| Work on the platform | [`architecture.md`](architecture.md), [`app-invariants.md`](app-invariants.md) | [`../workspace/README.md`](../workspace/README.md) |
| Review the module sandbox and guest protocol | [`module-sandbox.md`](module-sandbox.md), [terms](../CONTEXT.md) | [`sandbox-protocol.md`](sandbox-protocol.md), [`sandbox-platforms.md`](sandbox-platforms.md), [ADR index](adr/README.md) |
| Follow module sandbox implementation | [Implementation roadmap](sandbox-roadmap.md) | [Module isolation](module-sandbox.md), [performance targets](sandbox-performance.md) |
| Plan module startup, caching and scale tests | [Performance targets](sandbox-performance.md) | [Isolation decision](adr/0002-module-isolation.md), [current measurements](performance.md) |
| Run the module experiments | [Sandbox lab](sandbox-lab.md) | [Performance targets](sandbox-performance.md), [Games lab](sandbox-games-lab.md) |
| Work on CLI performance | [`performance.md`](performance.md) | [`native-candidates.md`](native-candidates.md), [`runbook.md`](runbook.md) |
| Change a contract | [`../../rook-core/docs/canon.md`](../../rook-core/docs/canon.md) | [`../../rook-core/docs/versioning.md`](../../rook-core/docs/versioning.md), [`../../rook-core/docs/adr/`](../../rook-core/docs/adr/) |
| Check host/module compatibility | [`compatibility-matrix.md`](compatibility-matrix.md) | [`COMPATIBILITY.md`](COMPATIBILITY.md), [`module-schema.md`](module-schema.md), [`../../rook-core/docs/versioning.md`](../../rook-core/docs/versioning.md) |
| Cut a release | [`releasing.md`](releasing.md) | [`delivery.md`](delivery.md), [`packaging.md`](packaging.md), [`key-custody.md`](key-custody.md), [`runbook.md`](runbook.md) |
| Debug a gap | [`known-gaps.md`](known-gaps.md) | [`support-matrix.md`](support-matrix.md), [`../workspace/friction/INDEX.md`](../workspace/friction/INDEX.md) |

## Repositories

| Repository | Owns |
|---|---|
| `rook-core` | Contracts, ABI, canon, SDK ADRs |
| `rook` | Host, kernel, runtime, CLI, desktop, product ADRs |
| `rook-games` | Compiled game modules |
| `rook-modules` | Optional providers and family data packs |
| `rook-registry` | Discovery index and signing |
| `rook-devkit` | Module-author workflow and skills |
| `libs/ReLib` | Minecraft metadata, install and launch library |

## Reference

Open by section, not end to end:

- SDK: [`module-sdk.md`](module-sdk.md) · Game tutorial: [`game-module.md`](game-module.md)
- Game artwork/title ownership: [ADR 0010](adr/0010-game-branding.md)
- Module GUI surfaces/forms/slots and shared catalog: [`module-surfaces.md`](module-surfaces.md) · GUI: [`gui-contract.md`](gui-contract.md)
- Product ADR index: [`adr/README.md`](adr/README.md)
- Analyzers: [`module-analyzers.md`](module-analyzers.md) · Manifest schema: [`module-schema.md`](module-schema.md)
- Compatibility: [`COMPATIBILITY.md`](COMPATIBILITY.md), matrix owner [`compatibility-matrix.md`](compatibility-matrix.md)
- Accounts: [`accounts.md`](accounts.md) · Sharing: [`sharing.md`](sharing.md) · Netplay: [`netplay.md`](netplay.md)
- Data-only packages: [`asset-packages.md`](asset-packages.md)
- Loader providers and install plans: [`../../rook-modules/docs/loader-provider.md`](../../rook-modules/docs/loader-provider.md)
- Portable root: [`portable.md`](portable.md)
- Distribution and packaging: [`delivery.md`](delivery.md), [`packaging.md`](packaging.md)
- Registry install proof: [`cli.md`](cli.md#registry-install-proof)
- Integration evidence: [`integration-matrix.md`](integration-matrix.md)
- CLI performance budget: [`performance.md`](performance.md)
- Native/native-helper candidates: [`native-candidates.md`](native-candidates.md)
- Provider continuation roadmap: [`../workspace/provider-roadmap.md`](../workspace/provider-roadmap.md)

## Skeptic route

If a mechanism looks like overengineering, read the decision, not the history:

- Modules and neutral core: [`architecture.md`](architecture.md), [`vision.md`](vision.md)
- Contract locks: [`../../rook-core/docs/canon.md`](../../rook-core/docs/canon.md), [`../../rook-core/docs/versioning.md`](../../rook-core/docs/versioning.md)
- Launch is a handoff: [`../../rook-core/docs/adr/0007-launch-is-a-handoff-of-trust.md`](../../rook-core/docs/adr/0007-launch-is-a-handoff-of-trust.md)
- Verbs, not shared nouns: [`../../rook-core/docs/adr/0005-verb-vocabulary-not-noun-contracts.md`](../../rook-core/docs/adr/0005-verb-vocabulary-not-noun-contracts.md)
- Signatures are admission, not sandbox: [`security.md`](security.md)
- Discover modules as data and activate on demand (proposal): [ADR 0002](adr/0002-module-isolation.md)
- Data packs: [`../../rook-modules/docs/game-packs.md`](../../rook-modules/docs/game-packs.md)

## Do not read by default

- `../workspace/friction/ledger/*` — records; open by ID.
- `../workspace/history/*`, `../workspace/dev-module.md`, `../.github/release-notes/*` — historical or planned.
- `../../rook-core/docs/adr/*` — only when changing a contract.
- `../../research/notes/*` — sources, not specs.

## Editing rules

- One fact, one owner. Link to the canonical document; do not copy it.
- New or edited document: add `Status:`, `Owner:`, `Read next:`.
- READMEs and STATUS describe the present. History goes to ADRs, release notes or `workspace/history/`.
- Add a new document to this page in the same change. Delete stale text instead of appending a correction.
