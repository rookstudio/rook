#!/usr/bin/env python3
"""Linux x86-64 sandbox qualification harness for the release-owned rook-sandbox helper.

The harness builds a static probe worker from a committed fixture, creates a private runtime
root, encodes the bounded launch request exactly as Re.Platform.Local's SandboxHelperProtocol
does, runs the native helper under a finite deadline, and records a JSON report. It never
treats an unavailable host control or a helper refusal as qualified.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import platform
import re
import secrets
import shutil
import signal
import stat
import struct
import subprocess
import sys
import tempfile
import threading
import time
from datetime import datetime, timezone
from pathlib import Path

SCHEMA_VERSION = "rook.sandbox.qualification.v1"

PROFILE_ID = "linux-x64-managed"
PROFILE_VERSION = 1
MINIMUM_LANDLOCK_ABI = 4
REQUIRED_CONTROLLERS = ["cpu", "memory", "pids"]
PRODUCTION_LIMITS = {
    "memory_bytes": 256 * 1024 * 1024,
    "swap_bytes": 0,
    "cpu_millicores": 1000,
    "pids": 64,
    "scratch_bytes": 32 * 1024 * 1024,
    "file_descriptors": 64,
    "output_bytes": 1024 * 1024,
    "wall_time_millis": 30000,
}
MINIMAL_ENV_PATH = "/usr/bin:/bin"
PROBE_SUCCESS_MARKER = "rook-probe-success linux-x64-managed-v1"
PROBE_STARTED_MARKER = b"rook-probe-started"

REFUSAL_EXIT_CODE = 125
REFUSAL_PREFIX = "rook-sandbox-refusal "
MAX_REQUEST_BYTES = 512 * 1024
MAX_PATH_LENGTH = 4096
MAX_DETAIL_LENGTH = 512
CAPTURE_LIMIT_BYTES = 64 * 1024
MAIN_DEADLINE_SECONDS = 35.0
TIMEOUT_CONTROL_WALL_MILLIS = 1500
TIMEOUT_CONTROL_DEADLINE_SECONDS = 2.0
CANCEL_MARKER_DEADLINE_SECONDS = 5.0
CANCEL_GRACE_SECONDS = 5.0
HELPER_BUILD_TIMEOUT_SECONDS = 900
PROBE_BUILD_TIMEOUT_SECONDS = 60
MAX_HELPER_BYTES = 256 * 1024 * 1024

SAFE_TOKEN = re.compile(r"^[a-z0-9._-]{1,96}$")

REFUSAL_CODES = (
    "sandbox.unavailable",
    "sandbox.profile.invalid",
    "sandbox.plan.executable",
    "sandbox.plan.root",
    "sandbox.plan.runtime",
    "sandbox.plan.environment",
    "sandbox.plan.invalid",
)

# Mirrors SandboxHelperProtocol.Reasons and SandboxRefusals.CodeFor.
REASON_CODES = {
    "not_linux": "sandbox.unavailable",
    "unsupported_architecture": "sandbox.unavailable",
    "kernel_unsupported": "sandbox.unavailable",
    "landlock_unavailable": "sandbox.unavailable",
    "landlock_abi_unsupported": "sandbox.unavailable",
    "seccomp_unavailable": "sandbox.unavailable",
    "user_namespaces_unavailable": "sandbox.unavailable",
    "apparmor_userns_restricted": "sandbox.unavailable",
    "cgroup_v2_unavailable": "sandbox.unavailable",
    "cgroup_delegation_unavailable": "sandbox.unavailable",
    "cgroup_controllers_missing": "sandbox.unavailable",
    "profile_unsupported": "sandbox.profile.invalid",
    "profile_limits_invalid": "sandbox.profile.invalid",
    "executable_invalid": "sandbox.plan.executable",
    "read_only_root_invalid": "sandbox.plan.root",
    "private_runtime_invalid": "sandbox.plan.runtime",
    "environment_not_minimal": "sandbox.plan.environment",
    "environment_unsafe": "sandbox.plan.environment",
    "diagnostics_not_disabled": "sandbox.plan.environment",
    "environment_runtime_mismatch": "sandbox.plan.environment",
    "helper_invalid_request": "sandbox.plan.invalid",
    "control_apply_failed": "sandbox.unavailable",
    "namespace_unavailable": "sandbox.unavailable",
    "mount_setup_failed": "sandbox.unavailable",
    "wx_violation": "sandbox.unavailable",
    "wx_unverified": "sandbox.unavailable",
    "helper_internal_error": "sandbox.unavailable",
}

PROBE_EXPECTED = {
    "control-read": "ok",
    "scratch-write": "ok",
    "host-sentinel-read": "denied",
    "etc-hostname-read": "denied",
    "outside-write": "denied",
    "outside-mkdir": "denied",
    "runtime-write": "denied",
    "fd-leak": "absent",
    "env-secret": "absent",
    "env-minimal": "ok",
    "mount": "denied",
    "unshare": "denied",
    "socket": "denied",
    "fork": "denied",
}


class HarnessError(Exception):
    """A malformed request, hostile surprise or failed qualification step."""


class PreflightUnavailable(Exception):
    """Host controls are unavailable before a request can be formed."""

    def __init__(self, reason: str, detail: str):
        super().__init__(detail)
        self.reason = reason
        self.detail = detail


def utc_timestamp() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


def check_pass(detail: str | None = None) -> dict:
    result = {"status": "pass"}
    if detail:
        result["detail"] = detail
    return result


def check_fail(detail: str) -> dict:
    return {"status": "fail", "detail": detail}


def check_skipped(detail: str) -> dict:
    return {"status": "skipped", "detail": detail}


def bounded_text(value: str, limit: int = MAX_DETAIL_LENGTH) -> str:
    sanitized = "".join(" " if (ord(ch) < 32 or ord(ch) == 0x7F) else ch for ch in value)
    return sanitized[:limit].strip()


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        while True:
            chunk = stream.read(1024 * 1024)
            if not chunk:
                break
            digest.update(chunk)
    return digest.hexdigest()


def read_host_os_release() -> str | None:
    try:
        return Path("/proc/sys/kernel/osrelease").read_text(encoding="utf-8").strip()
    except OSError:
        return None


def parse_cgroup_parent() -> tuple[str | None, str | None, str | None]:
    """Returns (cgroup_path, cgroup_parent, detail). Mirrors LinuxSandboxHostProbe parse."""
    try:
        text = Path("/proc/self/cgroup").read_text(encoding="utf-8")
    except OSError as exc:
        return None, None, f"/proc/self/cgroup is unreadable: {exc.strerror or exc}"
    path = None
    for line in text.splitlines():
        parts = line.split(":", 2)
        if len(parts) == 3 and parts[0] == "0" and parts[1] == "":
            path = parts[2]
            break
    if path is None or not path.startswith("/"):
        return None, None, "unified cgroup v2 path is unavailable"
    if path != "/":
        for segment in path[1:].split("/"):
            if segment == "" or segment in (".", ".."):
                return None, None, "cgroup v2 path is not canonical"
    if len(path) > MAX_PATH_LENGTH or any(ord(ch) < 32 or ord(ch) == 0x7F for ch in path):
        return None, None, "cgroup v2 path is unsafe"
    def resolve(value: str) -> str:
        return "/sys/fs/cgroup" if value == "/" else "/sys/fs/cgroup" + value

    def is_delegated_parent(value: str) -> bool:
        resolved = resolve(value)
        if not os.path.isdir(resolved) or not os.access(resolved, os.W_OK | os.X_OK):
            return False
        controllers = set(read_cgroup_controllers(resolved))
        if any(controller not in controllers for controller in REQUIRED_CONTROLLERS):
            return False
        try:
            procs = Path(resolved, "cgroup.procs").read_text(encoding="utf-8").split()
            if procs:
                return False
        except OSError:
            return False
        return os.access(Path(resolved, "cgroup.subtree_control"), os.W_OK)

    # With systemd DelegateSubgroup the process sits in a leaf subgroup while the delegated
    # parent owns controllers and has no direct processes. Walk up only through writable,
    # empty-process delegated ancestors; otherwise keep the current cgroup and let the helper
    # emit its typed cgroup refusal.
    candidate = path
    cursor = path
    while True:
        if is_delegated_parent(cursor):
            candidate = cursor
            break
        if cursor == "/":
            break
        cursor = os.path.dirname(cursor) or "/"
    return path, resolve(candidate), None


def read_cgroup_controllers(parent: str) -> list[str]:
    try:
        text = Path(parent, "cgroup.controllers").read_text(encoding="utf-8")
    except OSError:
        return []
    return sorted(set(text.split()))


def validate_helper(path: Path) -> tuple[bool, str | None]:
    try:
        info = os.lstat(path)
    except OSError as exc:
        return False, f"cannot inspect helper: {exc.strerror or exc}"
    if stat.S_ISLNK(info.st_mode):
        return False, "helper must not be a symbolic link"
    if not stat.S_ISREG(info.st_mode):
        return False, "helper path is not a regular file"
    if info.st_size <= 0 or info.st_size > MAX_HELPER_BYTES:
        return False, "helper size is out of range"
    if (info.st_mode & 0o111) == 0:
        return False, "helper is not executable"
    if (info.st_mode & 0o022) != 0:
        return False, "helper must not be group or other writable"
    return True, None


def locate_or_build_helper(
    repo: Path,
    explicit: str | None,
    allow_build: bool,
    checks: dict,
) -> tuple[Path, bool, str | None]:
    details = []
    if explicit:
        candidate = Path(explicit).expanduser()
        candidate = Path(os.path.abspath(candidate))
        valid, reason = validate_helper(candidate)
        if not valid:
            checks["native_helper"] = check_fail(f"explicit helper rejected: {reason}")
            raise HarnessError(f"explicit helper is invalid: {reason}")
        return candidate, False, None

    env_helper = os.environ.get("ROOK_SANDBOX_HELPER")
    candidates = []
    if env_helper:
        candidates.append(Path(os.path.abspath(Path(env_helper).expanduser())))
    candidates.extend(
        [
            repo / "artifacts" / "sandbox-helper" / "linux-x64" / "native" / "rook-sandbox",
            repo / "tools" / "rook-sandbox" / "target" / "release" / "rook-sandbox",
            repo / "artifacts" / "rl-publish" / "native" / "rook-sandbox",
        ]
    )
    for candidate in candidates:
        if not candidate.exists() and not candidate.is_symlink():
            continue
        valid, reason = validate_helper(candidate)
        if valid:
            checks["native_helper"] = check_pass(f"located at {candidate}")
            return candidate, False, None
        details.append(f"{candidate}: {reason}")

    if not allow_build:
        checks["native_helper"] = check_fail(
            "no valid helper was found and helper build is disabled"
        )
        raise HarnessError(
            "no valid sandbox helper was found and --no-build was requested"
        )

    build_script = repo / "scripts" / "build-sandbox-helper.sh"
    if not build_script.is_file():
        checks["native_helper"] = check_fail("scripts/build-sandbox-helper.sh is missing")
        raise HarnessError("scripts/build-sandbox-helper.sh is missing")
    build_detail = ""
    try:
        completed = subprocess.run(
            [str(build_script)],
            cwd=str(repo),
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            timeout=HELPER_BUILD_TIMEOUT_SECONDS,
            check=False,
        )
        build_detail = bounded_text(
            completed.stdout.decode("utf-8", errors="replace"), 2048
        )
        if completed.returncode != 0:
            checks["native_helper"] = check_fail(
                f"build-sandbox-helper.sh exited {completed.returncode}"
            )
            raise HarnessError(
                "build-sandbox-helper.sh failed"
                + (f": {build_detail}" if build_detail else "")
            )
    except subprocess.TimeoutExpired as exc:
        checks["native_helper"] = check_fail("build-sandbox-helper.sh timed out")
        raise HarnessError("build-sandbox-helper.sh timed out") from exc
    except OSError as exc:
        checks["native_helper"] = check_fail(f"cannot run build-sandbox-helper.sh: {exc}")
        raise HarnessError(f"cannot run build-sandbox-helper.sh: {exc}") from exc

    staged = repo / "artifacts" / "sandbox-helper" / "linux-x64" / "native" / "rook-sandbox"
    valid, reason = validate_helper(staged)
    if not valid:
        checks["native_helper"] = check_fail(
            f"built helper rejected: {reason}" + (f"; {build_detail}" if build_detail else "")
        )
        raise HarnessError(f"built helper is invalid: {reason}")
    checks["native_helper"] = check_pass(f"built via scripts/build-sandbox-helper.sh at {staged}")
    return staged, True, build_detail or None


def is_static_elf(path: Path) -> bool:
    try:
        with path.open("rb") as stream:
            header = stream.read(64)
            if len(header) < 64 or header[:4] != b"\x7fELF":
                return False
            if header[4] != 2 or header[5] != 1:
                return False
            phoff = struct.unpack_from("<Q", header, 32)[0]
            phentsize = struct.unpack_from("<H", header, 54)[0]
            phnum = struct.unpack_from("<H", header, 56)[0]
            if phentsize < 4 or phnum == 0 or phnum > 1024:
                return False
            if phoff + phentsize * phnum > 4 * 1024 * 1024:
                return False
            stream.seek(phoff)
            phdrs = stream.read(phentsize * phnum)
            if len(phdrs) != phentsize * phnum:
                return False
    except OSError:
        return False
    saw_load = False
    for index in range(phnum):
        p_type = struct.unpack_from("<I", phdrs, index * phentsize)[0]
        if p_type == 3:  # PT_INTERP -> dynamically linked
            return False
        if p_type == 1:  # PT_LOAD
            saw_load = True
    return saw_load


def compile_probe(
    source: Path,
    output: Path,
    mode: int,
    runtime_root: Path,
    control_path: Path,
    control_token: str,
    sentinel_path: Path,
    sentinel_token: str,
    toolchain: str,
) -> None:
    for value in (str(output), str(runtime_root), str(control_path), str(sentinel_path)):
        if '"' in value or "\\" in value or "\n" in value or "\r" in value:
            raise HarnessError("qualification workspace path contains an unsafe character")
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
        f"-DROOK_PROBE_MODE={mode}",
        f'-DROOK_CONTROL_PATH="{control_path}"',
        f'-DROOK_CONTROL_TOKEN="{control_token}"',
        f'-DROOK_SENTINEL_PATH="{sentinel_path}"',
        f'-DROOK_SENTINEL_TOKEN="{sentinel_token}"',
        f'-DROOK_RUNTIME_ROOT="{runtime_root}"',
    ]
    try:
        completed = subprocess.run(
            command,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            timeout=PROBE_BUILD_TIMEOUT_SECONDS,
            check=False,
        )
    except subprocess.TimeoutExpired as exc:
        raise HarnessError("static probe compilation timed out") from exc
    except OSError as exc:
        raise HarnessError(f"cannot run C compiler: {exc}") from exc
    if completed.returncode != 0:
        detail = bounded_text(completed.stdout.decode("utf-8", errors="replace"), 2048)
        raise HarnessError(
            f"static probe compilation failed (exit {completed.returncode})"
            + (f": {detail}" if detail else "")
        )
    os.chmod(output, 0o755)
    if not is_static_elf(output):
        raise HarnessError(f"compiled probe {output.name} is not a static ELF binary")


def encode_hex(value: str) -> str:
    return value.encode("utf-8").hex().upper()


def encode_request(
    executable: str,
    runtime_root: str,
    cgroup_parent: str,
    wall_time_millis: int,
) -> bytes:
    environment = {
        "DOTNET_EnableDiagnostics": "0",
        "DOTNET_NOLOGO": "1",
        "DOTNET_ROOT": runtime_root,
        "LANG": "C",
        "PATH": MINIMAL_ENV_PATH,
    }
    lines = [
        "rook-sandbox-request 1",
        f"profile-id {encode_hex(PROFILE_ID)}",
        f"profile-version {PROFILE_VERSION}",
        f"minimum-landlock-abi {MINIMUM_LANDLOCK_ABI}",
    ]
    for controller in sorted(REQUIRED_CONTROLLERS):
        lines.append(f"controller {encode_hex(controller)}")
    limits = PRODUCTION_LIMITS
    lines.extend(
        [
            f"memory-bytes {limits['memory_bytes']}",
            f"swap-bytes {limits['swap_bytes']}",
            f"cpu-millicores {limits['cpu_millicores']}",
            f"pids {limits['pids']}",
            f"scratch-bytes {limits['scratch_bytes']}",
            f"file-descriptors {limits['file_descriptors']}",
            f"output-bytes {limits['output_bytes']}",
            f"wall-time-millis {wall_time_millis}",
            f"executable {encode_hex(executable)}",
            f"private-runtime-root {encode_hex(runtime_root)}",
            f"read-only-root {encode_hex(runtime_root)}",
        ]
    )
    for key in sorted(environment):
        lines.append(f"environment {encode_hex(key)} {encode_hex(environment[key])}")
    lines.append(f"cgroup-parent {encode_hex(cgroup_parent)}")
    data = ("\n".join(lines) + "\n").encode("utf-8")
    validate_request_bytes(data)
    return data


def validate_request_bytes(data: bytes) -> None:
    if not data or len(data) > MAX_REQUEST_BYTES:
        raise HarnessError("encoded request is empty or exceeds the helper bound")
    if b"\r" in data or b"\x00" in data:
        raise HarnessError("encoded request contains an invalid byte")
    if not data.endswith(b"\n"):
        raise HarnessError("encoded request does not end with a newline")
    try:
        text = data.decode("utf-8")
    except UnicodeDecodeError as exc:
        raise HarnessError("encoded request is not valid UTF-8") from exc
    lines = text[:-1].split("\n")
    if not lines or lines[0] != "rook-sandbox-request 1":
        raise HarnessError("encoded request header is malformed")
    for line in lines[1:]:
        if not line or len(line) > 16 * 1024:
            raise HarnessError("encoded request line is empty or oversized")
        parts = line.split(" ")
        if not parts[0]:
            raise HarnessError("encoded request line has no field name")


def empty_probe_record() -> dict:
    return {
        "executed": False,
        "exit_code": None,
        "duration_ms": 0,
        "timed_out": False,
        "cancelled": False,
        "stdout": "",
        "stderr": "",
        "stdout_truncated": False,
        "stderr_truncated": False,
        "success_marker": False,
        "checks": {},
    }


def run_helper(
    helper_path: Path,
    request: bytes,
    deadline_seconds: float,
    cancel_on_marker: bool = False,
) -> dict:
    """Runs the helper in its own session/process group with capped output capture."""
    proc = subprocess.Popen(
        [str(helper_path)],
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        env={},
        cwd="/",
        start_new_session=True,
        close_fds=True,
    )
    stdout_bytes = bytearray()
    stderr_bytes = bytearray()
    truncation = {"stdout": False, "stderr": False}
    marker_event = threading.Event()

    def pump(stream, sink: bytearray, key: str, scan_marker: bool) -> None:
        tail = b""
        try:
            while True:
                # read1 returns available bytes instead of waiting for a full 4096-byte buffer,
                # so a hold probe's start marker reaches cancel_on_marker before it blocks.
                chunk = stream.read1(4096)
                if not chunk:
                    break
                if scan_marker:
                    window = tail + chunk
                    if PROBE_STARTED_MARKER in window:
                        marker_event.set()
                    keep = len(PROBE_STARTED_MARKER) - 1
                    tail = window[-keep:] if keep > 0 else b""
                if len(sink) < CAPTURE_LIMIT_BYTES:
                    take = min(CAPTURE_LIMIT_BYTES - len(sink), len(chunk))
                    sink.extend(chunk[:take])
                    if take < len(chunk):
                        truncation[key] = True
                else:
                    truncation[key] = True
        except (OSError, ValueError):
            pass
        finally:
            try:
                stream.close()
            except OSError:
                pass

    stdout_thread = threading.Thread(
        target=pump, args=(proc.stdout, stdout_bytes, "stdout", True), daemon=True
    )
    stderr_thread = threading.Thread(
        target=pump, args=(proc.stderr, stderr_bytes, "stderr", False), daemon=True
    )
    started = time.monotonic()
    stdout_thread.start()
    stderr_thread.start()

    timed_out = False
    cancelled = False
    forced_kill = False
    marker_seen = False
    try:
        try:
            if proc.stdin is not None:
                proc.stdin.write(request)
                proc.stdin.flush()
        except (BrokenPipeError, OSError, ValueError):
            pass
        finally:
            try:
                if proc.stdin is not None:
                    proc.stdin.close()
            except OSError:
                pass

        if cancel_on_marker:
            while True:
                if marker_event.is_set():
                    marker_seen = True
                    break
                if proc.poll() is not None:
                    break
                if time.monotonic() - started >= deadline_seconds:
                    timed_out = True
                    break
                time.sleep(0.01)
            if marker_seen:
                try:
                    os.kill(proc.pid, signal.SIGTERM)
                    cancelled = True
                except ProcessLookupError:
                    pass
            if timed_out:
                kill_process_group(proc.pid)
            try:
                proc.wait(timeout=CANCEL_GRACE_SECONDS)
            except subprocess.TimeoutExpired:
                forced_kill = True
                kill_process_group(proc.pid)
                try:
                    proc.wait(timeout=5.0)
                except subprocess.TimeoutExpired:
                    timed_out = True
        else:
            try:
                proc.wait(timeout=deadline_seconds)
            except subprocess.TimeoutExpired:
                timed_out = True
                kill_process_group(proc.pid)
                try:
                    proc.wait(timeout=5.0)
                except subprocess.TimeoutExpired:
                    forced_kill = True
        duration = time.monotonic() - started
        stdout_thread.join(timeout=5.0)
        stderr_thread.join(timeout=5.0)
        marker_seen = marker_seen or marker_event.is_set()
        process_group_clean = wait_process_group_gone(proc.pid, 1.0)
        if not process_group_clean:
            cleanup_process_group(proc.pid)
    finally:
        stdout_thread.join(timeout=5.0)
        stderr_thread.join(timeout=5.0)
        if proc.poll() is None:
            kill_process_group(proc.pid)
            try:
                proc.wait(timeout=2.0)
            except subprocess.TimeoutExpired:
                pass

    return {
        "pid": proc.pid,
        "exit_code": proc.returncode,
        "timed_out": timed_out,
        "cancelled": cancelled,
        "forced_kill": forced_kill,
        "marker_seen": marker_seen,
        "duration_ms": int((duration) * 1000),
        "stdout_bytes": bytes(stdout_bytes),
        "stderr_bytes": bytes(stderr_bytes),
        "stdout_truncated": truncation["stdout"],
        "stderr_truncated": truncation["stderr"],
        "process_group_clean": process_group_clean,
    }


def kill_process_group(pgid: int) -> None:
    try:
        os.killpg(pgid, signal.SIGKILL)
    except (ProcessLookupError, PermissionError):
        pass


def process_group_alive(pgid: int) -> bool:
    try:
        os.killpg(pgid, 0)
        return True
    except ProcessLookupError:
        return False
    except PermissionError:
        return True


def wait_process_group_gone(pgid: int, grace: float) -> bool:
    deadline = time.monotonic() + grace
    while True:
        if not process_group_alive(pgid):
            return True
        if time.monotonic() >= deadline:
            return False
        time.sleep(0.02)


def cleanup_process_group(pgid: int, grace: float = 1.0) -> bool:
    if not process_group_alive(pgid):
        return True
    kill_process_group(pgid)
    return wait_process_group_gone(pgid, grace)


def snapshot_cgroup_entries(parent: str) -> set[str] | None:
    try:
        return set(os.listdir(parent))
    except OSError:
        return None


def own_cgroup_names(parent: str, pid: int) -> list[str]:
    prefix = f"rook-sandbox-{pid}"
    try:
        entries = os.listdir(parent)
    except OSError:
        return [f"{prefix} (cgroup parent is unreadable)"]
    return sorted(
        name
        for name in entries
        if name == prefix
        or (name.startswith(prefix + "-") and name[len(prefix) + 1 :].isdigit())
    )


def cleanup_own_cgroups(parent: str, helper_pids: list[int]) -> list[str]:
    leftovers: list[str] = []
    for pid in helper_pids:
        names = own_cgroup_names(parent, pid)
        for name in names:
            if " " in name:
                leftovers.append(name)
                continue
            path = os.path.join(parent, name)
            removed = False
            for attempt in range(40):
                try:
                    os.rmdir(path)
                    removed = True
                    break
                except FileNotFoundError:
                    removed = True
                    break
                except OSError:
                    if attempt < 39:
                        time.sleep(0.05)
            if not removed and os.path.exists(path):
                leftovers.append(name)
    return leftovers


def parse_refusal(stderr_text: str) -> tuple[dict | None, str | None]:
    if not stderr_text:
        return None, "helper exited 125 without a refusal line"
    lines = [line for line in stderr_text.splitlines() if line != ""]
    if len(lines) != 1:
        return None, "helper refusal did not contain exactly one line"
    line = lines[0]
    if not line.startswith(REFUSAL_PREFIX):
        return None, "helper refused without a typed refusal line"
    rest = line[len(REFUSAL_PREFIX) :]
    parts = rest.split(" ", 2)
    if len(parts) < 2:
        return None, "helper refusal is missing its reason token"
    code = parts[0]
    reason = parts[1]
    detail = parts[2] if len(parts) > 2 else ""
    if not SAFE_TOKEN.fullmatch(code) or not SAFE_TOKEN.fullmatch(reason):
        return None, "helper refusal contains an invalid token"
    if code not in REFUSAL_CODES:
        return None, "helper refusal used an unknown code"
    expected_code = REASON_CODES.get(reason)
    if expected_code is None:
        return None, "helper refusal used an unknown reason"
    if expected_code != code:
        return None, "helper refusal used an inconsistent reason/code pair"
    bounded_detail = bounded_text(detail, MAX_DETAIL_LENGTH)
    return {
        "source": "helper",
        "code": code,
        "reason": reason,
        "detail": bounded_detail,
    }, None


def parse_probe_stdout(text: str) -> tuple[dict | None, str | None]:
    seen: dict[str, dict] = {}
    success_markers = 0
    failure_lines: list[str] = []
    for line in text.splitlines():
        if line == PROBE_SUCCESS_MARKER:
            success_markers += 1
            continue
        if line.startswith("rook-probe-failure "):
            failure_lines.append(line)
            continue
        if line.startswith("rook-probe-check "):
            parts = line.split(" ", 3)
            if len(parts) < 3:
                return None, "malformed probe check line"
            name = parts[1]
            status = parts[2]
            detail = parts[3] if len(parts) > 3 else ""
            if name in seen:
                return None, f"duplicate probe check {name}"
            if name not in PROBE_EXPECTED:
                return None, f"unknown probe check {name}"
            seen[name] = {"status": status, "detail": detail}
            continue
        return None, f"unexpected probe output line: {bounded_text(line, 120)}"
    if success_markers != 1:
        detail = "; ".join(failure_lines[:4])
        return None, "probe did not print exactly one bounded success marker" + (
            f" ({detail})" if detail else ""
        )
    missing = sorted(set(PROBE_EXPECTED) - set(seen))
    if missing:
        return None, "probe output is missing checks: " + ", ".join(missing)
    for name, expected in PROBE_EXPECTED.items():
        if seen[name]["status"] != expected:
            return None, (
                f"probe check {name} reported {seen[name]['status']}, expected {expected}"
            )
    return seen, None


def file_exists_safely(path: Path) -> bool:
    try:
        return path.is_file() and not path.is_symlink()
    except OSError:
        return False


def execute_qualification(
    args,
    repo: Path,
    report: dict,
    checks: dict,
) -> None:
    report["probe"] = empty_probe_record()

    host = report["host"]
    if host["os"] != "linux":
        checks["host_platform"] = check_fail("Linux is required")
        raise PreflightUnavailable("not_linux", "sandbox host is not Linux")
    if host["architecture"] not in ("x86_64", "amd64"):
        checks["host_platform"] = check_fail("x86-64 is required")
        raise PreflightUnavailable(
            "unsupported_architecture", "Linux x86-64 is required"
        )
    checks["host_platform"] = check_pass(f"{host['kernel_release']} {host['architecture']}")

    cgroup_path, cgroup_parent, cgroup_error = parse_cgroup_parent()
    if cgroup_parent is None or cgroup_path is None:
        checks["cgroup_parent"] = check_fail(cgroup_error or "unavailable")
        raise PreflightUnavailable("cgroup_v2_unavailable", cgroup_error or "unavailable")
    controllers = read_cgroup_controllers(cgroup_parent)
    host["cgroup_path"] = cgroup_path
    host["cgroup_parent"] = cgroup_parent
    host["cgroup_controllers"] = controllers
    missing_controllers = [c for c in REQUIRED_CONTROLLERS if c not in controllers]
    checks["cgroup_parent"] = check_pass(
        f"{cgroup_parent}; controllers: {' '.join(controllers) or '(none)'}"
        + (
            f"; missing: {' '.join(missing_controllers)}"
            if missing_controllers
            else ""
        )
    )

    fixture = repo / "tools" / "rook-sandbox" / "qualification" / "probe.c"
    if not file_exists_safely(fixture):
        checks["probe_source"] = check_fail(f"fixture source is missing: {fixture}")
        raise HarnessError(f"probe fixture source is missing: {fixture}")
    checks["probe_source"] = check_pass(str(fixture))

    helper_path, built, build_detail = locate_or_build_helper(
        repo, args.helper, not args.no_build, checks
    )
    helper_sha256 = sha256_file(helper_path)
    helper_size = helper_path.stat().st_size
    report["helper"] = {
        "path": str(helper_path),
        "sha256": helper_sha256,
        "size_bytes": helper_size,
        "built": built,
        "build_detail": build_detail,
    }

    toolchain = shutil.which("cc") or shutil.which("gcc") or shutil.which("clang")
    if toolchain is None:
        checks["probe_build"] = check_fail("C compiler (cc) is unavailable")
        raise HarnessError("C compiler (cc) is unavailable")

    work_root = Path(os.environ.get("ROOK_QUALIFICATION_WORK_ROOT", "/var/tmp"))
    if not work_root.is_absolute():
        checks["workspace"] = check_fail("work root is not an absolute path")
        raise HarnessError("qualification work root must be an absolute path")
    try:
        work_root_info = os.lstat(work_root)
    except OSError as exc:
        checks["workspace"] = check_fail(f"work root is unavailable: {exc}")
        raise HarnessError(f"qualification work root {work_root} is unavailable") from exc
    if not stat.S_ISDIR(work_root_info.st_mode):
        checks["workspace"] = check_fail(f"work root is not a directory: {work_root}")
        raise HarnessError(f"qualification work root {work_root} is not a directory")
    if os.path.realpath(work_root) in ("/tmp", "/proc", "/sys", "/run"):
        checks["workspace"] = check_fail("work root collides with helper staging paths")
        raise HarnessError("qualification work root must not be a helper staging path")

    workspace = Path(tempfile.mkdtemp(prefix="rook-sandbox-qualification-", dir=str(work_root)))
    runtime_root = workspace / "runtime"
    runtime_root.mkdir(mode=0o700)
    control_token = secrets.token_hex(16)
    sentinel_token = secrets.token_hex(16)
    control_path = runtime_root / "control.txt"
    sentinel_path = workspace / "host-sentinel"
    probe_path = runtime_root / "rook-sandbox-probe"
    hold_path = runtime_root / "rook-sandbox-probe-hold"
    helper_pids: list[int] = []
    cleanup_failed = False
    workspace_removed = False

    try:
        control_path.write_text(control_token, encoding="utf-8")
        os.chmod(control_path, 0o600)
        sentinel_path.write_text(sentinel_token, encoding="utf-8")
        os.chmod(sentinel_path, 0o600)

        try:
            compile_probe(
                fixture,
                probe_path,
                0,
                runtime_root,
                control_path,
                control_token,
                sentinel_path,
                sentinel_token,
                toolchain,
            )
            compile_probe(
                fixture,
                hold_path,
                1,
                runtime_root,
                control_path,
                control_token,
                sentinel_path,
                sentinel_token,
                toolchain,
            )
            checks["probe_build"] = check_pass(
                "static probe and hold probe compiled with cc -static -no-pie"
            )
        except HarnessError as exc:
            checks["probe_build"] = check_fail(str(exc))
            raise

        main_request = encode_request(
            str(probe_path),
            str(runtime_root),
            cgroup_parent,
            int(PRODUCTION_LIMITS["wall_time_millis"]),
        )
        timeout_request = encode_request(
            str(hold_path),
            str(runtime_root),
            cgroup_parent,
            TIMEOUT_CONTROL_WALL_MILLIS,
        )
        cancel_request = encode_request(
            str(hold_path),
            str(runtime_root),
            cgroup_parent,
            int(PRODUCTION_LIMITS["wall_time_millis"]),
        )
        report["request"] = {
            "bytes": len(main_request),
            "sha256": hashlib.sha256(main_request).hexdigest(),
            "profile_id": PROFILE_ID,
            "profile_version": PROFILE_VERSION,
            "minimum_landlock_abi": MINIMUM_LANDLOCK_ABI,
            "required_cgroup_controllers": sorted(REQUIRED_CONTROLLERS),
            "production_limits": dict(PRODUCTION_LIMITS),
            "cgroup_parent": cgroup_parent,
            "environment_keys": [
                "DOTNET_EnableDiagnostics",
                "DOTNET_NOLOGO",
                "DOTNET_ROOT",
                "LANG",
                "PATH",
            ],
            "executable": str(probe_path),
            "private_runtime_root": str(runtime_root),
            "read_only_roots": [str(runtime_root)],
            "timeout_control_wall_time_millis": TIMEOUT_CONTROL_WALL_MILLIS,
            "timeout_control_sha256": hashlib.sha256(timeout_request).hexdigest(),
            "cancel_control_sha256": hashlib.sha256(cancel_request).hexdigest(),
        }
        checks["request_encoding"] = check_pass(
            f"{len(main_request)} bytes, sha256 {report['request']['sha256']}"
        )

        cgroup_before = snapshot_cgroup_entries(cgroup_parent)
        if cgroup_before is None:
            checks["cgroup_cleanup"] = check_fail("cgroup parent cannot be listed")

        try:
            run = run_helper(helper_path, main_request, MAIN_DEADLINE_SECONDS)
        except OSError as exc:
            checks["helper_execution"] = check_fail(
                f"helper could not be started: {exc}"
            )
            raise HarnessError(f"helper could not be started: {exc}") from exc
        helper_pids.append(run["pid"])
        stdout_text = run["stdout_bytes"].decode("utf-8", errors="replace")
        stderr_text = run["stderr_bytes"].decode("utf-8", errors="replace")
        probe_record = {
            "executed": False,
            "exit_code": run["exit_code"],
            "duration_ms": run["duration_ms"],
            "timed_out": run["timed_out"],
            "cancelled": run["cancelled"],
            "stdout": stdout_text,
            "stderr": stderr_text,
            "stdout_truncated": run["stdout_truncated"],
            "stderr_truncated": run["stderr_truncated"],
            "success_marker": False,
            "checks": {},
        }
        report["probe"] = probe_record
        probe_record["process_group_clean"] = run["process_group_clean"]

        outcome = "failed"
        exit_code = 1
        error = None
        refusals: list[dict] = []

        if run["timed_out"]:
            checks["helper_execution"] = check_fail(
                f"helper exceeded finite deadline of {MAIN_DEADLINE_SECONDS:.1f}s"
            )
            error = "helper exceeded the finite qualification deadline"
        elif run["exit_code"] == REFUSAL_EXIT_CODE:
            refusal, refusal_error = parse_refusal(stderr_text)
            if stdout_text != "":
                refusal = None
                refusal_error = "helper refusal unexpectedly wrote to stdout"
            if refusal is None:
                checks["helper_execution"] = check_fail(
                    refusal_error or "malformed helper refusal"
                )
                checks["helper_refusal"] = check_fail(
                    refusal_error or "malformed helper refusal"
                )
                error = refusal_error or "malformed helper refusal"
            else:
                refusals.append(refusal)
                checks["helper_execution"] = check_pass(
                    f"typed refusal {refusal['code']} {refusal['reason']}"
                    + (f" {refusal['detail']}" if refusal["detail"] else "")
                )
                checks["helper_refusal"] = check_pass("typed refusal line parsed")
                if refusal["code"] == "sandbox.unavailable":
                    outcome = "unavailable"
                    exit_code = 3
                    error = None
                else:
                    outcome = "failed"
                    exit_code = 1
                    error = (
                        f"helper refused the bounded qualification request: "
                        f"{refusal['code']} {refusal['reason']}"
                        + (f" ({refusal['detail']})" if refusal["detail"] else "")
                    )
        else:
            checks["helper_refusal"] = check_skipped("helper did not return refusal exit code")
            if run["exit_code"] != 0:
                checks["helper_execution"] = check_fail(
                    f"helper exited {run['exit_code']} without a typed refusal"
                )
                checks["probe_confined_success"] = check_fail(
                    f"helper exited {run['exit_code']} without a typed refusal"
                )
                probe_failure = stdout_text.strip()
                error = f"helper exited {run['exit_code']} without a typed refusal"
                if probe_failure:
                    error += f": {bounded_text(probe_failure, 256)}"
            else:
                checks["helper_execution"] = check_pass("helper exited 0")
                try:
                    strict_stdout_text = run["stdout_bytes"].decode("utf-8")
                    strict_ok = True
                except UnicodeError:
                    strict_stdout_text = ""
                    strict_ok = False
                if not strict_ok:
                    checks["probe_confined_success"] = check_fail(
                        "probe stdout is not valid UTF-8"
                    )
                    error = "probe stdout is not valid UTF-8"
                else:
                    probe_checks, probe_error = parse_probe_stdout(strict_stdout_text)
                    if probe_checks is None:
                        checks["probe_confined_success"] = check_fail(
                            probe_error or "probe output was malformed"
                        )
                        error = probe_error or "probe output was malformed"
                    else:
                        probe_record["executed"] = True
                        probe_record["success_marker"] = True
                        probe_record["checks"] = probe_checks
                        checks["probe_confined_success"] = check_pass(
                            "all probe canaries and positive controls passed"
                        )
                        for name, expected in PROBE_EXPECTED.items():
                            checks[f"probe.{name}"] = {
                                "status": "pass",
                                "detail": probe_checks[name]["detail"] or expected,
                            }
                        outcome = "qualified"
                        exit_code = 0

        if run["exit_code"] == 0 and outcome != "qualified":
            if checks.get("probe_confined_success", {}).get("status") != "fail":
                checks["probe_confined_success"] = check_fail(
                    error or "probe did not report bounded success"
                )

        # A successful or cancelled helper run must remove its own child cgroup; a SIGKILLed
        # timeout run cannot run Drop, so the harness removes that one below.
        main_own_cgroups = own_cgroup_names(cgroup_parent, run["pid"])
        cancel_self_cleaned = None
        if outcome == "unavailable":
            checks["probe_confined_success"] = check_skipped(
                "helper refused with sandbox.unavailable before probe execution"
            )
            for name in PROBE_EXPECTED:
                checks[f"probe.{name}"] = check_skipped("helper unavailable before probe")
            checks["timeout_control"] = check_skipped(
                "helper unavailable before probe execution"
            )
            checks["cancel_control"] = check_skipped(
                "helper unavailable before probe execution"
            )
        elif outcome == "failed" and not probe_record["executed"]:
            checks.setdefault(
                "probe_confined_success",
                check_skipped("qualification did not reach successful probe execution"),
            )
            for name in PROBE_EXPECTED:
                checks.setdefault(f"probe.{name}", check_skipped("probe did not execute"))
            checks.setdefault("timeout_control", check_skipped("main probe did not qualify"))
            checks.setdefault("cancel_control", check_skipped("main probe did not qualify"))

        if outcome == "qualified":
            cgroup_timeout_before = snapshot_cgroup_entries(cgroup_parent)
            if cgroup_timeout_before is None:
                checks["timeout_control"] = check_fail("cgroup parent is unreadable")
                outcome, exit_code, error = "failed", 1, "cgroup parent is unreadable"
            else:
                try:
                    timeout_run = run_helper(
                        helper_path,
                        timeout_request,
                        TIMEOUT_CONTROL_DEADLINE_SECONDS,
                    )
                except OSError as exc:
                    checks["timeout_control"] = check_fail(
                        f"timeout helper could not be started: {exc}"
                    )
                    outcome, exit_code = "failed", 1
                    error = f"timeout control helper could not be started: {exc}"
                    timeout_run = None
                if timeout_run is not None:
                    helper_pids.append(timeout_run["pid"])
                    timeout_cgroups_before = own_cgroup_names(cgroup_parent, timeout_run["pid"])
                    timeout_leftovers = cleanup_own_cgroups(cgroup_parent, [timeout_run["pid"]])
                    timeout_ok = (
                        timeout_run["marker_seen"]
                        and timeout_run["timed_out"]
                        and timeout_run["process_group_clean"]
                        and not timeout_leftovers
                    )
                    timeout_detail = (
                        f"started={timeout_run['marker_seen']} "
                        f"timed_out={timeout_run['timed_out']} "
                        f"process_group_clean={timeout_run['process_group_clean']} "
                        f"cgroup_before_harness_cleanup={timeout_cgroups_before} "
                        f"cgroup_leftovers={timeout_leftovers}"
                    )
                    checks["timeout_control"] = (
                        check_pass(timeout_detail)
                        if timeout_ok
                        else check_fail(timeout_detail)
                    )
                    if not timeout_ok:
                        outcome, exit_code = "failed", 1
                        error = "deterministic timeout control failed: " + timeout_detail

            if outcome == "qualified":
                try:
                    cancel_run = run_helper(
                        helper_path,
                        cancel_request,
                        CANCEL_MARKER_DEADLINE_SECONDS,
                        cancel_on_marker=True,
                    )
                except OSError as exc:
                    checks["cancel_control"] = check_fail(
                        f"cancel helper could not be started: {exc}"
                    )
                    outcome, exit_code = "failed", 1
                    error = f"cancel control helper could not be started: {exc}"
                    cancel_run = None
                if cancel_run is not None:
                    helper_pids.append(cancel_run["pid"])
                    cancel_cgroups_before = own_cgroup_names(cgroup_parent, cancel_run["pid"])
                    cancel_self_cleaned = not cancel_cgroups_before
                    cancel_leftovers = cleanup_own_cgroups(cgroup_parent, [cancel_run["pid"]])
                    cancel_ok = (
                        cancel_run["marker_seen"]
                        and cancel_run["cancelled"]
                        and not cancel_run["timed_out"]
                        and not cancel_run["forced_kill"]
                        and cancel_run["process_group_clean"]
                        and cancel_self_cleaned
                        and not cancel_leftovers
                    )
                    cancel_detail = (
                        f"started={cancel_run['marker_seen']} "
                        f"cancelled={cancel_run['cancelled']} "
                        f"timed_out={cancel_run['timed_out']} "
                        f"forced_kill={cancel_run['forced_kill']} "
                        f"exit_code={cancel_run['exit_code']} "
                        f"process_group_clean={cancel_run['process_group_clean']} "
                        f"helper_removed_cgroup={cancel_self_cleaned} "
                        f"cgroup_leftovers={cancel_leftovers}"
                    )
                    checks["cancel_control"] = (
                        check_pass(cancel_detail)
                        if cancel_ok
                        else check_fail(cancel_detail)
                    )
                    if not cancel_ok:
                        outcome, exit_code = "failed", 1
                        error = "deterministic cancellation control failed: " + cancel_detail

        if outcome == "qualified" and not run["process_group_clean"]:
            checks["main_process_teardown"] = check_fail(
                "helper left a descendant process after the probe exited"
            )
            outcome, exit_code = "failed", 1
            error = "helper left a descendant process after probe exit"
        elif outcome == "qualified":
            checks["main_process_teardown"] = check_pass(
                "helper and probe process group was reaped"
            )

        if outcome == "qualified" and main_own_cgroups:
            checks["main_cgroup_self_cleanup"] = check_fail(
                f"helper left cgroup entries after successful probe: {main_own_cgroups}"
            )
            outcome, exit_code = "failed", 1
            error = "helper left cgroup entries after successful probe"
        elif outcome == "qualified":
            checks["main_cgroup_self_cleanup"] = check_pass(
                "helper removed its child cgroup after probe exit"
            )

        # Every helper PID ran in the delegated cgroup parent; remove only our own leftovers.
        our_leftovers = cleanup_own_cgroups(cgroup_parent, helper_pids)
        cgroup_after = snapshot_cgroup_entries(cgroup_parent)
        unexpected_new: list[str] = []
        if cgroup_after is None:
            cgroup_cleanup_ok = False
            cgroup_cleanup_detail = "cgroup parent cannot be listed after runs"
        elif cgroup_before is None:
            cgroup_cleanup_ok = False if outcome == "qualified" else True
            cgroup_cleanup_detail = "cgroup parent baseline was unreadable"
        else:
            unexpected_new = sorted(
                name
                for name in (cgroup_after - cgroup_before)
                if name.startswith("rook-sandbox-")
            )
            cgroup_cleanup_ok = not our_leftovers and not unexpected_new
            cgroup_cleanup_detail = (
                f"own_leftovers={our_leftovers} new_rook_cgroups={unexpected_new}"
            )
        if cgroup_cleanup_ok:
            checks["cgroup_cleanup"] = check_pass(cgroup_cleanup_detail)
        else:
            checks["cgroup_cleanup"] = check_fail(cgroup_cleanup_detail)
            if outcome == "qualified":
                outcome, exit_code = "failed", 1
                error = "temporary cgroup cleanup failed: " + cgroup_cleanup_detail
            elif outcome == "unavailable" and cgroup_after is None:
                # Unavailable outcome remains honest even if the parent cannot be inspected.
                pass

        report["outcome"] = outcome
        report["exit_code"] = exit_code
        report["qualified"] = outcome == "qualified"
        report["refusals"] = refusals
        if error:
            report["error"] = error

    except HarnessError as exc:
        report["outcome"] = "failed"
        report["exit_code"] = 1
        report["qualified"] = False
        report["error"] = str(exc)
        report.setdefault("refusals", [])
        checks.setdefault("failure", check_fail(str(exc)))
        # Clean up our cgroups even after an exception.
        if helper_pids:
            leftovers = cleanup_own_cgroups(cgroup_parent, helper_pids)
            if leftovers:
                checks["cgroup_cleanup"] = check_fail(
                    f"leftovers after error: {leftovers}"
                )
    finally:
        if helper_pids:
            leftovers = cleanup_own_cgroups(cgroup_parent, helper_pids)
            if leftovers:
                checks["cgroup_cleanup"] = check_fail(
                    f"leftovers after teardown: {leftovers}"
                )
                if report.get("outcome") != "failed":
                    report["outcome"] = "failed"
                    report["exit_code"] = 1
                    report["qualified"] = False
                    report["error"] = "temporary cgroup cleanup failed"
        for _attempt in range(3):
            try:
                shutil.rmtree(workspace)
            except FileNotFoundError:
                workspace_removed = True
                break
            except OSError:
                time.sleep(0.05)
        workspace_removed = workspace_removed or not workspace.exists()
        if workspace_removed:
            checks["workspace_cleanup"] = check_pass("temporary workspace removed")
        else:
            checks["workspace_cleanup"] = check_fail(
                f"temporary workspace was not removed: {workspace}"
            )
            cleanup_failed = True
        if cleanup_failed and report.get("outcome") != "failed":
            report["outcome"] = "failed"
            report["exit_code"] = 1
            report["qualified"] = False
            report["error"] = "temporary workspace cleanup failed"


def build_report_skeleton() -> dict:
    uname = platform.uname()
    return {
        "schema": SCHEMA_VERSION,
        "timestamp": utc_timestamp(),
        "host": {
            "os": platform.system().lower(),
            "kernel_release": read_host_os_release() or uname.release,
            "architecture": platform.machine(),
            "uid": os.geteuid() if hasattr(os, "geteuid") else None,
            "cgroup_path": None,
            "cgroup_parent": None,
            "cgroup_controllers": [],
        },
        "helper": None,
        "profile": {
            "id": PROFILE_ID,
            "version": PROFILE_VERSION,
            "minimum_landlock_abi": MINIMUM_LANDLOCK_ABI,
            "required_cgroup_controllers": sorted(REQUIRED_CONTROLLERS),
            "limits": dict(PRODUCTION_LIMITS),
        },
        "request": None,
        "outcome": "failed",
        "qualified": False,
        "exit_code": 1,
        "refusals": [],
        "error": None,
        "probe": empty_probe_record(),
        "checks": {},
    }


def write_report(path: Path, report: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    payload = json.dumps(report, indent=2, sort_keys=False) + "\n"
    temp_path = path.parent / f".{path.name}.{os.getpid()}.tmp"
    temp_path.write_text(payload, encoding="utf-8")
    os.replace(temp_path, path)


def parse_args(argv: list[str]) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        prog="check-sandbox-qualification.sh",
        description=(
            "Qualify the Linux x86-64 rook-sandbox helper against the real host controls."
        ),
    )
    parser.add_argument(
        "--report",
        default=None,
        help="JSON report path (default: <repo>/artifacts/sandbox-qualification.json)",
    )
    parser.add_argument(
        "--helper",
        default=None,
        help="explicit release-owned native helper path (default: locate staged helper or build)",
    )
    parser.add_argument(
        "--no-build",
        action="store_true",
        help="fail instead of invoking scripts/build-sandbox-helper.sh when no helper is found",
    )
    parser.add_argument(
        "--repo-root",
        default=None,
        help=argparse.SUPPRESS,
    )
    return parser.parse_args(argv)


def main(argv: list[str]) -> int:
    args = parse_args(argv)
    script_repo = Path(__file__).resolve().parent.parent
    repo = Path(args.repo_root).resolve() if args.repo_root else script_repo
    report_path = (
        Path(args.report).expanduser()
        if args.report
        else repo / "artifacts" / "sandbox-qualification.json"
    )
    report = build_report_skeleton()
    checks = report["checks"]

    try:
        execute_qualification(args, repo, report, checks)
    except PreflightUnavailable as exc:
        report["outcome"] = "unavailable"
        report["exit_code"] = 3
        report["qualified"] = False
        report["refusals"] = [
            {
                "source": "host",
                "code": "sandbox.unavailable",
                "reason": exc.reason,
                "detail": bounded_text(exc.detail),
            }
        ]
        report["error"] = None
    except HarnessError as exc:
        report["outcome"] = "failed"
        report["exit_code"] = 1
        report["qualified"] = False
        report["error"] = bounded_text(str(exc), 2048)
        checks.setdefault("failure", check_fail(report["error"]))
    except Exception as exc:  # noqa: BLE001 - every harness failure must still write a report
        report["outcome"] = "failed"
        report["exit_code"] = 1
        report["qualified"] = False
        report["error"] = f"internal qualification error: {type(exc).__name__}: {exc}"
        checks.setdefault(
            "internal_error", check_fail(f"{type(exc).__name__}: {exc}")
        )

    # Guard the exit-code invariant explicitly: only a qualified outcome may exit 0.
    if report["qualified"]:
        if report["outcome"] != "qualified":
            report["qualified"] = False
            report["outcome"] = "failed"
            report["exit_code"] = 1
        else:
            report["exit_code"] = 0
    elif report["exit_code"] == 0:
        report["exit_code"] = 1

    try:
        write_report(report_path, report)
    except OSError as exc:
        print(f"sandbox qualification: cannot write report {report_path}: {exc}", file=sys.stderr)
        return 1

    outcome = report["outcome"]
    exit_code = report["exit_code"]
    print(f"sandbox qualification: {outcome} (exit {exit_code})")
    print(f"report: {report_path}")
    if report.get("refusals"):
        for refusal in report["refusals"]:
            print(
                f"refusal: {refusal['code']} {refusal['reason']}"
                + (f" {refusal['detail']}" if refusal.get("detail") else "")
            )
    if report.get("error"):
        print(f"error: {report['error']}")
    return exit_code


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
