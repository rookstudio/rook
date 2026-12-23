# Sandbox games lab (test-only)

Status: current · Owner: rook · Read next: [sandbox-lab.md](sandbox-lab.md)

`tools/Re.SandboxGamesLab` is a standalone, test-only lab exercising the Linux x86-64 managed
sandbox (`rook-sandbox`, `SandboxExecutor.ExecuteChannelAsync`, strict framed channel) against two
installed real games: Minecraft (`HoxLand S1` instance and `java/java-runtime-gamma` from
`~/.local/share/ElyPrismLauncher`) and Terraria/tModLoader (`Mods` directory plus Steam `steamapps`
read-only for app `1281930`). Real roots are mounted read-only; the worker writes only staged
inventory under `/scratch` tmpfs. Nothing writes real game data or production sandbox code.

## Run

```bash
./scripts/sandbox-games-lab.sh
systemd-run --user --wait --pipe --collect --property=Delegate=yes \
  --property=DelegateSubgroup=supervisor --working-directory "$PWD" -- \
  ./scripts/sandbox-games-lab.sh --no-build --rounds 3 --concurrency 1,2,4
```

Reuses `artifacts/sandbox-helper`, `tools/rook-sandbox/target/release` or `artifacts/rl-publish`;
cargo runs only when no valid helper exists. Options: `--no-build`, `--rounds N`, `--concurrency 1,2,4`,
`--report PATH`, `--helper PATH`; default report `artifacts/sandbox-games-lab/<timestamp>.json`.
Exit `0` = all checks passed, `3` = delegated cgroup controls unavailable (fail-closed), `1` = failure.

## What it checks

- **Functional audit** (`game.audit@1`): reads instance config, verifies `JavaPath`, scans bounded jar and `.tmod` metadata, parses app manifest, writes inventory under `/scratch`.
- **Pentest** (`game.pentest@1`): denied canary reads (`~/.ssh`, Prism accounts, Steam config, product db, `/etc/passwd`, `/proc/1/environ`, `/sys`), writes/deletes against sentinel roots, symlink creation, process spawn and sockets; positive read controls must succeed.
- **Immutability:** records size, mtime and SHA-256 of game samples and canaries before/after.
- **Load matrix:** sequential/concurrent audit and pentest per game; records p50/p95 latency, success, child CPU and max RSS.

## Scope and limits

Test-only fixture; it does not change the product sandbox, module format, solution or grant policy.
Its grant JSON is lab-local, not the production `sandbox.grants.json` schema. Audit parsing is bounded
metadata inspection only. Load numbers include helper, .NET startup, mounts and audit work; not a
product benchmark. Plain user scopes without delegated cgroup controllers refuse with
`sandbox.unavailable`.
