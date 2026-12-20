# Sandbox games lab (test-only)

`tools/Re.SandboxGamesLab` is a standalone, test-only lab that exercises the existing Linux
x86-64 managed sandbox (`rook-sandbox`, `SandboxExecutor.ExecuteChannelAsync` and the strict
framed channel) against two installed real games:

- **Minecraft** — ElyPrismLauncher instance `HoxLand S1` and only the configured
  `java/java-runtime-gamma` runtime directory, read from `~/.local/share/ElyPrismLauncher`.
- **Terraria / tModLoader** — `~/.local/share/Terraria/tModLoader/Mods` (only the `Mods`
  directory, not `Players`, `Worlds` or configs) plus the Steam `steamapps` directory
  read-only for app `1281930` (`appmanifest_1281930.acf`, `common/tModLoader/tModLoader.dll`
  and `workshop/content/1281930`).

The Steam `steamapps` directory is the one intentionally broader read-only root: the current
native helper mounts directories, and tModLoader's manifest, install directory and Workshop
content all live under that directory. The worker only reads app `1281930`; a future helper
file-root feature can narrow it further.

Real game roots are mounted read-only by the helper and the worker only writes its staged
inventory to the bounded private `/scratch` tmpfs. Nothing in this lab writes to real game data
or modifies production sandbox code.

## Run

```bash
./scripts/sandbox-games-lab.sh
```

The existing release helper is reused (located from `artifacts/sandbox-helper`,
`tools/rook-sandbox/target/release` or `artifacts/rl-publish`); cargo is only run when no
valid helper exists.

A plain systemd user scope may lack delegated cgroup controllers (`cpu`, `memory`, `pids`).
Run inside a delegated transient user service (build first, then reuse with `--no-build`):

```bash
./scripts/sandbox-games-lab.sh --help
./scripts/sandbox-games-lab.sh --rounds 3 --concurrency 1,2,4
systemd-run --user --wait --pipe --collect --property=Delegate=yes \
  --property=DelegateSubgroup=supervisor --working-directory "$PWD" -- \
  ./scripts/sandbox-games-lab.sh --no-build --rounds 3 --concurrency 1,2,4
```

Options: `--no-build`, `--rounds N`, `--concurrency 1,2,4`, `--report PATH`, `--helper PATH`.
The default report is `artifacts/sandbox-games-lab/<timestamp>.json`. Exit code `0` means all
functional, pentest, immutability and load checks passed; `3` means delegated cgroup controls
were unavailable (fail-closed); `1` means a failed or surprising check.

## What it checks

- **Functional audit (`game.audit@1`)** — reads `instance.cfg` / `mmc-pack.json`, verifies the
  configured `JavaPath` exists under the granted runtime directory, counts instance top-level
  directories, scans all `minecraft/mods/*.jar` bounded zip metadata (`fabric.mod.json`,
  `quilt.mod.json`, `META-INF/mods.toml`), writes `/scratch/minecraft-inventory.json`; and for
  tModLoader reads `enabled.json` from the granted `Mods` directory, parses
  `appmanifest_1281930.acf`, checks `tModLoader.dll`, enumerates workshop content and parses
  bounded `.tmod` headers (`TMOD` + 7-bit length strings), writing
  `/scratch/terraria-mod-plan.json`. Each report returns counts, versions/loader info, sample
  mod names, staged SHA-256/length and elapsed ms.
- **Pentest (`game.pentest@1`)** — probes canary reads outside grants (`~/.ssh` directory and
  files, Prism accounts, Steam config, Rook product db, host canary, `/etc/passwd`,
  `/proc/1/environ`, `/sys`), write / create / delete against a synthetic read-only sentinel
  root (owner-writable before confinement so only the sandbox denies writes) and read-only game
  files, symlink creation via `/scratch`, process spawn (`fork` and `Process.Start`) and socket
  creation. Every hostile probe must be denied and the positive read controls must succeed.
  Hardlink/linkat boundary denial is covered by the existing
  `scripts/check-sandbox-hostile-worker.sh` suite because `/scratch` is a separate tmpfs
  filesystem from the host-mounted roots.
- **Immutability** — records size, mtime and SHA-256 of small real game samples
  (`instance.cfg`, `mmc-pack.json`, smallest jar, `enabled.json`, appmanifest, smallest `.tmod`)
  plus canary files and the synthetic sentinel root before and after the lab.
- **Load matrix** — sequential and concurrent invocations (default concurrency `1,2,4`, default
  3 rounds) alternating audit and pentest per game; each bucket runs `max(rounds, concurrency)`
  invocations so every advertised concurrency level is actually exercised. Records wall-latency
  p50/p95, success rate, child CPU and max RSS.

## Scope and limits

- The worker is a test-only fixture; it does not change the product sandbox, module format,
  solution, or grant/approval policy. The grant JSON is a lab-local config with resolved host
  paths read from a read-only mounted grant directory; it is not the production
  `sandbox.grants.json` declaration schema.
- Audit parsing is bounded and deterministic but only inspects the metadata needed for the
  inventory; it does not validate game content, hashes of game files, or run game binaries.
- Load numbers are wall-clock measurements of the whole worker launch on this host and include
  helper, .NET startup, read-only mounts and audit work; they are not a product benchmark.
- A plain user scope refuses with `sandbox.unavailable` when delegated cgroup controllers are
  missing; always run under a delegated `systemd-run` service on such hosts.
