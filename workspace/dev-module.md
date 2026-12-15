# Dev module architecture

Status: **implemented; the devkit retains thin wrappers over the optional `dev` module**. This is
the design record for the developer toolchain. Do not treat the temporary `rook-devkit` shell
wrappers as the target design.

Implemented: `rl --profile`/`RL_PROFILE`, propagation to detached daemons and isolated command
workers, `rookd --port`/`--token-file`, profile-owned daemon socket/token/pid, desktop
`ROOKD_PORT` plus profile token discovery, and `IHostInfo`/`TestHostInfo` so a module can re-enter
the same launcher and read its active profile. The optional `dev` module in `rook-modules` ships
`dev profile`, `dev environment`, `dev doctor`, `dev inspect`, `dev diff`, `dev verify`, `dev run`,
`dev scenario`, `dev test`, `dev audit`, `dev gui`, `dev fixture`, `dev registry`, `dev compat`,
`dev logs`, `dev watch` and `dev bench`; it is published in the signed central registry. The
`rook-devkit` wrappers delegate to `rl dev` instead of implementing a second development host.

## Decision

The production host stays single. An optional `dev` module orchestrates the same `rl`, `rookd`
and desktop application against an isolated profile. The devkit becomes an agent environment
(skills, prompts, briefs, policy), not a second CLI.

| Entity | Owns | Does not own |
|---|---|---|
| `rl`, `rookd`, desktop | loader, trust, commands, daemon, gRPC, UI | developer commands |
| `dev` module (`re.dev`, optional) | `rl dev ...`: orchestration, policy, fixtures, mocks, audit, GUI profile | a second host or loader |
| `rook-devkit` | skills, prompts, briefs, policy definitions, agent contracts | command implementations or shell wrappers |
| `Re.Module.Testing` | deterministic in-process test host for unit/integration tests | a runtime development host |

Do not replace the host in development. A replacement would duplicate manifest, trust, command
registration, service composition and daemon/UI behavior, then drift from production.

## Command surface

`dev` is an extension module with `distribution: "registry"`, one command group `dev`. It is never
bundled. Install it explicitly:

```bash
rl module registry install dev
```

Then:

```text
rl dev run <project> [-- <rl args>]      isolated profile + target + fixtures
rl dev test <project>                     conformance + host journey + command smoke
rl dev audit <project> [--tier ...]       policy + package + registry shape
rl dev gui <project>                      real rookd + real desktop, temp profile
rl dev fixture install <name>             fake provider/game/content fixture
rl dev registry check <dir>               thin call to the native registry gate
```

`new`, `check`, `pack` and `verify` stay native (`rl module ...`). The dev module does not
reimplement them.

## Host prerequisites

These are production seams, useful beyond the dev module:

1. **Profile root**: `rl --profile DIR` and `RL_PROFILE`. A profile selects data, cache, module root
   and daemon state. It must not touch the user's normal profile.
2. **Daemon address and token**: `rookd --port 0 --token-file PATH`; the desktop reads
   `ROOKD_PORT` and `ROOKD_TOKEN_FILE` from the environment. The current
   `GrpcLauncherGateway` defaults to port `47654`
   (`apps/desktop/lib/src/backend/grpc_launcher_gateway.dart:91`), so concurrent dev profiles
   cannot coexist.
3. **Host info seam**: an SDK service exposing `LauncherPath`, `DataRoot`, `ProfileRoot` and the
   daemon address. The dev module must not guess `Environment.ProcessPath` or parse layout.
4. **`Re.Module.Testing` package**: currently `IsPackable=false`
   (`src/Re.Module.Testing/Re.Module.Testing.csproj`). Package it into the SDK feed so an external
   author can write a host journey. `ModuleTestHost` remains a test library, not a runtime host.
5. **Desktop runtime environment**: the packaged desktop must accept the daemon port and token at
   runtime, not only through build-time `--dart-define`.

## Dev profile composition

`rl dev run` stages the exact package produced by `rl module pack` into a temporary profile:

- target module;
- bundled modules required by the target;
- explicit fixture modules selected by `rl dev fixture`;
- no user modules, no user cache, no user daemon state.

It then starts the same `rl` binary as a child with the dev profile. This is process isolation, not
a second implementation. The dev module must never load the target into its own `rl` process: that
would mutate the live command registry and trust state.

`rl dev gui` starts the same `rookd` and desktop binary with the same profile and a fresh port/token.
The GUI must use the real daemon. `RL_BACKEND=fake` remains a UI fixture and must not be accepted as
proof that a module works.

## Mocks

Mocks are fixture modules implementing public SDK contracts:

- fake account provider;
- fake game status / target;
- fake content provider;
- fake install identity.

They are installed only in the dev profile and load through the production loader. This keeps the
composition honest and gives the GUI real daemon data. `ModuleTestHost` is for fast deterministic
tests only.

## Devkit

`rook-devkit` becomes documentation and agent context:

- skills and `AGENTS.md`;
- briefs, prompts, review checklist;
- quality policy and tiers;
- bootstrap that installs `dev` and the skills.

The temporary `tools/rook dev` and `tools/rook audit` shell commands are reference prototypes. Delete
them once `rl dev` reaches parity. The devkit must not carry a second `rl` wrapper.

## Quality tiers

`rl dev audit` returns a machine-readable scorecard (`--json`) with `hard`, `warnings`, `checks`,
package digest and ABI.

| Tier | Required |
|---|---|
| `draft` | native check, tests, package shape |
| `preview` | draft + ABI, provenance, isolated dev run, zero hard audit failures |
| `publish` | preview + signed version 3, license, source/homepage, host journey, registry gate, zero warnings |

The registry gate stays native and independent of the optional dev module. A release must not need
`dev` installed to validate packages.

## Implementation order

1. `rl --profile` / `RL_PROFILE`; `rookd --port 0 --token-file`; desktop reads port/token.
2. SDK host-info seam.
3. Package `Re.Module.Testing` into the SDK feed; make host-journey tests possible externally.
4. Create `dev` module in `rook-modules`: commands, process orchestration, audit `--json`.
5. Add fixture modules and `rl dev fixture`.
6. Add `rl dev gui` with the real daemon and runtime port/token.
7. Reach parity, delete `tools/rook dev/audit`, and reduce the devkit to skills/policy/bootstrap.

## Acceptance

- A normal `rl` installation has no `dev` command and no dev package.
- `rl module registry install dev` makes `rl dev` available; removing it removes the command.
- `rl dev run` executes a target command without changing the user's module root or profile.
- `rl dev gui` shows the target in the real desktop application against the real daemon.
- `rl dev audit --tier publish --json` fails an unsigned, host-referencing, missing-test or
  absolute-path module.
- The same `rl`/`rookd`/desktop binaries are used; no test-only launcher is built.
- The native registry gate remains the release authority and does not depend on `dev`.

## Open questions

- Exact module id: `dev` versus `rook.dev`; registry namespace and official key ownership.
- Whether the dev module should be official-only or also a community-signed module.
- Whether profile isolation belongs in `rl`, `Re.Platform.Local` or a dev-only wrapper.
- How much of the audit policy is shared with the registry gate versus dev-only.
- Whether fixture modules ship inside the dev package or as separate registry entries.
