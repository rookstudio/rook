# Dev module architecture

Status: current · Owner: workspace · Read next: [`extension-model.md`](extension-model.md), [`../docs/module-sdk.md`](../docs/module-sdk.md)

The optional `dev` module in `rook-modules` orchestrates the same `rl`/desktop application against
an isolated profile; `rook-devkit` retains thin wrappers/skills over `rl dev`, not a second CLI or
development host. Implemented profile plumbing: `rl --profile`/`RL_PROFILE`, propagation to
detached daemons/command workers, profile-owned typed daemon endpoint/token/pid, and
`IHostInfo`/`TestHostInfo` so a module can re-enter the active profile. `dev` ships `dev profile`,
`environment`, `doctor`, `inspect`, `diff`, `verify`, `run`, `scenario`, `test`, `audit`, `gui`,
`fixture`, `registry`, `compat`, `logs`, `watch` and `bench` over a developer-only channel; it is
never published in the normal catalog, root index, release bundle or official-addons allowlist.

## Decision

The production host stays single. An optional `dev` module orchestrates `rl` and desktop against an
isolated profile; the devkit is an agent environment (skills, prompts, briefs, policy).

| Entity | Owns | Does not own |
|---|---|---|
| `rl`, desktop | loader, trust, commands, typed daemon, UI | developer commands |
| `dev` module (`re.dev`) | `rl dev ...`: orchestration, policy, fixtures, mocks, audit, GUI profile | second host/loader |
| `rook-devkit` | skills, prompts, briefs, policy, agent contracts | command implementations/wrappers |
| `Re.Module.Testing` | deterministic in-process test host | runtime development host |

Do not replace the host in development; a replacement duplicates manifest, trust, commands,
services, daemon/UI behavior and drifts.

## Command surface

`dev` is an extension module with `distribution: "registry"` and one command group `dev`, never
bundled or in the normal catalog. Both `rook-modules` and `rook-registry` keep
`registries/dev/source.json` with `enabled: false`, `channel: "developer"` and
`developerOnly: true` (schema unchanged). Opt in through a local package or standalone feed:

```bash
rl module pack rook-modules/modules/Re.Module.Dev --output /tmp/rook-dev
rl --profile /tmp/rook-dev-profile module install /tmp/rook-dev/dev-0.19.0-pre.tar.gz

./rook-modules/scripts/build-dev-registry.sh --out /tmp/rook-dev-registry
rl --profile /tmp/rook-dev-profile module registry list --registry /tmp/rook-dev-registry/index.json
rl --profile /tmp/rook-dev-profile module registry install dev --registry /tmp/rook-dev-registry/index.json
# or RL_REGISTRY=/tmp/rook-dev-registry/index.json; never the default
```

`build-dev-registry.sh` requires `--out DIR` outside both source checkouts and not an ancestor of
workspace, `$HOME` or `$TMPDIR`; it packs `modules/Re.Module.Dev` with `rl module pack` (or uses
`--package FILE`) and emits only a standalone schema-2 root index, child registry and package.
`--force` only replaces a recognizable prior developer feed. `--key PEM` signs both documents; an
unsigned feed is accepted only under permissive trust. Normal packaging/signing selections skip
disabled developer sources and reject mismatched `channel`/`developerOnly`/`enabled` metadata;
`scripts/test-dev-registry.sh` proves the normal root index has no `dev`, the explicit feed has it,
and normal selections skip it. Both gates run the check when the sibling checkout exists.

```text
rl dev run <project> [-- <rl args>]      isolated profile + target + fixtures
rl dev test <project>                     conformance + host journey + command smoke
rl dev audit <project> [--tier ...]       policy + package + registry shape
rl dev gui <project>                      real typed daemon + real desktop, temp profile
rl dev fixture install <name>             fake provider/game/content fixture
rl dev registry check <dir>               thin call to the native registry gate
```

`new`, `check`, `pack` and `verify` stay native (`rl module ...`).

## Host prerequisites

1. **Profile root:** `rl --profile DIR`/`RL_PROFILE` selects data, cache, module root and daemon state; never touches the user profile.
2. **Daemon endpoint/token:** resolved under the selected profile (`<profile>/run/rook` Unix; private loopback record Windows); `ROOK_RL_DAEMON_SOCKET` overrides when no explicit root. Desktop reads the same layout.
3. **Host info seam:** `IHostInfo` (`LauncherPath`, `DataRoot`, `ProfileRoot`, daemon endpoint layout); dev must not guess `Environment.ProcessPath` or parse layout.
4. **`Re.Module.Testing` package:** shipped in the SDK feed so external authors can write host journeys; it remains a test library, not a runtime host.
5. **Desktop runtime environment:** packaged desktop resolves endpoint/token at runtime from the selected profile, never baked at build time.

## Dev profile composition

`rl dev run` stages the exact `rl module pack` package into a temporary profile with target module,
required bundled modules and explicit fixtures; no user modules/cache/daemon state. It starts the
same `rl` binary as a child (process isolation, not a second implementation); the dev module never
loads the target into its own process (that would mutate the live command registry/trust state).
`rl dev gui` starts the same daemon and desktop binary with the same profile; the GUI uses the real
daemon. `RL_BACKEND=fake` is a UI fixture, not proof a module works.

Mocks are fixture modules implementing public SDK contracts (account provider, game status/target,
content provider, install identity), installed only in the dev profile and loaded through the
production loader.

## Devkit

`rook-devkit` becomes documentation/agent context: skills, `AGENTS.md`, briefs/prompts, review
checklist, quality policy/tiers, bootstrap installing `dev` and skills. Temporary `tools/rook dev`
and `tools/rook audit` shell prototypes are deleted once `rl dev` reaches parity; no second wrapper.

## Quality tiers

`rl dev audit` returns a machine-readable scorecard (`--json`) with `hard`, `warnings`, `checks`,
package digest and ABI.

| Tier | Required |
|---|---|
| `draft` | native check, tests, package shape |
| `preview` | draft + ABI, provenance, isolated dev run, zero hard audit failures |
| `publish` | preview + signed v6, license, source/homepage, host journey, registry gate, zero warnings |

The native registry gate stays independent of `dev`; a release must not need `dev` to validate packages.

## Acceptance

- Normal catalog/root index/release bundle/official-addons allowlist never offer `dev`; a clean normal install has no `dev` command/package.
- Explicit developer feed (`--registry`/`RL_REGISTRY`) or local package in an isolated profile makes `rl dev` available; removing it removes the command.
- `rl dev run` executes a target command without changing the user module root/profile; `rl dev gui` shows the target in the real desktop against the real daemon.
- `rl dev audit --tier publish --json` fails unsigned, host-referencing, missing-test or absolute-path modules.
- Same `rl`/desktop binaries are used; no test-only launcher. Native registry gate remains the release authority.

Open questions: community-signed distribution later; where profile isolation belongs; audit policy
shared with registry vs dev-only; fixture modules inside the dev package or separate registry entries.
