# ReLauncherEx — launcher

Multi-game platform launcher foundation (v0 atomic slice): the full `Re.Abi` surface
(39 types), a minimal extension-point broker (`Re.Host`), and a plugin-testing stub host
(`Re.Testing`). The core knows no game domain.

The ABI is **not frozen yet**: per design §12.11 (freeze-late), freezing requires the green
v0.3/v0.4 gates (a structurally different second game + external conformance against published
nupkgs). Until then the surface can still change — and it should, while it is cheap.

| Project | Kind | Purpose |
|---|---|---|
| `Re.Abi` | packable | Mechanism API — ids, lifecycle, extension points, imports, hooks, commands, store, jobs, events, trust, secrets. ≤45 public types. Not frozen until v0.3/v0.4 gates (§12.11, §12.6 two-implementations rule). |
| `Re.Host` | internal | Extension-point broker: plugin registration, resolve with policy+trust, idempotent `BuildAsync`/`ApplyAsync` reconciliation, component migrations, diagnostics. Never referenced by plugins. |
| `Re.Testing` | packable | In-memory store/jobs/events/vault + `TestHost` for conformance tests. |
| `Re.Abi.ApprovalTests` | tests | Locks the ABI: API approval file, type budget, domain-word grep (with negative-probe tests proving each lock can turn red). |
| `Re.Host.Tests` | tests | Behavioral broker tests, component-migration tests, and an honest `PendingInvariants` inventory of deferred guarantees. |

Build: `dotnet build`. Test: `dotnet test`.

Domain-word lock: the `Re.Abi` public API must stay game-agnostic. The check is
case-insensitive and matches stems (so `Instances`, `IInstanceLayout`, `ModRef`, `LaunchPlan`,
`GameKind` all trip), with legitimate non-domain tokens (e.g. `IActivationContext.Version`,
the `WireMode` transport) allowlisted in `tests/Re.Abi.ApprovalTests/ApprovedApi/domain-allowlist.txt`.

Known deferred-surface caveat: `IPluginBuilder.AddCommand` registers commands but nothing
dispatches them yet — the command dispatcher/generator is the next plan slice. Until it lands,
`AddCommand` is declared, not exercised by a consumer.