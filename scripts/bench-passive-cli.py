#!/usr/bin/env python3
"""Measure passive CLI work and latency across the Stage 1 descriptor scale matrix.

Every module fixture is the passive sentinel module: an admissible contract-4 module whose module
initializer, static constructor and Register write a marker and exit 97 if code executes. The
harness builds that fixture once, publishes it as a normal module directory, and creates 0, 10,
100 or 1,000 additional module descriptors (plus the fixed sentinel base). Each passive command
runs in an isolated profile; a marker, non-zero exit, timeout, stderr output or created product
state fails immediately.

The table reports p50/p95/p99 wall time and peak child RSS. The default budget checks follow
docs/sandbox-performance.md: CLI version 50 ms, root help and first-50 module list 100 ms, passive
status 150 ms, installed completion helper 15 ms, and at most 20 ms p95 growth for a fixed lookup
or identical first page between 10->100 and 100->1000 installed descriptors.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import platform
import shutil
import signal
import statistics
import subprocess
import sys
import tempfile
import threading
import time
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
DEFAULT_RL = REPO_ROOT / "artifacts" / "rl-publish" / "rl"
SENTINEL_PROJECT = (
    REPO_ROOT / "scripts" / "fixtures" / "passive-sentinel" / "module" / "PassiveSentinel.csproj"
)
SNAPSHOT_WRITER_PROJECT = (
    REPO_ROOT
    / "scripts"
    / "fixtures"
    / "passive-sentinel"
    / "snapshot-writer"
    / "PassiveSentinelSnapshotWriter.csproj"
)
SENTINEL_ASSEMBLY = "Re.Module.PassiveSentinel.dll"
SENTINEL_ID = "passive-sentinel"
BUILD_TIMEOUT_SECONDS = 900


class BenchError(RuntimeError):
    """A benchmark invariant or fixture operation failed."""


@dataclass(frozen=True)
class PassiveCommand:
    key: str
    args: tuple[str, ...]
    expect: str | None = None
    needs_snapshot: bool = False
    completion_helper: bool = False


COMMANDS: tuple[PassiveCommand, ...] = (
    PassiveCommand("version", ("--version",), "rl "),
    PassiveCommand("help", ("--no-color", "--help"), "Usage"),
    PassiveCommand(
        "module-list", ("--no-color", "module", "list"), SENTINEL_ID
    ),
    PassiveCommand(
        "module-show", ("--no-color", "module", "show", SENTINEL_ID), SENTINEL_ID
    ),
    PassiveCommand(
        "module-audit", ("--no-color", "module", "audit"), SENTINEL_ID
    ),
    PassiveCommand(
        "module-schema", ("--no-color", "module", "schema"), '"$schema"'
    ),
    PassiveCommand("status", ("--no-color", "status"), "unknown"),
    PassiveCommand("cache-status", ("--no-color", "cache", "status")),
    PassiveCommand("completion-bash", ("--no-color", "completion", "bash")),
    PassiveCommand(
        "completion-complete",
        ("--no-color", "completion", "complete", "--", "rl ec"),
        "echo",
        needs_snapshot=True,
    ),
    PassiveCommand(
        "completion-helper",
        (),
        "echo",
        needs_snapshot=True,
        completion_helper=True,
    ),
)


def run_checked(
    args: list[str],
    cwd: Path,
    timeout: float = BUILD_TIMEOUT_SECONDS,
) -> subprocess.CompletedProcess[str]:
    try:
        result = subprocess.run(
            args,
            cwd=cwd,
            capture_output=True,
            text=True,
            timeout=timeout,
        )
    except FileNotFoundError as error:
        raise BenchError(f"required command is missing: {args[0]}") from error
    except subprocess.TimeoutExpired as error:
        raise BenchError(f"command timed out: {' '.join(args)}") from error
    if result.returncode != 0:
        detail = (result.stderr or result.stdout).strip()
        raise BenchError(f"command failed ({result.returncode}): {' '.join(args)}\n{detail}")
    return result


def build_fixtures(build_root: Path) -> tuple[Path, Path, Path]:
    sentinel = build_root / "sentinel"
    snapshot_writer = build_root / "snapshot-writer"
    snapshot = build_root / "completion.json"

    run_checked(
        [
            "dotnet",
            "publish",
            str(SENTINEL_PROJECT),
            "--configuration",
            "Release",
            "--self-contained",
            "false",
            "-p:DebugType=None",
            "-p:DebugSymbols=false",
            "--output",
            str(sentinel),
            "--nologo",
        ],
        REPO_ROOT,
    )
    keep = {"module.json", SENTINEL_ASSEMBLY}
    for entry in list(sentinel.iterdir()):
        if entry.name in keep:
            continue
        if entry.is_dir() and not entry.is_symlink():
            shutil.rmtree(entry)
        else:
            entry.unlink()
    for required in keep:
        if not (sentinel / required).is_file():
            raise BenchError(f"published sentinel module is missing {required}")

    run_checked(
        [
            "dotnet",
            "publish",
            str(SNAPSHOT_WRITER_PROJECT),
            "--configuration",
            "Release",
            "--self-contained",
            "false",
            "-p:DebugType=None",
            "-p:DebugSymbols=false",
            "--output",
            str(snapshot_writer),
            "--nologo",
        ],
        REPO_ROOT,
    )
    run_checked(
        [
            "dotnet",
            str(snapshot_writer / "PassiveSentinelSnapshotWriter.dll"),
            str(snapshot),
        ],
        REPO_ROOT,
        timeout=60,
    )
    if not snapshot.is_file() or snapshot.stat().st_size == 0:
        raise BenchError("completion snapshot fixture wrote no snapshot")
    return sentinel, snapshot, snapshot_writer


def prepare_scale(
    work_root: Path,
    fixtures: int,
    sentinel: Path,
    snapshot_writer: Path,
) -> tuple[Path, Path]:
    scale_root = work_root / f"scale-{fixtures}"
    modules = scale_root / "modules"
    home = scale_root / "home"
    modules.mkdir(parents=True)
    home.mkdir(parents=True)
    marker = scale_root / "sentinel.marker"

    source_manifest = json.loads((sentinel / "module.json").read_text(encoding="utf-8"))
    source_assembly = sentinel / SENTINEL_ASSEMBLY

    def add_module(module_id: str, manifest: dict[str, object]) -> None:
        directory = modules / module_id
        directory.mkdir()
        (directory / "module.json").write_text(
            json.dumps(manifest, indent=2) + "\n", encoding="utf-8"
        )
        # module show/audit reject hard-linked entry assemblies, so every scale fixture owns
        # its own copy of the assembly bytes.
        shutil.copy2(source_assembly, directory / SENTINEL_ASSEMBLY)

    fixed = dict(source_manifest)
    fixed["id"] = SENTINEL_ID
    add_module(SENTINEL_ID, fixed)
    for index in range(1, fixtures + 1):
        manifest = dict(source_manifest)
        manifest["id"] = f"bench-{index:04d}"
        add_module(f"bench-{index:04d}", manifest)
    run_checked(
        [
            "dotnet",
            str(snapshot_writer / "PassiveSentinelSnapshotWriter.dll"),
            str(scale_root / "completion.json"),
            "--modules",
            str(modules),
            "--catalog",
            str(scale_root / "data" / "rook" / "catalog"),
            "--profile-root",
            str(scale_root),
        ],
        REPO_ROOT,
        timeout=60,
    )
    return scale_root, marker


def state_digest(root: Path) -> list[tuple[str, str]]:
    if not root.exists():
        return []
    return sorted(
        (
            str(path.relative_to(root)),
            hashlib.sha256(path.read_bytes()).hexdigest(),
        )
        for path in root.rglob("*")
        if path.is_file()
    )


def command_argv(
    command: PassiveCommand,
    rl: Path,
    rl_complete: Path | None,
    snapshot: Path,
) -> list[str]:
    if command.completion_helper:
        if rl_complete is None:
            raise BenchError("completion helper was selected but rl-complete is missing")
        return [
            str(rl_complete),
            "--snapshot",
            str(snapshot),
            "--app",
            "rl",
            "--",
            "rl ec",
        ]
    return [str(rl), *command.args]


def command_env(
    scale_root: Path,
    marker: Path,
    snapshot: Path,
    command: PassiveCommand,
) -> dict[str, str]:
    env = {
        "HOME": str(scale_root / "home"),
        "PATH": "/usr/bin:/bin",
        "LC_ALL": "C.UTF-8",
        "XDG_DATA_HOME": str(scale_root / "data"),
        "XDG_CONFIG_HOME": str(scale_root / "config"),
        "XDG_CACHE_HOME": str(scale_root / "cache"),
        "XDG_RUNTIME_DIR": str(scale_root / "run"),
        "RL_MODULES": str(scale_root / "modules"),
        "RL_PASSIVE_SENTINEL_MARKER": str(marker),
    }
    if command.needs_snapshot and not command.completion_helper:
        env["RL_COMPLETION_SNAPSHOT"] = str(snapshot)
    return env


def validate_command(
    command: PassiveCommand,
    argv: list[str],
    env: dict[str, str],
    marker: Path,
    timeout: float,
) -> None:
    marker.unlink(missing_ok=True)
    try:
        result = subprocess.run(
            argv,
            env=env,
            capture_output=True,
            text=True,
            timeout=timeout,
        )
    except subprocess.TimeoutExpired as error:
        raise BenchError(f"{command.key} timed out after {timeout:g} s") from error
    except FileNotFoundError as error:
        raise BenchError(f"{command.key}: executable is missing: {argv[0]}") from error
    if marker.exists():
        trip = marker.read_text(encoding="utf-8", errors="replace").strip()
        raise BenchError(f"{command.key} executed sentinel module code: {trip}")
    if result.returncode != 0:
        detail = (result.stderr or result.stdout).strip()
        raise BenchError(f"{command.key} exited {result.returncode}: {detail}")
    if result.stderr:
        raise BenchError(f"{command.key} wrote to stderr: {result.stderr.strip()}")
    if command.expect is not None and command.expect not in result.stdout:
        raise BenchError(
            f"{command.key} output did not contain {command.expect!r}: "
            f"{result.stdout[:400]!r}"
        )


def timed_run(
    argv: list[str],
    env: dict[str, str],
    marker: Path,
    timeout: float,
) -> tuple[float, float, float]:
    """Return wall milliseconds, peak child RSS in MiB and child CPU milliseconds."""
    marker.unlink(missing_ok=True)
    started = time.perf_counter()
    try:
        proc = subprocess.Popen(
            argv,
            env=env,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
    except FileNotFoundError as error:
        raise BenchError(f"executable is missing: {argv[0]}") from error

    finished = threading.Event()
    timed_out = threading.Event()

    def on_timeout() -> None:
        if finished.is_set():
            return
        timed_out.set()
        try:
            os.kill(proc.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass

    timer = threading.Timer(timeout, on_timeout)
    timer.daemon = True
    timer.start()
    try:
        _, status, usage = os.wait4(proc.pid, 0)
    finally:
        finished.set()
        timer.cancel()
    elapsed = time.perf_counter() - started
    code = os.waitstatus_to_exitcode(status)
    proc.returncode = code

    if code != 0:
        if timed_out.is_set():
            raise BenchError(f"command timed out after {timeout:g} s: {' '.join(argv)}")
        raise BenchError(f"command exited {code}: {' '.join(argv)}")
    if marker.exists():
        trip = marker.read_text(encoding="utf-8", errors="replace").strip()
        raise BenchError(f"passive command executed sentinel module code: {trip}")
    wall_ms = elapsed * 1000.0
    rss_mib = usage.ru_maxrss / 1024.0
    cpu_ms = (usage.ru_utime + usage.ru_stime) * 1000.0
    return wall_ms, rss_mib, cpu_ms


def percentile(values: list[float], fraction: float) -> float:
    ordered = sorted(values)
    if not ordered:
        return 0.0
    rank = (len(ordered) - 1) * fraction
    lower = int(rank)
    upper = min(lower + 1, len(ordered) - 1)
    return ordered[lower] + (ordered[upper] - ordered[lower]) * (rank - lower)


def parse_scales(text: str) -> list[int]:
    scales: list[int] = []
    for part in text.split(","):
        token = part.strip()
        if not token:
            continue
        try:
            value = int(token)
        except ValueError as error:
            raise BenchError(f"scale is not an integer: {token!r}") from error
        if value < 0:
            raise BenchError(f"scale must be non-negative: {value}")
        if value not in scales:
            scales.append(value)
    if not scales:
        raise BenchError("at least one scale is required")
    return scales


def select_commands(names: str, have_helper: bool, helper_explicit: bool) -> list[PassiveCommand]:
    lookup = {command.key: command for command in COMMANDS}
    selected: list[PassiveCommand] = []
    for raw in names.split(","):
        key = raw.strip()
        if not key:
            continue
        command = lookup.get(key)
        if command is None:
            raise BenchError(
                f"unknown command {key!r}; choose from {', '.join(lookup)}"
            )
        if command.completion_helper and not have_helper:
            if helper_explicit:
                raise BenchError("completion-helper requires rl-complete beside rl or via --rl-complete")
            continue
        selected.append(command)
    if not selected:
        raise BenchError("at least one command is required")
    return selected


def record_metrics(
    rows: list[dict[str, object]],
    command: PassiveCommand,
    fixtures: int,
    samples: list[float],
    rss_samples: list[float],
    cpu_samples: list[float],
) -> None:
    rows.append(
        {
            "command": command.key,
            "fixtures": fixtures,
            "installed": fixtures + 1,
            "samples": len(samples),
            "p50_ms": round(percentile(samples, 0.50), 3),
            "p95_ms": round(percentile(samples, 0.95), 3),
            "p99_ms": round(percentile(samples, 0.99), 3),
            "mean_ms": round(statistics.fmean(samples), 3),
            "max_ms": round(max(samples), 3),
            "peak_rss_mib": round(max(rss_samples), 3),
            "mean_cpu_ms": round(statistics.fmean(cpu_samples), 3),
        }
    )


def evaluate_budgets(rows: list[dict[str, object]]) -> tuple[list[dict[str, object]], list[str]]:
    by_key: dict[tuple[str, int], dict[str, object]] = {
        (str(row["command"]), int(row["fixtures"])): row for row in rows
    }
    checks: list[dict[str, object]] = []
    violations: list[str] = []

    def add_check(
        name: str,
        passed: bool,
        detail: str,
        *,
        command: str | None = None,
        fixtures: int | None = None,
    ) -> None:
        checks.append(
            {
                "name": name,
                "passed": passed,
                "detail": detail,
                "command": command,
                "fixtures": fixtures,
            }
        )
        if not passed:
            violations.append(f"{name}: {detail}")

    def p95(command: str, fixtures: int) -> float | None:
        row = by_key.get((command, fixtures))
        return None if row is None else float(row["p95_ms"])

    absolute = {
        "version": 50.0,
        "help": 100.0,
        "status": 150.0,
        "completion-helper": 15.0,
    }
    for command, limit in absolute.items():
        for fixtures in sorted({fixtures for key, fixtures in by_key if key == command}):
            value = p95(command, fixtures)
            if value is None:
                continue
            add_check(
                f"{command} p95 <= {limit:g} ms",
                value <= limit,
                f"p95 {value:.1f} ms at {fixtures} fixtures",
                command=command,
                fixtures=fixtures,
            )

    for fixtures in sorted({fixtures for key, fixtures in by_key if key == "module-list"}):
        if fixtures + 1 > 50:
            continue
        value = p95("module-list", fixtures)
        if value is None:
            continue
        add_check(
            "module-list first-50 p95 <= 100 ms",
            value <= 100.0,
            f"p95 {value:.1f} ms at {fixtures} fixtures ({fixtures + 1} installed)",
            command="module-list",
            fixtures=fixtures,
        )

    for command in ("module-show", "status"):
        for lower, upper in ((10, 100), (100, 1000)):
            lower_value = p95(command, lower)
            upper_value = p95(command, upper)
            if lower_value is None or upper_value is None:
                continue
            delta = upper_value - lower_value
            add_check(
                f"{command} p95 growth {lower}->{upper} <= 20 ms",
                delta <= 20.0,
                f"p95 {lower_value:.1f} -> {upper_value:.1f} ms, delta {delta:+.1f} ms",
                command=command,
                fixtures=upper,
            )
    return checks, violations


def print_table(rows: list[dict[str, object]]) -> None:
    header = (
        f"{'command':<20} {'fixtures':>8} {'installed':>9} {'n':>4} "
        f"{'p50 ms':>8} {'p95 ms':>8} {'p99 ms':>8} {'RSS MiB':>8}"
    )
    print(header)
    print("-" * len(header))
    for row in rows:
        print(
            f"{str(row['command']):<20} {int(row['fixtures']):>8} "
            f"{int(row['installed']):>9} {int(row['samples']):>4} "
            f"{float(row['p50_ms']):>8.1f} {float(row['p95_ms']):>8.1f} "
            f"{float(row['p99_ms']):>8.1f} {float(row['peak_rss_mib']):>8.1f}"
        )


def print_checks(checks: list[dict[str, object]]) -> None:
    print("\nbudget checks:")
    for check in checks:
        state = "PASS" if check["passed"] else "FAIL"
        print(f"  {state}  {check['name']}: {check['detail']}")


def parse_args(argv: list[str]) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description=(
            "Benchmark passive rl commands across 0, 10, 100 and 1,000 sentinel module "
            "descriptors and check the Stage 1 latency budgets."
        )
    )
    parser.add_argument("--rl", type=Path, default=DEFAULT_RL, help="published rl executable")
    parser.add_argument(
        "--rl-complete",
        type=Path,
        default=None,
        help="published rl-complete frontend (default: sibling of --rl)",
    )
    parser.add_argument(
        "--scales",
        default="0,10,100,1000",
        help="comma-separated extra module counts (default: 0,10,100,1000)",
    )
    parser.add_argument(
        "--commands",
        default=None,
        help=(
            "comma-separated passive commands to measure (default: every command, plus "
            "completion-helper when rl-complete is present)"
        ),
    )
    parser.add_argument("--samples", type=int, default=None, help="timed samples per cell")
    parser.add_argument("--warmups", type=int, default=None, help="warm-up runs per cell")
    parser.add_argument(
        "--quick",
        action="store_true",
        help="use 20 samples and 3 warm-ups instead of the 100/5 formal defaults",
    )
    parser.add_argument(
        "--timeout",
        type=float,
        default=30.0,
        help="per-command timeout in seconds (default: 30)",
    )
    parser.add_argument(
        "--json-out",
        type=Path,
        default=None,
        help="write the complete evidence report as JSON",
    )
    parser.add_argument(
        "--no-enforce-budgets",
        action="store_true",
        help="record budget misses without exiting non-zero",
    )
    return parser.parse_args(argv)


def main(argv: list[str]) -> int:
    args = parse_args(argv)
    rl = args.rl.resolve()
    if not rl.is_file() or not os.access(rl, os.X_OK):
        raise BenchError(f"no executable rl at {rl}; run scripts/package-cli.sh first")
    rl_complete = (
        args.rl_complete.resolve()
        if args.rl_complete is not None
        else rl.with_name("rl-complete")
    )
    have_helper = rl_complete.is_file() and os.access(rl_complete, os.X_OK)
    if args.rl_complete is not None and not have_helper:
        raise BenchError(f"rl-complete is not executable: {rl_complete}")

    samples = args.samples if args.samples is not None else (20 if args.quick else 100)
    warmups = args.warmups if args.warmups is not None else (3 if args.quick else 5)
    if samples < 1:
        raise BenchError("--samples must be at least 1")
    if warmups < 0:
        raise BenchError("--warmups cannot be negative")
    if args.timeout <= 0:
        raise BenchError("--timeout must be positive")

    scales = parse_scales(args.scales)
    if args.commands is None:
        default_names = ",".join(
            command.key
            for command in COMMANDS
            if have_helper or not command.completion_helper
        )
        commands = select_commands(default_names, have_helper, helper_explicit=False)
    else:
        helper_explicit = "completion-helper" in {
            token.strip() for token in args.commands.split(",")
        }
        commands = select_commands(args.commands, have_helper, helper_explicit)

    with tempfile.TemporaryDirectory(prefix="rook-passive-bench-") as temporary:
        work_root = Path(temporary)
        sentinel, snapshot, snapshot_writer = build_fixtures(work_root)
        rl_complete_arg = rl_complete if have_helper else None

        rows: list[dict[str, object]] = []
        for fixtures in scales:
            scale_root, marker = prepare_scale(
                work_root, fixtures, sentinel, snapshot_writer
            )
            seeded_data = state_digest(scale_root / "data")
            marker.unlink(missing_ok=True)
            for command in commands:
                argv = command_argv(command, rl, rl_complete_arg, snapshot)
                env = command_env(scale_root, marker, snapshot, command)
                validate_command(command, argv, env, marker, args.timeout)
                for _ in range(warmups):
                    timed_run(argv, env, marker, args.timeout)
                wall_samples: list[float] = []
                rss_samples: list[float] = []
                cpu_samples: list[float] = []
                for _ in range(samples):
                    wall_ms, rss_mib, cpu_ms = timed_run(argv, env, marker, args.timeout)
                    wall_samples.append(wall_ms)
                    rss_samples.append(rss_mib)
                    cpu_samples.append(cpu_ms)
                record_metrics(rows, command, fixtures, wall_samples, rss_samples, cpu_samples)
                row = rows[-1]
                print(
                    f"scale {fixtures:>4}: {command.key:<19} "
                    f"p50={row['p50_ms']} ms p95={row['p95_ms']} ms "
                    f"rss={row['peak_rss_mib']} MiB",
                    file=sys.stderr,
                    flush=True,
                )
            if state_digest(scale_root / "data") != seeded_data:
                raise BenchError(
                    "passive commands changed the seeded catalog/read-model store"
                )
            for state in ("config", "cache", "run"):
                state_path = scale_root / state
                if state_path.exists():
                    raise BenchError(
                        f"passive commands created product state at {state_path}"
                    )
            marker.unlink(missing_ok=True)

    checks, violations = evaluate_budgets(rows)
    print()
    print_table(rows)
    print_checks(checks)
    if violations:
        print(f"\n{len(violations)} budget miss(es)", file=sys.stderr)

    report = {
        "schemaVersion": "rook.passive-cli.bench.v1",
        "generatedAt": datetime.now(timezone.utc).isoformat(),
        "machine": {
            "platform": platform.platform(),
            "machine": platform.machine(),
            "python": platform.python_version(),
            "cpuCount": os.cpu_count(),
        },
        "rl": str(rl),
        "rlComplete": str(rl_complete) if have_helper else None,
        "scales": scales,
        "samples": samples,
        "warmups": warmups,
        "commands": [command.key for command in commands],
        "results": rows,
        "budgetChecks": checks,
        "violations": violations,
    }
    if args.json_out is not None:
        args.json_out.parent.mkdir(parents=True, exist_ok=True)
        args.json_out.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        print(f"\nwrote {args.json_out}")

    if violations and not args.no_enforce_budgets:
        return 1
    print(
        "\npassive budget check "
        + ("FAILED" if violations else "PASSED")
        + f" ({len(rows)} cells, {samples} samples, {warmups} warm-ups)"
    )
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main(sys.argv[1:]))
    except BenchError as error:
        print(f"bench-passive-cli: {error}", file=sys.stderr)
        raise SystemExit(1)
