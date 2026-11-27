# Final marathon audit

Audited against `docs/marathon-backlog.md` at app `b40eea6`, core `98e914f`.

| Definition-of-done clause | State | Evidence / blocker |
|---|---|---|
| Every P0/P1 shipped or explicitly accepted | **pass with accepted limits** | module lifecycle/security, Steam/Terraria truth, GUI consent/attach, Linux packaging and docs are covered; MC-01 and GUI-07 are accepted host/external-store limits recorded in the backlog |
| App, core, daemon, Flutter, SDK and native release gates green | **partial** | `./gate.sh` 1252/0 includes core, build, tests, SDK consumer, provenance, smoke, module template, CLI install lifecycle and Linux desktop package; Windows/macOS native gates cannot run on this host |
| Real install/launch journey per game + hermetic fake + opt-in real | **partial** | Minecraft/Terraria/Sunrise fake journeys are in the gate; Steam/Terraria live reads pass via `./live.sh 'Category=Live&Dependency=Steam'`; full Minecraft client and real Workshop/tModLoader scans are not automated here |
| Module authoring without internal references | **pass** | `Re.Module.Sdk 2.0.0` exact-version consumer, template check, public API baseline, signing recipe and signed index/revocation docs |
| Windows/macOS/Linux artifacts built and started natively | **blocked** | Linux package is built/checked; no Windows/macOS host exists for native startup, signing or notarization |
| GUI equivalent of CLI product surface | **pass for product surface** | generated forms, prompts, consent dependencies, durable attach/reconnect, modules, typed payloads, raw low-level runner with consent routing |
| No undocumented dead subsystem | **pass** | metadata transport removed; low-level commands keep explicit diagnostic status; SDK bumped to 2.0.0 |
| Docs describe only tested behavior; risks explicit | **pass** | `security.md`, `runbook.md`, `integration-matrix.md`, backlog evidence; native/remote rows are blockers |
| Remote exists and final gate pushed/tagged/reproduced | **blocked** | no git remote; CI has placeholder core/ReLib refs; no push/tag/clean-clone proof |

## Verified commands

```text
./gate.sh
GATE GREEN — launcher: 1252 passed, 0 skipped; rl published and smoked
desktop package OK: 1.0.0 (daemon 1.0.0)
linux package install/upgrade/uninstall OK
```

```text
./live.sh 'Category=Live&Dependency=Steam'
2 passed
```

Installed `rl 0.0.0-preview.0.36`; six modules load. Trees clean after the final docs commit.

## Residual work, not silently green

- Native Windows/macOS build, startup, signing/notarization and platform services.
- Remote creation, exact CI pin replacement, push/tag and fresh-clone reproduction.
- Automated full Minecraft client launch, real Workshop download and real tModLoader mod scan.
- Accepted P2 gaps: Sunrise port/pack/browser/server, Terraria server, file/world picker vocabulary,
  incremental reachability index and typed cross-volume materialization consent.
