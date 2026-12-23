# SS14 integration: friction report (condensed)

Date: 2026-12-05. Summary of what blocked the first `games/ss14` module, the platform seams added
in the follow-up pass, and what remains open.

| § | Finding | Outcome |
|---|---|---|
| 1.1 | Account login only supported a device-code challenge | FR-0005 fixed: `IPrompt.AskSecretAsync`, `AccountLoginRequest.AskCredentials` and `IAccountRegistrar`; no credential in the environment. |
| 1.2 | No process session handle | FR-0004 fixed: `IProcessSession`/`IProcessSessions` own long-lived module processes; cross-process stop of a kernel-supervised launch stays in `known-gaps.md`. |
| 1.3 | Child processes inherited launcher environment | FR-0004 fixed: `ProcessSpec.ScrubSensitiveEnvironment` denylist and `IProcessSessions` scrub/censor. |
| 1.4 | Double launch planning and a stringly identity | FR-0003 fixed: `LaunchIdentity` is `Default`/`Named`/`Anonymous`; the approved description starts verbatim with zero HTTP requests. |
| 1.5 | No hidden commands or raw argv passthrough | `CommandAttribute.Visibility = Hidden`, `[Passthrough]`, and generated scripts forward the tail after `--`. |
| 1.6 | `IGameStatus` was instance-only | FR-0006 fixed: neutral `SelectedSubject`/`Facts` in overview and desktop models. |
| 1.7 | GUI surface | Secret prompts, neutral subject/facts sections and a generated renderer for `LauncherServerBrowserList`; no game-specific Dart page. |
| 1.8 | Operation-centric progress | `GameProgress` and `ModuleOptions.GameProgress` map module progress onto the host operation view. |
| 1.9 | Test harness gaps | `TestHttpHandler`, `TestAccounts`, `TestProcessSessions`, `RecordingGameProgress`, `TestPrompt.AnswerSecret`. |

## Upstream friction and remaining debt

- SS14 auth has no device-code flow; username/password/TFA is the only path.
- The official loader ships separately from the engine zip; the in-process loader remains a
  documented workaround with an explicit loader override.
- The content protocol is de facto rather than specified; `manifest.yml` support covers only the
  top-level `modules:` subset, `/info` is heterogeneous, and engine module ranges/redirects need a
  strict resolver.
- Server probes use a 5-second linked token and bounded parallelism (8) instead of the shared
  100-second client timeout.
- `SS14ContentStore` and `SS14Operations` remain large; native libraries are host-provided; a local
  package may be unsigned; no authenticated live GUI end-to-end launch was run.

## Verification

`rook-games/gate.sh` was green; `Re.Eco.SS14.Tests` passed 39 tests. Live probes covered the
official hub, a community server, content manifest digest, engine download/verification, an engine
module from the upstream manifest, and the packed module loaded by `rl`.
