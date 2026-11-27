# Final marathon audit

Audited at app code `f8b02a4` and core `3744c43`; this document is the release-facing truth,
not a claim that unverified hosts work.

| Definition-of-done clause | State | Evidence / blocker |
|---|---|---|
| Every P0/P1 shipped or explicitly accepted | **pass with accepted limits** | module lifecycle/security, Steam/Terraria truth, GUI consent/attach, packaging, Terra/Sunrise depth and Minecraft live launch are covered; remaining P2 limits are listed below |
| App, core, daemon, Flutter, SDK and native release gates green | **partial** | `./gate.sh` 1260/0 includes core, build, tests, SDK consumer, provenance, published smoke, module template, CLI install lifecycle, real daemon attach/detach/cancel and the Linux desktop package; Windows/macOS native gates cannot run on this host |
| Real install/launch journey per game + hermetic fake + opt-in real | **pass for executable hosts** | hermetic Minecraft/Terraria/Sunrise journeys are in the gate; `scripts/check-minecraft-live.sh` fetches Temurin 17, launches the real 1.20.1 client, reaches LWJGL and exits 0 on window close; Steam/Terraria live reads pass; Sunrise has no live build on this host |
| Module authoring without internal references | **pass** | `Re.Module.Sdk 2.0.0` exact-version consumer, template check, public API baseline, signing recipe, signed index and revocation docs |
| Windows/macOS/Linux artifacts built and started natively | **blocked** | Linux bundle/package is built and checked; no Windows/macOS host exists for native startup, signing, notarization or platform services |
| GUI equivalent of CLI product surface | **pass for product surface** | generated forms, dependency consent, typed file/directory picker, prompts, durable attach/reconnect, modules, typed payloads and raw-runner consent routing; per-effect timeout remains transport-bound |
| No undocumented dead subsystem | **pass** | metadata transport removed; low-level commands keep explicit diagnostic status; SDK bumped to 2.0.0 |
| Docs describe only tested behavior; risks explicit | **pass** | `security.md`, `runbook.md`, `integration-matrix.md`, `live-minecraft.md`, product docs and this audit name every accepted limit |
| Remote exists and final gate pushed/tagged/reproduced | **blocked** | no git remote; CI still has placeholder core/ReLib refs; no push/tag/clean-clone proof |

## Verified commands

```text
./gate.sh
GATE GREEN — launcher: 1260 passed, 0 skipped; rl published and smoked
daemon attach check OK: detach leaves work running; cancel owns termination
desktop package OK: 1.0.0 (daemon 1.0.0)
linux package install/upgrade/uninstall OK
```

```text
./scripts/check-minecraft-live.sh artifacts/rl-publish/rl
Java installed: Managed, required major 17, 3766 files
openjdk version "17.0.15" 2025-04-15 LTS
Minecraft 1.20.1: Setting user: LiveUser; Backend library: LWJGL version 3.3.1
Status: Succeeded; Process: completed successfully; Exit code: 0
```

```text
./live.sh 'Category=Live&Dependency=Steam'
2 passed
```

## Residual work, not silently green

- Native Windows/macOS build, startup, signing/notarization and platform services.
- Remote creation, exact CI pin replacement, push/tag and fresh-clone reproduction.
- KERN-05: `store collect` still recomputes the full reachable set; correctness is fail-closed, the
  durable incremental index is an accepted P2 performance gap.
- KERN-07: a cross-volume store still degrades to a copy; the doctor reports a typed warning, but a
  per-operation copy/materialization consent card is not implemented. No silent same-volume claim is
  made.
- Real Steam Workshop download/tModLoader scan and a live Sunrise build were not exercised; their
  hermetic journeys and Steam live **read** path are green.
- Modules remain trusted in-process code. No sandbox exists in this phase; WASM/WASI is documented as
  a future module class, not a retrofit for current .NET modules.
