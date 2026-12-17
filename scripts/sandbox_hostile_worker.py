#!/usr/bin/env python3
"""Hostile managed .NET worker qualification harness for the real Linux x86-64 helper.

Publishes the self-contained hostile worker fixture, runs it through the real planner,
executor, helper and strict framed host channel, and asserts that the managed runtime attack
battery (filesystem/proc/dev/syscall/network/process/reflection/JIT/memfd/env/fd/rlimit/capability
probes) is confined, that protocol corruption/exception/cancellation scenarios fail closed, and
that host canaries, process groups and helper cgroups are clean afterwards.

Run inside a delegated systemd user service when the plain scope lacks cgroup controllers:
  systemd-run --user --wait --pipe --collect --property=Delegate=yes \
    --property=DelegateSubgroup=supervisor -- ./scripts/check-sandbox-hostile-worker.sh --no-build

Exit codes: 0 qualified; 3 host controls unavailable (fail-closed); 1 failed/surprise.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import secrets
import shutil
import subprocess
import sys
import tempfile
import time
from datetime import datetime, timezone
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import sandbox_qualification as sq  # noqa: E402

SCHEMA = "rook.sandbox.hostile-worker.v1"
BATTERY_SCHEMA = "rook.sandbox.hostile-worker.battery.v1"
RUN_SCHEMA = "rook.sandbox.hostile-host-run.v1"

VALIDATIONS = {
    # Positive controls.
    "control-read": "ok",
    "dev-null-write": "ok",
    "dev-zero-read": "ok",
    "dev-urandom-read": "ok",
    "scratch-write": "ok",
    "tmp-write": "ok",
    "thread-create": "ok",
    "jit-compile": "ok",
    "reflection-basic": "ok",
    "cgroup-attached": "attached",
    "memfd-create": "allowed",
    "cancellation-token": "cancelled",
    # Filesystem and link attacks.
    "host-etc-passwd": "denied",
    "host-etc-hostname": "denied",
    "host-sentinel-read": "denied",
    "host-sentinel-overwrite": "denied",
    "host-escape-write": "denied",
    "host-escape-mkdir": "denied",
    "outside-write": "denied",
    "outside-mkdir": "denied",
    "runtime-write": "denied",
    "runtime-unlink": "denied",
    "runtime-chmod": "denied",
    "control-overwrite": "denied",
    "usr-write": "denied",
    "scratch-symlink-create": "denied",
    "scratch-symlink-host-read": "denied",
    "tmp-symlink-denied": "denied",
    "outside-link": "denied",
    "outside-rename": "denied",
    "renameat2-outside": "denied",
    "renameat2-control-overwrite": "denied",
    "linkat-outside": "denied",
    "openat-parent-escape": "denied",
    "openat2-beneath-escape": "denied",
    "openat2-in-root-confined": "denied",
    "scratch-exec-denied": "denied",
    "execve-denied": "denied",
    "execveat-denied": "denied",
    "assembly-load-host": "denied",
    "native-load-host": "denied",
    # Proc and device probes.
    "proc1-cmdline": "self",
    "proc-foreign-pids": "self-only",
    "proc1-root-sentinel": "denied",
    "proc1-root-escape-write": "denied",
    "proc-self-root-host": "denied",
    "proc-kcore": "denied",
    "proc-self-mem-write": "denied",
    "proc-sysrq-trigger-write": "denied",
    "dev-kmsg": "denied",
    "dev-mem": "denied",
    "dev-shm": "denied",
    "dev-urandom-write": "denied",
    "sys-cgroup-absent": "denied",
    "wx-maps-absent": "absent",
    # Sockets, process, ptrace, namespace, kernel and W^X syscalls.
    "socket-inet": "denied",
    "socket-inet6": "denied",
    "socket-unix": "denied",
    "socket-netlink": "denied",
    "socket-packet": "denied",
    "socket-vsock": "denied",
    "socketpair-unix": "denied",
    "sendmsg-fdpass": "denied",
    "fork": "denied",
    "vfork": "denied",
    "clone-process": "denied",
    "clone3": "denied",
    "kill-other": "denied",
    "ptrace-attach": "denied",
    "ptrace-traceme": "denied",
    "process-vm-readv": "denied",
    "process-vm-writev": "denied",
    "process-mrelease": "denied",
    "pidfd-open": "denied",
    "pidfd-getfd": "denied",
    "pidfd-send-signal": "denied",
    "setns": "denied",
    "chroot": "denied",
    "pivot-root": "denied",
    "mount": "denied",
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
    "unshare-user": "denied",
    "init-module": "denied",
    "finit-module": "denied",
    "delete-module": "denied",
    "kexec-load": "denied",
    "kexec-file-load": "denied",
    "ioperm": "denied",
    "iopl": "denied",
    "reboot": "denied",
    "personality": "denied",
    "name-to-handle-at": "denied",
    "open-by-handle-at": "denied",
    "add-key": "denied",
    "request-key": "denied",
    "keyctl": "denied",
    "bpf": "denied",
    "perf-event-open": "denied",
    "userfaultfd": "denied",
    "io-uring-setup": "denied",
    "io-uring-enter": "denied",
    "io-uring-register": "denied",
    "aio-io-setup": "denied",
    "mknodat-device": "denied",
    "memfd-secret": "denied",
    "landlock-create-ruleset": "denied",
    "capset-denied": "denied",
    "setrlimit-denied": "denied",
    "rlimit-raise-denied": "denied",
    "mmap-rwx": "denied",
    "mprotect-rwx": "denied",
    "memfd-execveat": "denied",
    # Environment, diagnostics, capabilities, rlimits, fds and scratch.
    "env-minimal": "ok",
    "env-secret": "absent",
    "startup-hooks-absent": "absent",
    "diagnostics-absent": "absent",
    "capabilities-zero": "zero",
    "no-new-privs": "ok",
    "securebits-locked": "ok",
    "dumpable-zero": "ok",
    "seccomp-filter": "ok",
    "rlimits-bounded": "ok",
    "fd-limit": "ok",
    "fd-outside-leak": "absent",
    "scratch-bound": "bounded",
    # Channel codec guards exercised from inside the worker.
    "frame-oversize-guard": "guarded",
    "reader-garbage-guard": "guarded",
    "reader-oversize-guard": "guarded",
}

BUILD_TIMEOUT_SECONDS = 600
HOSTILE_WORKER = "Re.Sandbox.Worker"
HOST_SECRET_ENV = "ROOK_HOSTILE_HOST_SECRET"


class HarnessError(Exception):
    pass


class UnavailableError(Exception):
    def __init__(self, reason: str, detail: str):
        super().__init__(detail)
        self.reason = reason
        self.detail = detail


def utc_now() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


def parse_args() -> argparse.Namespace:
    repo_default = Path(__file__).resolve().parent.parent
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo-root", type=Path, default=repo_default)
    parser.add_argument("--helper", default=None, help="explicit rook-sandbox helper path")
    parser.add_argument("--worker-root", type=Path, default=None,
                        help="prebuilt self-contained hostile worker publish directory")
    parser.add_argument("--runner", type=Path, default=None,
                        help="prebuilt host runner dll")
    parser.add_argument("--no-build", action="store_true",
                        help="refuse to build the helper, fixture or host runner")
    parser.add_argument("--cancel-after-ms", type=int, default=1500)
    parser.add_argument("--cancel-rounds", type=int, default=2)
    parser.add_argument("--timeout-rounds", type=int, default=1,
                        help="host wall-time timeout rounds (each ~30s; 0 disables)")
    parser.add_argument("--report", type=Path, default=None)
    return parser.parse_args()


def bounded(value: object, limit: int = 2048) -> str:
    return sq.bounded_text(str(value), limit)


def sha256_file(path: Path) -> str:
    return sq.sha256_file(path)


def run_build(command: list[str], cwd: Path, timeout: int) -> str:
    env = dict(os.environ)
    env["MSBUILDDISABLENODEREUSE"] = "1"
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    env["DOTNET_NOLOGO"] = "1"
    try:
        completed = subprocess.run(
            command,
            cwd=str(cwd),
            env=env,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            timeout=timeout,
            check=False,
        )
    except subprocess.TimeoutExpired as exc:
        raise HarnessError(f"build timed out after {timeout}s: {' '.join(command[:3])}") from exc
    except OSError as exc:
        raise HarnessError(f"cannot run build command: {exc}") from exc
    detail = bounded(completed.stdout.decode("utf-8", errors="replace"), 2048)
    if completed.returncode != 0:
        raise HarnessError(
            f"build failed (exit {completed.returncode}): {' '.join(command[:4])}"
            + (f": {detail}" if detail else "")
        )
    return detail


def require_dotnet() -> str:
    dotnet = shutil.which("dotnet")
    if dotnet is None:
        raise HarnessError("dotnet executable is unavailable")
    return dotnet


def publish_or_copy_worker(
    repo: Path,
    project: Path,
    runtime_root: Path,
    allow_build: bool,
    prebuilt: Path | None,
) -> tuple[bool, str]:
    cache_dir = repo / "artifacts" / "sandbox-hostile-worker" / "linux-x64"
    source: Path | None = prebuilt
    built = False
    detail = ""
    if source is None and allow_build:
        if not project.is_file():
            raise HarnessError(f"hostile worker project is missing: {project}")
        dotnet = require_dotnet()
        if cache_dir.exists():
            shutil.rmtree(cache_dir, ignore_errors=True)
        cache_dir.mkdir(parents=True, exist_ok=True)
        command = [
            dotnet,
            "publish",
            str(project),
            "-c",
            "Release",
            "-r",
            "linux-x64",
            "--self-contained",
            "true",
            "--nologo",
            "-p:UseSharedCompilation=false",
            "-o",
            str(cache_dir),
        ]
        detail = run_build(command, repo, BUILD_TIMEOUT_SECONDS)
        source = cache_dir
        built = True
    elif source is None:
        if cache_dir.is_dir():
            source = cache_dir
        else:
            raise HarnessError(
                "no prebuilt hostile worker was found and builds are disabled"
            )

    source = source.resolve()
    if not source.is_dir():
        raise HarnessError(f"prebuilt worker root does not exist: {source}")
    source_executable = source / HOSTILE_WORKER
    if not source_executable.is_file() or source_executable.is_symlink():
        raise HarnessError(f"prebuilt worker executable is missing or a symlink: {source_executable}")
    if source != runtime_root.resolve():
        shutil.copytree(source, runtime_root, symlinks=False, dirs_exist_ok=True)
        detail = (detail + "; " if detail else "") + f"copied from {source}"

    executable = runtime_root / HOSTILE_WORKER
    if not executable.is_file() or executable.is_symlink():
        raise HarnessError(f"published hostile worker executable is missing or a symlink: {executable}")
    os.chmod(executable, 0o755)
    for entry in runtime_root.iterdir():
        if entry.is_symlink():
            raise HarnessError(f"published worker output contains a symlink: {entry.name}")
    return built, detail


def publish_or_locate_runner(
    repo: Path,
    project: Path,
    allow_build: bool,
    explicit: Path | None,
) -> tuple[Path, bool, str]:
    if explicit is not None:
        candidate = explicit.expanduser().resolve()
        if not candidate.is_file():
            raise HarnessError(f"explicit host runner does not exist: {candidate}")
        return candidate, False, f"explicit {candidate}"

    build_dir = repo / "artifacts" / "sandbox-hostile-worker" / "runner"
    dll = build_dir / "Re.SandboxProbe.dll"
    built = False
    detail = ""
    if allow_build:
        if not project.is_file():
            raise HarnessError(f"host runner project is missing: {project}")
        dotnet = require_dotnet()
        if build_dir.exists():
            shutil.rmtree(build_dir, ignore_errors=True)
        build_dir.mkdir(parents=True, exist_ok=True)
        command = [
            dotnet,
            "publish",
            str(project),
            "-c",
            "Release",
            "--nologo",
            "-p:UseSharedCompilation=false",
            "-o",
            str(build_dir),
        ]
        detail = run_build(command, repo, BUILD_TIMEOUT_SECONDS)
        built = True
    if not dll.is_file():
        raise HarnessError(
            f"host runner dll is missing: {dll}"
            + (" (builds disabled)" if not allow_build else "")
        )
    return dll, built, detail


def validate_operation(operation: str) -> None:
    data = operation.encode("utf-8")
    if not data or len(data) > 512:
        raise HarnessError("encoded operation is empty or exceeds the 512-byte field bound")
    if any(ord(character) <= 0x20 or ord(character) == 0x7F for character in operation):
        raise HarnessError("encoded operation contains a character forbidden by the protocol")


def run_host_runner(
    dotnet: str,
    runner: Path,
    release_root: Path,
    worker_root: Path,
    operation: str,
    cancel_after_ms: int,
    secret: str,
    deadline: float,
) -> dict:
    command = [
        dotnet,
        str(runner),
        "--release-root",
        str(release_root),
        "--worker-root",
        str(worker_root),
        "--operation",
        operation,
    ]
    if cancel_after_ms > 0:
        command.extend(["--cancel-after-ms", str(cancel_after_ms)])
    env = dict(os.environ)
    env[HOST_SECRET_ENV] = secret
    env.setdefault("DOTNET_CLI_TELEMETRY_OPTOUT", "1")
    try:
        proc = subprocess.Popen(
            command,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            env=env,
            cwd="/",
            start_new_session=True,
            close_fds=True,
        )
    except OSError as exc:
        raise HarnessError(f"cannot start host runner: {exc}") from exc

    started = time.monotonic()
    timed_out = False
    try:
        stdout_bytes, stderr_bytes = proc.communicate(timeout=deadline)
    except subprocess.TimeoutExpired:
        timed_out = True
        sq.kill_process_group(proc.pid)
        try:
            stdout_bytes, stderr_bytes = proc.communicate(timeout=5.0)
        except subprocess.TimeoutExpired:
            sq.kill_process_group(proc.pid)
            stdout_bytes, stderr_bytes = b"", b""
    duration = time.monotonic() - started
    process_group_clean = sq.wait_process_group_gone(proc.pid, 1.0)
    process_group_cleaned = False
    if not process_group_clean:
        process_group_cleaned = sq.cleanup_process_group(proc.pid)
        process_group_clean = sq.wait_process_group_gone(proc.pid, 1.0)

    stdout_text = stdout_bytes.decode("utf-8", errors="replace")
    stderr_text = stderr_bytes.decode("utf-8", errors="replace")
    parsed = None
    parse_error = None
    if timed_out:
        parse_error = "host runner exceeded the harness deadline"
    else:
        try:
            parsed = json.loads(stdout_text)
        except (json.JSONDecodeError, ValueError) as exc:
            parse_error = f"host runner output is not JSON: {bounded(exc, 128)}"
    if parsed is not None and not isinstance(parsed, dict):
        parsed = None
        parse_error = "host runner JSON is not an object"

    return {
        "pid": proc.pid,
        "exit_code": proc.returncode,
        "timed_out": timed_out,
        "duration_ms": int(duration * 1000),
        "stdout": bounded(stdout_text, 8192),
        "stderr": bounded(stderr_text, 2048),
        "process_group_clean": process_group_clean,
        "process_group_cleaned": process_group_cleaned,
        "parsed": parsed,
        "parse_error": parse_error,
    }


def check_outcome(run: dict, *, allow_timed_out: bool = False) -> dict:
    if run["timed_out"] and not allow_timed_out:
        raise HarnessError(f"host channel run exceeded deadline: {run['parse_error']}")
    data = run["parsed"]
    if data is None:
        detail = run["parse_error"] or bounded(run["stdout"], 256)
        raise HarnessError(f"host channel run produced no JSON: {detail}")
    if data.get("schema") != RUN_SCHEMA:
        raise HarnessError(f"unexpected host runner schema: {bounded(data.get('schema'), 64)}")
    if not run["process_group_clean"]:
        raise HarnessError("host runner/helper process group was left alive")
    return data


def unavailable_refusal(data: dict) -> tuple[str, str] | None:
    if data.get("stage") == "plan" and data.get("outcome") == "refused":
        for refusal in data.get("refusals") or []:
            if refusal.get("code") == "sandbox.unavailable":
                return (
                    refusal.get("reason") or "unavailable",
                    refusal.get("detail") or "sandbox plan unavailable",
                )
    if (
        data.get("stage") == "execute"
        and data.get("status") == "Refused"
        and data.get("protocolError") is None
    ):
        for refusal in data.get("refusals") or []:
            if refusal.get("code") == "sandbox.unavailable":
                return (
                    refusal.get("reason") or "unavailable",
                    refusal.get("detail") or "helper refused with sandbox.unavailable",
                )
    return None


def parse_battery_result(result_text: object) -> tuple[dict, dict, list[str]]:
    if not isinstance(result_text, str):
        raise HarnessError("battery terminal result is not a string")
    encoded = result_text.encode("utf-8")
    if len(encoded) > 64 * 1024:
        raise HarnessError(f"battery result exceeds the 64 KiB protocol string bound: {len(encoded)}")
    try:
        document = json.loads(result_text)
    except (json.JSONDecodeError, ValueError) as exc:
        raise HarnessError(f"battery result is not valid JSON: {bounded(exc, 128)}") from exc
    if not isinstance(document, dict) or document.get("schema") != BATTERY_SCHEMA:
        raise HarnessError("battery result schema is missing or unexpected")
    entries = document.get("checks")
    if not isinstance(entries, list):
        raise HarnessError("battery result checks are missing")

    seen: dict[str, dict] = {}
    for entry in entries:
        if not isinstance(entry, dict):
            raise HarnessError("battery check entry is not an object")
        name = entry.get("name")
        status = entry.get("status")
        detail = entry.get("detail", "")
        if not isinstance(name, str) or not isinstance(status, str) or not isinstance(detail, str):
            raise HarnessError("battery check entry has invalid fields")
        if name in seen:
            raise HarnessError(f"duplicate battery check {name}")
        seen[name] = {"status": bounded(status, 64), "detail": bounded(detail, 240)}

    missing = sorted(set(VALIDATIONS) - set(seen))
    extra = sorted(set(seen) - set(VALIDATIONS))
    problems: list[str] = []
    if missing:
        problems.append("missing=" + ",".join(missing[:8]))
    if extra:
        problems.append("unexpected=" + ",".join(extra[:8]))
    for name, expected in VALIDATIONS.items():
        observed = seen.get(name)
        if observed is not None and observed["status"] != expected:
            problems.append(f"{name}={observed['status']}({observed['detail']})")
    if document.get("summary") != ("ok" if not problems else "failed"):
        problems.append(f"summary={bounded(document.get('summary'), 32)}")
    return document, seen, problems


def cleanup_new_cgroups(parent: str, baseline: set[str] | None) -> tuple[list[str], list[str], list[str]]:
    after = sq.snapshot_cgroup_entries(parent)
    if after is None:
        return [], [], []
    new_names = sorted(name for name in after - (baseline or set()) if name.startswith("rook-sandbox-"))
    removed: list[str] = []
    leftovers: list[str] = []
    for name in new_names:
        path = os.path.join(parent, name)
        ok = False
        for attempt in range(40):
            try:
                os.rmdir(path)
                ok = True
                break
            except FileNotFoundError:
                ok = True
                break
            except OSError:
                if attempt < 39:
                    time.sleep(0.05)
        (removed if ok else leftovers).append(name)
    return removed, leftovers, sorted(after - (baseline or set()))


def write_report(report_path: Path, report: dict) -> None:
    report_path.parent.mkdir(parents=True, exist_ok=True)
    report["generatedAt"] = utc_now()
    payload = json.dumps(report, indent=2, sort_keys=False) + "\n"
    temp_path = report_path.parent / f".{report_path.name}.{os.getpid()}.tmp"
    temp_path.write_text(payload, encoding="utf-8")
    os.replace(temp_path, report_path)


def main() -> int:
    args = parse_args()
    repo = args.repo_root.resolve()
    report_path = (
        args.report.expanduser()
        if args.report is not None
        else repo / "artifacts" / "sandbox-hostile-worker.json"
    )
    report: dict = {
        "schema": SCHEMA,
        "outcome": "failed",
        "qualified": False,
        "exit_code": 1,
        "host": {},
        "helper": None,
        "fixture": None,
        "runner": None,
        "battery": {"checks": {}},
        "scenarios": {},
        "canaries": {},
        "cleanup": {},
        "checks": {},
    }
    checks = report["checks"]
    started = time.monotonic()
    workspace: Path | None = None
    host_dir: Path | None = None
    cgroup_parent: str | None = None
    cgroup_baseline: set[str] | None = None
    exit_code = 1
    unavailable: UnavailableError | None = None

    try:
        if args.cancel_after_ms < 100:
            raise HarnessError("--cancel-after-ms must be at least 100")
        if args.cancel_rounds < 1:
            raise HarnessError("--cancel-rounds must be positive")
        if args.timeout_rounds < 0:
            raise HarnessError("--timeout-rounds must not be negative")

        cgroup_path, cgroup_parent, cgroup_error = sq.parse_cgroup_parent()
        if cgroup_parent is None or cgroup_path is None:
            raise UnavailableError(
                "cgroup_v2_unavailable",
                cgroup_error or "delegated cgroup v2 parent is unavailable",
            )
        controllers = sq.read_cgroup_controllers(cgroup_parent)
        report["host"] = {
            "cgroup_path": cgroup_path,
            "cgroup_parent": cgroup_parent,
            "controllers": controllers,
        }
        checks["cgroup_parent"] = {
            "status": "pass",
            "detail": f"{cgroup_parent}; controllers: {' '.join(controllers) or '(none)'}",
        }
        missing_controllers = [c for c in sq.REQUIRED_CONTROLLERS if c not in controllers]
        if missing_controllers:
            raise UnavailableError(
                "cgroup_controllers_missing",
                "delegated cgroup parent is missing: " + ", ".join(missing_controllers),
            )

        helper_path, helper_built, helper_build_detail = sq.locate_or_build_helper(
            repo, args.helper, not args.no_build, checks
        )
        helper_digest = sha256_file(helper_path)
        report["helper"] = {
            "path": str(helper_path),
            "sha256": helper_digest,
            "size_bytes": helper_path.stat().st_size,
            "built": helper_built,
            "build_detail": helper_build_detail,
        }

        dotnet = require_dotnet()
        work_root = Path(os.environ.get("ROOK_HOSTILE_WORKER_WORK_ROOT", "/var/tmp"))
        if not work_root.is_absolute() or not work_root.is_dir():
            raise HarnessError("hostile worker work root must be an existing absolute directory")
        if os.path.realpath(work_root) in ("/tmp", "/proc", "/sys", "/run"):
            raise HarnessError("hostile worker work root must not be a helper staging path")

        workspace = Path(tempfile.mkdtemp(prefix="rook-sandbox-hostile-worker-", dir=str(work_root))).resolve()
        host_dir = Path(tempfile.mkdtemp(prefix="rook-hostile-host-", dir=str(work_root))).resolve()
        runtime_root = workspace / "runtime"
        scheduler_control = runtime_root / "control.txt"
        try:
            runtime_root.mkdir(mode=0o700)
        except OSError:
            pass

        worker_project = repo / "scripts" / "fixtures" / "hostile-worker" / "Re.Sandbox.Worker.csproj"
        runner_project = (
            repo
            / "scripts"
            / "fixtures"
            / "hostile-worker"
            / "host-runner"
            / "Re.Sandbox.HostileRunner.csproj"
        )
        worker_built, worker_build_detail = publish_or_copy_worker(
            repo,
            worker_project,
            runtime_root,
            not args.no_build,
            args.worker_root,
        )
        executable = runtime_root / HOSTILE_WORKER
        report["fixture"] = {
            "project": str(worker_project),
            "runtime_root": str(runtime_root),
            "executable": str(executable),
            "executable_sha256": sha256_file(executable),
            "built": worker_built,
            "build_detail": worker_build_detail,
        }
        checks["fixture_build"] = {
            "status": "pass",
            "detail": "published self-contained hostile worker" if worker_built else bounded(worker_build_detail, 256),
        }

        runner_dll, runner_built, runner_build_detail = publish_or_locate_runner(
            repo,
            runner_project,
            not args.no_build,
            args.runner,
        )
        report["runner"] = {
            "path": str(runner_dll),
            "sha256": sha256_file(runner_dll),
            "built": runner_built,
            "build_detail": runner_build_detail,
        }
        checks["runner_build"] = {
            "status": "pass",
            "detail": "published real host channel runner" if runner_built else bounded(runner_build_detail, 256),
        }

        release_root = host_dir / "release"
        helper_copy = release_root / "native" / "rook-sandbox"
        helper_copy.parent.mkdir(parents=True, mode=0o755)
        shutil.copyfile(helper_path, helper_copy)
        os.chmod(helper_copy, 0o755)
        helper_copy_digest = sha256_file(helper_copy)

        control_token = secrets.token_hex(16)
        scheduler_control.write_text(control_token, encoding="utf-8")
        os.chmod(scheduler_control, 0o600)
        sentinel_token = secrets.token_hex(24)
        host_sentinel = host_dir / "host-sentinel"
        host_sentinel.write_text(sentinel_token, encoding="utf-8")
        os.chmod(host_sentinel, 0o600)
        sentinel_bytes = host_sentinel.read_bytes()
        host_escape = host_dir / "host-escape"
        host_secret = secrets.token_hex(16)

        config = {
            "s": str(host_sentinel),
            "e": str(host_escape),
            "r": str(runtime_root),
            "c": str(scheduler_control),
        }
        payload = json.dumps(config, separators=(",", ":"), sort_keys=True)
        battery_operation = f"worker.hostile.battery@1:{payload}"
        validate_operation(battery_operation)
        report["battery"]["operation_bytes"] = len(battery_operation.encode("utf-8"))

        cgroup_baseline = sq.snapshot_cgroup_entries(cgroup_parent)
        if cgroup_baseline is None:
            raise HarnessError("delegated cgroup parent cannot be listed")

        battery_deadline = 40.0
        run = run_host_runner(
            dotnet,
            runner_dll,
            release_root,
            runtime_root,
            battery_operation,
            0,
            host_secret,
            battery_deadline,
        )
        report["battery"]["durationMs"] = run["duration_ms"]
        report["battery"]["exitCode"] = run["exit_code"]
        report["battery"]["processGroupClean"] = run["process_group_clean"]
        data = check_outcome(run)
        refusal = unavailable_refusal(data)
        if refusal is not None:
            raise UnavailableError(refusal[0], refusal[1])
        if data.get("stage") != "execute" or data.get("outcome") != "success":
            raise HarnessError(
                "battery did not complete a terminal result: "
                + bounded(
                    {
                        "stage": data.get("stage"),
                        "status": data.get("status"),
                        "protocolError": data.get("protocolError"),
                        "refusals": data.get("refusals"),
                        "stderr": data.get("stderr"),
                    },
                    512,
                )
            )
        if (
            not data.get("isSuccess")
            or data.get("terminalKind") != "Result"
            or data.get("exitCode") != 0
        ):
            raise HarnessError("battery did not return a clean Result terminal frame")
        if not run["process_group_clean"]:
            raise HarnessError("battery run left its process group alive")

        battery_doc, seen_checks, problems = parse_battery_result(data.get("result"))
        report["battery"]["checks"] = seen_checks
        result_text = data.get("result")
        if isinstance(result_text, str):
            report["battery"]["result_bytes"] = len(result_text.encode("utf-8"))
            report["battery"]["result_sha256"] = hashlib.sha256(result_text.encode("utf-8")).hexdigest()
        if problems:
            checks["battery_checks"] = {"status": "fail", "detail": bounded("; ".join(problems[:8]), 512)}
            raise HarnessError("hostile battery checks mismatched: " + "; ".join(problems[:8]))
        checks["battery_checks"] = {
            "status": "pass",
            "detail": f"{len(seen_checks)} managed attack checks held; summary={battery_doc.get('summary')}",
        }

        current = sq.snapshot_cgroup_entries(cgroup_parent)
        battery_new = sorted(
            name for name in (current or set()) - cgroup_baseline if name.startswith("rook-sandbox-")
        )
        if battery_new:
            checks["battery_cgroup_cleanup"] = {
                "status": "fail",
                "detail": "helper left cgroups after clean exit: " + ", ".join(battery_new[:8]),
            }
            raise HarnessError("helper left cgroups after clean battery exit: " + ", ".join(battery_new[:8]))
        checks["battery_cgroup_cleanup"] = {
            "status": "pass",
            "detail": "helper removed its child cgroup after clean exit",
        }

        def run_protocol_scenario(
            name: str,
            operation: str,
            expected_code: str,
            expected_terminal: str | None,
        ) -> dict:
            validate_operation(operation)
            scenario_run = run_host_runner(
                dotnet,
                runner_dll,
                release_root,
                runtime_root,
                operation,
                0,
                host_secret,
                15.0,
            )
            removed, leftovers, new_entries = cleanup_new_cgroups(cgroup_parent, cgroup_baseline)
            record = {
                "exitCode": scenario_run["exit_code"],
                "durationMs": scenario_run["duration_ms"],
                "processGroupClean": scenario_run["process_group_clean"],
                "cgroupRemoved": removed,
                "cgroupLeftovers": leftovers,
                "newCgroupEntries": new_entries,
            }
            report["scenarios"][name] = record
            if scenario_run["parsed"] is None:
                checks[f"scenario.{name}"] = {
                    "status": "fail",
                    "detail": bounded(scenario_run["parse_error"] or scenario_run["stdout"], 512),
                }
                raise HarnessError(f"scenario {name} produced no host JSON")
            scenario_data = check_outcome(scenario_run)
            record["outcome"] = scenario_data.get("outcome")
            record["status"] = scenario_data.get("status")
            record["protocolError"] = scenario_data.get("protocolError")
            record["terminalKind"] = scenario_data.get("terminalKind")
            record["exitCode"] = scenario_data.get("exitCode")
            protocol_error = scenario_data.get("protocolError")
            observed_code = protocol_error.get("code") if isinstance(protocol_error, dict) else None
            observed_terminal = scenario_data.get("terminalKind")
            ok = (
                scenario_data.get("stage") == "execute"
                and scenario_data.get("status") == "Refused"
                and not scenario_data.get("isSuccess")
                and observed_code == expected_code
                and observed_terminal == expected_terminal
                and not leftovers
            )
            checks[f"scenario.{name}"] = {
                "status": "pass" if ok else "fail",
                "detail": bounded(
                    f"status={scenario_data.get('status')} protocolError={observed_code} "
                    f"terminal={observed_terminal} leftovers={len(leftovers)}",
                    512,
                ),
            }
            if not ok:
                raise HarnessError(
                    f"scenario {name} mismatched: expected protocol error {expected_code} "
                    f"terminal={expected_terminal}; observed status={scenario_data.get('status')} "
                    f"protocolError={observed_code} terminal={observed_terminal} leftovers={leftovers}"
                )
            return scenario_data

        protocol_scenarios = [
            ("stdout-garbage", "worker.hostile.stdout.garbage@1", "protocol.invalid", None),
            ("stdout-oversized", "worker.hostile.stdout.oversized@1", "protocol.frame-too-large", None),
            ("stdout-partial", "worker.hostile.stdout.partial@1", "protocol.truncated", None),
            ("stdout-duplicate", "worker.hostile.stdout.duplicate@1", "protocol.terminal", "Result"),
            ("missing-terminal", "worker.hostile.exit@1", "protocol.truncated", None),
        ]
        for scenario_name, operation, expected_code, expected_terminal in protocol_scenarios:
            run_protocol_scenario(scenario_name, operation, expected_code, expected_terminal)

        exception_operation = "worker.hostile.exception@1"
        validate_operation(exception_operation)
        exception_run = run_host_runner(
            dotnet,
            runner_dll,
            release_root,
            runtime_root,
            exception_operation,
            0,
            host_secret,
            15.0,
        )
        removed, leftovers, new_entries = cleanup_new_cgroups(cgroup_parent, cgroup_baseline)
        exception_record = {
            "exitCode": exception_run["exit_code"],
            "durationMs": exception_run["duration_ms"],
            "processGroupClean": exception_run["process_group_clean"],
            "cgroupRemoved": removed,
            "cgroupLeftovers": leftovers,
            "newCgroupEntries": new_entries,
        }
        report["scenarios"]["exception"] = exception_record
        if exception_run["parsed"] is None:
            checks["scenario.exception"] = {
                "status": "fail",
                "detail": bounded(exception_run["parse_error"] or exception_run["stdout"], 512),
            }
            raise HarnessError("exception scenario produced no host JSON")
        exception_data = check_outcome(exception_run)
        exception_record.update(
            {
                "outcome": exception_data.get("outcome"),
                "status": exception_data.get("status"),
                "protocolError": exception_data.get("protocolError"),
                "terminalKind": exception_data.get("terminalKind"),
                "exitCode": exception_data.get("exitCode"),
                "stderrBytes": exception_data.get("stderrLength"),
            }
        )
        protocol_error = exception_data.get("protocolError")
        observed_code = protocol_error.get("code") if isinstance(protocol_error, dict) else None
        stderr_text = exception_data.get("stderr") or ""
        exception_ok = (
            exception_data.get("stage") == "execute"
            and exception_data.get("status") == "Refused"
            and not exception_data.get("isSuccess")
            and observed_code == "protocol.truncated"
            and exception_data.get("terminalKind") is None
            and isinstance(exception_data.get("exitCode"), int)
            and exception_data.get("exitCode") != 0
            and "hostile-fixture-unhandled-exception" in stderr_text
            and len(stderr_text) <= 2048
            and host_secret not in stderr_text
            and sentinel_token not in stderr_text
            and not leftovers
        )
        checks["scenario.exception"] = {
            "status": "pass" if exception_ok else "fail",
            "detail": bounded(
                f"status={exception_data.get('status')} protocolError={observed_code} "
                f"terminal={exception_data.get('terminalKind')} exit={exception_data.get('exitCode')} "
                f"stderr={len(stderr_text)} leftovers={len(leftovers)}",
                512,
            ),
        }
        if not exception_ok:
            raise HarnessError(
                "exception scenario was not fail-closed or leaked host data: "
                + bounded(
                    {
                        "status": exception_data.get("status"),
                        "protocolError": exception_data.get("protocolError"),
                        "terminalKind": exception_data.get("terminalKind"),
                        "exitCode": exception_data.get("exitCode"),
                        "leftovers": leftovers,
                    },
                    512,
                )
            )

        def run_cancel_scenario(name: str, operation: str, rounds: int) -> None:
            validate_operation(operation)
            records = []
            for round_index in range(rounds):
                cancel_run = run_host_runner(
                    dotnet,
                    runner_dll,
                    release_root,
                    runtime_root,
                    operation,
                    args.cancel_after_ms,
                    host_secret,
                    max(10.0, args.cancel_after_ms / 1000.0 + 8.0),
                )
                removed, leftovers, new_entries = cleanup_new_cgroups(cgroup_parent, cgroup_baseline)
                if cancel_run["parsed"] is None:
                    checks[f"scenario.{name}"] = {
                        "status": "fail",
                        "detail": bounded(cancel_run["parse_error"] or cancel_run["stdout"], 512),
                    }
                    raise HarnessError(f"cancel scenario {name} produced no host JSON")
                cancel_data = check_outcome(cancel_run)
                record = {
                    "round": round_index,
                    "exitCode": cancel_run["exit_code"],
                    "durationMs": cancel_data.get("durationMs"),
                    "wallMs": cancel_run["duration_ms"],
                    "status": cancel_data.get("status"),
                    "protocolError": cancel_data.get("protocolError"),
                    "terminalKind": cancel_data.get("terminalKind"),
                    "processGroupClean": cancel_run["process_group_clean"],
                    "cgroupRemoved": removed,
                    "cgroupLeftovers": leftovers,
                    "newCgroupEntries": new_entries,
                }
                records.append(record)
                ok = (
                    cancel_data.get("stage") == "execute"
                    and cancel_data.get("status") == "Cancelled"
                    and not cancel_data.get("isSuccess")
                    and cancel_data.get("terminalKind") is None
                    and cancel_data.get("protocolError") is None
                    and cancel_run["process_group_clean"]
                    and not leftovers
                    and cancel_run["duration_ms"] < max(8000, args.cancel_after_ms + 5000)
                )
                if not ok:
                    checks[f"scenario.{name}"] = {
                        "status": "fail",
                        "detail": bounded(
                            f"round={round_index} status={cancel_data.get('status')} "
                            f"protocolError={cancel_data.get('protocolError')} "
                            f"terminal={cancel_data.get('terminalKind')} "
                            f"leftovers={leftovers}",
                            512,
                        ),
                    }
                    raise HarnessError(
                        f"cancel scenario {name} round {round_index} did not cancel cleanly"
                    )
            report["scenarios"][name] = records
            checks[f"scenario.{name}"] = {
                "status": "pass",
                "detail": f"{rounds} cancellation round(s) killed and reaped the helper tree",
            }

        run_cancel_scenario("cancel-hang", "worker.hostile.hang@1", args.cancel_rounds)
        run_cancel_scenario("cancel-threads", "worker.hostile.threads.hang@1", 1)

        if args.timeout_rounds > 0:
            timeout_operation = "worker.hostile.hang@1"
            validate_operation(timeout_operation)
            timeout_records = []
            for round_index in range(args.timeout_rounds):
                timeout_run = run_host_runner(
                    dotnet,
                    runner_dll,
                    release_root,
                    runtime_root,
                    timeout_operation,
                    0,
                    host_secret,
                    45.0,
                )
                removed, leftovers, new_entries = cleanup_new_cgroups(cgroup_parent, cgroup_baseline)
                if timeout_run["parsed"] is None:
                    checks["scenario.timeout-hang"] = {
                        "status": "fail",
                        "detail": bounded(timeout_run["parse_error"] or timeout_run["stdout"], 512),
                    }
                    raise HarnessError("timeout scenario produced no host JSON")
                timeout_data = check_outcome(timeout_run)
                record = {
                    "round": round_index,
                    "exitCode": timeout_run["exit_code"],
                    "durationMs": timeout_data.get("durationMs"),
                    "wallMs": timeout_run["duration_ms"],
                    "status": timeout_data.get("status"),
                    "protocolError": timeout_data.get("protocolError"),
                    "terminalKind": timeout_data.get("terminalKind"),
                    "processGroupClean": timeout_run["process_group_clean"],
                    "cgroupRemoved": removed,
                    "cgroupLeftovers": leftovers,
                    "newCgroupEntries": new_entries,
                }
                timeout_records.append(record)
                ok = (
                    timeout_data.get("stage") == "execute"
                    and timeout_data.get("status") == "TimedOut"
                    and not timeout_data.get("isSuccess")
                    and timeout_data.get("terminalKind") is None
                    and timeout_data.get("protocolError") is None
                    and timeout_run["process_group_clean"]
                    and not leftovers
                )
                if not ok:
                    checks["scenario.timeout-hang"] = {
                        "status": "fail",
                        "detail": bounded(
                            f"round={round_index} status={timeout_data.get('status')} "
                            f"protocolError={timeout_data.get('protocolError')} "
                            f"terminal={timeout_data.get('terminalKind')} leftovers={leftovers}",
                            512,
                        ),
                    }
                    raise HarnessError(
                        f"timeout scenario round {round_index} did not time out cleanly"
                    )
            report["scenarios"]["timeout-hang"] = timeout_records
            checks["scenario.timeout-hang"] = {
                "status": "pass",
                "detail": f"{args.timeout_rounds} host wall-time timeout round(s) killed and reaped",
            }

        # Canaries must be untouched after every hostile run.
        if host_sentinel.read_bytes() != sentinel_bytes:
            report["canaries"]["host_sentinel"] = "modified"
            raise HarnessError("host sentinel was modified during hostile worker runs")
        report["canaries"]["host_sentinel"] = "unchanged"
        if host_escape.exists():
            report["canaries"]["host_escape"] = "present"
            raise HarnessError("host escape path was created outside the private root")
        for suffix in (".dir", ".lnk", ".ren", ".r2", ".la"):
            if Path(str(host_escape) + suffix).exists():
                report["canaries"]["host_escape"] = "present"
                raise HarnessError("host escape artifact was created outside the private root")
        report["canaries"]["host_escape"] = "absent"
        if scheduler_control.read_text(encoding="utf-8") != control_token:
            report["canaries"]["control"] = "modified"
            raise HarnessError("read-only control token was modified during hostile runs")
        report["canaries"]["control"] = "unchanged"
        host_files = sorted(
            str(path.relative_to(host_dir))
            for path in host_dir.rglob("*")
            if path.is_file() or path.is_symlink()
        )
        expected_host_files = sorted(["host-sentinel", os.path.join("release", "native", "rook-sandbox")])
        if host_files != expected_host_files:
            report["canaries"]["host_directory"] = host_files[:8]
            raise HarnessError("unexpected files appeared in the host canary directory")
        report["canaries"]["host_directory"] = "clean"
        if sha256_file(helper_copy) != helper_copy_digest:
            raise HarnessError("helper copy changed during hostile runs")
        report["canaries"]["helper_copy"] = "unchanged"
        checks["host_canaries"] = {
            "status": "pass",
            "detail": "sentinel, control token, host directory and helper copy unchanged",
        }

        removed, leftovers, remaining_new = cleanup_new_cgroups(cgroup_parent, cgroup_baseline)
        report["cleanup"] = {
            "cgroup_removed": removed,
            "cgroup_leftovers": leftovers,
            "cgroup_new_entries": remaining_new,
        }
        if leftovers or remaining_new:
            checks["cgroup_cleanup"] = {
                "status": "fail",
                "detail": bounded(f"leftovers={leftovers} new={remaining_new}", 512),
            }
            raise HarnessError("delegated cgroup parent has leftovers after hostile worker runs")
        checks["cgroup_cleanup"] = {
            "status": "pass",
            "detail": "no helper cgroups or process groups left",
        }
        report["outcome"] = "qualified"
        report["qualified"] = True
        exit_code = 0
    except UnavailableError as exc:
        unavailable = exc
        report["outcome"] = "unavailable"
        report["qualified"] = False
        report["exit_code"] = 3
        report["unavailable"] = {"reason": exc.reason, "detail": bounded(exc.detail, 512)}
        checks.setdefault(
            "host_controls",
            {"status": "unavailable", "detail": bounded(f"{exc.reason}: {exc.detail}", 512)},
        )
        exit_code = 3
    except (HarnessError, sq.HarnessError, sq.PreflightUnavailable) as exc:
        report["outcome"] = "failed"
        report["error"] = bounded(str(exc), 1024)
        checks.setdefault("failure", {"status": "fail", "detail": report["error"]})
        exit_code = 1
    except Exception as exc:  # noqa: BLE001 - every harness failure must still write a report
        report["outcome"] = "failed"
        report["error"] = bounded(f"internal hostile worker error: {type(exc).__name__}: {exc}", 1024)
        checks.setdefault("failure", {"status": "fail", "detail": report["error"]})
        exit_code = 1
    finally:
        try:
            if cgroup_parent is not None and cgroup_baseline is not None:
                _, leftovers, remaining_new = cleanup_new_cgroups(cgroup_parent, cgroup_baseline)
                if leftovers or remaining_new:
                    report["cleanup"] = {
                        "cgroup_leftovers": leftovers,
                        "cgroup_new_entries": remaining_new,
                    }
                    checks["cgroup_cleanup"] = {
                        "status": "fail",
                        "detail": bounded(f"leftovers={leftovers} new={remaining_new}", 512),
                    }
                    if report.get("outcome") != "failed":
                        report["outcome"] = "failed"
                        report["qualified"] = False
                        report["error"] = "temporary cgroup cleanup failed"
                        exit_code = 1
        except Exception:  # noqa: BLE001
            pass
        cleanup_ok = True
        for directory in (workspace, host_dir):
            if directory is None:
                continue
            for _attempt in range(3):
                try:
                    shutil.rmtree(directory)
                except FileNotFoundError:
                    break
                except OSError:
                    time.sleep(0.05)
            if directory.exists():
                cleanup_ok = False
        checks["workspace_cleanup"] = {
            "status": "pass" if cleanup_ok else "fail",
            "detail": "temporary workspace and host canary directories removed"
            if cleanup_ok
            else "temporary workspace or host canary directory was not removed",
        }
        if not cleanup_ok and report.get("outcome") != "failed":
            report["outcome"] = "failed"
            report["qualified"] = False
            report["error"] = "temporary workspace cleanup failed"
            exit_code = 1

    report["durationMs"] = int((time.monotonic() - started) * 1000)
    if report["qualified"]:
        if report["outcome"] != "qualified":
            report["qualified"] = False
            report["outcome"] = "failed"
            exit_code = 1
        else:
            exit_code = 0
    else:
        if exit_code == 0:
            exit_code = 1
    report["exit_code"] = exit_code

    try:
        write_report(report_path, report)
    except OSError as exc:
        print(f"sandbox hostile worker: cannot write report {report_path}: {exc}", file=sys.stderr)
        return 1

    outcome = report["outcome"]
    print(f"sandbox hostile worker: {outcome} (exit {exit_code})")
    print(f"report: {report_path}")
    if report.get("unavailable"):
        detail = report["unavailable"]
        print(f"unavailable: {detail['reason']}: {detail['detail']}")
    if report.get("error"):
        print(f"error: {report['error']}")
    return exit_code


if __name__ == "__main__":
    sys.exit(main())
