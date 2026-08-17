# ReLauncherEx — launcher

Multi-game platform launcher foundation (v0 atomic slice): the full `Re.Abi` surface
(39 types, frozen with v1), a minimal extension-point broker (`Re.Host`), and a
plugin-testing stub host (`Re.Testing`). The core knows no game domain.

| Project | Kind | Purpose |
|---|---|---|
| `Re.Abi` | packable | Frozen mechanism API — ids, lifecycle, extension points, imports, hooks, commands, store, jobs, events, trust, secrets. ≤45 public types. |
| `Re.Host` | internal | Extension-point broker: plugin registration, resolve with policy+trust, diagnostics. Never referenced by plugins. |
| `Re.Testing` | packable | In-memory store/jobs/events/vault + `TestHost` for conformance tests. |
| `Re.Abi.ApprovalTests` | tests | Locks the ABI: API approval file, type budget, domain-word grep. |
| `Re.Host.Tests` | tests | Behavioral broker tests via `Re.Testing`. |

Build: `dotnet build`. Test: `dotnet test`.

Domain-word lock: the `Re.Abi` public API must stay game-agnostic — no
`instance/mod/version/game/account/loader/launch/minecraft/terraria` (case-sensitive).