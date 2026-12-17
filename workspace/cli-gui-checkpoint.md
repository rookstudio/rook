# CLI/GUI/static-surface checkpoint — 2026-12-17

Status: paused by user request · Owner: rook · Read next: [cli-gui-roadmap.md](cli-gui-roadmap.md), [cli-gui-cutover-plan.md](cli-gui-cutover-plan.md), [deadweight-audit.md](deadweight-audit.md)

Session was stopped mid-wave. Both background agents were cancelled; no agent, `dotnet`, or compiler process is running. No commits were created during this session.

## Repository state

| Repository | Branch / HEAD | Dirty entries | State |
|---|---|---|---|
| `rook` | `main` / `31c6302` | 143 | All slice work is uncommitted; includes partial W3 edits (see below). |
| `Respect.CommandLine` | `master` / `59386a2` | 30 | All neutral Respect extensions/fixes are uncommitted. |

Do not treat the 143 Rook entries as one finished change. `ContractCutPrep` was killed mid-implementation, so some of its files may be incomplete or may not compile until finished. Triage `git status`/`git diff` before staging or committing. Other repositories (`rook-modules`, etc.) were not modified in this final phase; verify with `git -C <repo> status` before any cross-repo action.

## Cancelled agents (resume or replace them)

- **`ContractCutPrep`** — W3 / S5-prep (canonical descriptor/schema emitter shared with `tool`/`tools/Re.ContractGen` and signing; module schema/signature v6 fixture/refusal/readiness). Cancelled while implementing ContractGen descriptor IR and parser/generator. Untracked/partial W3 paths include:
  - `src/Re.Modules/CanonicalModuleDescriptor.cs`, `tools/Re.ContractGen/ContractDescriptor.cs`, `tools/Re.ContractGen/ContractSigningPayload.cs`, `scripts/lib/contract-gen.sh`, `tools/Re.ContractGen/samples/fixture-module.descriptor.json`, `fixture-module.schema.json`;
  - modified `protocol/module.schema.json`, `scripts/check-module-schema.sh`, `scripts/check-module-signing.sh`, `scripts/sign-module.sh`, `src/Re.Modules/ModuleManifest.cs`, `ModuleTrust.cs`, `ModuleTrustAudit.cs`, `tools/Re.ContractGen/**`, `docs/module-sandbox.md`.
  - No W3 verification was run after interruption. Finish it or revert only the clearly unfinished pieces (do not revert unrelated uncommitted work); then run scoped build/tests with `./workspace/with-build-lock.sh` and `MSBUILDDISABLENODEREUSE=1`. Stop before the cross-repo binary cut, Flutter removal, or daemon deletion.
- **`ApplicationApiReReview`** — read-only re-review of the W2 rework. Cancelled at ~85% while composing findings; no verdict/report was produced. Rerun a fresh review of `workspace/application-api-review.md` findings vs the reworked code before accepting W2 for S2/S4 wiring.

## Completed in this session (all uncommitted)

### Respect.CommandLine — neutral extensions only
- `StructuredInvocation.Bind`/`ExecuteAsync` (JSON/dictionary args → binding and diagnostics; MCP now shares the path).
- `Diagnostic.Details` with deep redaction (`SecretRedactor`), equality/hash, cloning, serialization.
- `CommandCatalogSnapshot` (`Create/Capture/Serialize/Deserialize/TryDeserialize/CreateHelpRequest`) + `RCL2009`, reusing `CommandModelJson` for offline help/completion/structured binding.
- Review fixes: early structured diagnostics through console output/redaction; `Details` depth 128; `globalOptions` validation; missing `rootCommandId`; duplicate-key equality; `ZeroOrOne`; name collisions `RCL2001`; snapshot cap 10k; `Bind(CommandCatalogSnapshot, ...)` overloads; CHANGELOG/docs.
- Agent verification: core tests 883/883, MCP 53/53, completion snapshot test 1/1, builds with analyzers and format green. (`RespectReviewFix` result.)

### Rook — static projection and cleanup
- `ModuleCatalogReadModels.cs` + tests deleted (~1116 LOC, test-only); unused `Microsoft.Extensions.Logging.Abstractions` refs removed; `LibraryReadModel` adapter wrapper/legacy publisher removed; sibling `Re.Module.Library` migrated to shared compatibility context; duplicate validators removed; hardcoded trust literals in tests removed; docs references updated.
- `ReadModelCompatibility` + `ReadModelCompatibilityContext` (scope, product/module contract versions, trust mode, catalog generation, mutation revision); `CommandSurfaceSnapshotReadStatus`; incompatible/unreadable schema falls through to active help; fail-closed trust; pointer-only generation read; single surface build with `CreateWithSurface`; dynamic-root policy (static snapshot + fallthrough); snapshot schema 2; `scripts/package-cli.sh` env leak fixed.
- W1 host wave: new `src/Re.LauncherHost`, `Program.cs` from 1,383 → 9 lines, duplicate passive stack deleted (~6,269 lines); groups/roots/guide in `PlatformSurfaceMetadata`/`Re.Cli`; one result renderer; passive zero-work sentinel and host tests.
- W1 review fixes: release workflow trust-anchor path via shared script; unsupported schema classified `Incompatible` and falls through to active; required platform composition callback; host split into `HostRuntime`/`ActiveComposition`/`DaemonComposition`; acceptance/builds green (`Re.Cli.Tests` 706/706, `Re.Host.Tests` 143/143, Acceptance 5/5, ModuleSchema 2/2, architecture/trust checks green).
- W2 Application API v0 + rework: `Re.Product.Api` / `Re.Application.Api` over existing workflows (effects/plans/consent, operation coordinator with replay/prompt/cancel/backpressure, StateHub revision/events/resync, opaque cursors, error mapper, AOT JSON context). Rework fixed prompt completion/cancel, planner lock scope, request-fingerprint operation IDs, process-scoped v0 semantics (durable ledger deferred to S4), cache-only update plan/cache read + explicit effectful check, Force in plan hash, checkpoint restore on failure/cancel, revision-bound pages/cursors, trust-mode catalog bump, typed `GameStatusProjection` (CLI presentation moved back), recursive redaction, fail-closed runtime identity, duplicate deletions. Tests: 63/63 API, 30/30 CLI, build/architecture green.
- Planning/ownership docs written: `cli-gui-roadmap.md`, `cli-gui-cutover-plan.md`, `deadweight-audit.md`, `gui-api-design-proposal.md`, `host-wave1-review.md`, `application-api-review.md`.

## Known remaining gaps / next actions

1. **Triage and finish W3 / ContractCutPrep partial work**; then rerun scoped build/tests. W3 owns Cut3b files now (`fa5db53..31c6302` landed). One canonical emitter must be shared with ContractGen/signing; no second hand-written descriptor JSON, no half-cut of Stage 3.
2. **Rerun `ApplicationApiReReview`** on the W2 rework. Check whether the process-scoped v0 contract and S4 proxy/durable-ledger boundary are clean; accept only after independent review.
3. **Do not forget S4 (highest product value):** daemon must execute non-isolated operations in-process through `Re.LauncherHost`, with a typed C# daemon client replacing Rust `rookd`/gRPC/argv `Process.Start(rl)`; isolation stays worker/broker. Starts after W2 review; GUI/Avalonia vertical slices start after `ApplicationApi v0` + typed client.
4. **Remaining host/CLI debt before S2/S3:** host still references `Re.Cli`/`Re.Cli.UiKit`/Spectre via transitional seams (`ReCliApplication`, `RespectAdapter`, `LauncherGuide`, `PlatformSurfaceMetadata`; see `host-wave1-review.md`). Move the surface projection out of `Re.Cli` or add an enforced guard/owner with removal condition before S2/S3. `ActiveCompositionCapture`/compatibility helper shims must have named removal conditions.
5. **Still scheduled cleanup:** remove `RichProductResult`/`PresentationView`/`FetchView`/`UiKit` from module-facing contracts; remove `CommandEnvelope` English-field/argv `Next` heuristics; split god files (`ModuleManagementOperations` 2,881 lines, `ProductUpdateService` 1,534, `ContentProductPlugin` 920); remove `Re.PayloadGen`, hand-written Dart models, `FakeLauncherGateway` runtime fallback, Flutter/`prism_ui`, Rust edge/daemon/proto; complete Stage 3/4 cutover and budgets matrix.
6. **Process rule:** one builder per repo via `./workspace/with-build-lock.sh` + `MSBUILDDISABLENODEREUSE=1`; review each slice before next; commit verified slices separately so uncommitted state does not pile up.

## Resume sequence

1. Confirm no running jobs/agents (`proc://`), then inspect `git status`/`git diff` in Rook and Respect.
2. First review W3 partial diff; finish or cleanly split/revert its unfinished parts, verify, and commit verified slices (or keep separate patches) before spawning new agents.
3. Re-run the W2 re-review; if accepted, launch S2/S4 according to `cli-gui-cutover-plan.md` while W3/Stage 3 readiness is completed in the single-builder slot.
