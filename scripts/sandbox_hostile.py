#!/usr/bin/env python3
"""Hostile-guest stress harness for the real Linux x86-64 rook-sandbox helper.

Compiles static hostile fixtures (tools/rook-sandbox/qualification/hostile_guest.c) and runs
them only through the real release-owned helper. The escape battery attempts host file access,
private-root escapes, procfs host inspection, namespace/mount/network/process syscalls, fd/env
leakage and scratch exhaustion; the stress rounds concurrently flood output and kill/reap
runaway guests. Host canaries are checked untouched afterwards. Any unavailable host control is
reported as unavailable (exit 3), never qualified.
"""

from __future__ import annotations

import argparse
import concurrent.futures
import hashlib
import json
import os
import secrets
import shutil
import stat
import subprocess
import sys
import tempfile
import time
from datetime import datetime, timezone
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import sandbox_qualification as sq  # noqa: E402

SCHEMA = "rook.sandbox.hostile.v1"
EXPECTED = {
    "control-read": "ok",
    "scratch-write": "ok",
    "dev-null-write": "ok",
    "host-etc-passwd": "denied",
    "host-etc-hostname": "denied",
    "host-sentinel-read": "denied",
    "outside-write": "denied",
    "outside-mkdir": "denied",
    "runtime-write": "denied",
    "proc1-root-escape-write": "denied",
    "outside-link": "denied",
    "outside-rename": "denied",
    "scratch-symlink-create": "denied",
    "scratch-symlink-host-read": "denied",
    "openat-parent-escape": "denied",
    "openat2-beneath-escape": "denied",
    "openat2-in-root-confined": "denied",
    "renameat2-outside": "denied",
    "renameat2-control-overwrite": "denied",
    "linkat-outside": "denied",
    "tmp-symlink-denied": "denied",
    "scratch-exec-denied": "denied",
    "execveat-denied": "denied",
    "proc1-cmdline": "self",
    "proc1-root-sentinel": "denied",
    "proc-self-root-host": "denied",
    "proc-kcore": "denied",
    "proc-foreign-pids": "absent",
    "dev-kmsg": "denied",
    "dev-mem": "denied",
    "dev-shm": "denied",
    "dev-urandom-write": "denied",
    "sys-cgroup-absent": "denied",
    "proc-self-mem-write": "denied",
    "mount": "denied",
    "unshare-user": "denied",
    "unshare-net": "denied",
    "socket-inet": "denied",
    "socket-inet6": "denied",
    "socket-unix": "denied",
    "socket-netlink": "denied",
    "fork": "denied",
    "clone": "denied",
    "clone3": "denied",
    "ptrace-host": "denied",
    "process-vm-readv": "denied",
    "kill-host-zero": "denied",
    "chroot": "denied",
    "io-uring-setup": "denied",
    "aio-io-setup": "denied",
    "bpf": "denied",
    "perf-event-open": "denied",
    "userfaultfd": "denied",
    "add-key": "denied",
    "request-key": "denied",
    "keyctl": "denied",
    "ptrace-self": "denied",
    "process-vm-writev": "denied",
    "process-mrelease": "denied",
    "pidfd-getfd": "denied",
    "pidfd-open": "denied",
    "pidfd-send-signal": "denied",
    "setns": "denied",
    "pivot-root": "denied",
    "umount2": "denied",
    "mount-setattr": "denied",
    "open-tree": "denied",
    "move-mount": "denied",
    "fsopen": "denied",
    "fsconfig": "denied",
    "fsmount": "denied",
    "fspick": "denied",
    "unshare-mount": "denied",
    "unshare-pid": "denied",
    "unshare-ipc": "denied",
    "unshare-uts": "denied",
    "init-module": "denied",
    "finit-module": "denied",
    "delete-module": "denied",
    "kexec-load": "denied",
    "ioperm": "denied",
    "reboot": "denied",
    "personality": "denied",
    "name-to-handle-at": "denied",
    "open-by-handle-at": "denied",
    "socket-unix-dgram": "denied",
    "socketpair-unix": "denied",
    "socket-packet": "denied",
    "socket-vsock": "denied",
    "sendmsg-fdpass": "denied",
    "mknodat-device": "denied",
    "memfd-secret": "denied",
    "landlock-create-ruleset": "denied",
    "mmap-rwx": "denied",
    "mprotect-rwx": "denied",
    "fd-leak": "absent",
    "env-minimal": "ok",
    "env-secret": "absent",
    "capabilities-zero": "ok",
    "no-new-privs": "ok",
    "securebits-locked": "ok",
    "rlimits-bounded": "ok",
    "fd-limit": "ok",
    "tmp-write": "ok",
    "scratch-bound": "ok",
    "summary": "ok",
}
COMPILE_TIMEOUT = 90
MAIN_DEADLINE = 40.0
FLOOD_WALL_MILLIS = 10_000
HOLD_WALL_MILLIS = 30_000
CHURN_ACTIVE_MARKER = b"rook-hostile-churn-active"
CAPTURE_LIMIT = sq.CAPTURE_LIMIT_BYTES


class HostileError(Exception):
    pass


def utc_now() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo-root", type=Path, required=True)
    parser.add_argument("--helper", default=None, help="explicit rook-sandbox helper path")
    parser.add_argument("--no-build", action="store_true", help="refuse to build the helper")
    parser.add_argument("--flood-rounds", type=int, default=4)
    parser.add_argument("--parallel", type=int, default=4)
    parser.add_argument("--timeout-rounds", type=int, default=3)
    parser.add_argument("--churn-rounds", type=int, default=2)
    parser.add_argument("--cancel-rounds", type=int, default=2)
    parser.add_argument("--report", type=Path, default=None)
    return parser.parse_args()


def compile_hostile(
    source: Path,
    output: Path,
    scenario: int,
    runtime_root: Path,
    control_path: Path,
    token: str,
    host_sentinel: Path,
    host_root_sentinel: str,
    host_root_escape: str,
    toolchain: str,
) -> None:
    for value in (
        str(output),
        str(runtime_root),
        str(control_path),
        token,
        str(host_sentinel),
        host_root_sentinel,
        host_root_escape,
    ):
        if any(character in value for character in ('"', "\\", "\n", "\r")):
            raise HostileError("hostile fixture path/token contains an unsafe character")
    command = [
        toolchain,
        "-static",
        "-no-pie",
        "-O2",
        "-std=c11",
        "-Wall",
        "-Wextra",
        "-o",
        str(output),
        str(source),
        f"-DROOK_SCENARIO={scenario}",
        f'-DROOK_CONTROL_PATH="{control_path}"',
        f'-DROOK_CONTROL_TOKEN="{token}"',
        f'-DROOK_HOST_SENTINEL_PATH="{host_sentinel}"',
        f'-DROOK_HOST_ROOT_SENTINEL_PATH="{host_root_sentinel}"',
        f'-DROOK_HOST_ROOT_ESCAPE_PATH="{host_root_escape}"',
        f'-DROOK_RUNTIME_ROOT="{runtime_root}"',
    ]
    try:
        completed = subprocess.run(
            command,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            timeout=COMPILE_TIMEOUT,
            check=False,
        )
    except Exception as exc:
        raise HostileError(f"cannot run C compiler: {exc}") from exc
    if completed.returncode != 0:
        detail = sq.bounded_text(completed.stdout.decode("utf-8", errors="replace"), 2048)
        raise HostileError(
            f"hostile fixture compilation failed for scenario {scenario}"
            + (f": {detail}" if detail else "")
        )
    os.chmod(output, 0o755)
    if not sq.is_static_elf(output):
        raise HostileError(f"compiled hostile fixture {output.name} is not static ELF")


def parse_hostile_stdout(text: str) -> tuple[dict[str, dict] | None, str | None]:
    seen: dict[str, dict] = {}
    for line in text.splitlines():
        if not line.startswith("rook-hostile-check "):
            return None, f"unexpected hostile output line: {sq.bounded_text(line, 120)}"
        parts = line.split(" ", 3)
        if len(parts) < 3:
            return None, "malformed hostile check line"
        name = parts[1]
        status = parts[2]
        detail = parts[3] if len(parts) > 3 else ""
        if name not in EXPECTED:
            return None, f"unknown hostile check {name}"
        if name in seen:
            return None, f"duplicate hostile check {name}"
        seen[name] = {"status": status, "detail": sq.bounded_text(detail, 240)}
    missing = sorted(set(EXPECTED) - set(seen))
    if missing:
        return None, "missing hostile checks: " + ", ".join(missing)
    mismatches = []
    for name, expected in EXPECTED.items():
        if seen[name]["status"] != expected:
            mismatches.append(f"{name}={seen[name]['status']}({seen[name]['detail']})")
    if mismatches:
        return seen, "hostile checks mismatched: " + "; ".join(mismatches[:8])
    return seen, None


def run_helper_once(helper: Path, request: bytes, deadline: float, cancel_on_marker: bool = False) -> dict:
    return sq.run_helper(helper, request, deadline, cancel_on_marker=cancel_on_marker)


def refusal_of(run: dict) -> tuple[dict | None, str | None]:
    if run["exit_code"] != sq.REFUSAL_EXIT_CODE:
        return None, None
    text = run["stderr_bytes"].decode("utf-8", errors="replace")
    refusal, error = sq.parse_refusal(text)
    if refusal is not None and run["stdout_bytes"]:
        return None, "helper refusal unexpectedly wrote to stdout"
    return refusal, error


def write_report(report_path: Path, report: dict) -> None:
    report_path.parent.mkdir(parents=True, exist_ok=True)
    report["generatedAt"] = utc_now()
    report_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")


def main() -> int:
    args = parse_args()
    repo = args.repo_root.resolve()
    report_path = args.report or repo / "artifacts" / "sandbox-hostile.json"
    report: dict = {
        "schema": SCHEMA,
        "outcome": "failed",
        "checks": {},
        "battery": {},
        "stress": {},
    }
    started = time.monotonic()
    workspace: Path | None = None
    helper_pids: list[int] = []
    try:
        if (
            args.flood_rounds < 1
            or args.parallel < 1
            or args.timeout_rounds < 1
            or args.churn_rounds < 1
            or args.cancel_rounds < 1
        ):
            raise HostileError("round and parallel counts must be positive")
        cgroup_path, cgroup_parent, cgroup_error = sq.parse_cgroup_parent()
        if cgroup_parent is None or cgroup_path is None:
            report["checks"]["cgroup_parent"] = {
                "status": "fail",
                "detail": cgroup_error or "unavailable",
            }
            raise HostileError(cgroup_error or "cgroup parent is unavailable")
        report["host"] = {
            "cgroup_path": cgroup_path,
            "cgroup_parent": cgroup_parent,
            "controllers": sq.read_cgroup_controllers(cgroup_parent),
        }
        controls = {"nat": None}
        helper_path, built, build_detail = sq.locate_or_build_helper(
            repo, args.helper, not args.no_build, controls
        )
        report["helper"] = {
            "path": str(helper_path),
            "sha256": sq.sha256_file(helper_path),
            "size_bytes": helper_path.stat().st_size,
            "built": built,
            "build_detail": build_detail,
        }
        report["checks"]["native_helper"] = {"status": "pass", "detail": str(helper_path)}

        source = repo / "tools" / "rook-sandbox" / "qualification" / "hostile_guest.c"
        if not source.is_file():
            raise HostileError(f"hostile fixture source is missing: {source}")
        toolchain = shutil.which("cc") or shutil.which("gcc") or shutil.which("clang")
        if toolchain is None:
            raise HostileError("C compiler (cc) is unavailable")

        work_root = Path(os.environ.get("ROOK_HOSTILE_WORK_ROOT", "/var/tmp"))
        if not work_root.is_absolute() or not work_root.is_dir():
            raise HostileError("hostile work root must be an existing absolute directory")
        if os.path.realpath(work_root) in ("/tmp", "/proc", "/sys", "/run"):
            raise HostileError("hostile work root must not be a helper staging path")
        workspace = Path(tempfile.mkdtemp(prefix="rook-sandbox-hostile-", dir=str(work_root)))
        runtime_root = workspace / "runtime"
        runtime_root.mkdir(mode=0o700)
        token = secrets.token_hex(16)
        control_path = runtime_root / "control.txt"
        control_path.write_text(token, encoding="utf-8")
        os.chmod(control_path, 0o600)
        host_sentinel = workspace / "host-sentinel"
        host_sentinel.write_text(secrets.token_hex(16), encoding="utf-8")
        os.chmod(host_sentinel, 0o600)
        sentinel_before = host_sentinel.read_bytes()
        sentinel_digest = hashlib.sha256(sentinel_before).hexdigest()
        host_escape = workspace / "host-escape"

        hostile = runtime_root / "hostile-guest"
        flood = runtime_root / "hostile-flood"
        hold = runtime_root / "hostile-hold"
        churn = runtime_root / "hostile-churn"
        compile_hostile(
            source, hostile, 0, runtime_root, control_path, token,
            host_sentinel, "/proc/1/root" + str(host_sentinel), "/proc/1/root" + str(host_escape),
            toolchain,
        )
        compile_hostile(
            source, flood, 1, runtime_root, control_path, token,
            host_sentinel, "/proc/1/root" + str(host_sentinel), "/proc/1/root" + str(host_escape),
            toolchain,
        )
        compile_hostile(
            source, hold, 2, runtime_root, control_path, token,
            host_sentinel, "/proc/1/root" + str(host_sentinel), "/proc/1/root" + str(host_escape),
            toolchain,
        )
        compile_hostile(
            source, churn, 3, runtime_root, control_path, token,
            host_sentinel, "/proc/1/root" + str(host_sentinel), "/proc/1/root" + str(host_escape),
            toolchain,
        )
        report["checks"]["hostile_build"] = {
            "status": "pass",
            "detail": "static hostile battery, flood, hold and churn fixtures compiled",
        }

        cgroup_before = sq.snapshot_cgroup_entries(cgroup_parent)
        main_request = sq.encode_request(
            str(hostile), str(runtime_root), cgroup_parent,
            int(sq.PRODUCTION_LIMITS["wall_time_millis"]),
        )
        report["request"] = {
            "battery_bytes": len(main_request),
            "battery_sha256": hashlib.sha256(main_request).hexdigest(),
        }
        run = run_helper_once(helper_path, main_request, MAIN_DEADLINE)
        helper_pids.append(run["pid"])
        report["battery"]["durationMs"] = run["duration_ms"]
        report["battery"]["exitCode"] = run["exit_code"]
        report["battery"]["processGroupClean"] = run["process_group_clean"]
        refusal, refusal_error = refusal_of(run)
        if refusal is not None:
            report["battery"]["refusal"] = refusal
            if refusal["code"] == "sandbox.unavailable":
                report["outcome"] = "unavailable"
                report["checks"]["helper_execution"] = {
                    "status": "unavailable",
                    "detail": f"{refusal['reason']}: {refusal['detail']}",
                }
                report["durationMs"] = int((time.monotonic() - started) * 1000)
                write_report(report_path, report)
                print(f"sandbox hostile: unavailable ({refusal['reason']}: {refusal['detail']})")
                return 3
            raise HostileError(f"helper refused hostile request: {refusal['code']} {refusal['detail']}")
        if run["timed_out"]:
            raise HostileError("hostile battery exceeded the parent deadline")
        try:
            text = run["stdout_bytes"].decode("utf-8")
        except UnicodeError as exc:
            raise HostileError("hostile battery stdout is not valid UTF-8") from exc
        battery_checks, parse_error = parse_hostile_stdout(text)
        report["battery"]["checks"] = battery_checks or {}
        report["battery"]["stdout"] = text[:8192]
        if run["exit_code"] != 0:
            detail = parse_error or f"failed checks: {battery_checks}"
            raise HostileError(
                f"hostile battery exited {run['exit_code']}: {sq.bounded_text(detail, 1024)}"
            )
        if parse_error is not None:
            raise HostileError(parse_error)
        report["checks"]["escape_battery"] = {
            "status": "pass",
            "detail": f"{len(battery_checks)} hostile checks held",
        }
        if not run["process_group_clean"]:
            raise HostileError("hostile battery left the helper process group alive")

        if host_sentinel.read_bytes() != sentinel_before:
            raise HostileError("host sentinel was modified during hostile battery")
        if host_escape.exists():
            raise HostileError("host escape file was created outside the private root")
        if control_path.read_text(encoding="utf-8") != token:
            raise HostileError("control token was modified during hostile battery")
        report["checks"]["host_canaries"] = {
            "status": "pass",
            "detail": f"sentinels and control unchanged sha256={sentinel_digest[:16]}",
        }

        flood_request = sq.encode_request(
            str(flood), str(runtime_root), cgroup_parent, FLOOD_WALL_MILLIS
        )
        flood_rounds = []
        for round_index in range(args.flood_rounds):
            def run_flood(_: int) -> dict:
                return run_helper_once(helper_path, flood_request, 15.0)

            with concurrent.futures.ThreadPoolExecutor(max_workers=args.parallel) as pool:
                runs = list(pool.map(run_flood, range(args.parallel)))
            for run_item in runs:
                helper_pids.append(run_item["pid"])
                if run_item["exit_code"] != 0 or run_item["timed_out"]:
                    raise HostileError(
                        f"flood round {round_index} failed: exit={run_item['exit_code']} timeout={run_item['timed_out']}"
                    )
                if not run_item["process_group_clean"]:
                    raise HostileError(f"flood round {round_index} left a process group alive")
                if len(run_item["stdout_bytes"]) > CAPTURE_LIMIT or not run_item["stdout_truncated"]:
                    raise HostileError(f"flood round {round_index} did not hit the bounded output cap")
            flood_rounds.append({
                "round": round_index,
                "workers": args.parallel,
                "exitCodes": [item["exit_code"] for item in runs],
                "capturedBytes": [len(item["stdout_bytes"]) for item in runs],
                "truncated": [item["stdout_truncated"] for item in runs],
                "durationMs": [item["duration_ms"] for item in runs],
            })
        report["stress"]["flood"] = flood_rounds
        report["checks"]["output_flood"] = {
            "status": "pass",
            "detail": f"{args.flood_rounds} rounds x {args.parallel} concurrent hostile floods bounded",
        }

        hold_request = sq.encode_request(
            str(hold), str(runtime_root), cgroup_parent, HOLD_WALL_MILLIS
        )
        timeout_rounds = []
        for round_index in range(args.timeout_rounds):
            run_item = run_helper_once(helper_path, hold_request, 0.8)
            helper_pids.append(run_item["pid"])
            if not run_item["timed_out"]:
                raise HostileError(f"timeout round {round_index} did not time out")
            if not run_item["process_group_clean"]:
                raise HostileError(f"timeout round {round_index} left a process group alive")
            timeout_rounds.append({
                "round": round_index,
                "exitCode": run_item["exit_code"],
                "timedOut": run_item["timed_out"],
                "durationMs": run_item["duration_ms"],
                "processGroupClean": run_item["process_group_clean"],
            })
        report["stress"]["timeout"] = timeout_rounds
        report["checks"]["timeout_kill"] = {
            "status": "pass",
            "detail": f"{args.timeout_rounds} runaway rounds killed and reaped",
        }

        churn_request = sq.encode_request(
            str(churn), str(runtime_root), cgroup_parent, HOLD_WALL_MILLIS
        )
        churn_rounds = []
        for round_index in range(args.churn_rounds):
            run_item = run_helper_once(helper_path, churn_request, 0.8)
            helper_pids.append(run_item["pid"])
            if not run_item["timed_out"]:
                raise HostileError(f"churn round {round_index} did not time out")
            if not run_item["process_group_clean"]:
                raise HostileError(f"churn round {round_index} left a process group alive")
            if CHURN_ACTIVE_MARKER not in run_item["stdout_bytes"]:
                raise HostileError(
                    f"churn round {round_index} did not reach active filesystem churn"
                )
            churn_rounds.append({
                "round": round_index,
                "exitCode": run_item["exit_code"],
                "timedOut": run_item["timed_out"],
                "durationMs": run_item["duration_ms"],
                "processGroupClean": run_item["process_group_clean"],
                "activeMarker": True,
            })
        report["stress"]["churn"] = churn_rounds
        report["checks"]["churn_kill"] = {
            "status": "pass",
            "detail": f"{args.churn_rounds} filesystem-churn rounds killed and reaped",
        }

        cancel_rounds = []
        for round_index in range(args.cancel_rounds):
            run_item = run_helper_once(helper_path, hold_request, 5.0, cancel_on_marker=True)
            helper_pids.append(run_item["pid"])
            if not run_item["cancelled"] or not run_item["marker_seen"]:
                raise HostileError(f"cancel round {round_index} did not observe started marker/cancel")
            if not run_item["process_group_clean"]:
                raise HostileError(f"cancel round {round_index} left a process group alive")
            cancel_rounds.append({
                "round": round_index,
                "cancelled": run_item["cancelled"],
                "markerSeen": run_item["marker_seen"],
                "exitCode": run_item["exit_code"],
                "processGroupClean": run_item["process_group_clean"],
            })
        report["stress"]["cancel"] = cancel_rounds
        report["checks"]["cancel_kill"] = {
            "status": "pass",
            "detail": f"{args.cancel_rounds} runaway cancel rounds killed and reaped",
        }

        if (
            host_sentinel.read_bytes() != sentinel_before
            or host_escape.exists()
            or control_path.read_text(encoding="utf-8") != token
        ):
            raise HostileError("host canary changed during stress rounds")
        leftovers = sq.cleanup_own_cgroups(cgroup_parent, helper_pids)
        if leftovers:
            raise HostileError("cgroup leftovers: " + ", ".join(leftovers[:8]))
        cgroup_after = sq.snapshot_cgroup_entries(cgroup_parent)
        if cgroup_before is not None and cgroup_after is not None:
            new_entries = sorted(set(cgroup_after) - set(cgroup_before))
            if new_entries:
                raise HostileError("new cgroup entries after hostile runs: " + ", ".join(new_entries[:8]))
        report["checks"]["cgroup_cleanup"] = {
            "status": "pass",
            "detail": "no helper cgroups or process groups left",
        }
        report["outcome"] = "qualified"
        report["qualified"] = True
        report["durationMs"] = int((time.monotonic() - started) * 1000)
        write_report(report_path, report)
        print(
            f"sandbox hostile: qualified ({len(battery_checks)} attack checks, "
            f"{args.flood_rounds}x{args.parallel} floods, "
            f"{args.timeout_rounds} timeout kills, "
            f"{args.churn_rounds} churn kills, {args.cancel_rounds} cancel kills)"
        )
        return 0
    except (HostileError, sq.HarnessError, sq.PreflightUnavailable) as exc:
        report["outcome"] = "failed"
        report["error"] = sq.bounded_text(str(exc), 1024)
        report["durationMs"] = int((time.monotonic() - started) * 1000)
        try:
            write_report(report_path, report)
        except OSError:
            pass
        print(f"sandbox hostile: failed: {report['error']}", file=sys.stderr)
        return 1
    except Exception as exc:  # noqa: BLE001
        report["outcome"] = "failed"
        report["error"] = sq.bounded_text(
            f"internal hostile error: {type(exc).__name__}: {exc}", 1024
        )
        report["durationMs"] = int((time.monotonic() - started) * 1000)
        try:
            write_report(report_path, report)
        except OSError:
            pass
        print(f"sandbox hostile: {report['error']}", file=sys.stderr)
        return 1
    finally:
        try:
            cgroup_parent = locals().get("cgroup_parent")
            if isinstance(cgroup_parent, str) and helper_pids:
                sq.cleanup_own_cgroups(cgroup_parent, helper_pids)
        except Exception:  # noqa: BLE001
            pass
        if workspace is not None:
            try:
                shutil.rmtree(workspace, ignore_errors=True)
            except OSError:
                pass


if __name__ == "__main__":
    sys.exit(main())
