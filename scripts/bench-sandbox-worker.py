#!/usr/bin/env python3
"""Measure fresh Linux helper + managed worker channel invocations and fan-out.

Runs the release-owned worker through the real helper via tools/Re.SandboxProbe. The probe
must report outcome=qualified for every invocation; any refusal or protocol error fails the
measurement. Run inside a delegated systemd user service (see
scripts/check-sandbox-qualification.sh) when the plain scope lacks cpu/memory/pids cgroups.

This is an evidence harness, not a CI latency threshold gate.
"""

from __future__ import annotations

import argparse
import concurrent.futures
import json
import os
import statistics
import subprocess
import sys
import time
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent


def percentile(values: list[float], fraction: float) -> float:
    ordered = sorted(values)
    if not ordered:
        return 0.0
    rank = (len(ordered) - 1) * fraction
    low = int(rank)
    high = min(low + 1, len(ordered) - 1)
    return ordered[low] + (ordered[high] - ordered[low]) * (rank - low)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--release-root",
        type=Path,
        default=REPO_ROOT / "artifacts" / "sandbox-helper" / "linux-x64",
    )
    parser.add_argument(
        "--worker-root",
        type=Path,
        default=REPO_ROOT / "artifacts" / "sandbox-worker" / "linux-x64",
    )
    parser.add_argument(
        "--probe",
        type=Path,
        default=REPO_ROOT
        / "tools"
        / "Re.SandboxProbe"
        / "bin"
        / "Release"
        / "net10.0"
        / "Re.SandboxProbe.dll",
    )
    parser.add_argument("--samples", type=int, default=10)
    parser.add_argument("--warmups", type=int, default=3)
    parser.add_argument("--fanout", default="2,4,8")
    parser.add_argument("--fanout-rounds", type=int, default=5)
    parser.add_argument("--json-out", type=Path, default=None)
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    for path in (args.release_root, args.worker_root, args.probe):
        if not path.exists():
            raise SystemExit(f"sandbox worker bench: missing {path}")
    if args.samples < 1 or args.warmups < 0 or args.fanout_rounds < 1:
        raise SystemExit("sandbox worker bench: invalid counts")
    fanout = [int(item) for item in args.fanout.split(",") if item.strip()]
    if any(value < 1 for value in fanout):
        raise SystemExit("sandbox worker bench: fanout must be positive")

    command = [
        "dotnet",
        str(args.probe),
        "--release-root",
        str(args.release_root),
        "--worker-root",
        str(args.worker_root),
    ]
    env = dict(os.environ)
    env.setdefault("DOTNET_ROOT", str(Path.home() / ".dotnet"))
    env.setdefault("PATH", "/usr/bin:/bin")

    def run_once() -> dict[str, object]:
        started = time.perf_counter()
        result = subprocess.run(
            command,
            env=env,
            capture_output=True,
            text=True,
            timeout=60,
        )
        wall_ms = (time.perf_counter() - started) * 1000.0
        if result.returncode != 0:
            raise SystemExit(
                f"sandbox worker bench: probe exited {result.returncode}: "
                f"{result.stdout.strip()} {result.stderr.strip()}"
            )
        data = json.loads(result.stdout)
        if data.get("outcome") != "qualified" or data.get("status") != "Exited":
            raise SystemExit(f"sandbox worker bench: probe refused: {result.stdout.strip()}")
        return {
            "wall_ms": wall_ms,
            "internal_ms": float(data["durationMs"]),
            "exit_code": data["exitCode"],
        }

    for _ in range(args.warmups):
        run_once()
    fresh = [run_once() for _ in range(args.samples)]
    walls = [float(row["wall_ms"]) for row in fresh]
    internal = [float(row["internal_ms"]) for row in fresh]
    report: dict[str, object] = {
        "schema": "rook.sandbox-worker.bench.v1",
        "fresh": {
            "samples": len(fresh),
            "wall_p50_ms": round(statistics.median(walls), 1),
            "wall_p95_ms": round(percentile(walls, 0.95), 1),
            "wall_min_ms": round(min(walls), 1),
            "wall_max_ms": round(max(walls), 1),
            "internal_p50_ms": round(statistics.median(internal), 1),
            "internal_p95_ms": round(percentile(internal, 0.95), 1),
        },
        "fanout": [],
    }
    for width in fanout:
        rounds: list[float] = []
        for _ in range(args.fanout_rounds):
            started = time.perf_counter()
            with concurrent.futures.ThreadPoolExecutor(max_workers=width) as pool:
                results = list(pool.map(lambda _: run_once(), range(width)))
            completed = (time.perf_counter() - started) * 1000.0
            assert all(row["exit_code"] == 0 for row in results)
            rounds.append(completed)
        report["fanout"].append(
            {
                "workers": width,
                "rounds": args.fanout_rounds,
                "wall_p50_ms": round(statistics.median(rounds), 1),
                "wall_max_ms": round(max(rounds), 1),
            }
        )
    print(json.dumps(report, indent=2))
    if args.json_out is not None:
        args.json_out.parent.mkdir(parents=True, exist_ok=True)
        args.json_out.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main())
