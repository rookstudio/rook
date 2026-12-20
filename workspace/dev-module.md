# Dev module architecture

Status: **implemented; the devkit retains thin wrappers over the optional `dev` module**. This is
the design record for the developer toolchain. Do not treat the temporary `rook-devkit` shell
wrappers as the target design.

Implemented: `rl --profile`/`RL_PROFILE`, propagation to detached daemons and isolated command
workers, profile-owned typed daemon endpoint/token/pid, and `IHostInfo`/`TestHostInfo` so a module
can re-enter the same launcher and read its active profile. The optional `dev` module in `rook-modules` ships
`dev profile`, `dev environment`, `dev doctor`, `dev inspect`, `dev diff`, `dev verify`, `dev run`,
`dev scenario`, `dev test`, `dev audit`, `dev gui`, `dev fixture`, `dev registry`, `dev compat`,
`dev logs`, `dev watch` and `dev bench`; it uses a developer-only channel and is never published
in the normal catalog, root index, release bundle or official-addons allowlist. The `rook-devkit`
wrappers delegate to `rl dev` instead of implementing a second development host.

## Decision

The production host stays single. An optional `dev` module orchestrates the same `rl` and desktop
application against an isolated profile. The devkit becomes an agent environment
(skills, prompts, briefs, policy), not a second CLI.

| Entity | Owns | Does not own |
|---|---|---|
| `rl`, desktop | loader, trust, commands, typed daemon, UI | developer commands |
| `dev` module (`re.dev`, optional) | `rl dev ...`: orchestration, policy, fixtures, mocks, audit, GUI profile | a second host or loader |
| `rook-devkit` | skills, prompts, briefs, policy definitions, agent contracts | command implementations or shell wrappers |
| `Re.Module.Testing` | deterministic in-process test host for unit/integration tests | a runtime development host |

Do not replace the host in development. A replacement would duplicate manifest, trust, command
registration, service composition and daemon/UI behavior, then drift from production.

## Command surface

`dev` is an extension module with `distribution: "registry"`, one command group `dev`. It is never
bundled and never a normal catalog offer: both `rook-modules` and `rook-registry` keep
`registries/dev/source.json` with `enabled: false`, `channel: "developer"` and
`developerOnly: true` (the manifest schema stays unchanged). Normal users therefore do not see or
install it accidentally from the default index.

Developers opt in explicitly through a local package or a standalone developer feed:

```bash
# Local package authoring path (unsigned unless signed separately)
rl module pack rook-modules/modules/Re.Module.Dev --output /tmp/rook-dev
rl --profile /tmp/rook-dev-profile module install /tmp/rook-dev/dev-0.19.0-pre.tar.gz

# Explicit developer registry feed outside the normal index
./rook-modules/scripts/build-dev-registry.sh --out /tmp/rook-dev-registry
rl --profile /tmp/rook-dev-profile module registry list \
  --registry /tmp/rook-dev-registry/index.json
rl --profile /tmp/rook-dev-profile module registry install dev \
  --registry /tmp/rook-dev-registry/index.json
# or RL_REGISTRY=/tmp/rook-dev-registry/index.json; never the default
```

`build-dev-registry.sh` requires an explicit `--out DIR` outside both source checkouts and never
an ancestor of the workspace, `$HOME` or `$TMPDIR`; it packs `modules/Re.Module.Dev` with
`rl module pack` (or consumes `--package FILE`) and emits only a standalone schema-2 root index,
child registry and package. --force is limited to replacing a recognizable prior developer
feed. Pass `--key PEM` to sign both documents; an unsigned feed is accepted only under permissive
trust. A clean checkout normal build (`package-module.sh`, `sign-registry.sh`,
`build-registry-set.py`, `verify-packages.sh`) skips disabled developer sources and rejects
mismatched `channel`/`developerOnly`/`enabled` metadata, and `scripts/test-dev-registry.sh` proves
the normal root index has no `dev` entry, the explicit feed contains `dev`, and normal
packaging/signing selections skip it. Both repository gates run that check when the sibling
checkout is present, and standalone checkouts skip the sibling-owned step.

Then:

```text
rl dev run <project> [-- <rl args>]      isolated profile + target + fixtures
rl dev test <project>                     conformance + host journey + command smoke
rl dev audit <project> [--tier ...]       policy + package + registry shape
rl dev gui <project>                      real typed daemon + real desktop, temp profile
rl dev fixture install <name>             fake provider/game/content fixture
rl dev registry check <dir>               thin call to the native registry gate
```

`new`, `check`, `pack` and `verify` stay native (`rl module ...`). The dev module does not
reimplement them.

## Host prerequisites

These are production seams, useful beyond the dev module:

1. **Profile root**: `rl --profile DIR` and `RL_PROFILE`. A profile selects data, cache, module root
   and daemon state. It must not touch the user's normal profile.
2. **Daemon endpoint and token**: the typed daemon resolves its socket/endpoint, token, pid and
   startup lease under the selected profile (`<profile>/run/rook` on Unix; a private loopback
   endpoint record on Windows); `ROOK_RL_DAEMON_SOCKET` overrides the endpoint when no explicit
   root is set. The desktop transport must read the same profile-owned layout so concurrent dev
   profiles do not share a daemon.
3. **Host info seam**: an SDK service exposing `LauncherPath`, `DataRoot`, `ProfileRoot` and the
   daemon endpoint layout. The dev module must not guess `Environment.ProcessPath` or parse layout.
4. **`Re.Module.Testing` package**: currently `IsPackable=false`
   (`src/Re.Module.Testing/Re.Module.Testing.csproj`). Package it into the SDK feed so an external
   author can write a host journey. `ModuleTestHost` remains a test library, not a runtime host.
5. **Desktop runtime environment**: the packaged desktop must resolve the daemon endpoint and token
   at runtime from the selected profile, never baked at build time.

## Dev profile composition

`rl dev run` stages the exact package produced by `rl module pack` into a temporary profile:

- target module;
- bundled modules required by the target;
- explicit fixture modules selected by `rl dev fixture`;
- no user modules, no user cache, no user daemon state.

It then starts the same `rl` binary as a child with the dev profile. This is process isolation, not
a second implementation. The dev module must never load the target into its own `rl` process: that
would mutate the live command registry and trust state.

`rl dev gui` starts the same `rl` daemon and desktop binary with the same profile, so the daemon
endpoint and token are profile-owned. The GUI must use the real daemon. `RL_BACKEND=fake` remains a
UI fixture and must not be accepted as proof that a module works.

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

1. `rl --profile` / `RL_PROFILE`; profile-owned typed daemon endpoint/token; desktop reads the shared layout.
2. SDK host-info seam.
3. Package `Re.Module.Testing` into the SDK feed; make host-journey tests possible externally.
4. Create `dev` module in `rook-modules`: commands, process orchestration, audit `--json`.
5. Add fixture modules and `rl dev fixture`.
6. Add `rl dev gui` with the real daemon and the profile-owned runtime endpoint.
7. Reach parity, delete `tools/rook dev/audit`, and reduce the devkit to skills/policy/bootstrap.

## Acceptance

- The normal catalog, root index, release bundle and official-addons allowlist never offer `dev`;
  a clean normal installation has no `dev` command and no dev package.
- An explicit developer feed (`--registry`/`RL_REGISTRY`) or a local package installed into an
  isolated profile makes `rl dev` available; removing it removes the command.
- `rl dev run` executes a target command without changing the user's module root or profile.
- `rl dev gui` shows the target in the real desktop application against the real daemon.
- `rl dev audit --tier publish --json` fails an unsigned, host-referencing, missing-test or
  absolute-path module.
- The same `rl`/desktop binaries are used; no test-only launcher is built.
- The native registry gate remains the release authority and does not depend on `dev`.

## Open questions

- Whether the dev module should later gain a community-signed distribution path in addition to the
  explicit developer feed.
- Whether profile isolation belongs in `rl`, `Re.Platform.Local` or a dev-only wrapper.
- How much of the audit policy is shared with the registry gate versus dev-only.
- Whether fixture modules ship inside the dev package or as separate registry entries.
