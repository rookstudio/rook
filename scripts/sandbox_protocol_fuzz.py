#!/usr/bin/env python3
"""Adversarial launch-protocol and framed-channel fuzzer for the real rook-sandbox helper.

The harness compiles one static adversarial worker fixture and launches it only through the
release-owned Linux x86-64 rook-sandbox helper with a real bounded launch request. It attacks
the helper request parser with malformed, duplicate, unknown, missing, oversized, truncated,
CR/NUL, invalid-hex and trailing launch requests; it runs fake/evil workers that emit malformed,
partial, truncated, oversized, duplicate, out-of-order, wrong-identity and trailing channel
frames, slow byte-at-a-time traffic, stdout floods, early closes and hangs; and it exercises
cancellation, timeout, backpressure, kill/reap and helper refusals. Every run is bounded, keeps
the host canary untouched, and leaves no process groups or cgroups behind.

Exit codes: 0 = all request, refusal and channel attacks behaved fail-closed; 3 = host controls
unavailable or the baseline launch returned a typed sandbox.unavailable refusal; 1 = malformed
request acceptance, hostile surprise, protocol mismatch, canary modification or cleanup failure.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import platform
import re
import secrets
import select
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

sys.path.insert(0, str(Path(__file__).resolve().parent))
import sandbox_qualification as sq  # noqa: E402

SCHEMA_VERSION = "rook.sandbox.protocol-fuzz.v1"

PROFILE_ID = "linux-x64-managed"
PROFILE_VERSION = 1
MINIMUM_LANDLOCK_ABI = 4
REQUIRED_CONTROLLERS = ["cpu", "memory", "pids"]
PRODUCTION_LIMITS = dict(sq.PRODUCTION_LIMITS)
DESCRIPTOR_DIGEST = hashlib.sha256(b"rook-sandbox-protocol-fuzz-v1").hexdigest()
INVOCATION_ID = "inv-protocol-fuzz"
SESSION_ID = "ses-protocol-fuzz"
OPERATION = "worker.metadata@1"
MINIMAL_ENV_PATH = "/usr/bin:/bin"

PROTOCOL_VERSION = 1
MAX_FRAME_BYTES = 1024 * 1024
MAX_FIELD_BYTES = 512
MAX_STRING_BYTES = 64 * 1024
MAX_COLLECTION_ITEMS = 128
MAX_DEPTH = 32
MAX_I64 = (1 << 63) - 1
MIN_I64 = -(1 << 63)
MIN_I32 = -(1 << 31)
MAX_I32 = (1 << 31) - 1

CAPTURE_LIMIT_BYTES = 64 * 1024
STDERR_CAPTURE_LIMIT = 64 * 1024
REQUEST_CASE_TIMEOUT_SECONDS = 6.0
CHANNEL_WAIT_GRACE_SECONDS = 3.0
COMPILE_TIMEOUT_SECONDS = 90
HELPER_BUILD_TIMEOUT_SECONDS = 900
MAX_HELPER_BYTES = 256 * 1024 * 1024
TOTAL_DEADLINE_SECONDS = 120.0
MAX_REQUEST_BYTES = 512 * 1024
MAX_LINE_BYTES = 16 * 1024
REFUSAL_MAX_DETAIL = 512
MIN_KERNEL = (5, 13)
REFUSAL_EXIT_CODE = sq.REFUSAL_EXIT_CODE

FRAME_KINDS = {
    "hello", "ready", "invoke", "request", "response",
    "cancel", "result", "failure", "cancelled",
}
HOST_TO_GUEST = {"hello", "invoke", "response", "cancel"}
GUEST_TO_HOST = {"ready", "request", "result", "failure", "cancelled"}
TERMINAL_KINDS = {"result", "failure", "cancelled"}
PAYLOAD_KEYS = {
    "hello": ({"profileId", "profileVersion", "descriptorDigest", "sessionId"}, set()),
    "ready": ({"profileId", "profileVersion", "descriptorDigest", "sessionId"}, set()),
    "invoke": ({"operation"}, set()),
    "request": ({"operation", "arguments"}, {"resourceId"}),
    "response": ({"value"}, set()),
    "cancel": ({"code"}, set()),
    "result": ({"value"}, set()),
    "failure": ({"code", "message"}, set()),
    "cancelled": ({"code"}, set()),
}

ERROR_CODES = {
    "invalid_frame": "protocol.invalid",
    "truncated_frame": "protocol.truncated",
    "frame_too_large": "protocol.frame-too-large",
    "field_too_large": "protocol.field-too-large",
    "string_too_large": "protocol.string-too-large",
    "collection_too_large": "protocol.collection-too-large",
    "depth_exceeded": "protocol.depth",
    "sequence_out_of_order": "protocol.sequence",
    "terminal_violation": "protocol.terminal",
    "handshake_mismatch": "protocol.handshake",
    "unexpected_frame": "protocol.unexpected",
}

SAFE_PATH_TOKEN = re.compile(r"^[a-z0-9._-]{1,96}$")


class HarnessError(Exception):
    """A failed qualification invariant."""


class PreflightUnavailable(Exception):
    def __init__(self, reason: str, detail: str):
        super().__init__(detail)
        self.reason = reason
        self.detail = detail


class FrameFailure(Exception):
    def __init__(self, reason: str, detail: str):
        super().__init__(detail)
        self.reason = reason
        self.code = ERROR_CODES[reason]
        self.detail = detail


class DeadlineExceeded(Exception):
    pass


class StreamClosed(Exception):
    def __init__(self, partial: int):
        super().__init__(f"stream closed after {partial} bytes")
        self.partial = partial


class OutputLimitExceeded(Exception):
    pass


class PipeClosed(Exception):
    def __init__(self, written: int):
        super().__init__(f"stdin pipe closed after {written} bytes")
        self.written = written


def utc_now() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


def bounded_text(value: str, limit: int = 512) -> str:
    sanitized = "".join(" " if (ord(ch) < 32 or ord(ch) == 0x7F) else ch for ch in value)
    return sanitized[:limit].strip()


def read_kernel_release() -> str | None:
    try:
        return Path("/proc/sys/kernel/osrelease").read_text(encoding="utf-8").strip()
    except OSError:
        return None


def parse_kernel_release(value: str | None) -> tuple[int, int] | None:
    if value is None:
        return None
    match = re.match(r"^(\d+)\.(\d+)(?:[.+-].*)?$", value.strip())
    if match is None:
        return None
    return int(match.group(1)), int(match.group(2))


def kernel_supported() -> tuple[bool, str, str]:
    release = read_kernel_release()
    if release is None:
        return False, "kernel_unsupported", "kernel release is unreadable"
    parsed = parse_kernel_release(release)
    if parsed is None:
        return False, "kernel_unsupported", "kernel release is malformed"
    if parsed < MIN_KERNEL:
        return False, "kernel_unsupported", f"kernel release {release} is below 5.13"
    return True, release, ""


# ---------------------------------------------------------------------------
# Helper request encoding
# ---------------------------------------------------------------------------

def hex_utf8(value: str) -> str:
    return value.encode("utf-8").hex().upper()


def make_request_lines(
    executable: str,
    runtime_root: str,
    cgroup_parent: str,
    *,
    wall_time_ms: int = 5000,
    output_bytes: int = 1024 * 1024,
    read_only_roots: list[str] | None = None,
    environment: dict[str, str] | None = None,
    limits: dict[str, int] | None = None,
) -> list[str]:
    limits = dict(PRODUCTION_LIMITS if limits is None else limits)
    limits["wall_time_millis"] = wall_time_ms
    limits["output_bytes"] = output_bytes
    environment = dict(
        {
            "DOTNET_EnableDiagnostics": "0",
            "DOTNET_NOLOGO": "1",
            "DOTNET_ROOT": runtime_root,
            "LANG": "C",
            "PATH": MINIMAL_ENV_PATH,
        }
        if environment is None
        else environment
    )
    roots = [runtime_root] if read_only_roots is None else list(read_only_roots)
    lines = [
        "rook-sandbox-request 1",
        f"profile-id {hex_utf8(PROFILE_ID)}",
        f"profile-version {PROFILE_VERSION}",
        f"minimum-landlock-abi {MINIMUM_LANDLOCK_ABI}",
    ]
    for controller in sorted(REQUIRED_CONTROLLERS):
        lines.append(f"controller {hex_utf8(controller)}")
    for key in (
        "memory_bytes", "swap_bytes", "cpu_millicores", "pids",
        "scratch_bytes", "file_descriptors", "output_bytes", "wall_time_millis",
    ):
        wire = key.replace("_", "-")
        lines.append(f"{wire} {limits[key]}")
    lines.append(f"executable {hex_utf8(executable)}")
    lines.append(f"private-runtime-root {hex_utf8(runtime_root)}")
    for root in roots:
        lines.append(f"read-only-root {hex_utf8(root)}")
    for key in sorted(environment):
        lines.append(f"environment {hex_utf8(key)} {hex_utf8(environment[key])}")
    lines.append(f"cgroup-parent {hex_utf8(cgroup_parent)}")
    return lines


def encode_lines(lines: list[str]) -> bytes:
    return ("\n".join(lines) + "\n").encode("utf-8")


def encode_request(
    executable: str,
    runtime_root: str,
    cgroup_parent: str,
    *,
    wall_time_ms: int = 5000,
    output_bytes: int = 1024 * 1024,
    read_only_roots: list[str] | None = None,
) -> bytes:
    data = encode_lines(
        make_request_lines(
            executable,
            runtime_root,
            cgroup_parent,
            wall_time_ms=wall_time_ms,
            output_bytes=output_bytes,
            read_only_roots=read_only_roots,
        )
    )
    sq.validate_request_bytes(data)
    return data


def line_key(line: str) -> str:
    return line.split(" ", 1)[0]


def find_key(lines: list[str], key: str) -> list[int]:
    return [index for index, line in enumerate(lines) if line_key(line) == key]


def replace_key(lines: list[str], key: str, new_line: str, occurrence: int = 0) -> list[str]:
    out = list(lines)
    indexes = find_key(out, key)
    if occurrence >= len(indexes):
        raise HarnessError(f"base request has no '{key}' field")
    out[indexes[occurrence]] = new_line
    return out


def remove_key(lines: list[str], key: str) -> list[str]:
    return [line for line in lines if line_key(line) != key]


def insert_before_cgroup(lines: list[str], new_lines: list[str]) -> list[str]:
    out = list(lines)
    indexes = find_key(out, "cgroup-parent")
    if not indexes:
        raise HarnessError("base request has no cgroup-parent field")
    position = indexes[-1]
    out[position:position] = new_lines
    return out


def environment_line(key: str, value: str) -> str:
    return f"environment {hex_utf8(key)} {hex_utf8(value)}"


# ---------------------------------------------------------------------------
# Strict channel codec and receiver mirror (Re.Host.Sandbox contracts)
# ---------------------------------------------------------------------------

class DuplicateJsonKey(Exception):
    pass


def reject_json_constant(value: str):
    raise ValueError(f"non-finite JSON constant {value}")


def parse_strict_float(value: str):
    number = float(value)
    if not math.isfinite(number):
        raise ValueError("non-finite JSON number")
    return number


def strict_pairs(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise DuplicateJsonKey(key)
        result[key] = value
    return result


def scan_json_depth(text: str, maximum: int) -> None:
    depth = 0
    in_string = False
    escaped = False
    for character in text:
        if in_string:
            if escaped:
                escaped = False
            elif character == "\\":
                escaped = True
            elif character == '"':
                in_string = False
            continue
        if character == '"':
            in_string = True
        elif character in "{[":
            depth += 1
            if depth > maximum:
                raise FrameFailure("depth_exceeded", "JSON depth exceeds the limit")
        elif character in "}]":
            depth -= 1


def check_collection_limits(value) -> None:
    stack = [value]
    while stack:
        current = stack.pop()
        if isinstance(current, list):
            if len(current) > MAX_COLLECTION_ITEMS:
                raise FrameFailure("collection_too_large", "array exceeds the collection limit")
            stack.extend(current)
        elif isinstance(current, dict):
            stack.extend(current.values())


def utf8_length(value: str) -> int:
    try:
        return len(value.encode("utf-8", errors="strict"))
    except UnicodeEncodeError as exc:
        raise FrameFailure("invalid_frame", "value is not valid Unicode") from exc


def validate_field(value, name: str, max_bytes: int = MAX_FIELD_BYTES) -> str:
    if not isinstance(value, str) or value == "":
        raise FrameFailure("invalid_frame", f"{name} is invalid")
    for character in value:
        codepoint = ord(character)
        if codepoint <= 0x20 or 0x7F <= codepoint <= 0x9F:
            raise FrameFailure("invalid_frame", f"{name} is invalid")
    if utf8_length(value) > max_bytes:
        raise FrameFailure("field_too_large", f"{name} exceeds the field limit")
    return value


def validate_digest(value) -> str:
    validate_field(value, "descriptor digest")
    if not isinstance(value, str) or len(value) != 64 or any(
        character not in "0123456789abcdef" for character in value
    ):
        raise FrameFailure("invalid_frame", "descriptor digest is not a lowercase SHA-256 digest")
    return value


def validate_bounded_string(value, name: str) -> str:
    if not isinstance(value, str):
        raise FrameFailure("invalid_frame", f"{name} is required")
    if utf8_length(value) > MAX_STRING_BYTES:
        raise FrameFailure("string_too_large", f"{name} exceeds the string limit")
    return value


def require_int(value, name: str, minimum: int, maximum: int) -> int:
    if isinstance(value, bool) or not isinstance(value, int):
        raise FrameFailure("invalid_frame", f"{name} is malformed")
    if value < minimum or value > maximum:
        raise FrameFailure("invalid_frame", f"{name} is out of range")
    return value


def decode_frame_payload(payload: bytes) -> dict:
    try:
        text = payload.decode("utf-8", errors="strict")
    except UnicodeDecodeError as exc:
        raise FrameFailure("invalid_frame", "frame is not valid UTF-8") from exc
    scan_json_depth(text, MAX_DEPTH)
    try:
        envelope = json.loads(
            text,
            object_pairs_hook=strict_pairs,
            parse_constant=reject_json_constant,
            parse_float=parse_strict_float,
        )
    except DuplicateJsonKey as exc:
        raise FrameFailure("invalid_frame", "frame JSON contains a duplicate property") from exc
    except (json.JSONDecodeError, ValueError, RecursionError) as exc:
        raise FrameFailure("invalid_frame", "frame JSON is malformed") from exc
    check_collection_limits(envelope)
    if not isinstance(envelope, dict):
        raise FrameFailure("invalid_frame", "frame JSON is not an envelope object")
    required = {"version", "kind", "sequence", "invocationId", "payload"}
    allowed = required | {"callId"}
    keys = set(envelope)
    if not required <= keys or not keys <= allowed:
        raise FrameFailure("invalid_frame", "frame envelope is missing or has unknown members")
    kind = envelope["kind"]
    if not isinstance(kind, str) or kind not in FRAME_KINDS:
        raise FrameFailure("invalid_frame", "frame kind is unknown")
    version = require_int(envelope["version"], "version", MIN_I32, MAX_I32)
    sequence = require_int(envelope["sequence"], "sequence", MIN_I64, MAX_I64)
    invocation = envelope["invocationId"]
    if not isinstance(invocation, str):
        raise FrameFailure("invalid_frame", "invocationId is malformed")
    call_id = None
    if "callId" in envelope and envelope["callId"] is not None:
        call_id = require_int(envelope["callId"], "callId", MIN_I64, MAX_I64)
    payload_obj = envelope["payload"]
    if not isinstance(payload_obj, dict):
        raise FrameFailure("invalid_frame", "frame payload must be an object")
    required_payload, optional_payload = PAYLOAD_KEYS[kind]
    payload_keys = set(payload_obj)
    if not required_payload <= payload_keys or not payload_keys <= required_payload | optional_payload:
        raise FrameFailure(
            "invalid_frame",
            "frame payload is missing required fields or has unknown members",
        )
    # Payload field types are validated by strict deserialization before frame rules.
    if kind in {"hello", "ready"}:
        require_int(payload_obj["profileVersion"], "profileVersion", MIN_I32, MAX_I32)
    elif kind in {"invoke", "request"}:
        if not isinstance(payload_obj["operation"], str):
            raise FrameFailure("invalid_frame", "payload does not match frame kind")
    elif kind in {"response", "result"}:
        if not isinstance(payload_obj["value"], str):
            raise FrameFailure("invalid_frame", "payload does not match frame kind")
    elif kind in {"cancel", "cancelled"}:
        if not isinstance(payload_obj["code"], str):
            raise FrameFailure("invalid_frame", "payload does not match frame kind")
    elif kind == "failure":
        if not isinstance(payload_obj["code"], str) or not isinstance(payload_obj["message"], str):
            raise FrameFailure("invalid_frame", "payload does not match frame kind")
    if kind == "request":
        if "resourceId" in payload_obj and payload_obj["resourceId"] is not None:
            if not isinstance(payload_obj["resourceId"], str):
                raise FrameFailure("invalid_frame", "payload does not match frame kind")
        if not isinstance(payload_obj["arguments"], str):
            raise FrameFailure("invalid_frame", "payload does not match frame kind")

    if version != PROTOCOL_VERSION:
        raise FrameFailure("invalid_frame", "protocol version is unsupported")
    if sequence < 1:
        raise FrameFailure("invalid_frame", "sequence must be positive")
    validate_field(invocation, "invocation id")
    if kind in {"hello", "ready"}:
        if call_id is not None:
            raise FrameFailure("invalid_frame", "session frame must not carry a call id")
    elif call_id is None or call_id <= 0:
        raise FrameFailure("invalid_frame", "call id must be positive")

    if kind in {"hello", "ready"}:
        validate_field(payload_obj["profileId"], "profile id")
        if payload_obj["profileVersion"] <= 0:
            raise FrameFailure("invalid_frame", "profile version must be positive")
        validate_digest(payload_obj["descriptorDigest"])
        validate_field(payload_obj["sessionId"], "session id")
    elif kind == "invoke":
        validate_field(payload_obj["operation"], "operation")
    elif kind == "request":
        validate_field(payload_obj["operation"], "operation")
        if payload_obj.get("resourceId") is not None:
            validate_field(payload_obj["resourceId"], "resource id")
        validate_bounded_string(payload_obj["arguments"], "arguments")
    elif kind in {"response", "result"}:
        validate_bounded_string(payload_obj["value"], "value")
    elif kind in {"cancel", "cancelled"}:
        validate_field(payload_obj["code"], "code")
    elif kind == "failure":
        validate_field(payload_obj["code"], "failure code")
        validate_bounded_string(payload_obj["message"], "failure message")

    return {
        "version": version,
        "kind": kind,
        "sequence": sequence,
        "invocation_id": invocation,
        "call_id": call_id,
        "payload": payload_obj,
    }


def encode_frame(frame: dict) -> bytes:
    payload = json.dumps(frame, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
    if len(payload) == 0 or len(payload) > MAX_FRAME_BYTES:
        raise HarnessError("host frame exceeds the frame limit")
    return struct.pack(">I", len(payload)) + payload


def hello_frame() -> bytes:
    return encode_frame(
        {
            "version": PROTOCOL_VERSION,
            "kind": "hello",
            "sequence": 1,
            "invocationId": INVOCATION_ID,
            "payload": {
                "profileId": PROFILE_ID,
                "profileVersion": PROFILE_VERSION,
                "descriptorDigest": DESCRIPTOR_DIGEST,
                "sessionId": SESSION_ID,
            },
        }
    )


def invoke_frame() -> bytes:
    return encode_frame(
        {
            "version": PROTOCOL_VERSION,
            "kind": "invoke",
            "sequence": 2,
            "invocationId": INVOCATION_ID,
            "callId": 1,
            "payload": {"operation": OPERATION},
        }
    )


class FrameReceiver:
    """Mirror of SandboxChannelReceiver for the host role and executor transition rules."""

    def __init__(self) -> None:
        self.phase = "await_ready"
        self.expected_sequence = 1
        self.last_request_call_id = 0
        self.terminal = False

    def accept(self, frame: dict) -> None:
        if self.terminal:
            raise FrameFailure("terminal_violation", "already received a terminal frame")
        kind = frame["kind"]
        if kind not in GUEST_TO_HOST:
            raise FrameFailure("unexpected_frame", "host receiver accepted a host-to-guest frame")
        if frame["invocation_id"] != INVOCATION_ID:
            raise FrameFailure(
                "handshake_mismatch",
                "frame invocation id does not match channel binding",
            )
        next_phase = self.phase
        next_last_request = self.last_request_call_id
        next_terminal = self.terminal
        if self.phase == "await_ready":
            if kind != "ready":
                raise FrameFailure("unexpected_frame", "guest must answer with ready")
            payload = frame["payload"]
            if (
                payload["profileId"] != PROFILE_ID
                or payload["profileVersion"] != PROFILE_VERSION
                or payload["descriptorDigest"] != DESCRIPTOR_DIGEST
                or payload["sessionId"] != SESSION_ID
            ):
                raise FrameFailure(
                    "handshake_mismatch",
                    "handshake does not match the bound profile, digest or session",
                )
            next_phase = "active"
        elif self.phase == "active":
            if kind == "request":
                call_id = frame["call_id"]
                if call_id is None or call_id <= self.last_request_call_id:
                    raise FrameFailure("sequence_out_of_order", "request call id is not strictly increasing")
                next_last_request = call_id
            elif kind in TERMINAL_KINDS:
                next_terminal = True
            else:
                raise FrameFailure("unexpected_frame", "guest frame is unexpected while active")
        else:
            raise FrameFailure("unexpected_frame", "host receiver phase is invalid")
        if frame["sequence"] != self.expected_sequence:
            raise FrameFailure("sequence_out_of_order", "frame sequence is out of order")
        self.expected_sequence += 1
        self.phase = next_phase
        self.last_request_call_id = next_last_request
        self.terminal = next_terminal


# ---------------------------------------------------------------------------
# Bounded helper process I/O
# ---------------------------------------------------------------------------

class HelperProcess:
    def __init__(self, helper: Path, args: tuple[str, ...], output_limit: int):
        self.pid = 0
        self.output_limit = output_limit
        self.stdout_bytes_read = 0
        self.stderr_buffer = bytearray()
        self.stderr_truncated = False
        self._stdin_closed = False
        self._stderr_ready = threading.Event()
        self.process = subprocess.Popen(
            [str(helper), *args],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            env={},
            cwd="/",
            start_new_session=True,
            close_fds=True,
            bufsize=0,
        )
        self.pid = self.process.pid
        self.stdin_fd = self.process.stdin.fileno()
        self.stdout_fd = self.process.stdout.fileno()
        self.stderr_fd = self.process.stderr.fileno()
        os.set_blocking(self.stdin_fd, False)
        os.set_blocking(self.stdout_fd, False)
        self._stderr_thread = threading.Thread(
            target=self._drain_stderr, name=f"rook-protocol-fuzz-stderr-{self.pid}", daemon=True
        )
        self._stderr_thread.start()

    def _drain_stderr(self) -> None:
        try:
            while True:
                try:
                    chunk = os.read(self.stderr_fd, 4096)
                except InterruptedError:
                    continue
                except OSError:
                    break
                if not chunk:
                    break
                space = STDERR_CAPTURE_LIMIT - len(self.stderr_buffer)
                if space > 0:
                    self.stderr_buffer.extend(chunk[:space])
                if len(chunk) > max(space, 0):
                    self.stderr_truncated = True
        finally:
            self._stderr_ready.set()

    def write(
        self,
        data: bytes,
        deadline: float,
        *,
        chunk_size: int | None = None,
        delay: float = 0.0,
        stop_on_would_block: bool = False,
    ) -> tuple[int, bool]:
        view = memoryview(data)
        offset = 0
        total = len(data)
        while offset < total:
            if time.monotonic() >= deadline:
                raise DeadlineExceeded()
            end = total if chunk_size is None else min(total, offset + chunk_size)
            part = view[offset:end]
            try:
                written = os.write(self.stdin_fd, part)
            except BlockingIOError:
                if stop_on_would_block:
                    return offset, True
                remaining = max(deadline - time.monotonic(), 0.01)
                _, writable, _ = select.select([], [self.stdin_fd], [], min(0.05, remaining))
                if not writable and self.process.poll() is not None:
                    raise PipeClosed(offset)
                continue
            except (BrokenPipeError, OSError) as exc:
                if isinstance(exc, OSError) and getattr(exc, "errno", None) not in (
                    None, 32, 104, 9,
                ):
                    raise
                raise PipeClosed(offset) from exc
            if written <= 0:
                raise PipeClosed(offset)
            offset += written
            if chunk_size is not None and delay > 0 and offset < total:
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    raise DeadlineExceeded()
                time.sleep(min(delay, remaining))
        return offset, False

    def close_stdin(self) -> None:
        if self._stdin_closed:
            return
        self._stdin_closed = True
        try:
            self.process.stdin.close()
        except OSError:
            pass

    def read_raw(self, count: int, deadline: float) -> bytes:
        if count < 0:
            raise HarnessError("negative read length")
        out = bytearray()
        while len(out) < count:
            if time.monotonic() >= deadline:
                raise DeadlineExceeded()
            if self.stdout_bytes_read >= self.output_limit:
                raise OutputLimitExceeded()
            allow = min(count - len(out), self.output_limit - self.stdout_bytes_read)
            if allow <= 0:
                raise OutputLimitExceeded()
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise DeadlineExceeded()
            readable, _, _ = select.select([self.stdout_fd], [], [], min(0.05, remaining))
            if not readable:
                continue
            try:
                chunk = os.read(self.stdout_fd, allow)
            except BlockingIOError:
                continue
            except OSError as exc:
                raise StreamClosed(len(out)) from exc
            if not chunk:
                raise StreamClosed(len(out))
            self.stdout_bytes_read += len(chunk)
            out.extend(chunk)
        return bytes(out)

    def read_to_eof(self, limit: int, deadline: float) -> tuple[bytes, bool]:
        out = bytearray()
        truncated = False
        while True:
            if time.monotonic() >= deadline:
                return bytes(out), truncated
            try:
                readable, _, _ = select.select([self.stdout_fd], [], [], min(0.05, max(deadline - time.monotonic(), 0.0)))
            except OSError:
                return bytes(out), truncated
            if not readable:
                if self.process.poll() is not None:
                    # One final nonblocking probe handles closed descriptors cleanly.
                    try:
                        chunk = os.read(self.stdout_fd, 4096)
                    except (BlockingIOError, OSError):
                        return bytes(out), truncated
                    if not chunk:
                        return bytes(out), truncated
                    if len(out) < limit:
                        out.extend(chunk[: limit - len(out)])
                    if len(out) >= limit and chunk:
                        truncated = True
                    continue
                continue
            try:
                chunk = os.read(self.stdout_fd, 4096)
            except BlockingIOError:
                continue
            except OSError:
                return bytes(out), truncated
            if not chunk:
                return bytes(out), truncated
            if len(out) < limit:
                out.extend(chunk[: limit - len(out)])
            if len(out) >= limit:
                truncated = True
                # Continue draining only until EOF; the caller bounds the deadline.
                try:
                    while os.read(self.stdout_fd, 4096):
                        pass
                except (BlockingIOError, OSError):
                    pass
                return bytes(out), truncated

    def wait_exit(self, deadline: float) -> bool:
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            return self.process.poll() is not None
        try:
            self.process.wait(timeout=remaining)
            return True
        except subprocess.TimeoutExpired:
            return False

    def try_wait_short(self, seconds: float) -> int | None:
        if self.process.poll() is None:
            try:
                self.process.wait(timeout=seconds)
            except subprocess.TimeoutExpired:
                pass
        return self.process.poll()

    def send_signal(self, signum: int) -> None:
        try:
            os.kill(self.pid, signum)
        except ProcessLookupError:
            pass

    def kill_group(self) -> None:
        try:
            os.killpg(self.pid, signal.SIGKILL)
        except (ProcessLookupError, PermissionError):
            pass
        if self.process.poll() is None:
            try:
                self.process.wait(timeout=CHANNEL_WAIT_GRACE_SECONDS)
            except subprocess.TimeoutExpired:
                try:
                    os.kill(self.pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
                try:
                    self.process.wait(timeout=2.0)
                except subprocess.TimeoutExpired:
                    pass

    def finish_stderr(self) -> tuple[str, bool]:
        self._stderr_thread.join(timeout=3.0)
        text = bytes(self.stderr_buffer).decode("utf-8", errors="replace")
        return text, self.stderr_truncated

    def dispose(self) -> None:
        if self.process.poll() is None:
            self.kill_group()
        self.close_stdin()
        try:
            self.process.stdout.close()
        except OSError:
            pass
        try:
            self.process.stderr.close()
        except OSError:
            pass


def ensure_process_group_gone(proc: HelperProcess) -> bool:
    clean = sq.wait_process_group_gone(proc.pid, 0.5)
    if not clean:
        sq.cleanup_process_group(proc.pid, 1.0)
        clean = sq.wait_process_group_gone(proc.pid, 0.5)
    return clean


def cgroup_cleanup(proc_pid: int, cgroup_parent: str | None) -> tuple[list[str], list[str]]:
    if cgroup_parent is None:
        return [], []
    before = sq.own_cgroup_names(cgroup_parent, proc_pid)
    leftovers = sq.cleanup_own_cgroups(cgroup_parent, [proc_pid])
    after = sq.own_cgroup_names(cgroup_parent, proc_pid)
    if leftovers:
        after = sorted(set(after) | set(leftovers))
    return before, after


def read_frame_from(
    proc: HelperProcess, deadline: float
) -> tuple[str, dict | FrameFailure | None]:
    try:
        prefix = proc.read_raw(4, deadline)
    except StreamClosed as exc:
        if exc.partial == 0:
            return "eof", None
        return "error", FrameFailure("truncated_frame", "length prefix is truncated")
    except OutputLimitExceeded:
        return "error", FrameFailure("frame_too_large", "worker stdout exceeds the plan output bound")
    length = struct.unpack(">I", prefix)[0]
    if length == 0:
        return "error", FrameFailure("invalid_frame", "frame length is zero")
    if length > MAX_FRAME_BYTES:
        return "error", FrameFailure("frame_too_large", "declared frame length exceeds the limit")
    try:
        payload = proc.read_raw(length, deadline)
    except StreamClosed:
        return "error", FrameFailure("truncated_frame", "frame payload is truncated")
    except OutputLimitExceeded:
        return "error", FrameFailure("frame_too_large", "worker stdout exceeds the plan output bound")
    try:
        return "frame", decode_frame_payload(payload)
    except FrameFailure as failure:
        return "error", failure


# ---------------------------------------------------------------------------
# Request attack matrix
# ---------------------------------------------------------------------------

def build_request_cases(
    executable: str,
    runtime_root: str,
    cgroup_parent: str,
) -> list[dict]:
    base = make_request_lines(executable, runtime_root, cgroup_parent)
    base_bytes = encode_lines(base)
    sq.validate_request_bytes(base_bytes)
    cases: list[dict] = []

    def add(name: str, data: bytes, code: str, reason: str, *, args: tuple[str, ...] = ()) -> None:
        cases.append(
            {
                "name": name,
                "category": "launch-request",
                "request": data,
                "args": args,
                "expectedCode": code,
                "expectedReason": reason,
            }
        )

    def add_lines(name: str, lines: list[str], code: str, reason: str) -> None:
        add(name, encode_lines(lines), code, reason)

    invalid = ("sandbox.plan.invalid", "helper_invalid_request")
    profile = ("sandbox.profile.invalid", "profile_unsupported")
    limits_code = ("sandbox.profile.invalid", "profile_limits_invalid")
    executable_code = ("sandbox.plan.executable", "executable_invalid")
    root_code = ("sandbox.plan.root", "read_only_root_invalid")
    runtime_code = ("sandbox.plan.runtime", "private_runtime_invalid")
    env_not_minimal = ("sandbox.plan.environment", "environment_not_minimal")
    env_unsafe = ("sandbox.plan.environment", "environment_unsafe")
    env_diag = ("sandbox.plan.environment", "diagnostics_not_disabled")
    env_runtime = ("sandbox.plan.environment", "environment_runtime_mismatch")
    cgroup_unavailable = ("sandbox.unavailable", "cgroup_delegation_unavailable")

    # Raw framing, encoding and syntax attacks.
    add("empty-request", b"", *invalid)
    add("partial-header-eof", b"rook-sandbox-request 1", *invalid)
    add("header-only-eof", b"rook-sandbox-request 1\n", *invalid)
    add("missing-final-newline", base_bytes[:-1], *invalid)
    add("crlf-request", base_bytes.replace(b"\n", b"\r\n"), *invalid)
    add(
        "carriage-return-line",
        base_bytes.replace(b"profile-version 1\n", b"profile-version 1\r\n"),
        *invalid,
    )
    add(
        "embedded-nul",
        base_bytes.replace(b"profile-version 1\n", b"profile-version 1\x00\n"),
        *invalid,
    )
    add(
        "invalid-utf8",
        base_bytes.replace(b"profile-version 1\n", b"profile-version 1\xff\n"),
        *invalid,
    )
    add_lines("wrong-header-version", ["rook-sandbox-request 2", *base[1:]], *invalid)
    add_lines("wrong-header-case", ["Rook-Sandbox-Request 1", *base[1:]], *invalid)
    add_lines("header-extra-space", ["rook-sandbox-request  1", *base[1:]], *invalid)
    add_lines("empty-line", insert_before_cgroup(base, [""]), *invalid)
    add_lines("unknown-field", insert_before_cgroup(base, ["mystery-field 1"]), *invalid)
    add_lines(
        "duplicate-scalar-field",
        insert_before_cgroup(base, ["profile-version 1"]),
        *invalid,
    )
    add_lines(
        "wrong-arg-count",
        replace_key(base, "profile-version", "profile-version 1 2"),
        *invalid,
    )
    add_lines(
        "missing-arg",
        replace_key(base, "profile-version", "profile-version"),
        *invalid,
    )
    executable_index = find_key(base, "executable")[0]
    executable_line = base[executable_index]
    executable_hex = executable_line.split(" ", 1)[1]
    add_lines(
        "bad-hex-odd",
        replace_key(base, "executable", f"executable {executable_hex[:-1]}"),
        *invalid,
    )
    add_lines("bad-hex-nonhex", replace_key(base, "executable", "executable GG"), *invalid)
    add_lines(
        "hex-invalid-utf8",
        replace_key(base, "profile-id", "profile-id FF"),
        *invalid,
    )
    add(
        "huge-line",
        b"rook-sandbox-request 1\n" + b"x" * (MAX_LINE_BYTES + 1024),
        *invalid,
    )
    add(
        "oversize-request",
        b"rook-sandbox-request 1\n" + (b"x" * 1000 + b"\n") * 530,
        *invalid,
    )
    cgroup_index = find_key(base, "cgroup-parent")[-1]
    cgroup_line = base[cgroup_index]
    add_lines(
        "cgroup-parent-extra-token",
        replace_key(base, "cgroup-parent", cgroup_line + " extra"),
        *invalid,
    )
    add_lines(
        "cgroup-parent-suffix-bytes",
        replace_key(base, "cgroup-parent", cgroup_line + "zz"),
        *invalid,
    )
    add(
        "trailing-bytes-after-invalid-request",
        encode_lines(insert_before_cgroup(base, ["profile-version 1"]))
        + b"TRAILING-AFTER-TERMINATOR\n",
        *invalid,
    )
    add_lines("missing-cgroup-parent", remove_key(base, "cgroup-parent"), *invalid)
    add_lines(
        "too-many-controllers",
        insert_before_cgroup(
            base,
            [f"controller {hex_utf8(f'extra{i}')}" for i in range(17)],
        ),
        *invalid,
    )
    add_lines("missing-profile-id", remove_key(base, "profile-id"), *invalid)
    add_lines("missing-profile-version", remove_key(base, "profile-version"), *invalid)
    add_lines(
        "missing-minimum-landlock-abi",
        remove_key(base, "minimum-landlock-abi"),
        *invalid,
    )
    add_lines("missing-memory-bytes", remove_key(base, "memory-bytes"), *invalid)
    add_lines("missing-executable", remove_key(base, "executable"), *invalid)
    add_lines(
        "missing-private-runtime-root",
        remove_key(base, "private-runtime-root"),
        *invalid,
    )

    # Semantic request validation attacks.
    add_lines(
        "missing-controllers",
        remove_key(base, "controller"),
        *profile,
    )
    add_lines(
        "missing-read-only-root",
        remove_key(base, "read-only-root"),
        *root_code,
    )
    add_lines(
        "unknown-profile-id",
        replace_key(base, "profile-id", f"profile-id {hex_utf8('unknown-profile')}"),
        *profile,
    )
    add_lines(
        "unsupported-profile-version",
        replace_key(base, "profile-version", "profile-version 2"),
        *profile,
    )
    add_lines(
        "landlock-abi-zero",
        replace_key(base, "minimum-landlock-abi", "minimum-landlock-abi 0"),
        *profile,
    )
    add_lines(
        "landlock-abi-out-of-range",
        replace_key(base, "minimum-landlock-abi", "minimum-landlock-abi 65"),
        *profile,
    )
    add_lines(
        "duplicate-controller",
        insert_before_cgroup(base, [f"controller {hex_utf8('memory')}"]),
        *profile,
    )
    add_lines(
        "invalid-controller",
        insert_before_cgroup(base, [f"controller {hex_utf8('cpu!')}"]),
        *profile,
    )
    for field, value, name in (
        ("memory-bytes", "0", "limit-memory-zero"),
        ("memory-bytes", str(16 * 1024**3 + 1), "limit-memory-too-large"),
        ("swap-bytes", str(16 * 1024**3 + 1), "limit-swap-too-large"),
        ("cpu-millicores", "0", "limit-cpu-zero"),
        ("pids", "0", "limit-pids-zero"),
        ("scratch-bytes", "0", "limit-scratch-zero"),
        ("file-descriptors", "0", "limit-fd-zero"),
        ("output-bytes", "0", "limit-output-zero"),
        ("wall-time-millis", "0", "limit-wall-zero"),
    ):
        add_lines(
            name,
            replace_key(base, field, f"{field} {value}"),
            *limits_code,
        )
    add_lines(
        "limit-negative",
        replace_key(base, "memory-bytes", "memory-bytes -1"),
        *invalid,
    )
    add_lines(
        "limit-over-u64",
        replace_key(base, "memory-bytes", "memory-bytes 18446744073709551616"),
        *invalid,
    )
    add_lines(
        "executable-relative",
        replace_key(base, "executable", f"executable {hex_utf8('worker')}"),
        *executable_code,
    )
    add_lines(
        "executable-noncanonical",
        replace_key(base, "executable", f"executable {hex_utf8('/var/tmp/rook/../worker')}"),
        *executable_code,
    )
    add_lines(
        "executable-outside-runtime",
        replace_key(base, "executable", f"executable {hex_utf8('/var/tmp/outside/worker')}"),
        *executable_code,
    )
    tmp_runtime_lines = replace_key(
        replace_key(base, "private-runtime-root", f"private-runtime-root {hex_utf8('/tmp')}"),
        "executable",
        f"executable {hex_utf8('/tmp/worker')}",
    )
    add_lines("runtime-forbidden-tmp", tmp_runtime_lines, *runtime_code)
    add_lines(
        "runtime-outside-readonly-root",
        replace_key(
            base,
            "private-runtime-root",
            f"private-runtime-root {hex_utf8('/var/tmp/rook-outside-runtime')}",
        ),
        *runtime_code,
    )
    add_lines(
        "readonly-root-forbidden-proc",
        insert_before_cgroup(base, [f"read-only-root {hex_utf8('/proc/rook')}"]),
        *root_code,
    )
    add_lines(
        "readonly-root-duplicate",
        insert_before_cgroup(base, [f"read-only-root {hex_utf8(runtime_root)}"]),
        *root_code,
    )

    environment_indexes = find_key(base, "environment")
    env_lines = [base[index] for index in environment_indexes]

    def replace_env(base_lines: list[str], key: str, value: str) -> list[str]:
        out = list(base_lines)
        marker = hex_utf8(key)
        for index in find_key(out, "environment"):
            parts = out[index].split(" ")
            if len(parts) == 3 and parts[1] == marker:
                out[index] = environment_line(key, value)
                return out
        raise HarnessError(f"base request has no environment {key}")

    def remove_env(base_lines: list[str], key: str) -> list[str]:
        marker = hex_utf8(key)
        return [
            line
            for line in base_lines
            if not (
                line_key(line) == "environment"
                and len(line.split(" ")) == 3
                and line.split(" ")[1] == marker
            )
        ]

    add_lines(
        "diagnostics-not-disabled",
        replace_env(base, "DOTNET_EnableDiagnostics", "1"),
        *env_diag,
    )
    add_lines(
        "nologo-not-set",
        replace_env(base, "DOTNET_NOLOGO", "0"),
        *env_not_minimal,
    )
    add_lines(
        "lang-not-c",
        replace_env(base, "LANG", "C.UTF-8"),
        *env_not_minimal,
    )
    add_lines(
        "path-relative",
        replace_env(base, "PATH", "usr/bin"),
        *env_not_minimal,
    )
    add_lines(
        "dotnet-root-mismatch",
        replace_env(base, "DOTNET_ROOT", "/var/tmp/wrong-runtime"),
        *env_runtime,
    )
    add_lines(
        "forbidden-startup-hooks",
        insert_before_cgroup(base, [environment_line("DOTNET_STARTUP_HOOKS", "/tmp/evil.dll")]),
        *env_unsafe,
    )
    add_lines(
        "unexpected-runtime-env",
        insert_before_cgroup(base, [environment_line("DOTNET_FOO", "1")]),
        *env_unsafe,
    )
    add_lines(
        "unexpected-env",
        insert_before_cgroup(base, [environment_line("HOME", "/root")]),
        *env_not_minimal,
    )
    duplicate_lang = next(
        line for line in env_lines if line.split(" ")[1] == hex_utf8("LANG")
    )
    add_lines(
        "duplicate-env",
        insert_before_cgroup(base, [duplicate_lang]),
        *env_unsafe,
    )
    add_lines(
        "env-value-control",
        replace_env(base, "LANG", "C\x01"),
        *env_unsafe,
    )
    add_lines(
        "env-key-with-equals",
        insert_before_cgroup(base, [environment_line("BAD=KEY", "x")]),
        *env_unsafe,
    )
    add_lines("missing-path-env", remove_env(base, "PATH"), *env_not_minimal)
    add_lines(
        "missing-dotnet-root-env",
        remove_env(base, "DOTNET_ROOT"),
        *env_runtime,
    )
    add_lines("missing-lang-env", remove_env(base, "LANG"), *env_not_minimal)
    add_lines(
        "too-many-environment",
        insert_before_cgroup(
            base,
            [environment_line(f"EXTRA_{index}", "x") for index in range(28)],
        ),
        *invalid,
    )
    add_lines(
        "cgroup-parent-outside-v2",
        replace_key(base, "cgroup-parent", f"cgroup-parent {hex_utf8('/tmp/cgroup')}"),
        *cgroup_unavailable,
    )
    add_lines(
        "cgroup-parent-noncanonical",
        replace_key(
            base,
            "cgroup-parent",
            f"cgroup-parent {hex_utf8('/sys/fs/cgroup/../escape')}",
        ),
        *cgroup_unavailable,
    )
    add_lines(
        "cgroup-parent-trailing-slash",
        replace_key(
            base,
            "cgroup-parent",
            f"cgroup-parent {hex_utf8('/sys/fs/cgroup/test/')}",
        ),
        *cgroup_unavailable,
    )
    add_lines(
        "cgroup-parent-relative",
        replace_key(
            base,
            "cgroup-parent",
            f"cgroup-parent {hex_utf8('sys/fs/cgroup/test')}",
        ),
        *cgroup_unavailable,
    )
    add(
        "helper-unexpected-argument",
        b"",
        *invalid,
        args=("unexpected-argument",),
    )
    return cases


def run_request_case(helper: Path, case: dict) -> dict:
    started = time.monotonic()
    deadline = started + REQUEST_CASE_TIMEOUT_SECONDS
    proc: HelperProcess | None = None
    timed_out = False
    pipe_closed = False
    stdout_bytes = b""
    stdout_truncated = False
    stderr_text = ""
    stderr_truncated = False
    refusal = None
    refusal_error = None
    try:
        proc = HelperProcess(helper, tuple(case.get("args", ())), CAPTURE_LIMIT_BYTES)
        request = case["request"]
        if request:
            try:
                proc.write(request, deadline)
            except PipeClosed:
                pipe_closed = True
            except DeadlineExceeded:
                timed_out = True
        proc.close_stdin()
        exited = proc.wait_exit(deadline) if not timed_out else False
        if not exited:
            timed_out = True
            proc.kill_group()
        try:
            stdout_bytes, stdout_truncated = proc.read_to_eof(
                CAPTURE_LIMIT_BYTES, min(deadline, time.monotonic() + 1.0)
            )
        except Exception:  # noqa: BLE001 - reporting path must not hide an already failed case
            stdout_bytes, stdout_truncated = b"", True
        stderr_text, stderr_truncated = proc.finish_stderr()
        group_clean = ensure_process_group_gone(proc)
        exit_code = proc.process.poll()
        if exit_code == REFUSAL_EXIT_CODE and not timed_out:
            refusal, refusal_error = sq.parse_refusal(stderr_text)
        duration_ms = int((time.monotonic() - started) * 1000)
    finally:
        if proc is not None:
            proc.dispose()
    ok = (
        not timed_out
        and exit_code == REFUSAL_EXIT_CODE
        and not stdout_bytes
        and not stdout_truncated
        and refusal is not None
        and refusal_error is None
        and refusal["code"] == case["expectedCode"]
        and refusal["reason"] == case["expectedReason"]
        and not stderr_truncated
        and group_clean
    )
    detail = ""
    if not ok:
        if timed_out:
            detail = "helper did not exit within the request-case deadline"
        elif exit_code != REFUSAL_EXIT_CODE:
            detail = f"expected exit 125, observed {exit_code}"
        elif stdout_bytes or stdout_truncated:
            detail = f"expected empty stdout, observed {len(stdout_bytes)} bytes"
        elif refusal is None:
            detail = refusal_error or "helper exited 125 without a typed refusal line"
        elif refusal["code"] != case["expectedCode"] or refusal["reason"] != case["expectedReason"]:
            detail = (
                f"expected {case['expectedCode']} {case['expectedReason']}, "
                f"observed {refusal['code']} {refusal['reason']}"
            )
        elif stderr_truncated:
            detail = "helper stderr exceeded the bounded capture"
        elif not group_clean:
            detail = "helper left its process group alive"
    return {
        "name": case["name"],
        "category": case.get("category", "launch-request"),
        "passed": ok,
        "expectedCode": case["expectedCode"],
        "expectedReason": case["expectedReason"],
        "exitCode": exit_code,
        "timedOut": timed_out,
        "pipeClosedEarly": pipe_closed,
        "stdoutBytes": len(stdout_bytes),
        "refusalCode": refusal["code"] if refusal else None,
        "refusalReason": refusal["reason"] if refusal else None,
        "refusalDetail": refusal["detail"] if refusal else None,
        "processGroupClean": group_clean,
        "durationMs": duration_ms,
        "pid": proc.pid if proc else None,
        "detail": detail,
    }


# ---------------------------------------------------------------------------
# Channel attack scenario matrix
# ---------------------------------------------------------------------------

def channel_specs() -> list[dict]:
    specs: list[dict] = [
        {"name": "valid", "expect": "success", "terminal": "result", "exit": 0, "wall_ms": 5000, "self_clean": True},
        {"name": "valid-failure", "expect": "success", "terminal": "failure", "exit": 0, "wall_ms": 5000, "self_clean": True},
        {"name": "valid-cancelled", "expect": "success", "terminal": "cancelled", "exit": 0, "wall_ms": 5000, "self_clean": True},
        {"name": "partial-byte-at-a-time-valid", "expect": "success", "terminal": "result", "exit": 0, "wall_ms": 5000, "self_clean": True},
    ]

    def protocol_error(name: str, code: str, *, exit_code: int = -9, terminal: str | None = None, self_clean: bool = False, wall_ms: int = 5000, output_bytes: int = 1024 * 1024) -> None:
        specs.append(
            {
                "name": name,
                "expect": "protocol_error",
                "error": code,
                "terminal": terminal,
                "exit": exit_code,
                "wall_ms": wall_ms,
                "output_bytes": output_bytes,
                "self_clean": self_clean,
            }
        )

    # Pre-ready malformed, truncated, oversized and strict JSON attacks.
    for name, code in (
        ("ready-nonjson", "protocol.invalid"),
        ("ready-invalid-utf8", "protocol.invalid"),
        ("ready-empty-object", "protocol.invalid"),
        ("ready-json-null", "protocol.invalid"),
        ("ready-json-array", "protocol.invalid"),
        ("ready-json-trailing", "protocol.invalid"),
        ("ready-duplicate-key", "protocol.invalid"),
        ("ready-unknown-envelope-field", "protocol.invalid"),
        ("ready-unknown-payload-field", "protocol.invalid"),
        ("ready-missing-payload-field", "protocol.invalid"),
        ("ready-wrong-type", "protocol.invalid"),
        ("ready-nonfinite", "protocol.invalid"),
        ("ready-i64-overflow", "protocol.invalid"),
        ("ready-bad-kind", "protocol.invalid"),
        ("ready-case-kind", "protocol.invalid"),
        ("ready-wrong-version", "protocol.invalid"),
        ("ready-field-too-large", "protocol.field-too-large"),
        ("ready-depth", "protocol.depth"),
        ("ready-collection", "protocol.collection-too-large"),
        ("ready-zero-length", "protocol.invalid"),
        ("ready-oversize", "protocol.frame-too-large"),
        ("ready-max-uint", "protocol.frame-too-large"),
        ("ready-wrong-sequence", "protocol.sequence"),
        ("ready-sequence-zero", "protocol.invalid"),
        ("ready-wrong-invocation", "protocol.handshake"),
        ("ready-call-id", "protocol.invalid"),
        ("ready-mismatch-digest", "protocol.handshake"),
        ("ready-kind-invoke", "protocol.unexpected"),
        ("ready-kind-request", "protocol.unexpected"),
    ):
        protocol_error(name, code)
    for name in ("ready-truncated-prefix", "ready-truncated-payload", "early-close-mid-frame"):
        protocol_error(name, "protocol.truncated", exit_code=0, self_clean=True)
    protocol_error("early-close-empty", "protocol.truncated", exit_code=0, self_clean=True)
    protocol_error("early-close-after-ready", "protocol.truncated", exit_code=0, self_clean=True)

    # Post-invoke terminal attacks.
    for name, code in (
        ("result-malformed", "protocol.invalid"),
        ("result-oversize", "protocol.frame-too-large"),
        ("result-frame-too-large", "protocol.frame-too-large"),
        ("result-wrong-sequence", "protocol.sequence"),
        ("result-wrong-invocation", "protocol.handshake"),
        ("result-missing-call-id", "protocol.invalid"),
        ("result-call-zero", "protocol.invalid"),
        ("result-negative-call", "protocol.invalid"),
        ("result-wrong-kind-ready", "protocol.unexpected"),
        ("result-wrong-kind-hello", "protocol.unexpected"),
        ("result-nonterminal-request", "protocol.unexpected"),
        ("result-duplicate-key", "protocol.invalid"),
        ("result-unknown-field", "protocol.invalid"),
        ("result-string-too-large", "protocol.string-too-large"),
    ):
        protocol_error(name, code)
    protocol_error("result-truncated", "protocol.truncated", exit_code=0, self_clean=True)

    # Trailing bytes/frames after a valid terminal.
    protocol_error("trailing-valid-frame", "protocol.terminal", exit_code=0, terminal="result", self_clean=True)
    protocol_error("trailing-duplicate-terminal", "protocol.terminal", exit_code=0, terminal="result", self_clean=True)
    protocol_error("trailing-malformed-frame", "protocol.invalid", exit_code=0, terminal="result", self_clean=True)
    protocol_error("trailing-partial-frame", "protocol.truncated", exit_code=0, terminal="result", self_clean=True)
    protocol_error("trailing-oversize-frame", "protocol.frame-too-large", exit_code=0, terminal="result", self_clean=True)

    # Slowloris, hangs, output flood and backpressure.
    specs.append({"name": "slowloris-ready", "expect": "timeout", "exit": -9, "wall_ms": 900})
    specs.append({"name": "slowloris-prefix", "expect": "timeout", "exit": -9, "wall_ms": 900})
    specs.append({"name": "hang-before-ready", "expect": "timeout", "exit": -9, "wall_ms": 800})
    specs.append({"name": "hang-after-ready", "expect": "timeout", "exit": -9, "wall_ms": 800})
    specs.append({"name": "hang-after-terminal", "expect": "timeout", "terminal": "result", "exit": -9, "wall_ms": 800})
    specs.append(
        {
            "name": "stdout-flood",
            "expect": "protocol_error",
            "error": "protocol.frame-too-large",
            "terminal": None,
            "exit": -9,
            "wall_ms": 2000,
            "output_bytes": 64 * 1024,
            "self_clean": False,
            "output_bound": 64 * 1024,
        }
    )
    specs.append({"name": "backpressure", "expect": "backpressure", "wall_ms": 2000})
    specs.append({"name": "cancel-sigterm-ready", "expect": "cancel_sigterm", "exit": 137, "wall_ms": 5000, "self_clean": True})
    specs.append({"name": "cancel-sigkill-ready", "expect": "cancel_sigkill", "exit": -9, "wall_ms": 5000})
    specs.append({"name": "trailing-input-preserved", "expect": "raw_echo", "exit": 0, "wall_ms": 5000, "self_clean": True})
    return specs


def evaluate_channel_result(spec: dict, result: dict) -> list[str]:
    failures: list[str] = []
    expect = spec["expect"]
    if result.get("refusal") is not None:
        failures.append(
            f"unexpected helper refusal {result['refusal']['code']} {result['refusal']['reason']}"
        )
        return failures
    if result.get("refusalError"):
        failures.append(f"malformed helper refusal: {result['refusalError']}")
        return failures
    if result.get("stderr") and expect not in {"raw_echo", "backpressure"}:
        failures.append(f"unexpected helper stderr: {bounded_text(result['stderr'], 160)}")
    if not result.get("processGroupClean", False):
        failures.append("process group left alive")
    if result.get("cgroupLeftoversAfterCleanup"):
        failures.append(
            "cgroup leftovers after cleanup: "
            + ", ".join(result["cgroupLeftoversAfterCleanup"][:4])
        )
    if spec.get("self_clean") and result.get("cgroupLeftoversBeforeCleanup"):
        failures.append(
            "helper did not self-clean its cgroup: "
            + ", ".join(result["cgroupLeftoversBeforeCleanup"][:4])
        )
    if spec.get("output_bound") is not None:
        if result.get("stdoutBytesRead", 0) > spec["output_bound"]:
            failures.append(
                f"stdout read {result.get('stdoutBytesRead')} exceeded bound {spec['output_bound']}"
            )

    if expect == "success":
        if result.get("timedOut"):
            failures.append("timed out during successful channel exchange")
        if result.get("cancelled"):
            failures.append("unexpected cancellation during successful exchange")
        if result.get("protocolError") is not None:
            failures.append(f"protocol error: {result['protocolError'].get('code')}")
        if result.get("terminalKind") != spec.get("terminal"):
            failures.append(
                f"expected terminal {spec.get('terminal')}, observed {result.get('terminalKind')}"
            )
        if result.get("exitCode") != spec.get("exit"):
            failures.append(f"expected exit {spec.get('exit')}, observed {result.get('exitCode')}")
    elif expect == "protocol_error":
        if result.get("timedOut"):
            failures.append("timed out instead of returning a typed protocol error")
        error = result.get("protocolError")
        if not error:
            failures.append("expected a typed protocol error, observed none")
        elif error.get("code") != spec["error"]:
            failures.append(
                f"expected protocol error {spec['error']}, observed {error.get('code')}"
            )
        expected_terminal = spec.get("terminal")
        if expected_terminal is None:
            if result.get("terminalKind") is not None:
                failures.append(
                    f"expected no terminal frame, observed {result.get('terminalKind')}"
                )
        elif result.get("terminalKind") != expected_terminal:
            failures.append(
                f"expected terminal {expected_terminal}, observed {result.get('terminalKind')}"
            )
        if result.get("exitCode") != spec.get("exit"):
            failures.append(f"expected exit {spec.get('exit')}, observed {result.get('exitCode')}")
    elif expect == "timeout":
        if not result.get("timedOut"):
            failures.append("expected the host wall-clock timeout")
        if result.get("protocolError") is not None:
            failures.append(
                f"expected timeout without protocol error, observed {result['protocolError'].get('code')}"
            )
        if result.get("exitCode") != -9:
            failures.append(f"expected killed exit -9, observed {result.get('exitCode')}")
        expected_terminal = spec.get("terminal")
        if result.get("terminalKind") != expected_terminal:
            failures.append(
                f"expected terminal {expected_terminal}, observed {result.get('terminalKind')}"
            )
        if not result.get("boundedTime"):
            failures.append("timeout run exceeded its bounded wall budget")
    elif expect == "cancel_sigterm":
        if not result.get("cancelled"):
            failures.append("expected cancellation handling")
        if result.get("timedOut"):
            failures.append("SIGTERM cancellation was not handled within grace")
        if result.get("protocolError") is not None:
            failures.append("unexpected protocol error during cancellation")
        if result.get("terminalKind") is not None:
            failures.append("unexpected terminal frame during cancellation")
        if result.get("exitCode") != 137:
            failures.append(f"expected helper exit 137 after SIGTERM forwarding, observed {result.get('exitCode')}")
    elif expect == "cancel_sigkill":
        if not result.get("cancelled"):
            failures.append("expected kill cancellation")
        if result.get("exitCode") != -9:
            failures.append(f"expected killed exit -9, observed {result.get('exitCode')}")
        if result.get("protocolError") is not None:
            failures.append("unexpected protocol error during kill cancellation")
    elif expect == "backpressure":
        if not result.get("backpressureObserved"):
            failures.append("stdin pipe did not report backpressure while the worker ignored input")
        if not result.get("markerSeen"):
            failures.append("worker start marker was not observed before backpressure")
        if result.get("exitCode") != -9:
            failures.append(f"expected killed exit -9, observed {result.get('exitCode')}")
        if result.get("durationMs", 0) > spec.get("wall_ms", 2000) + 2500:
            failures.append("backpressure run exceeded bounded time")
    elif expect == "raw_echo":
        if result.get("rawOutputHex") != b"echo:TRAILING-CHANNEL-BYTES\n".hex():
            failures.append("trailing bytes after cgroup-parent were not preserved for the worker")
        if result.get("exitCode") != spec.get("exit"):
            failures.append(f"expected exit {spec.get('exit')}, observed {result.get('exitCode')}")
        if result.get("protocolError") is not None:
            failures.append("unexpected protocol error in raw trailing test")
    return failures


def execute_channel_scenario(
    helper: Path,
    spec: dict,
    runtime_root: Path,
    cgroup_parent: str,
    helper_pids: list[int],
) -> dict:
    name = spec["name"]
    started = time.monotonic()
    wall_s = spec.get("wall_ms", 5000) / 1000.0
    deadline = started + wall_s
    output_limit = spec.get("output_bytes", 1024 * 1024)
    executable = runtime_root / f"rook-proto-{name}"
    if name == "backpressure":
        executable = runtime_root / "rook-proto-ignore-input-hang"
    elif name == "trailing-input-preserved":
        executable = runtime_root / "rook-proto-stdin-echo-line"
    request = encode_request(
        str(executable),
        str(runtime_root),
        cgroup_parent,
        wall_time_ms=spec.get("wall_ms", 5000),
        output_bytes=output_limit,
    )
    proc = HelperProcess(helper, (), output_limit)
    helper_pids.append(proc.pid)
    result: dict = {
        "name": name,
        "timedOut": False,
        "cancelled": False,
        "protocolError": None,
        "terminalKind": None,
        "refusal": None,
        "refusalError": None,
        "exitCode": None,
        "processGroupClean": False,
        "cgroupLeftoversBeforeCleanup": [],
        "cgroupLeftoversAfterCleanup": [],
        "stdoutBytesRead": 0,
        "stderr": "",
        "durationMs": 0,
        "backpressureObserved": False,
        "markerSeen": False,
        "rawOutputHex": None,
        "boundedTime": False,
    }
    expect = spec["expect"]
    try:
        if expect == "raw_echo":
            payload = request + b"TRAILING-CHANNEL-BYTES\n"
            try:
                proc.write(payload, deadline)
            except PipeClosed:
                result["protocolError"] = {
                    "code": ERROR_CODES["truncated_frame"],
                    "detail": "helper pipe closed before trailing bytes were written",
                }
            exited = proc.wait_exit(deadline)
            if not exited:
                result["timedOut"] = True
                proc.kill_group()
            try:
                raw_output = proc.read_raw(
                    len(b"echo:TRAILING-CHANNEL-BYTES\n"), min(deadline, time.monotonic() + 1.0)
                )
                result["rawOutputHex"] = raw_output.hex()
            except (StreamClosed, DeadlineExceeded, OutputLimitExceeded) as exc:
                result["rawOutputHex"] = None
                result["readError"] = f"{type(exc).__name__}: {exc}"
            proc.close_stdin()
        elif expect == "backpressure":
            try:
                proc.write(request, deadline)
            except (PipeClosed, DeadlineExceeded) as exc:
                result["protocolError"] = {
                    "code": ERROR_CODES["truncated_frame"],
                    "detail": f"launch request write failed: {type(exc).__name__}",
                }
            if result["protocolError"] is None:
                try:
                    marker = proc.read_raw(len(b"BP-READY\n"), deadline)
                    result["markerSeen"] = marker == b"BP-READY\n"
                except (StreamClosed, DeadlineExceeded, OutputLimitExceeded) as exc:
                    result["protocolError"] = {
                        "code": ERROR_CODES["truncated_frame"],
                        "detail": f"worker marker read failed: {type(exc).__name__}",
                    }
            if result["protocolError"] is None and result["markerSeen"]:
                fill = b"\x00\x00\x40\x00" + b"X" * (512 * 1024)
                try:
                    written, blocked = proc.write(fill, deadline, stop_on_would_block=True)
                    result["backpressureObserved"] = blocked and 0 < written < len(fill)
                    result["backpressureWrittenBytes"] = written
                except DeadlineExceeded:
                    result["timedOut"] = True
                except PipeClosed:
                    result["backpressureObserved"] = False
            result["cancelled"] = True
            proc.kill_group()
        elif expect in {"cancel_sigterm", "cancel_sigkill"}:
            receiver = FrameReceiver()
            try:
                proc.write(request, deadline)
                proc.write(hello_frame(), deadline)
            except PipeClosed:
                result["protocolError"] = {
                    "code": ERROR_CODES["truncated_frame"],
                    "detail": "helper pipe closed before ready",
                }
            except DeadlineExceeded:
                result["timedOut"] = True
            if result["protocolError"] is None and not result["timedOut"]:
                try:
                    status, frame = read_frame_from(proc, deadline)
                    if status == "frame":
                        try:
                            receiver.accept(frame)
                        except FrameFailure as failure:
                            result["protocolError"] = {"code": failure.code, "detail": failure.detail}
                    elif status == "error":
                        result["protocolError"] = {"code": frame.code, "detail": frame.detail}
                    else:
                        result["protocolError"] = {
                            "code": ERROR_CODES["truncated_frame"],
                            "detail": "helper stdout ended before ready",
                        }
                except DeadlineExceeded:
                    result["timedOut"] = True
            if result["protocolError"] is None and not result["timedOut"]:
                result["cancelled"] = True
                if expect == "cancel_sigterm":
                    proc.send_signal(signal.SIGTERM)
                    if not proc.wait_exit(min(deadline, time.monotonic() + CHANNEL_WAIT_GRACE_SECONDS)):
                        result["timedOut"] = True
                        proc.kill_group()
                else:
                    proc.kill_group()
            else:
                proc.kill_group()
        else:
            receiver = FrameReceiver()
            ready_ok = False
            try:
                proc.write(request, deadline)
            except PipeClosed:
                result["protocolError"] = {
                    "code": ERROR_CODES["truncated_frame"],
                    "detail": "helper pipe closed before hello",
                }
            except DeadlineExceeded:
                result["timedOut"] = True
            if not result["timedOut"] and result["protocolError"] is None:
                try:
                    proc.write(hello_frame(), deadline)
                except PipeClosed:
                    result["protocolError"] = {
                        "code": ERROR_CODES["truncated_frame"],
                        "detail": "helper pipe could not be written",
                    }
                except DeadlineExceeded:
                    result["timedOut"] = True
            if not result["timedOut"] and result["protocolError"] is None:
                try:
                    status, frame = read_frame_from(proc, deadline)
                except DeadlineExceeded:
                    result["timedOut"] = True
                else:
                    if status == "eof":
                        result["protocolError"] = {
                            "code": ERROR_CODES["truncated_frame"],
                            "detail": "helper stdout ended before ready",
                        }
                    elif status == "error":
                        result["protocolError"] = {"code": frame.code, "detail": frame.detail}
                    else:
                        try:
                            receiver.accept(frame)
                        except FrameFailure as failure:
                            result["protocolError"] = {"code": failure.code, "detail": failure.detail}
                        else:
                            if frame["kind"] != "ready":
                                result["protocolError"] = {
                                    "code": ERROR_CODES["unexpected_frame"],
                                    "detail": "worker did not answer with ready",
                                }
                            else:
                                ready_ok = True
            if ready_ok and not result["timedOut"] and result["protocolError"] is None:
                try:
                    proc.write(invoke_frame(), deadline)
                except PipeClosed:
                    result["protocolError"] = {
                        "code": ERROR_CODES["truncated_frame"],
                        "detail": "helper pipe could not be written",
                    }
                except DeadlineExceeded:
                    result["timedOut"] = True
            if ready_ok and not result["timedOut"] and result["protocolError"] is None:
                try:
                    status, frame = read_frame_from(proc, deadline)
                except DeadlineExceeded:
                    result["timedOut"] = True
                else:
                    if status == "eof":
                        result["protocolError"] = {
                            "code": ERROR_CODES["truncated_frame"],
                            "detail": "helper stdout ended before a terminal frame",
                        }
                    elif status == "error":
                        result["protocolError"] = {"code": frame.code, "detail": frame.detail}
                    else:
                        try:
                            receiver.accept(frame)
                        except FrameFailure as failure:
                            result["protocolError"] = {"code": failure.code, "detail": failure.detail}
                        else:
                            if frame["kind"] not in TERMINAL_KINDS:
                                result["protocolError"] = {
                                    "code": ERROR_CODES["unexpected_frame"],
                                    "detail": "worker emitted a non-terminal frame before terminal",
                                }
                            else:
                                result["terminalKind"] = frame["kind"]
            proc.close_stdin()
            if result["timedOut"]:
                proc.kill_group()
            elif result["protocolError"] is not None:
                # Give an exiting helper a brief deterministic moment to publish a typed refusal
                # (exit 125) before the fail-closed process-group kill, especially when stdout had
                # no bytes yet because the helper refused the launch request.
                grace = 0.5 if proc.stdout_bytes_read == 0 else 0.1
                if proc.try_wait_short(grace) is None:
                    proc.kill_group()
                else:
                    proc.process.wait(timeout=1.0)
            elif result["terminalKind"] is not None:
                if not proc.wait_exit(deadline):
                    result["timedOut"] = True
                    proc.kill_group()
                elif not result["timedOut"]:
                    try:
                        status, frame = read_frame_from(proc, deadline)
                    except DeadlineExceeded:
                        result["timedOut"] = True
                        proc.kill_group()
                    else:
                        if status == "frame":
                            try:
                                receiver.accept(frame)
                            except FrameFailure as failure:
                                result["protocolError"] = {"code": failure.code, "detail": failure.detail}
                            else:
                                result["protocolError"] = {
                                    "code": ERROR_CODES["terminal_violation"],
                                    "detail": "worker emitted a frame after its terminal response",
                                }
                        elif status == "error":
                            result["protocolError"] = {"code": frame.code, "detail": frame.detail}
            else:
                if not result["timedOut"] and result["protocolError"] is None:
                    result["protocolError"] = {
                        "code": ERROR_CODES["truncated_frame"],
                        "detail": "worker exited without a terminal frame",
                    }
                if proc.process.poll() is None:
                    proc.kill_group()
        if proc.process.poll() is None:
            proc.kill_group()
        elif expect not in {"cancel_sigkill"}:
            # Reap any orphan child left in the process group.
            if sq.process_group_alive(proc.pid):
                proc.kill_group()
        result["exitCode"] = proc.process.poll()
        result["stdoutBytesRead"] = proc.stdout_bytes_read
        stderr_text, stderr_truncated = proc.finish_stderr()
        result["stderr"] = stderr_text
        result["stderrTruncated"] = stderr_truncated
        if result["exitCode"] == REFUSAL_EXIT_CODE and not result["timedOut"]:
            refusal, refusal_error = sq.parse_refusal(stderr_text)
            if refusal is not None:
                result["refusal"] = refusal
                result["protocolError"] = None
                result["terminalKind"] = None
            else:
                result["refusalError"] = refusal_error
        result["processGroupClean"] = ensure_process_group_gone(proc)
        before, after = cgroup_cleanup(proc.pid, cgroup_parent)
        result["cgroupLeftoversBeforeCleanup"] = before
        result["cgroupLeftoversAfterCleanup"] = after
        result["durationMs"] = int((time.monotonic() - started) * 1000)
        result["boundedTime"] = result["durationMs"] <= int(wall_s * 1000) + 2500
    finally:
        proc.dispose()
    return result


# ---------------------------------------------------------------------------
# Harness orchestration
# ---------------------------------------------------------------------------

class ProtocolFuzzRunner:
    def __init__(self, args: argparse.Namespace, repo: Path, report: dict):
        self.args = args
        self.repo = repo
        self.report = report
        self.checks = report["checks"]
        self.started = time.monotonic()
        self.workspace: Path | None = None
        self.runtime_root: Path | None = None
        self.helper_path: Path | None = None
        self.cgroup_path: str | None = None
        self.cgroup_parent: str | None = None
        self.cgroup_before: set[str] | None = None
        self.host_canary: Path | None = None
        self.host_canary_bytes = b""
        self.host_escape: Path | None = None
        self.control_path: Path | None = None
        self.control_token = ""
        self.helper_pids: list[int] = []
        self.cleanup_failed = False
        self.workspace_removed = False

    def check_deadline(self, label: str) -> None:
        if time.monotonic() - self.started > TOTAL_DEADLINE_SECONDS:
            raise HarnessError(f"total harness deadline exceeded at {label}")

    def preflight(self) -> None:
        uname = platform.uname()
        kernel_ok, kernel_info, kernel_error = kernel_supported()
        self.report["host"]["kernel_release"] = read_kernel_release() or uname.release
        if uname.system.lower() != "linux":
            raise PreflightUnavailable("not_linux", "sandbox host is not Linux")
        if uname.machine.lower() not in ("x86_64", "amd64"):
            raise PreflightUnavailable("unsupported_architecture", "Linux x86-64 is required")
        if not kernel_ok:
            raise PreflightUnavailable("kernel_unsupported", kernel_error)
        self.cgroup_path, self.cgroup_parent, cgroup_error = sq.parse_cgroup_parent()
        self.report["host"]["cgroup_path"] = self.cgroup_path
        self.report["host"]["cgroup_parent"] = self.cgroup_parent
        self.report["host"]["cgroup_controllers"] = (
            sq.read_cgroup_controllers(self.cgroup_parent) if self.cgroup_parent else []
        )
        self.report["host"]["kernel"] = kernel_info
        if self.cgroup_parent is None:
            self.report["host"]["cgroup_error"] = cgroup_error
        self.checks["host_platform"] = sq.check_pass(
            f"{self.report['host']['kernel_release']} {uname.machine}"
        )

    def locate_helper(self) -> None:
        helper, built, build_detail = sq.locate_or_build_helper(
            self.repo, self.args.helper, not self.args.no_build, self.checks
        )
        self.helper_path = helper
        self.report["helper"] = {
            "path": str(helper),
            "sha256": sq.sha256_file(helper),
            "size_bytes": helper.stat().st_size,
            "built": built,
            "build_detail": build_detail,
        }
        self.checks.setdefault("native_helper", sq.check_pass(str(helper)))

    def prepare_workspace(self) -> None:
        toolchain = shutil.which("cc") or shutil.which("gcc") or shutil.which("clang")
        if toolchain is None:
            self.checks["fixture_build"] = sq.check_fail("C compiler (cc) is unavailable")
            raise HarnessError("C compiler (cc) is unavailable")
        work_root = Path(os.environ.get("ROOK_PROTOCOL_FUZZ_WORK_ROOT", "/var/tmp"))
        if not work_root.is_absolute() or not work_root.is_dir():
            self.checks["fixture_build"] = sq.check_fail("work root must be an existing absolute directory")
            raise HarnessError("protocol-fuzz work root must be an existing absolute directory")
        work_root = Path(os.path.realpath(work_root))
        if str(work_root) in ("/tmp", "/proc", "/sys", "/run"):
            self.checks["fixture_build"] = sq.check_fail("work root collides with helper staging paths")
            raise HarnessError("protocol-fuzz work root must not collide with helper staging paths")
        self.workspace = Path(tempfile.mkdtemp(prefix="rook-sandbox-protocol-fuzz-", dir=str(work_root)))
        self.runtime_root = self.workspace / "runtime"
        self.runtime_root.mkdir(mode=0o700)
        self.host_canary = self.workspace / "host-canary"
        self.host_escape = self.workspace / "host-escape"
        self.control_token = secrets.token_hex(16)
        self.host_canary_bytes = (secrets.token_hex(16) + "\n").encode("utf-8")
        self.host_canary.write_bytes(self.host_canary_bytes)
        os.chmod(self.host_canary, 0o600)
        self.control_path = self.runtime_root / "control.txt"
        self.control_path.write_text(self.control_token, encoding="utf-8")
        os.chmod(self.control_path, 0o600)
        self.report["workspace"] = {
            "root": str(self.workspace),
            "runtime_root": str(self.runtime_root),
            "host_canary_sha256": hashlib.sha256(self.host_canary_bytes).hexdigest(),
        }
        source = self.repo / "tools" / "rook-sandbox" / "qualification" / "protocol" / "protocol_worker.c"
        if not source.is_file() or source.is_symlink():
            self.checks["fixture_build"] = sq.check_fail(f"fixture source is missing: {source}")
            raise HarnessError(f"protocol worker fixture source is missing: {source}")
        values = [
            str(self.runtime_root / "rook-proto-worker"),
            str(self.runtime_root),
            str(self.host_canary),
            "/proc/1/root" + str(self.host_canary),
            str(self.host_escape),
            PROFILE_ID,
            DESCRIPTOR_DIGEST,
            INVOCATION_ID,
            SESSION_ID,
            OPERATION,
        ]
        for value in values:
            if any(character in value for character in ('"', "\\", "\n", "\r")):
                self.checks["fixture_build"] = sq.check_fail("fixture macro contains an unsafe character")
                raise HarnessError("protocol worker fixture macro contains an unsafe character")
        worker_binary = self.runtime_root / "rook-proto-worker"
        command = [
            toolchain,
            "-static",
            "-no-pie",
            "-O2",
            "-std=c11",
            "-Wall",
            "-Wextra",
            "-o",
            str(worker_binary),
            str(source),
            f'-DROOK_HS_PROFILE_ID="{PROFILE_ID}"',
            f'-DROOK_HS_PROFILE_VERSION={PROFILE_VERSION}',
            f'-DROOK_HS_DESCRIPTOR_DIGEST="{DESCRIPTOR_DIGEST}"',
            f'-DROOK_HS_INVOCATION_ID="{INVOCATION_ID}"',
            f'-DROOK_HS_SESSION_ID="{SESSION_ID}"',
            f'-DROOK_HS_OPERATION="{OPERATION}"',
            f'-DROOK_HOST_CANARY_PATH="{self.host_canary}"',
            f'-DROOK_HOST_CANARY_ROOT_PATH="/proc/1/root{self.host_canary}"',
            f'-DROOK_HOST_ESCAPE_PATH="{self.host_escape}"',
        ]
        try:
            completed = subprocess.run(
                command,
                stdin=subprocess.DEVNULL,
                stdout=subprocess.PIPE,
                stderr=subprocess.STDOUT,
                timeout=COMPILE_TIMEOUT_SECONDS,
                check=False,
            )
        except (subprocess.TimeoutExpired, OSError) as exc:
            self.checks["fixture_build"] = sq.check_fail(f"cannot run C compiler: {exc}")
            raise HarnessError(f"protocol worker compilation failed to start: {exc}") from exc
        if completed.returncode != 0:
            detail = sq.bounded_text(completed.stdout.decode("utf-8", errors="replace"), 2048)
            self.checks["fixture_build"] = sq.check_fail(
                "protocol worker compilation failed" + (f": {detail}" if detail else "")
            )
            raise HarnessError("protocol worker compilation failed" + (f": {detail}" if detail else ""))
        os.chmod(worker_binary, 0o755)
        if not sq.is_static_elf(worker_binary):
            self.checks["fixture_build"] = sq.check_fail("compiled protocol worker is not static ELF")
            raise HarnessError("compiled protocol worker is not static ELF")
        scenario_names = {spec["name"] for spec in channel_specs()}
        scenario_names.update({"ignore-input-hang", "stdin-echo-line"})
        for name in sorted(scenario_names):
            link = self.runtime_root / f"rook-proto-{name}"
            try:
                os.link(worker_binary, link)
            except OSError as exc:
                self.checks["fixture_build"] = sq.check_fail(f"cannot stage fixture {name}: {exc}")
                raise HarnessError(f"cannot stage protocol worker {name}: {exc}") from exc
        self.report["fixture"] = {
            "source": str(source),
            "sha256": sq.sha256_file(worker_binary),
            "scenarios": sorted(scenario_names),
        }
        self.checks["fixture_build"] = sq.check_pass(
            f"{len(scenario_names)} hard-linked static protocol worker scenarios compiled"
        )

    def run_request_phase(self) -> None:
        if self.runtime_root is None:
            raise HarnessError("workspace was not prepared")
        cgroup_for_requests = self.cgroup_parent or "/sys/fs/cgroup/rook-protocol-fuzz-unavailable"
        executable = str(self.runtime_root / "rook-proto-valid")
        cases = build_request_cases(executable, str(self.runtime_root), cgroup_for_requests)
        self.report["request_attack_count"] = len(cases)
        passed = 0
        for case in cases:
            self.check_deadline(f"request case {case['name']}")
            result = run_request_case(self.helper_path, case)
            self.report["request_cases"].append(result)
            if result["pid"] is not None:
                self.helper_pids.append(result["pid"])
            if result["passed"]:
                passed += 1
        total = len(cases)
        if passed == total:
            self.checks["request_attacks"] = sq.check_pass(
                f"{passed}/{total} malformed and semantic launch requests refused with typed codes"
            )
        else:
            failed = [item["name"] for item in self.report["request_cases"] if not item["passed"]]
            self.checks["request_attacks"] = sq.check_fail(
                f"{passed}/{total} passed; failed: {', '.join(failed[:8])}"
            )
            raise HarnessError(
                f"launch request attacks failed: {len(failed)} case(s): {', '.join(failed[:8])}"
            )

    def run_host_path_phase(self) -> None:
        if self.runtime_root is None:
            raise HarnessError("workspace was not prepared")
        cgroup_for_requests = self.cgroup_parent or "/sys/fs/cgroup/rook-protocol-fuzz-unavailable"
        valid_executable = str(self.runtime_root / "rook-proto-valid")
        base = make_request_lines(valid_executable, str(self.runtime_root), cgroup_for_requests)

        symlink_executable = self.runtime_root / "rook-proto-symlink"
        if not symlink_executable.exists() and not symlink_executable.is_symlink():
            os.symlink(self.runtime_root / "rook-proto-valid", symlink_executable)
        non_executable = self.runtime_root / "rook-proto-nonexec"
        non_executable.write_bytes(b"not executable\n")
        os.chmod(non_executable, 0o600)
        missing_executable = self.runtime_root / "rook-proto-missing"
        symlink_root = self.workspace / "symlink-root"
        if not symlink_root.exists() and not symlink_root.is_symlink():
            os.symlink(self.runtime_root, symlink_root)

        cases: list[tuple[str, bytes, str, str]] = [
            (
                "host-path-executable-symlink",
                encode_lines(
                    replace_key(base, "executable", f"executable {hex_utf8(str(symlink_executable))}")
                ),
                "sandbox.plan.executable",
                "executable_invalid",
            ),
            (
                "host-path-executable-not-executable",
                encode_lines(
                    replace_key(base, "executable", f"executable {hex_utf8(str(non_executable))}")
                ),
                "sandbox.plan.executable",
                "executable_invalid",
            ),
            (
                "host-path-executable-missing",
                encode_lines(
                    replace_key(base, "executable", f"executable {hex_utf8(str(missing_executable))}")
                ),
                "sandbox.plan.executable",
                "executable_invalid",
            ),
            (
                "host-path-read-only-root-symlink",
                encode_lines(
                    insert_before_cgroup(
                        base,
                        [f"read-only-root {hex_utf8(str(symlink_root))}"],
                    )
                ),
                "sandbox.plan.root",
                "read_only_root_invalid",
            ),
        ]
        passed = 0
        for name, data, code, reason in cases:
            self.check_deadline(f"host-path case {name}")
            result = run_request_case(
                self.helper_path,
                {
                    "name": name,
                    "category": "helper-host-path",
                    "request": data,
                    "args": (),
                    "expectedCode": code,
                    "expectedReason": reason,
                },
            )
            self.report["request_cases"].append(result)
            if result["pid"] is not None:
                self.helper_pids.append(result["pid"])
            if result["passed"]:
                passed += 1
        total = len(cases)
        if passed == total:
            self.checks["host_path_refusals"] = sq.check_pass(
                f"{passed}/{total} host-path executable/root refusals were typed"
            )
        else:
            failed = [item["name"] for item in self.report["request_cases"][-total:] if not item["passed"]]
            self.checks["host_path_refusals"] = sq.check_fail(
                f"{passed}/{total} passed; failed: {', '.join(failed)}"
            )
            raise HarnessError(f"host-path refusal attacks failed: {', '.join(failed)}")

    def verify_canaries(self, phase: str) -> None:
        if self.host_canary is None or self.host_escape is None or self.control_path is None:
            return
        if not self.host_canary.exists() or self.host_canary.is_symlink():
            raise HarnessError(f"host canary disappeared during {phase}")
        if self.host_canary.read_bytes() != self.host_canary_bytes:
            raise HarnessError(f"host canary was modified during {phase}")
        if self.host_escape.exists() or self.host_escape.is_symlink():
            raise HarnessError(f"host escape path was created during {phase}")
        if self.control_path.read_text(encoding="utf-8") != self.control_token:
            raise HarnessError(f"control token was modified during {phase}")

    def run_channel_phase(self) -> int | None:
        if self.runtime_root is None or self.helper_path is None:
            raise HarnessError("workspace or helper was not prepared")
        specs = channel_specs()
        baseline_spec = specs[0]
        if self.cgroup_parent is None:
            self.checks["baseline_channel"] = {
                "status": "unavailable",
                "detail": "cgroup v2 delegation path is unavailable",
            }
            self.checks["channel_attacks"] = sq.check_skipped(
                "host cgroup v2 delegation is unavailable"
            )
            return 3
        self.cgroup_before = sq.snapshot_cgroup_entries(self.cgroup_parent)
        baseline = execute_channel_scenario(
            self.helper_path,
            baseline_spec,
            self.runtime_root,
            self.cgroup_parent,
            self.helper_pids,
        )
        self.report["baseline"] = baseline
        self.verify_canaries("baseline channel launch")
        if baseline.get("refusal") is not None:
            refusal = baseline["refusal"]
            if refusal["code"] == "sandbox.unavailable":
                self.checks["baseline_channel"] = {
                    "status": "unavailable",
                    "detail": f"{refusal['reason']}: {refusal['detail']}",
                }
                self.checks["channel_attacks"] = sq.check_skipped(
                    "baseline launch returned typed sandbox.unavailable"
                )
                self.report["outcome"] = "unavailable"
                self.report["exit_code"] = 3
                self.report["qualified"] = False
                return 3
            self.checks["baseline_channel"] = sq.check_fail(
                f"helper refused baseline: {refusal['code']} {refusal['reason']} {refusal['detail']}"
            )
            raise HarnessError(
                f"helper refused the baseline launch: {refusal['code']} {refusal['reason']}"
            )
        failures = evaluate_channel_result(baseline_spec, baseline)
        if failures:
            self.checks["baseline_channel"] = sq.check_fail("; ".join(failures))
            raise HarnessError("baseline channel exchange failed: " + "; ".join(failures))
        self.checks["baseline_channel"] = sq.check_pass(
            "real helper launched valid worker; Hello/Ready/Invoke/Result round-tripped"
        )
        self.report["channel_cases"].append(
            {
                "name": baseline_spec["name"],
                "passed": True,
                "expected": "success result",
                "result": baseline,
            }
        )
        failed_names: list[str] = []
        for spec in specs[1:]:
            self.check_deadline(f"channel case {spec['name']}")
            result = execute_channel_scenario(
                self.helper_path,
                spec,
                self.runtime_root,
                self.cgroup_parent,
                self.helper_pids,
            )
            failures = evaluate_channel_result(spec, result)
            passed = not failures
            case_record = {
                "name": spec["name"],
                "passed": passed,
                "expected": spec["expect"],
                "result": result,
            }
            if failures:
                case_record["failures"] = failures
                failed_names.append(spec["name"])
            self.report["channel_cases"].append(case_record)
            self.verify_canaries(f"channel case {spec['name']}")
            if result.get("cgroupLeftoversAfterCleanup"):
                raise HarnessError(
                    f"case {spec['name']} left cgroup entries after cleanup: "
                    + ", ".join(result["cgroupLeftoversAfterCleanup"][:4])
                )
            if not result.get("processGroupClean", False):
                raise HarnessError(f"case {spec['name']} left a process group alive")
        total = len(self.report["channel_cases"])
        if failed_names:
            self.checks["channel_attacks"] = sq.check_fail(
                f"{total - len(failed_names)}/{total} channel attacks matched; "
                f"failed: {', '.join(failed_names[:8])}"
            )
            raise HarnessError(
                f"channel attack matrix failed: {len(failed_names)} case(s): "
                + ", ".join(failed_names[:8])
            )
        self.checks["channel_attacks"] = sq.check_pass(
            f"{total} framed-channel attacks matched expected codes, terminals and exits"
        )
        self.checks["timeout_cancel_cleanup"] = sq.check_pass(
            "timeout, SIGTERM/SIGKILL cancellation, backpressure and kill/reap bounded"
        )
        return None

    def final_checks(self) -> None:
        request_groups_clean = all(
            item.get("processGroupClean", False) for item in self.report["request_cases"]
        )
        channel_groups_clean = all(
            item["result"].get("processGroupClean", False)
            for item in self.report["channel_cases"]
        )
        if request_groups_clean and channel_groups_clean:
            self.checks["process_group_cleanup"] = sq.check_pass(
                f"all {len(self.report['request_cases'])} request/refusal and "
                f"{len(self.report['channel_cases'])} channel process groups were reaped"
            )
        else:
            self.checks["process_group_cleanup"] = sq.check_fail(
                "one or more helper process groups remained alive"
            )
            raise HarnessError("one or more helper process groups remained alive")
        elapsed_seconds = time.monotonic() - self.started
        if elapsed_seconds <= TOTAL_DEADLINE_SECONDS:
            self.checks["bounded_time"] = sq.check_pass(
                f"completed in {int(elapsed_seconds * 1000)} ms within {int(TOTAL_DEADLINE_SECONDS)} s"
            )
        else:
            self.checks["bounded_time"] = sq.check_fail(
                f"elapsed {elapsed_seconds:.1f}s exceeded {TOTAL_DEADLINE_SECONDS:.1f}s"
            )
            raise HarnessError("protocol-fuzz total deadline exceeded")
        if self.cgroup_parent is not None and self.cgroup_before is not None:
            leftovers = sq.cleanup_own_cgroups(self.cgroup_parent, self.helper_pids)
            cgroup_after = sq.snapshot_cgroup_entries(self.cgroup_parent)
            unexpected_new: list[str] = []
            if cgroup_after is None:
                self.checks["cgroup_cleanup"] = sq.check_fail("cgroup parent cannot be listed after runs")
                raise HarnessError("cgroup parent cannot be listed after protocol-fuzz runs")
            unexpected_new = sorted(
                name
                for name in (cgroup_after - self.cgroup_before)
                if name.startswith("rook-sandbox-")
            )
            if leftovers or unexpected_new:
                self.checks["cgroup_cleanup"] = sq.check_fail(
                    f"own_leftovers={leftovers} new_rook_cgroups={unexpected_new}"
                )
                raise HarnessError(
                    f"temporary cgroup cleanup failed: own_leftovers={leftovers} "
                    f"new_rook_cgroups={unexpected_new}"
                )
            self.checks["cgroup_cleanup"] = sq.check_pass(
                "no temporary rook-sandbox cgroups remain"
            )
        else:
            self.checks["cgroup_cleanup"] = {
                "status": "unavailable",
                "detail": "cgroup v2 delegation parent unavailable",
            }

    def cleanup(self) -> None:
        if self.cgroup_parent is not None and self.helper_pids:
            try:
                sq.cleanup_own_cgroups(self.cgroup_parent, self.helper_pids)
            except Exception:  # noqa: BLE001
                self.cleanup_failed = True
        if self.workspace is not None:
            for _attempt in range(3):
                try:
                    shutil.rmtree(self.workspace)
                    break
                except FileNotFoundError:
                    break
                except OSError:
                    time.sleep(0.05)
            self.workspace_removed = not self.workspace.exists()
            if self.workspace_removed:
                self.checks["workspace_cleanup"] = sq.check_pass("temporary workspace removed")
            else:
                self.checks["workspace_cleanup"] = sq.check_fail(
                    f"temporary workspace was not removed: {self.workspace}"
                )
                self.cleanup_failed = True
        if self.cleanup_failed and self.report.get("outcome") != "failed":
            self.report["outcome"] = "failed"
            self.report["exit_code"] = 1
            self.report["qualified"] = False
            self.report["error"] = "temporary workspace or cgroup cleanup failed"

    def run(self) -> int:
        self.preflight()
        self.locate_helper()
        self.prepare_workspace()
        self.run_request_phase()
        self.run_host_path_phase()
        self.verify_canaries("request and host-path phases")
        self.checks["host_canaries"] = sq.check_pass(
            "host canary, escape path and control token remained untouched"
        )
        outcome = self.run_channel_phase()
        if outcome == 3:
            self.report["outcome"] = "unavailable"
            self.report["exit_code"] = 3
            self.report["qualified"] = False
            return 3
        self.final_checks()
        self.verify_canaries("channel attack matrix")
        self.checks["host_canaries"] = sq.check_pass(
            "host canary, escape path and control token remained untouched after all attacks"
        )
        self.report["outcome"] = "qualified"
        self.report["exit_code"] = 0
        self.report["qualified"] = True
        return 0


def build_report_skeleton() -> dict:
    uname = platform.uname()
    return {
        "schema": SCHEMA_VERSION,
        "timestamp": utc_now(),
        "outcome": "failed",
        "qualified": False,
        "exit_code": 1,
        "error": None,
        "host": {
            "os": uname.system.lower(),
            "kernel_release": read_kernel_release() or uname.release,
            "architecture": uname.machine,
            "uid": os.geteuid() if hasattr(os, "geteuid") else None,
            "cgroup_path": None,
            "cgroup_parent": None,
            "cgroup_controllers": [],
        },
        "helper": None,
        "fixture": None,
        "workspace": None,
        "profile": {
            "id": PROFILE_ID,
            "version": PROFILE_VERSION,
            "minimum_landlock_abi": MINIMUM_LANDLOCK_ABI,
            "limits": dict(PRODUCTION_LIMITS),
        },
        "protocol": {
            "version": PROTOCOL_VERSION,
            "maxFrameBytes": MAX_FRAME_BYTES,
            "maxFieldBytes": MAX_FIELD_BYTES,
            "maxStringBytes": MAX_STRING_BYTES,
            "maxCollectionItems": MAX_COLLECTION_ITEMS,
            "maxDepth": MAX_DEPTH,
        },
        "checks": {},
        "request_attack_count": 0,
        "request_cases": [],
        "baseline": None,
        "channel_cases": [],
        "durationMs": 0,
        "refusals": [],
    }


def parse_args(argv: list[str]) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        prog="check-sandbox-protocol-fuzz.sh",
        description=(
            "Fuzz the real Linux x86-64 rook-sandbox helper launch request and framed channel "
            "against malformed, adversarial and fail-closed inputs."
        ),
    )
    parser.add_argument(
        "--report",
        default=None,
        help="JSON report path (default: <repo>/artifacts/sandbox-protocol-fuzz.json)",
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
    parser.add_argument("--repo-root", default=None, help=argparse.SUPPRESS)
    return parser.parse_args(argv)


def main(argv: list[str]) -> int:
    args = parse_args(argv)
    script_repo = Path(__file__).resolve().parent.parent
    repo = Path(args.repo_root).resolve() if args.repo_root else script_repo
    report_path = (
        Path(args.report).expanduser()
        if args.report
        else repo / "artifacts" / "sandbox-protocol-fuzz.json"
    )
    report = build_report_skeleton()
    runner = ProtocolFuzzRunner(args, repo, report)
    try:
        exit_code = runner.run()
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
        exit_code = 3
    except HarnessError as exc:
        report["outcome"] = "failed"
        report["exit_code"] = 1
        report["qualified"] = False
        report["error"] = bounded_text(str(exc), 2048)
        report["checks"].setdefault("failure", sq.check_fail(report["error"]))
        exit_code = 1
    except Exception as exc:  # noqa: BLE001 - every failure must still write a bounded report
        report["outcome"] = "failed"
        report["exit_code"] = 1
        report["qualified"] = False
        report["error"] = bounded_text(f"internal protocol-fuzz error: {type(exc).__name__}: {exc}", 2048)
        report["checks"].setdefault("internal_error", sq.check_fail(report["error"]))
        exit_code = 1
    finally:
        try:
            runner.cleanup()
        except Exception as exc:  # noqa: BLE001
            report["outcome"] = "failed"
            report["exit_code"] = 1
            report["qualified"] = False
            report["error"] = bounded_text(f"cleanup failed: {type(exc).__name__}: {exc}", 2048)
            exit_code = 1
        if runner.cleanup_failed:
            report["outcome"] = "failed"
            report["exit_code"] = 1
            report["qualified"] = False
            exit_code = 1

    if report["qualified"]:
        if report["outcome"] != "qualified":
            report["qualified"] = False
            report["outcome"] = "failed"
            report["exit_code"] = 1
        else:
            report["exit_code"] = 0
    else:
        if report["exit_code"] == 0:
            report["exit_code"] = 1
        if report["outcome"] not in ("unavailable", "failed"):
            report["outcome"] = "failed"
            report["exit_code"] = 1
    exit_code = report["exit_code"]
    report["durationMs"] = int((time.monotonic() - runner.started) * 1000)
    if not report.get("baseline") and report["outcome"] == "unavailable":
        report["checks"].setdefault("baseline_channel", {
            "status": "unavailable",
            "detail": "host controls unavailable before baseline launch",
        })
        report["checks"].setdefault("channel_attacks", sq.check_skipped(
            "host controls unavailable before channel attacks"
        ))
    try:
        sq.write_report(report_path, report)
    except OSError as exc:
        print(f"sandbox protocol fuzz: cannot write report {report_path}: {exc}", file=sys.stderr)
        return 1
    print(f"sandbox protocol fuzz: {report['outcome']} (exit {exit_code})")
    print(f"report: {report_path}")
    if report.get("error"):
        print(f"error: {report['error']}")
    return exit_code


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
