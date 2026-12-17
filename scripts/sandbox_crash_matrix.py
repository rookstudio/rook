#!/usr/bin/env python3
"""Real-process crash and fencing matrix for the host sandbox broker.

The harness launches the standalone Re.SandboxCrashProbe process against file-backed durable
sandbox stores, SIGKILLs it at deterministic marker phases, reloads and recovers the same state
root in fresh processes, races two or three broker processes over shared tickets/epochs/
revocations/continuations, and injects torn, malformed, contradictory and oversized durable
files. It writes artifacts/sandbox-crash-matrix.json and exits 0 only when every invariant check
passes, 3 when the host cannot run the probe, and 1 on any failure.
"""

from __future__ import annotations

import argparse
import json
import os
import shutil
import signal
import subprocess
import sys
import tempfile
import time
import uuid
from datetime import datetime, timezone
from pathlib import Path

SCHEMA = "rook.sandbox.crash-matrix.v1"
PROBE_SCHEMA = "rook.sandbox.crash-probe.v1"
MARKER_SCHEMA = "rook.sandbox.crash-marker.v1"
OPERATION = "worker.echo"
RESOURCE = "fixture:input"
CHECKPOINT_OPERATION = "worker.echo/step"
DIGEST_A = "a" * 64
DIGEST_B = "b" * 64
DIGEST_C = "c" * 64
DIGEST_D = "d" * 64
DIGEST_1 = "1" * 64
MAX_DETAIL = 512


class UnavailableError(Exception):
    """Host prerequisites for launching the probe are unavailable."""


class HarnessFailure(Exception):
    """A malformed probe invocation or unexpected probe result."""


class CaseFailure(Exception):
    """An expected invariant check failed."""


def utc_timestamp() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


def bounded(value: str | None, limit: int = MAX_DETAIL) -> str:
    text = "" if value is None else str(value)
    sanitized = "".join(" " if (ord(ch) < 32 or ord(ch) == 0x7F) else ch for ch in text)
    return sanitized[:limit]


def slug(name: str) -> str:
    return "".join(ch if ch.isalnum() or ch in "._-" else "-" for ch in name)[:80]


def own_cgroup_pids() -> set[int] | None:
    try:
        lines = Path("/proc/self/cgroup").read_text(encoding="utf-8").splitlines()
    except OSError:
        return None
    for line in lines:
        if not line.startswith("0::"):
            continue
        relative = line[3:].strip().lstrip("/")
        path = Path("/sys/fs/cgroup") / relative / "cgroup.procs"
        try:
            return {
                int(token)
                for token in path.read_text(encoding="utf-8").split()
                if token.isdigit()
            }
        except OSError:
            return None
    return None


class CaseContext:
    def __init__(self, name: str, category: str):
        self.name = name
        self.category = category
        self.checks: list[dict] = []
        self.findings: list[dict] = []
        self.notes: list[dict] = []
        self.status = "pass"
        self.error: str | None = None

    def add_check(self, name: str, condition: bool, detail: str = "") -> bool:
        entry = {"name": name, "status": "pass" if condition else "fail"}
        if detail:
            entry["detail"] = bounded(detail)
        self.checks.append(entry)
        return condition

    def check(self, name: str, condition: bool, detail: str = "") -> None:
        if not self.add_check(name, condition, detail):
            raise CaseFailure(f"{name}: {bounded(detail)}")

    def check_finding(self, name: str, condition: bool, detail: str = "") -> None:
        if not self.add_check(name, condition, detail):
            self.findings.append({"name": name, "detail": bounded(detail)})
            raise CaseFailure(f"{name}: {bounded(detail)}")

    def note(self, name: str, detail: str = "") -> None:
        entry = {"name": name, "status": "info"}
        if detail:
            entry["detail"] = bounded(detail)
        self.notes.append(entry)

    def observation(self, name: str, condition: bool, detail: str = "") -> None:
        """Record an audit observation in notes; unexpected observations remain findings."""
        observed = "observed" if condition else "not-observed"
        text = f"{observed}: {detail}" if detail else observed
        self.notes.append({"name": name, "status": "info", "detail": bounded(text)})
        self.add_check(name, condition, detail)
        # Observations are informational checks, reported alongside findings in the case notes.
        self.checks[-1]["status"] = "info"
        if not condition:
            self.findings.append({"name": name, "detail": bounded(detail)})


class Harness:
    def __init__(
        self,
        repo_root: Path,
        probe: Path,
        keep_state: bool,
        marker_timeout: float = 15.0,
        process_timeout: float = 45.0,
    ):
        self.repo_root = repo_root
        self.probe = probe
        self.keep_state = keep_state
        self.marker_timeout = marker_timeout
        self.process_timeout = process_timeout
        self.tmp_root = Path(tempfile.mkdtemp(prefix="rook-sandbox-crash-matrix-"))
        self.run_counter = 0
        self.tracked_pids: set[int] = set()
        self.live: dict[int, subprocess.Popen] = {}
        self.initial_cgroup_pids = own_cgroup_pids()
        if probe.suffix == ".dll":
            dotnet = shutil.which("dotnet")
            if dotnet is None:
                raise UnavailableError("dotnet executable is required to launch the probe dll")
            self.probe_cmd = [dotnet, str(probe)]
        else:
            self.probe_cmd = [str(probe)]

    def new_state(self, name: str, trial: int = 0) -> Path:
        path = self.tmp_root / slug(name) / str(trial)
        path.mkdir(parents=True, exist_ok=True)
        return path

    def _build_command(
        self,
        state: Path,
        command: str,
        args: list[str],
        crash_point: str | None,
    ) -> tuple[list[str], Path]:
        self.run_counter += 1
        marker_dir = state / "markers" / f"run-{self.run_counter}-{uuid.uuid4().hex[:8]}"
        cmd = [
            *self.probe_cmd,
            command,
            "--state-root",
            str(state),
            "--markers-dir",
            str(marker_dir),
            "--token-seed",
            "matrix",
            "--hold-seconds",
            "60",
        ]
        if crash_point is not None:
            cmd.extend(["--crash-point", crash_point])
        cmd.extend(args)
        return cmd, marker_dir

    def start(
        self,
        state: Path,
        command: str,
        args: list[str] | None = None,
        crash_point: str | None = None,
    ) -> tuple[subprocess.Popen, Path]:
        cmd, marker_dir = self._build_command(state, command, list(args or []), crash_point)
        proc = subprocess.Popen(
            cmd,
            cwd=self.repo_root,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            start_new_session=True,
            text=True,
        )
        self.tracked_pids.add(proc.pid)
        self.live[proc.pid] = proc
        return proc, marker_dir

    def _kill_group(self, proc: subprocess.Popen) -> tuple[str, str]:
        if proc.poll() is None:
            try:
                os.killpg(proc.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
            except PermissionError:
                proc.kill()
        try:
            out, err = proc.communicate(timeout=8)
        except subprocess.TimeoutExpired:
            try:
                os.killpg(proc.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
            try:
                out, err = proc.communicate(timeout=5)
            except subprocess.TimeoutExpired:
                out, err = "", "probe did not exit after SIGKILL"
        self.live.pop(proc.pid, None)
        return out, err or ""

    def finish(
        self,
        proc: subprocess.Popen,
        allow_exit_codes: tuple[int, ...] = (0,),
        timeout: float | None = None,
    ) -> dict:
        try:
            out, err = proc.communicate(timeout=timeout or self.process_timeout)
        except subprocess.TimeoutExpired:
            self._kill_group(proc)
            raise HarnessFailure("probe process exceeded its deadline")
        self.live.pop(proc.pid, None)
        out_text = out or ""
        err_text = err or ""
        if proc.returncode not in allow_exit_codes:
            raise HarnessFailure(
                f"probe exited {proc.returncode}; stdout={bounded(out_text)} stderr={bounded(err_text)}"
            )
        payload = out_text.strip()
        if not payload:
            raise HarnessFailure(
                f"probe produced no JSON output; exit={proc.returncode} stderr={bounded(err_text)}"
            )
        try:
            result = json.loads(payload)
        except json.JSONDecodeError as exc:
            raise HarnessFailure(
                f"probe produced invalid JSON ({exc}); stdout={bounded(payload)} stderr={bounded(err_text)}"
            ) from exc
        if not isinstance(result, dict):
            raise HarnessFailure("probe JSON output is not an object")
        result["_exitCode"] = proc.returncode
        if err_text.strip():
            result["_stderr"] = bounded(err_text)
        return result

    def run(
        self,
        state: Path,
        command: str,
        args: list[str] | None = None,
        crash_point: str | None = None,
        expect_crash: bool = False,
        allow_exit_codes: tuple[int, ...] = (0,),
        timeout: float | None = None,
    ) -> dict:
        proc, marker_dir = self.start(state, command, args, crash_point)
        if not expect_crash:
            return self.finish(proc, allow_exit_codes=allow_exit_codes, timeout=timeout)
        marker_path = marker_dir / "crash.marker"
        deadline = time.monotonic() + self.marker_timeout
        while time.monotonic() < deadline:
            if marker_path.exists():
                break
            if proc.poll() is not None:
                out, err = self._kill_group(proc)
                raise HarnessFailure(
                    f"crash point '{crash_point}' was not reached; exit={proc.returncode} "
                    f"stdout={bounded(out)} stderr={bounded(err)}"
                )
            time.sleep(0.01)
        else:
            out, err = self._kill_group(proc)
            raise HarnessFailure(
                f"timed out waiting for crash marker '{crash_point}'; "
                f"stdout={bounded(out)} stderr={bounded(err)}"
            )
        try:
            marker = json.loads(marker_path.read_text(encoding="utf-8"))
        except (OSError, json.JSONDecodeError) as exc:
            self._kill_group(proc)
            raise HarnessFailure(f"crash marker is unreadable or malformed: {exc}") from exc
        if marker.get("schema") != MARKER_SCHEMA:
            self._kill_group(proc)
            raise HarnessFailure(f"unexpected crash marker schema: {marker.get('schema')}")
        if marker.get("point") != crash_point:
            self._kill_group(proc)
            raise HarnessFailure(
                f"crash marker point {marker.get('point')} does not match '{crash_point}'"
            )
        if marker.get("pid") != proc.pid:
            self._kill_group(proc)
            raise HarnessFailure(
                f"crash marker pid {marker.get('pid')} does not match probe pid {proc.pid}"
            )
        out, err = self._kill_group(proc)
        if proc.returncode is None or proc.returncode >= 0:
            raise HarnessFailure(
                f"probe at crash point '{crash_point}' exited normally "
                f"(code={proc.returncode}) instead of being SIGKILLed"
            )
        return {
            "_exitCode": proc.returncode,
            "_stderr": bounded(err),
            "marker": marker,
        }

    def wait_for_gate(
        self,
        proc: subprocess.Popen,
        path: Path,
        timeout: float = 15.0,
    ) -> dict:
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if path.exists():
                try:
                    return json.loads(path.read_text(encoding="utf-8"))
                except (OSError, json.JSONDecodeError) as exc:
                    raise HarnessFailure(f"effect gate file is invalid: {exc}") from exc
            if proc.poll() is not None:
                out, err = self._kill_group(proc)
                raise HarnessFailure(
                    f"gate process exited before ready; exit={proc.returncode} "
                    f"stdout={bounded(out)} stderr={bounded(err)}"
                )
            time.sleep(0.01)
        self._kill_group(proc)
        raise HarnessFailure(f"timed out waiting for gate file {path.name}")

    def kill_all_live(self) -> None:
        for proc in list(self.live.values()):
            if proc.poll() is None:
                self._kill_group(proc)
            else:
                self.live.pop(proc.pid, None)
                try:
                    proc.communicate(timeout=2)
                except Exception:
                    pass

    def orphan_report(self) -> tuple[bool, bool, list[str]]:
        self.kill_all_live()
        problems: list[str] = []
        for pid in sorted(self.tracked_pids):
            if Path(f"/proc/{pid}").exists():
                problems.append(f"pid {pid} still exists")
        tracked_pgids = set(self.tracked_pids)
        if not problems:
            for entry in Path("/proc").iterdir():
                if not entry.name.isdigit():
                    continue
                try:
                    stat = (entry / "stat").read_text(encoding="utf-8")
                    close = stat.rfind(")")
                    if close < 0:
                        continue
                    fields = stat[close + 2 :].split()
                    if len(fields) < 3:
                        continue
                    pgrp = int(fields[2])
                    if pgrp in tracked_pgids:
                        problems.append(f"process {entry.name} remains in tracked group {pgrp}")
                except (OSError, ValueError):
                    continue
        current_cgroup = own_cgroup_pids()
        cgroup_ok = True
        if current_cgroup is not None:
            residues = sorted(self.tracked_pids & current_cgroup)
            if residues:
                cgroup_ok = False
                problems.extend(f"pid {pid} remains in cgroup" for pid in residues)
        return not problems, cgroup_ok, problems

    def cleanup_temp(self) -> tuple[bool, str]:
        if self.keep_state:
            return True, f"kept state at {self.tmp_root}"
        shutil.rmtree(self.tmp_root, ignore_errors=True)
        ok = not self.tmp_root.exists()
        return ok, "removed" if ok else f"left behind {self.tmp_root}"


def refusal_code(result: dict) -> str | None:
    refusal = result.get("refusal")
    if isinstance(refusal, dict):
        return refusal.get("code")
    return None


def inspect_state(harness: Harness, state: Path) -> dict:
    result = harness.run(state, "inspect")
    value = result.get("state")
    if not isinstance(value, dict):
        raise HarnessFailure("inspect output is missing state")
    return value


def find_entry(state_data: dict, operation: str, step: str) -> dict | None:
    for entry in state_data["ledger"]["entries"]:
        if entry.get("operation") == operation and entry.get("step") == step:
            return entry
    return None


def ledger_entry_state(state_data: dict, operation: str, step: str) -> str | None:
    entry = find_entry(state_data, operation, step)
    return entry.get("state") if entry else None


def journal_kinds(state_data: dict) -> list[str]:
    return [record.get("kind") for record in state_data["journal"]]


def effect_count(state_data: dict, operation: str | None = None, step: str | None = None) -> int:
    total = 0
    for item in state_data["effects"]:
        if operation is not None and item.get("operation") != operation:
            continue
        if step is not None and item.get("step") != step:
            continue
        total += int(item.get("count", 0))
    return total


def total_effect_count(state_data: dict) -> int:
    return sum(int(item.get("count", 0)) for item in state_data["effects"])


def direct_effect_count(
    state: Path,
    operation: str | None = None,
    step: str | None = None,
) -> int:
    effects = state / "effects"
    if not effects.is_dir():
        return 0
    count = 0
    for path in sorted(effects.glob("*.json")):
        try:
            item = json.loads(path.read_text(encoding="utf-8"))
        except (OSError, json.JSONDecodeError):
            continue
        if operation is not None and item.get("operation") != operation:
            continue
        if step is not None and item.get("step") != step:
            continue
        count += 1
    return count


def tickets(state_data: dict) -> list[dict]:
    return state_data["approvals"]["approvals"]


def plans(state_data: dict) -> list[dict]:
    return state_data["approvals"]["plans"]


def continuations(state_data: dict) -> list[dict]:
    return state_data["checkpoints"]["continuations"]


def checkpoint_list(state_data: dict) -> list[dict]:
    return state_data["checkpoints"]["checkpoints"]


def revocation_domain(state_data: dict, domain: str = "acme") -> dict | None:
    for item in state_data.get("revocations", []):
        if item.get("domain") == domain:
            return item
    return None


def open_check(
    harness: Harness,
    state: Path,
    domain: str = "acme",
    module: str | None = None,
) -> dict:
    args = ["--domain", domain]
    if module is not None:
        args.extend(["--module", module])
    return harness.run(state, "open-check", args)


def assert_open_check_refused(
    ctx: CaseContext,
    result: dict,
    store: str,
    label: str,
    allowed_errors: tuple[str, ...] = ("InvalidDataException", "JsonException"),
    expected_refusal: str | None = None,
) -> None:
    ctx.check(f"{label}-outcome-refused", result.get("outcome") == "refused", str(result.get("outcome")))
    checks = result.get("checks") or {}
    entry = checks.get(store) or {}
    ctx.check(f"{label}-{store}-check-failed", entry.get("ok") is False, str(entry))
    if expected_refusal is not None:
        ctx.check(
            f"{label}-{store}-typed-refusal",
            entry.get("refusal") == expected_refusal,
            str(entry),
        )
    else:
        ctx.check(
            f"{label}-{store}-error-type",
            entry.get("error") in allowed_errors,
            str(entry),
        )


def copy_state(source: Path, destination: Path) -> Path:
    if destination.exists():
        shutil.rmtree(destination)
    destination.parent.mkdir(parents=True, exist_ok=True)
    shutil.copytree(source, destination)
    return destination


def truncate_file(path: Path, length: int) -> None:
    with path.open("r+b") as stream:
        stream.truncate(length)


def mutate_json(path: Path, mutate) -> None:
    value = json.loads(path.read_text(encoding="utf-8"))
    mutate(value)
    path.write_text(json.dumps(value, separators=(",", ":")), encoding="utf-8")


# --------------------------------------------------------------------------------------
# Operation lifecycle crash cases
# --------------------------------------------------------------------------------------


def case_lifecycle_normal(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    first = harness.run(state, "run-operation")
    ctx.check("first-status-completed", first.get("status") == "Completed", str(first))
    ctx.check("first-dispatched-once", first.get("dispatched") == 1, str(first.get("dispatched")))
    ctx.check("first-entry-success", (first.get("entry") or {}).get("state") == "Success")
    data = inspect_state(harness, state)
    ctx.check(
        "ledger-success",
        ledger_entry_state(data, OPERATION, "step-1") == "Success",
        str(data["ledger"]),
    )
    ctx.check(
        "journal-intent-success",
        journal_kinds(data) == ["Intent", "Success"],
        str(journal_kinds(data)),
    )
    ctx.check("effect-exactly-one", total_effect_count(data) == 1, str(effect_count(data)))
    approval_rows = tickets(data)
    ctx.check(
        "one-ticket-consumed",
        len(approval_rows) == 1 and approval_rows[0].get("consumed") is True,
        str(approval_rows),
    )
    plan_rows = plans(data)
    ctx.check(
        "one-plan-committed",
        len(plan_rows) == 1 and plan_rows[0].get("state") == "Committed",
        str(plan_rows),
    )

    second = harness.run(state, "run-operation")
    ctx.check("second-existing-success", second.get("status") == "ExistingSuccess", str(second))
    ctx.check("second-dispatched-zero", second.get("dispatched") == 0)
    data2 = inspect_state(harness, state)
    ctx.check("effect-still-one", total_effect_count(data2) == 1)


def make_approval_ticket_case(point: str, expect_persisted: bool):
    def case(harness: Harness, ctx: CaseContext) -> None:
        state = harness.new_state(ctx.name)
        harness.run(
            state,
            "run-operation",
            ["--direct-ticket"],
            crash_point=point,
            expect_crash=True,
        )
        data = inspect_state(harness, state)
        ctx.check("no-ledger-entry-added", len(data["ledger"]["entries"]) == 0)
        ctx.check("no-effect-before-retry", total_effect_count(data) == 0)
        ctx.check("epoch-unchanged", data["epoch"] == 1, str(data["epoch"]))
        approval_rows = tickets(data)
        if expect_persisted:
            ctx.check(
                "ticket-persisted-unconsumed",
                len(approval_rows) == 1 and approval_rows[0].get("consumed") is False,
                str(approval_rows),
            )
        else:
            ctx.check("no-ticket-persisted", len(approval_rows) == 0, str(approval_rows))

        retry = harness.run(state, "run-operation", ["--direct-ticket"])
        ctx.check("retry-completed", retry.get("status") == "Completed", str(retry))
        ctx.check("retry-dispatched-once", retry.get("dispatched") == 1)
        data2 = inspect_state(harness, state)
        ctx.check("retry-effect-exactly-one", total_effect_count(data2) == 1)
        approval_rows2 = tickets(data2)
        ctx.check(
            "recovery-reuses-single-ticket",
            len(approval_rows2) == 1 and approval_rows2[0].get("consumed") is True,
            str(approval_rows2),
        )
        ctx.check(
            "journal-intent-success-after-retry",
            journal_kinds(data2) == ["Intent", "Success"],
            str(journal_kinds(data2)),
        )

    return case


def make_plan_crash_case(point: str, expected_plan_state: str, expect_ticket: bool):
    def case(harness: Harness, ctx: CaseContext) -> None:
        state = harness.new_state(ctx.name)
        harness.run(state, "run-operation", crash_point=point, expect_crash=True)
        data = inspect_state(harness, state)
        plan_rows = plans(data)
        ctx.check("one-durable-plan", len(plan_rows) == 1, str(plan_rows))
        ctx.check(
            "durable-plan-state",
            plan_rows[0].get("state") == expected_plan_state,
            f"expected {expected_plan_state}, got {plan_rows[0].get('state')}",
        )
        approval_rows = tickets(data)
        if expect_ticket:
            ctx.check(
                "ticket-persisted-unconsumed",
                len(approval_rows) == 1
                and approval_rows[0].get("consumed") is False
                and approval_rows[0].get("planToken") == plan_rows[0].get("handle"),
                str(approval_rows),
            )
        else:
            ctx.check("ticket-not-yet-persisted", len(approval_rows) == 0, str(approval_rows))
        ctx.check("no-ledger-entry-yet", len(data["ledger"]["entries"]) == 0)
        ctx.check("no-effect-yet", total_effect_count(data) == 0)

        retry = harness.run(state, "run-operation")
        ctx.check("resume-completed", retry.get("status") == "Completed", str(retry))
        ctx.check("resume-dispatched-once", retry.get("dispatched") == 1)
        data2 = inspect_state(harness, state)
        plan_rows2 = plans(data2)
        ctx.check("plan-count-stays-one", len(plan_rows2) == 1, str(plan_rows2))
        ctx.check("plan-committed-after-resume", plan_rows2[0].get("state") == "Committed")
        approval_rows2 = tickets(data2)
        ctx.check(
            "ticket-count-stays-one-consumed",
            len(approval_rows2) == 1 and approval_rows2[0].get("consumed") is True,
            str(approval_rows2),
        )
        ctx.check("effect-exactly-one", total_effect_count(data2) == 1)
        ctx.check(
            "journal-intent-success",
            journal_kinds(data2) == ["Intent", "Success"],
            str(journal_kinds(data2)),
        )

    return case


def case_claim_crash_before_commit(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    harness.run(state, "run-operation", crash_point="claim-commit-before", expect_crash=True)
    data = inspect_state(harness, state)
    ctx.check("no-ledger-entry-persisted", len(data["ledger"]["entries"]) == 0, str(data["ledger"]))
    ctx.check("no-journal-intent-persisted", journal_kinds(data) == [], str(journal_kinds(data)))
    ctx.check("no-effect", total_effect_count(data) == 0)
    approval_rows = tickets(data)
    ctx.check(
        "ticket-consumed-durably",
        len(approval_rows) == 1 and approval_rows[0].get("consumed") is True,
        str(approval_rows),
    )

    recovered = harness.run(state, "recover")
    ctx.check("recover-empty", recovered.get("recovered") == [], str(recovered))
    retry = harness.run(state, "run-operation")
    ctx.check(
        "retry-refused-after-ticket-consumed",
        retry.get("status") == "Refused"
        and refusal_code(retry) == "approval.reused"
        and retry.get("dispatched") == 0,
        str(retry),
    )
    data2 = inspect_state(harness, state)
    ctx.check("effect-still-zero", total_effect_count(data2) == 0)
    ctx.check("ledger-still-empty", len(data2["ledger"]["entries"]) == 0, str(data2["ledger"]))
    ctx.check("journal-still-empty", journal_kinds(data2) == [], str(journal_kinds(data2)))


def case_claim_crash_after_commit(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    harness.run(state, "run-operation", crash_point="claim-commit-after", expect_crash=True)
    data = inspect_state(harness, state)
    ctx.check("ledger-intent-persisted", ledger_entry_state(data, OPERATION, "step-1") == "Intent")
    ctx.check("journal-empty", journal_kinds(data) == [], str(journal_kinds(data)))
    ctx.check("no-effect", total_effect_count(data) == 0)
    approval_rows = tickets(data)
    ctx.check(
        "ticket-consumed-before-claim",
        len(approval_rows) == 1 and approval_rows[0].get("consumed") is True,
        str(approval_rows),
    )

    recovered = harness.run(state, "recover")
    recovered_rows = recovered.get("recovered") or []
    ctx.check(
        "recover-one-indeterminate",
        len(recovered_rows) == 1 and recovered_rows[0].get("state") == "Indeterminate",
        str(recovered_rows),
    )
    data2 = inspect_state(harness, state)
    ctx.check("ledger-indeterminate", ledger_entry_state(data2, OPERATION, "step-1") == "Indeterminate")
    ctx.check("journal-records-indeterminate", journal_kinds(data2) == ["Indeterminate"], str(journal_kinds(data2)))
    ctx.check("recovery-no-effect", total_effect_count(data2) == 0)

    retry = harness.run(state, "execute-operation")
    ctx.check(
        "retry-existing-indeterminate",
        retry.get("status") == "ExistingIndeterminate"
        and refusal_code(retry) == "ledger.reuse"
        and retry.get("dispatched") == 0,
        str(retry),
    )
    data3 = inspect_state(harness, state)
    ctx.check("still-no-effect", total_effect_count(data3) == 0)
    ctx.check("ledger-stays-indeterminate", ledger_entry_state(data3, OPERATION, "step-1") == "Indeterminate")
    ctx.note(
        "approval-consumed-before-claim",
        "ticket is durably consumed before the ledger claim and remains consumed after crash",
    )

    recovered_again = harness.run(state, "recover")
    ctx.check("second-recover-idempotent", recovered_again.get("recovered") == [])
    data4 = inspect_state(harness, state)
    ctx.check("journal-stable-after-second-recover", journal_kinds(data4) == ["Indeterminate"])


def case_journal_intent_before(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    harness.run(state, "run-operation", crash_point="journal-intent-before", expect_crash=True)
    data = inspect_state(harness, state)
    ctx.check("ledger-intent-persisted", ledger_entry_state(data, OPERATION, "step-1") == "Intent")
    ctx.check("journal-empty", journal_kinds(data) == [], str(journal_kinds(data)))
    ctx.check("no-effect", total_effect_count(data) == 0)

    recovered = harness.run(state, "recover")
    recovered_rows = recovered.get("recovered") or []
    ctx.check(
        "recover-one-indeterminate",
        len(recovered_rows) == 1 and recovered_rows[0].get("state") == "Indeterminate",
        str(recovered_rows),
    )
    data2 = inspect_state(harness, state)
    ctx.check("ledger-indeterminate", ledger_entry_state(data2, OPERATION, "step-1") == "Indeterminate")
    ctx.check("journal-indeterminate-only", journal_kinds(data2) == ["Indeterminate"], str(journal_kinds(data2)))
    retry = harness.run(state, "execute-operation")
    ctx.check(
        "retry-existing-indeterminate",
        retry.get("status") == "ExistingIndeterminate"
        and refusal_code(retry) == "ledger.reuse"
        and retry.get("dispatched") == 0,
        str(retry),
    )
    ctx.check("effect-still-zero", total_effect_count(inspect_state(harness, state)) == 0)


def case_journal_intent_after(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    harness.run(state, "run-operation", crash_point="journal-intent-after", expect_crash=True)
    data = inspect_state(harness, state)
    ctx.check("ledger-intent-persisted", ledger_entry_state(data, OPERATION, "step-1") == "Intent")
    ctx.check("journal-intent-persisted", journal_kinds(data) == ["Intent"], str(journal_kinds(data)))
    ctx.check("no-effect", total_effect_count(data) == 0)

    recovered = harness.run(state, "recover")
    recovered_rows = recovered.get("recovered") or []
    ctx.check(
        "recover-one-indeterminate",
        len(recovered_rows) == 1 and recovered_rows[0].get("state") == "Indeterminate",
        str(recovered_rows),
    )
    data2 = inspect_state(harness, state)
    ctx.check("ledger-indeterminate", ledger_entry_state(data2, OPERATION, "step-1") == "Indeterminate")
    ctx.check(
        "journal-intent-indeterminate",
        journal_kinds(data2) == ["Intent", "Indeterminate"],
        str(journal_kinds(data2)),
    )
    retry = harness.run(state, "execute-operation")
    ctx.check(
        "retry-existing-indeterminate",
        retry.get("status") == "ExistingIndeterminate"
        and refusal_code(retry) == "ledger.reuse"
        and retry.get("dispatched") == 0,
        str(retry),
    )
    data3 = inspect_state(harness, state)
    ctx.check("effect-still-zero", total_effect_count(data3) == 0)
    ctx.observation(
        "ticket-consumed-after-intent-crash-window",
        len(tickets(data3)) == 1 and tickets(data3)[0].get("consumed") is True,
        str(tickets(data3)),
    )


def case_ticket_reuse_after_intent_crash(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    harness.run(state, "run-operation", crash_point="journal-intent-after", expect_crash=True)
    harness.run(state, "recover")
    data = inspect_state(harness, state)
    ctx.check("ledger-indeterminate-after-recover", ledger_entry_state(data, OPERATION, "step-1") == "Indeterminate")

    reuse = harness.run(state, "execute-operation", ["--step", "step-reuse"])
    data2 = inspect_state(harness, state)
    status = reuse.get("status")
    code = refusal_code(reuse)
    reused_effect = effect_count(data2, OPERATION, "step-reuse")
    detail = (
        f"status={status} refusal={code} dispatched={reuse.get('dispatched')} "
        f"step-reuse-effects={reused_effect} tickets={tickets(data2)}"
    )
    ctx.check_finding(
        "single-use-ticket-refuses-reuse-after-crash",
        status == "Refused" and code == "approval.reused" and reuse.get("dispatched") == 0 and reused_effect == 0,
        detail,
    )
    ctx.check("no-guest-effect-after-recovery", total_effect_count(data2) == 0, str(data2["effects"]))


def make_effect_crash_case(point: str, expected_effects: int):
    def case(harness: Harness, ctx: CaseContext) -> None:
        state = harness.new_state(ctx.name)
        harness.run(state, "run-operation", crash_point=point, expect_crash=True)
        data = inspect_state(harness, state)
        ctx.check("ledger-intent", ledger_entry_state(data, OPERATION, "step-1") == "Intent")
        ctx.check("journal-intent", journal_kinds(data) == ["Intent"], str(journal_kinds(data)))
        ctx.check(
            "effect-count-at-crash",
            total_effect_count(data) == expected_effects,
            str(data["effects"]),
        )
        approval_rows = tickets(data)
        ctx.check(
            "approval-consumed-durably",
            len(approval_rows) == 1 and approval_rows[0].get("consumed") is True,
            str(approval_rows),
        )
        plan_rows = plans(data)
        ctx.check(
            "plan-committed-durably",
            len(plan_rows) == 1 and plan_rows[0].get("state") == "Committed",
            str(plan_rows),
        )

        recovered = harness.run(state, "recover")
        recovered_rows = recovered.get("recovered") or []
        ctx.check(
            "recover-one-indeterminate",
            len(recovered_rows) == 1 and recovered_rows[0].get("state") == "Indeterminate",
            str(recovered_rows),
        )
        data2 = inspect_state(harness, state)
        ctx.check("ledger-indeterminate", ledger_entry_state(data2, OPERATION, "step-1") == "Indeterminate")
        ctx.check(
            "journal-intent-indeterminate",
            journal_kinds(data2) == ["Intent", "Indeterminate"],
            str(journal_kinds(data2)),
        )
        ctx.check("effect-preserved-through-recovery", total_effect_count(data2) == expected_effects)

        retry = harness.run(state, "execute-operation")
        ctx.check(
            "retry-existing-indeterminate",
            retry.get("status") == "ExistingIndeterminate"
            and refusal_code(retry) == "ledger.reuse"
            and retry.get("dispatched") == 0,
            str(retry),
        )
        data3 = inspect_state(harness, state)
        ctx.check("effect-never-replayed", total_effect_count(data3) == expected_effects, str(data3["effects"]))
        ctx.check("journal-no-replay-records", journal_kinds(data3) == ["Intent", "Indeterminate"])

    return case


def make_terminal_crash_case(
    point: str,
    expected_ledger: str,
    expected_journal: list[str],
    expect_recovered: bool,
    observation: tuple[str, bool] | None = None,
):
    def case(harness: Harness, ctx: CaseContext) -> None:
        state = harness.new_state(ctx.name)
        harness.run(state, "run-operation", crash_point=point, expect_crash=True)
        data = inspect_state(harness, state)
        ctx.check(
            "terminal-ledger-state",
            ledger_entry_state(data, OPERATION, "step-1") == expected_ledger,
            f"expected {expected_ledger}, got {ledger_entry_state(data, OPERATION, 'step-1')}",
        )
        ctx.check(
            "terminal-journal-state",
            journal_kinds(data) == expected_journal,
            f"expected {expected_journal}, got {journal_kinds(data)}",
        )
        ctx.check("effect-exactly-one", total_effect_count(data) == 1, str(data["effects"]))

        recovered = harness.run(state, "recover")
        recovered_rows = recovered.get("recovered") or []
        if expect_recovered:
            ctx.check(
                "recover-one-indeterminate",
                len(recovered_rows) == 1 and recovered_rows[0].get("state") == "Indeterminate",
                str(recovered_rows),
            )
        else:
            ctx.check("recover-empty", recovered_rows == [], str(recovered_rows))
        data2 = inspect_state(harness, state)
        expected_after_recovery = "Indeterminate" if expect_recovered else expected_ledger
        ctx.check(
            "ledger-state-after-recovery",
            ledger_entry_state(data2, OPERATION, "step-1") == expected_after_recovery,
            f"expected {expected_after_recovery}, "
                + f"got {ledger_entry_state(data2, OPERATION, 'step-1')}",
        )
        if observation is not None:
            ctx.observation(observation[0], observation[1], str(journal_kinds(data2)))

        retry = harness.run(state, "execute-operation")
        if expected_ledger == "Success":
            ctx.check(
                "retry-existing-success",
                retry.get("status") == "ExistingSuccess"
                and retry.get("dispatched") == 0
                and refusal_code(retry) is None,
                str(retry),
            )
        else:
            ctx.check(
                "retry-existing-indeterminate",
                retry.get("status") == "ExistingIndeterminate"
                and refusal_code(retry) == "ledger.reuse"
                and retry.get("dispatched") == 0,
                str(retry),
            )
        data3 = inspect_state(harness, state)
        ctx.check("effect-never-replayed", total_effect_count(data3) == 1, str(data3["effects"]))

    return case


def make_recovery_crash_case(point: str, expected_journal: list[str], expect_journal_gap: bool):
    def case(harness: Harness, ctx: CaseContext) -> None:
        state = harness.new_state(ctx.name)
        harness.run(state, "run-operation", crash_point="effect-after", expect_crash=True)
        setup_data = inspect_state(harness, state)
        ctx.check("setup-ledger-intent", ledger_entry_state(setup_data, OPERATION, "step-1") == "Intent")
        ctx.check("setup-effect-one", total_effect_count(setup_data) == 1)

        harness.run(state, "recover", crash_point=point, expect_crash=True)
        data = inspect_state(harness, state)
        ctx.check(
            "recover-crash-ledger-state",
            ledger_entry_state(data, OPERATION, "step-1") == ("Intent" if point == "recovery-before" else "Indeterminate"),
            f"point={point} state={ledger_entry_state(data, OPERATION, 'step-1')}",
        )
        ctx.check(
            "recover-crash-journal-state",
            journal_kinds(data) == expected_journal,
            f"expected {expected_journal}, got {journal_kinds(data)}",
        )
        ctx.check("recover-crash-effect-one", total_effect_count(data) == 1)

        second = harness.run(state, "recover")
        recovered_rows = second.get("recovered") or []
        if point == "recovery-before":
            ctx.check(
                "second-recover-completes",
                len(recovered_rows) == 1 and recovered_rows[0].get("state") == "Indeterminate",
                str(recovered_rows),
            )
        else:
            ctx.check("second-recover-empty", recovered_rows == [], str(recovered_rows))
        data2 = inspect_state(harness, state)
        ctx.check("final-ledger-indeterminate", ledger_entry_state(data2, OPERATION, "step-1") == "Indeterminate")
        if expect_journal_gap:
            ctx.observation(
                "recovery-journal-gap",
                journal_kinds(data2) == ["Intent"],
                str(journal_kinds(data2)),
            )
        else:
            ctx.check(
                "final-journal-complete",
                journal_kinds(data2) == ["Intent", "Indeterminate"],
                str(journal_kinds(data2)),
            )

        retry = harness.run(state, "execute-operation")
        ctx.check(
            "retry-existing-indeterminate",
            retry.get("status") == "ExistingIndeterminate"
            and refusal_code(retry) == "ledger.reuse"
            and retry.get("dispatched") == 0,
            str(retry),
        )
        data3 = inspect_state(harness, state)
        ctx.check("effect-never-replayed", total_effect_count(data3) == 1)

    return case


# --------------------------------------------------------------------------------------
# Checkpoint / continuation crash and race cases
# --------------------------------------------------------------------------------------


def setup_checkpoint(
    harness: Harness,
    state: Path,
    with_continuation: bool,
    handoff: Path | None = None,
) -> dict:
    args: list[str] = []
    if with_continuation:
        args.append("--with-continuation")
    if handoff is not None:
        args.extend(["--handoff", str(handoff)])
    result = harness.run(state, "setup-checkpoint", args)
    if result.get("status") != "Prepared":
        raise HarnessFailure(f"checkpoint setup failed: {result}")
    return result


def make_consume_crash_case(point: str, expected_consumed: bool, expect_retry_consumed: bool):
    def case(harness: Harness, ctx: CaseContext) -> None:
        state = harness.new_state(ctx.name)
        setup_checkpoint(harness, state, with_continuation=True)
        initial = inspect_state(harness, state)
        ctx.check("one-checkpoint", len(checkpoint_list(initial)) == 1, str(initial["checkpoints"]))
        ctx.check(
            "one-unconsumed-continuation",
            len(continuations(initial)) == 1
            and continuations(initial)[0].get("consumed") is False
            and continuations(initial)[0].get("revoked") is False,
            str(continuations(initial)),
        )

        harness.run(state, "consume-continuation", crash_point=point, expect_crash=True)
        data = inspect_state(harness, state)
        cont = continuations(data)
        ctx.check(
            "consumed-state-after-crash",
            len(cont) == 1 and cont[0].get("consumed") is expected_consumed,
            f"expected consumed={expected_consumed}, got {cont}",
        )

        if expect_retry_consumed:
            retry = harness.run(state, "consume-continuation")
            ctx.check(
                "retry-consumes-once",
                retry.get("status") == "Consumed"
                and retry.get("succeeded") is True
                and (retry.get("resumed") or {}).get("contentDigest") == DIGEST_C,
                str(retry),
            )
            data2 = inspect_state(harness, state)
            ctx.check(
                "continuation-consumed-after-retry",
                continuations(data2)[0].get("consumed") is True,
            )
            replay = harness.run(state, "consume-continuation")
            ctx.check(
                "replay-refused",
                replay.get("status") == "Refused"
                and refusal_code(replay) == "continuation.replay"
                and replay.get("resumed") is None,
                str(replay),
            )
        else:
            replay = harness.run(state, "consume-continuation")
            ctx.check(
                "replay-refused-after-durable-consume",
                replay.get("status") == "Refused"
                and refusal_code(replay) == "continuation.replay"
                and replay.get("resumed") is None,
                str(replay),
            )
            data2 = inspect_state(harness, state)
            ctx.check(
                "continuation-consumed-stays-true",
                continuations(data2)[0].get("consumed") is True,
            )
            ctx.check("no-second-consumption", replay.get("succeeded") is False)

    return case


def case_race_continuation_consume(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    setup_checkpoint(harness, state, with_continuation=True)
    procs = [harness.start(state, "consume-continuation") for _ in range(3)]
    results = [harness.finish(proc) for proc, _ in procs]
    consumed = [r for r in results if r.get("status") == "Consumed"]
    refused = [r for r in results if r.get("status") == "Refused"]
    ctx.check("exactly-one-consumed", len(consumed) == 1 and len(refused) == 2, str(
        [(r.get("status"), refusal_code(r)) for r in results]
    ))
    ctx.check("losers-continuation-replay", all(refusal_code(r) == "continuation.replay" for r in refused))
    ctx.check(
        "winner-resumed-checkpoint",
        (consumed[0].get("resumed") or {}).get("contentDigest") == DIGEST_C,
        str(consumed[0]),
    )
    data = inspect_state(harness, state)
    ctx.check(
        "durable-single-consumed-continuation",
        len(continuations(data)) == 1 and continuations(data)[0].get("consumed") is True,
        str(continuations(data)),
    )


def case_race_continuation_issue(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    setup_checkpoint(harness, state, with_continuation=False)
    data0 = inspect_state(harness, state)
    ctx.check("no-continuation-before-race", len(continuations(data0)) == 0)
    procs = [harness.start(state, "issue-continuation") for _ in range(3)]
    results = [harness.finish(proc) for proc, _ in procs]
    issued = [r for r in results if r.get("status") == "Issued"]
    refused = [r for r in results if r.get("status") == "Refused"]
    ctx.check("exactly-one-issued", len(issued) == 1 and len(refused) == 2, str(
        [(r.get("status"), refusal_code(r)) for r in results]
    ))
    ctx.check("losers-continuation-replay", all(refusal_code(r) == "continuation.replay" for r in refused))
    ctx.check("winner-has-handle", bool(issued[0].get("continuation")), str(issued[0]))
    data = inspect_state(harness, state)
    ctx.check(
        "durable-single-continuation",
        len(continuations(data)) == 1 and len(checkpoint_list(data)) == 1,
        str(data["checkpoints"]),
    )


def case_race_revoke_vs_consume(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    setup_checkpoint(harness, state, with_continuation=True)
    consume_proc, _ = harness.start(state, "consume-continuation")
    revoke_proc, _ = harness.start(state, "revoke-continuation")
    consume_result = harness.finish(consume_proc)
    revoke_result = harness.finish(revoke_proc)
    ctx.check(
        "revoke-always-succeeds",
        revoke_result.get("revoked") is True and revoke_result.get("status") == "Revoked",
        str(revoke_result),
    )
    consume_status = consume_result.get("status")
    consume_code = refusal_code(consume_result)
    ctx.check(
        "consume-valid-linearized-outcome",
        (consume_status == "Consumed" and consume_code is None)
        or (
            consume_status == "Refused"
            and consume_code in ("continuation.invalid", "continuation.replay")
        ),
        str(consume_result),
    )
    data = inspect_state(harness, state)
    cont = continuations(data)
    ctx.check("continuation-still-single", len(cont) == 1, str(cont))
    ctx.check("continuation-revoked-durably", cont[0].get("revoked") is True, str(cont))
    if consume_status == "Consumed":
        ctx.check("linearized-consumed", cont[0].get("consumed") is True, str(cont))
    else:
        ctx.check(
            "revoked-before-consume-refusal",
            consume_code == "continuation.invalid",
            str(consume_result),
        )
        ctx.check("not-consumed-when-refused", cont[0].get("consumed") is False, str(cont))


# --------------------------------------------------------------------------------------
# Revocation and epoch crash/race cases
# --------------------------------------------------------------------------------------


def prepare_ticket(harness: Harness, state: Path, step: str = "step-1") -> dict:
    result = harness.run(state, "prepare-operation", ["--direct-ticket", "--step", step])
    if result.get("status") != "Prepared":
        raise HarnessFailure(f"prepare-operation failed: {result}")
    return result


def assert_ticket_fenced(harness: Harness, ctx: CaseContext, state: Path, label: str) -> None:
    result = harness.run(state, "execute-operation")
    ctx.check(
        f"{label}-old-ticket-refused",
        result.get("status") == "Refused"
        and refusal_code(result) == "policy.epoch"
        and result.get("dispatched") == 0,
        str(result),
    )
    data = inspect_state(harness, state)
    ctx.check(f"{label}-no-guest-effect", total_effect_count(data) == 0, str(data["effects"]))
    ctx.check(f"{label}-no-ledger-claim", len(data["ledger"]["entries"]) == 0, str(data["ledger"]))


def assert_revocation_gate(
    harness: Harness,
    ctx: CaseContext,
    state: Path,
    label: str,
    domain: str = "acme",
) -> None:
    revoked = harness.run(
        state,
        "revocation-gate",
        ["--domain", domain, "--module", f"{domain}/game"],
    )
    ctx.check(
        f"{label}-revoked-module-denied",
        revoked.get("allowed") is False and refusal_code(revoked) == "revocation.revoked",
        str(revoked),
    )
    allowed = harness.run(
        state,
        "revocation-gate",
        ["--domain", domain, "--module", f"{domain}/other"],
    )
    ctx.check(f"{label}-other-module-allowed", allowed.get("allowed") is True, str(allowed))


def make_revocation_crash_case(point: str, expected_epoch_after_crash: int, expected_watermark: bool):
    def case(harness: Harness, ctx: CaseContext) -> None:
        state = harness.new_state(ctx.name)
        prepare_ticket(harness, state)
        args = [
            "--domain",
            "acme",
            "--sequence",
            "1",
            "--digest",
            DIGEST_B,
            "--revoked",
            "acme/game",
        ]
        harness.run(state, "apply-revocation", args, crash_point=point, expect_crash=True)
        data = inspect_state(harness, state)
        ctx.check(
            "epoch-after-crash",
            data["epoch"] == expected_epoch_after_crash,
            f"expected {expected_epoch_after_crash}, got {data['epoch']}",
        )
        domain = revocation_domain(data, "acme") or {}
        if expected_watermark:
            ctx.check(
                "watermark-accepted-durably",
                domain.get("present") is True
                and domain.get("sequence") == 1
                and domain.get("digest") == DIGEST_B
                and domain.get("revoked") == ["acme/game"],
                str(domain),
            )
        else:
            ctx.check(
                "watermark-absent",
                domain.get("present") is False,
                str(domain),
            )
        ctx.check("no-effect-during-revocation", total_effect_count(data) == 0)

        retry = harness.run(state, "apply-revocation", args)
        ctx.check(
            "retry-accepted",
            retry.get("status") == "Accepted"
            and retry.get("acceptOutcome") in ("Accepted", "Existing"),
            str(retry),
        )
        data2 = inspect_state(harness, state)
        expected_final_epoch = expected_epoch_after_crash + 1
        ctx.check(
            "epoch-advanced-after-repair",
            data2["epoch"] == expected_final_epoch and retry.get("policyEpoch") == expected_final_epoch,
            f"expected {expected_final_epoch}, inspect={data2['epoch']} retry={retry.get('policyEpoch')}",
        )
        domain2 = revocation_domain(data2, "acme") or {}
        ctx.check(
            "single-watermark-sequence",
            domain2.get("present") is True
            and domain2.get("sequence") == 1
            and domain2.get("digest") == DIGEST_B,
            str(domain2),
        )
        assert_ticket_fenced(harness, ctx, state, "revocation")
        assert_revocation_gate(harness, ctx, state, "revocation")

    return case


def case_race_revocation_same_metadata(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    args = [
        "--domain",
        "acme",
        "--sequence",
        "1",
        "--digest",
        DIGEST_B,
        "--revoked",
        "acme/game",
    ]
    procs = [harness.start(state, "apply-revocation", args) for _ in range(3)]
    results = [harness.finish(proc) for proc, _ in procs]
    ctx.check("all-three-accepted", all(r.get("status") == "Accepted" for r in results), str(
        [r.get("status") for r in results]
    ))
    outcomes = sorted(str(r.get("acceptOutcome")) for r in results)
    ctx.check("one-accepted-two-existing", outcomes == ["Accepted", "Existing", "Existing"], str(outcomes))
    epochs = sorted(int(r.get("epochs", [r.get("policyEpoch")])[0]) for r in results)
    ctx.check("three-monotonic-epochs", epochs == [2, 3, 4], str(epochs))
    data = inspect_state(harness, state)
    ctx.check("final-epoch-four", data["epoch"] == 4, str(data["epoch"]))
    domain = revocation_domain(data, "acme") or {}
    ctx.check(
        "watermark-single-sequence",
        domain.get("present") is True
        and domain.get("sequence") == 1
        and domain.get("digest") == DIGEST_B
        and domain.get("revoked") == ["acme/game"],
        str(domain),
    )
    assert_revocation_gate(harness, ctx, state, "same-metadata-race")


def case_race_revocation_conflicting(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    digests = [DIGEST_B, DIGEST_C, DIGEST_D]
    procs = []
    for digest in digests:
        args = [
            "--domain",
            "acme",
            "--sequence",
            "1",
            "--digest",
            digest,
            "--revoked",
            "acme/game",
        ]
        procs.append(harness.start(state, "apply-revocation", args))
    results = [harness.finish(proc) for proc, _ in procs]
    accepted = [r for r in results if r.get("status") == "Accepted"]
    refused = [r for r in results if r.get("status") == "Refused"]
    ctx.check(
        "exactly-one-conflicting-metadata-wins",
        len(accepted) == 1 and len(refused) == 2,
        str([(r.get("status"), refusal_code(r)) for r in results]),
    )
    ctx.check("losers-revocation-changed", all(refusal_code(r) == "revocation.changed" for r in refused))
    winning_digest = (accepted[0].get("watermark") or {}).get("digest")
    ctx.check("winning-digest-in-race", winning_digest in digests, str(winning_digest))
    data = inspect_state(harness, state)
    ctx.check("only-accepted-advances-epoch", data["epoch"] == 2, str(data["epoch"]))
    domain = revocation_domain(data, "acme") or {}
    ctx.check(
        "watermark-matches-winner",
        domain.get("present") is True
        and domain.get("sequence") == 1
        and domain.get("digest") == winning_digest,
        str(domain),
    )
    assert_revocation_gate(harness, ctx, state, "conflicting-race")


def case_race_revocation_cross_domain(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    args_a = [
        "--domain",
        "acme",
        "--sequence",
        "1",
        "--digest",
        DIGEST_B,
        "--revoked",
        "acme/game",
    ]
    args_z = [
        "--domain",
        "z.acme",
        "--sequence",
        "1",
        "--digest",
        DIGEST_C,
        "--revoked",
        "z.acme/game",
    ]
    procs = [
        harness.start(state, "apply-revocation", args_a),
        harness.start(state, "apply-revocation", args_z),
    ]
    results = [harness.finish(proc) for proc, _ in procs]
    ctx.check(
        "both-domains-accepted",
        all(r.get("status") == "Accepted" for r in results),
        str([(r.get("status"), refusal_code(r)) for r in results]),
    )
    epochs = sorted(int((r.get("epochs") or [r.get("policyEpoch")])[0]) for r in results)
    ctx.check("epochs-two-and-three", epochs == [2, 3], str(epochs))
    data = inspect_state(harness, state)
    ctx.check("cross-domain-final-epoch-three", data["epoch"] == 3, str(data["epoch"]))
    acme = revocation_domain(data, "acme") or {}
    zeta = revocation_domain(data, "z.acme") or {}
    ctx.check(
        "both-watermarks-written",
        acme.get("present") is True
        and acme.get("sequence") == 1
        and zeta.get("present") is True
        and zeta.get("sequence") == 1,
        f"acme={acme} z.acme={zeta}",
    )
    assert_revocation_gate(harness, ctx, state, "cross-domain-acme", domain="acme")
    assert_revocation_gate(harness, ctx, state, "cross-domain-zeta", domain="z.acme")


def make_epoch_crash_case(point: str, expected_epoch_after_crash: int):
    def case(harness: Harness, ctx: CaseContext) -> None:
        state = harness.new_state(ctx.name)
        harness.run(state, "advance-epoch", crash_point=point, expect_crash=True)
        data = inspect_state(harness, state)
        ctx.check(
            "epoch-after-crash",
            data["epoch"] == expected_epoch_after_crash,
            f"expected {expected_epoch_after_crash}, got {data['epoch']}",
        )
        retry = harness.run(state, "advance-epoch")
        expected_next = expected_epoch_after_crash + 1
        ctx.check(
            "retry-advances-once",
            retry.get("epochs") == [expected_next] and retry.get("finalEpoch") == expected_next,
            str(retry),
        )
        data2 = inspect_state(harness, state)
        ctx.check("durable-epoch-after-retry", data2["epoch"] == expected_next, str(data2["epoch"]))

    return case


def case_race_epoch_advance(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    procs = [harness.start(state, "advance-epoch") for _ in range(3)]
    results = [harness.finish(proc) for proc, _ in procs]
    returned = []
    for result in results:
        epochs = result.get("epochs") or []
        ctx.check("one-advance-per-process", len(epochs) == 1, str(result))
        returned.append(int(epochs[0]))
        ctx.check("broker-epoch-matches-return", result.get("finalEpoch") == epochs[0], str(result))
    ctx.check("all-epochs-unique-monotonic", sorted(returned) == [2, 3, 4], str(returned))
    data = inspect_state(harness, state)
    ctx.check("final-durable-epoch-four", data["epoch"] == 4, str(data["epoch"]))


def case_epoch_fence_inflight_operation(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    prepare_ticket(harness, state, step="step-fence")
    ready = state / "gate-ready.json"
    release = state / "gate-release.json"
    proc, _ = harness.start(
        state,
        "execute-operation",
        ["--effect-gate-ready", str(ready), "--dispatch-release-file", str(release)],
    )
    harness.wait_for_gate(proc, ready)
    data = inspect_state(harness, state)
    ctx.check("ledger-intent-before-release", ledger_entry_state(data, OPERATION, "step-fence") == "Intent")
    ctx.check("journal-intent-before-release", journal_kinds(data) == ["Intent"], str(journal_kinds(data)))
    ctx.check("guest-effect-before-epoch-advance", total_effect_count(data) == 1, str(data["effects"]))

    epoch_result = harness.run(state, "advance-epoch")
    ctx.check("epoch-advanced-midflight", epoch_result.get("epochs") == [2], str(epoch_result))
    release.write_text("release", encoding="utf-8")
    operation = harness.finish(proc)
    ctx.check(
        "completion-fenced-policy-epoch",
        operation.get("status") == "Refused"
        and refusal_code(operation) == "policy.epoch"
        and operation.get("dispatched") == 1,
        str(operation),
    )
    data2 = inspect_state(harness, state)
    ctx.check(
        "ledger-indeterminate-after-epoch-fence",
        ledger_entry_state(data2, OPERATION, "step-fence") == "Indeterminate",
        str(data2["ledger"]),
    )
    ctx.check(
        "journal-intent-indeterminate",
        journal_kinds(data2) == ["Intent", "Indeterminate"],
        str(journal_kinds(data2)),
    )
    ctx.check("effect-still-one", total_effect_count(data2) == 1)

    recovered = harness.run(state, "recover")
    ctx.check("recover-empty-after-fence", recovered.get("recovered") == [], str(recovered))
    retry = harness.run(state, "execute-operation")
    ctx.check(
        "retry-existing-indeterminate-no-dispatch",
        retry.get("status") == "ExistingIndeterminate"
        and refusal_code(retry) == "ledger.reuse"
        and retry.get("dispatched") == 0,
        str(retry),
    )
    ctx.check("effect-still-one-after-retry", total_effect_count(inspect_state(harness, state)) == 1)


def case_revocation_fence_inflight_operation(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    prepare_ticket(harness, state, step="step-fence")
    ready = state / "gate-ready.json"
    release = state / "gate-release.json"
    proc, _ = harness.start(
        state,
        "execute-operation",
        ["--effect-gate-ready", str(ready), "--dispatch-release-file", str(release)],
    )
    harness.wait_for_gate(proc, ready)
    data = inspect_state(harness, state)
    ctx.check("ledger-intent-before-revocation", ledger_entry_state(data, OPERATION, "step-fence") == "Intent")
    ctx.check("effect-before-revocation", total_effect_count(data) == 1)

    revocation = harness.run(
        state,
        "apply-revocation",
        [
            "--domain",
            "acme",
            "--sequence",
            "1",
            "--digest",
            DIGEST_B,
            "--revoked",
            "acme/game",
        ],
    )
    ctx.check(
        "revocation-accepted-midflight",
        revocation.get("status") == "Accepted" and revocation.get("policyEpoch") == 2,
        str(revocation),
    )
    release.write_text("release", encoding="utf-8")
    operation = harness.finish(proc)
    ctx.check(
        "completion-fenced-by-revocation",
        operation.get("status") == "Refused"
        and refusal_code(operation) == "policy.epoch"
        and operation.get("dispatched") == 1,
        str(operation),
    )
    data2 = inspect_state(harness, state)
    ctx.check(
        "ledger-indeterminate-after-revocation",
        ledger_entry_state(data2, OPERATION, "step-fence") == "Indeterminate",
        str(data2["ledger"]),
    )
    ctx.check("effect-still-one", total_effect_count(data2) == 1)
    assert_revocation_gate(harness, ctx, state, "in-flight-revocation")

    new_step = harness.run(state, "execute-operation", ["--step", "step-new"])
    ctx.check(
        "old-ticket-refused-for-new-step",
        new_step.get("status") == "Refused"
        and refusal_code(new_step) == "policy.epoch"
        and new_step.get("dispatched") == 0,
        str(new_step),
    )
    ctx.check("new-step-no-effect", total_effect_count(inspect_state(harness, state)) == 1)
    retry = harness.run(state, "execute-operation")
    ctx.check(
        "retry-existing-indeterminate",
        retry.get("status") == "ExistingIndeterminate"
        and refusal_code(retry) == "ledger.reuse"
        and retry.get("dispatched") == 0,
        str(retry),
    )
    ctx.check("effect-still-one-after-retry", total_effect_count(inspect_state(harness, state)) == 1)


def case_race_claim_same_request(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    prepared = harness.run(state, "prepare-operation", ["--step", "step-race"])
    ctx.check("prepared-with-ticket", prepared.get("status") == "Prepared", str(prepared))
    procs = [
        harness.start(
            state,
            "execute-operation",
            ["--step", "step-race", "--dispatch-delay-ms", "400"],
        )
        for _ in range(3)
    ]
    results = [harness.finish(proc) for proc, _ in procs]
    completed = [r for r in results if r.get("status") == "Completed"]
    others = [r for r in results if r.get("status") != "Completed"]
    ctx.check("exactly-one-completed", len(completed) == 1, str([r.get("status") for r in results]))
    ctx.check(
        "losers-existing-inflight-or-success",
        all(r.get("status") in ("ExistingInFlight", "ExistingSuccess") for r in others),
        str([(r.get("status"), refusal_code(r)) for r in others]),
    )
    ctx.check("winner-dispatched-once", completed[0].get("dispatched") == 1, str(completed[0]))
    ctx.check("losers-dispatched-zero", all(r.get("dispatched") == 0 for r in others))
    ctx.check(
        "existing-inflight-typed-refusal",
        all(
            refusal_code(r) == "ledger.reuse"
            for r in others
            if r.get("status") == "ExistingInFlight"
        ),
    )
    data = inspect_state(harness, state)
    entry = find_entry(data, OPERATION, "step-race")
    ctx.check("single-ledger-entry-success", len(data["ledger"]["entries"]) == 1 and entry and entry.get("state") == "Success", str(data["ledger"]))
    ctx.check("journal-intent-success", journal_kinds(data) == ["Intent", "Success"], str(journal_kinds(data)))
    ctx.check("exactly-one-guest-effect", effect_count(data, OPERATION, "step-race") == 1, str(data["effects"]))
    approval_rows = tickets(data)
    ctx.check("single-ticket-consumed", len(approval_rows) == 1 and approval_rows[0].get("consumed") is True)
    plan_rows = plans(data)
    ctx.check("single-plan-committed", len(plan_rows) == 1 and plan_rows[0].get("state") == "Committed")


def case_race_ticket_different_steps(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    prepared = harness.run(state, "prepare-operation", ["--step", "base-step"])
    ctx.check("prepared-with-ticket", prepared.get("status") == "Prepared", str(prepared))
    steps = ["step-a", "step-b", "step-c"]
    procs = [
        harness.start(
            state,
            "execute-operation",
            ["--step", step, "--dispatch-delay-ms", "100"],
        )
        for step in steps
    ]
    results = [harness.finish(proc) for proc, _ in procs]
    completed = [r for r in results if r.get("status") == "Completed"]
    refused = [r for r in results if r.get("status") == "Refused"]
    ctx.check("exactly-one-step-completed", len(completed) == 1 and len(refused) == 2, str(
        [(r.get("status"), refusal_code(r)) for r in results]
    ))
    ctx.check("losers-approval-reused", all(refusal_code(r) == "approval.reused" for r in refused))
    ctx.check("winner-dispatched-once", completed[0].get("dispatched") == 1)
    ctx.check("losers-dispatched-zero", all(r.get("dispatched") == 0 for r in refused))
    data = inspect_state(harness, state)
    ctx.check("single-ledger-success-any-step", len(data["ledger"]["entries"]) == 1 and data["ledger"]["entries"][0].get("state") == "Success", str(data["ledger"]))
    ctx.check("journal-intent-success", journal_kinds(data) == ["Intent", "Success"], str(journal_kinds(data)))
    ctx.check("single-guest-effect-total", total_effect_count(data) == 1, str(data["effects"]))
    approval_rows = tickets(data)
    ctx.check("ticket-consumed-once", len(approval_rows) == 1 and approval_rows[0].get("consumed") is True)
    plan_rows = plans(data)
    ctx.check("plan-committed-once", len(plan_rows) == 1 and plan_rows[0].get("state") == "Committed")


# --------------------------------------------------------------------------------------
# Durable-file torture cases
# --------------------------------------------------------------------------------------


def crash_effect_state(harness: Harness, name: str) -> Path:
    state = harness.new_state(name)
    harness.run(state, "run-operation", crash_point="effect-after", expect_crash=True)
    return state


def case_torture_ledger(harness: Harness, ctx: CaseContext) -> None:
    base = crash_effect_state(harness, ctx.name)
    base_effects = direct_effect_count(base)
    ctx.check("base-has-effect", base_effects == 1, str(base_effects))

    mutations = {}

    def torn(path: Path) -> None:
        data = path.read_bytes()
        path.write_bytes(data[: max(1, len(data) // 2)])

    def shape(path: Path) -> None:
        path.write_text('{"schemaVersion":99,"entries":[],"bindings":[]}', encoding="utf-8")

    def contradictory(path: Path) -> None:
        def mutate(value: dict) -> None:
            value["entries"][0]["principal"] = "other/principal@1"

        mutate_json(path, mutate)

    def oversized(path: Path) -> None:
        truncate_file(path, 16 * 1024 * 1024 + 1)

    mutations["torn"] = (torn, ("JsonException", "InvalidDataException"))
    mutations["malformed-shape"] = (shape, ("InvalidDataException",))
    mutations["contradictory-binding"] = (contradictory, ("InvalidDataException",))
    mutations["oversized"] = (oversized, ("InvalidDataException",))

    for label, (mutator, errors) in mutations.items():
        copy = copy_state(base, harness.new_state(f"{ctx.name}-{label}"))
        mutator(copy / "ledger.json")
        check = open_check(harness, copy)
        assert_open_check_refused(ctx, check, "ledger", label, errors)
        execution = harness.run(copy, "execute-operation", allow_exit_codes=(1,))
        ctx.check(
            f"{label}-operation-fails-closed",
            execution.get("outcome") == "error" and execution.get("error") in errors,
            str(execution),
        )
        ctx.check(
            f"{label}-no-new-effect",
            direct_effect_count(copy) == base_effects,
            str(direct_effect_count(copy)),
        )


def case_torture_journal(harness: Harness, ctx: CaseContext) -> None:
    base = crash_effect_state(harness, ctx.name)
    journal = base / "journal.jsonl"
    ctx.check("base-journal-exists", journal.is_file() and journal.stat().st_size > 0)

    def torn(path: Path) -> None:
        data = path.read_bytes()
        path.write_bytes(data[: max(1, len(data) // 2)])

    def unknown_kind(path: Path) -> None:
        path.write_text(
            '{"kind":"bogus","at":"2026-01-01T00:00:00.0000000+00:00","policyEpoch":1,"entry":{}}\n',
            encoding="utf-8",
        )

    def oversized(path: Path) -> None:
        truncate_file(path, 64 * 1024 * 1024 + 1)

    for label, mutator, errors in (
        ("torn", torn, ("JsonException", "InvalidDataException")),
        ("unknown-kind", unknown_kind, ("InvalidDataException",)),
        ("oversized", oversized, ("InvalidDataException",)),
    ):
        copy = copy_state(base, harness.new_state(f"{ctx.name}-{label}"))
        mutator(copy / "journal.jsonl")
        check = open_check(harness, copy)
        assert_open_check_refused(ctx, check, "journal", label, errors)
        inspected = harness.run(copy, "inspect", allow_exit_codes=(1,))
        ctx.check(
            f"{label}-inspect-fails-closed",
            inspected.get("outcome") == "error" and inspected.get("error") in errors,
            str(inspected),
        )
        if label == "oversized":
            execution = harness.run(copy, "execute-operation", allow_exit_codes=(1,))
            ctx.check(
                "oversized-operation-fails-closed",
                execution.get("outcome") == "error"
                and execution.get("error") in errors,
                str(execution),
            )


def case_gap_journal_malformed_recovery(harness: Harness, ctx: CaseContext) -> None:
    base = crash_effect_state(harness, ctx.name)
    copy = copy_state(base, harness.new_state(f"{ctx.name}-copy"))
    journal = copy / "journal.jsonl"
    data = journal.read_bytes()
    journal.write_bytes(data[: max(1, len(data) // 2)])
    result = harness.run(copy, "recover", allow_exit_codes=(0, 1))
    state_after = None
    try:
        state_after = inspect_state(harness, copy)
    except Exception as exc:  # inspect itself should remain fail-closed
        state_after = {"inspectError": str(exc)}
    detail = (
        f"recover exit={result.get('_exitCode')} outcome={result.get('outcome')} "
        f"error={result.get('error')} ledger={state_after.get('ledger') if isinstance(state_after, dict) else state_after}"
    )
    ctx.check_finding(
        "malformed-journal-fails-closed-during-recovery",
        result.get("_exitCode") == 1
        and result.get("outcome") == "error"
        and result.get("error") in ("JsonException", "InvalidDataException"),
        detail,
    )


def case_torture_epoch(harness: Harness, ctx: CaseContext) -> None:
    base = harness.new_state(ctx.name)
    advanced = harness.run(base, "advance-epoch")
    ctx.check("base-epoch-advanced", advanced.get("finalEpoch") == 2, str(advanced))
    epoch_path = base / "policy-epoch.json"
    ctx.check("base-epoch-file-exists", epoch_path.is_file())

    def torn(path: Path) -> None:
        data = path.read_bytes()
        path.write_bytes(data[: max(1, len(data) // 2)])

    def invalid(path: Path) -> None:
        path.write_text('{"schemaVersion":1,"policyEpoch":0}', encoding="utf-8")

    def oversized(path: Path) -> None:
        truncate_file(path, 4097)

    for label, mutator, errors in (
        ("torn", torn, ("JsonException", "InvalidDataException")),
        ("invalid-epoch", invalid, ("InvalidDataException",)),
        ("oversized", oversized, ("InvalidDataException",)),
    ):
        copy = copy_state(base, harness.new_state(f"{ctx.name}-{label}"))
        mutator(copy / "policy-epoch.json")
        check = open_check(harness, copy)
        assert_open_check_refused(ctx, check, "epoch", label, errors)
        failed = harness.run(copy, "advance-epoch", allow_exit_codes=(1,))
        ctx.check(
            f"{label}-advance-fails-closed",
            failed.get("outcome") == "error" and failed.get("error") in errors,
            str(failed),
        )


def case_torture_approvals(harness: Harness, ctx: CaseContext) -> None:
    base = harness.new_state(ctx.name)
    prepared = harness.run(base, "prepare-operation", ["--step", "step-1"])
    ctx.check("base-prepared", prepared.get("status") == "Prepared", str(prepared))
    approval_path = base / "approvals.json"
    ctx.check("base-approvals-file-exists", approval_path.is_file())

    def torn(path: Path) -> None:
        data = path.read_bytes()
        path.write_bytes(data[: max(1, len(data) // 2)])

    def invalid_state(path: Path) -> None:
        def mutate(value: dict) -> None:
            value["plans"][0]["state"] = "Bogus"

        mutate_json(path, mutate)

    def contradictory(path: Path) -> None:
        def mutate(value: dict) -> None:
            value["approvals"][0]["planToken"] = "missing-plan-token"

        mutate_json(path, mutate)

    def oversized(path: Path) -> None:
        truncate_file(path, 4 * 1024 * 1024 + 1)

    for label, mutator, errors in (
        ("torn", torn, ("JsonException", "InvalidDataException")),
        ("invalid-plan-state", invalid_state, ("InvalidDataException",)),
        ("contradictory-plan-link", contradictory, ("InvalidDataException",)),
        ("oversized", oversized, ("InvalidDataException",)),
    ):
        copy = copy_state(base, harness.new_state(f"{ctx.name}-{label}"))
        mutator(copy / "approvals.json")
        check = open_check(harness, copy)
        assert_open_check_refused(ctx, check, "approvals", label, errors)
        execution = harness.run(copy, "execute-operation", allow_exit_codes=(1,))
        ctx.check(
            f"{label}-operation-fails-closed",
            execution.get("outcome") == "error" and execution.get("error") in errors,
            str(execution),
        )
        ctx.check(f"{label}-no-effect", direct_effect_count(copy) == 0)


def case_torture_checkpoints(harness: Harness, ctx: CaseContext) -> None:
    base = harness.new_state(ctx.name)
    setup_checkpoint(harness, base, with_continuation=True)
    checkpoint_path = base / "checkpoints.json"
    ctx.check("base-checkpoints-file-exists", checkpoint_path.is_file())

    def torn(path: Path) -> None:
        data = path.read_bytes()
        path.write_bytes(data[: max(1, len(data) // 2)])

    def unknown_field(path: Path) -> None:
        def mutate(value: dict) -> None:
            value["extra"] = 1

        mutate_json(path, mutate)

    def missing_checkpoint(path: Path) -> None:
        def mutate(value: dict) -> None:
            value["checkpoints"] = []

        mutate_json(path, mutate)

    def duplicate_continuation(path: Path) -> None:
        def mutate(value: dict) -> None:
            duplicate = dict(value["continuations"][0])
            duplicate["handle"] = "duplicate-continuation-handle"
            value["continuations"].append(duplicate)

        mutate_json(path, mutate)

    def oversized(path: Path) -> None:
        truncate_file(path, 4 * 1024 * 1024 + 1)

    for label, mutator, errors in (
        ("torn", torn, ("InvalidDataException",)),
        ("unknown-field", unknown_field, ("InvalidDataException",)),
        ("missing-checkpoint", missing_checkpoint, ("InvalidDataException",)),
        ("duplicate-continuation", duplicate_continuation, ("InvalidDataException",)),
        ("oversized", oversized, ("InvalidDataException",)),
    ):
        copy = copy_state(base, harness.new_state(f"{ctx.name}-{label}"))
        mutator(copy / "checkpoints.json")
        check = open_check(harness, copy)
        assert_open_check_refused(ctx, check, "checkpoints", label, errors)
        consumption = harness.run(copy, "consume-continuation", allow_exit_codes=(1,))
        ctx.check(
            f"{label}-consume-fails-closed",
            consumption.get("outcome") == "error"
            and consumption.get("error") in errors,
            str(consumption),
        )


def case_torture_revocations(harness: Harness, ctx: CaseContext) -> None:
    base = harness.new_state(ctx.name)
    applied = harness.run(
        base,
        "apply-revocation",
        [
            "--domain",
            "acme",
            "--sequence",
            "1",
            "--digest",
            DIGEST_B,
            "--revoked",
            "acme/game",
        ],
    )
    ctx.check("base-revocation-accepted", applied.get("status") == "Accepted", str(applied))
    state_file = base / "revocations" / "domains" / "acme.json"
    ctx.check("base-revocation-file-exists", state_file.is_file())

    def torn(path: Path) -> None:
        data = path.read_bytes()
        path.write_bytes(data[: max(1, len(data) // 2)])

    def unknown_property(path: Path) -> None:
        def mutate(value: dict) -> None:
            value["extra"] = 1

        mutate_json(path, mutate)

    def unsorted_ids(path: Path) -> None:
        def mutate(value: dict) -> None:
            value["revoked"] = ["acme/zzz", "acme/aaa"]

        mutate_json(path, mutate)

    def oversized(path: Path) -> None:
        truncate_file(path, 512 * 1024 + 1)

    for label, mutator, errors in (
        ("torn", torn, ("InvalidDataException", "JsonException")),
        ("unknown-property", unknown_property, ("InvalidDataException",)),
        ("unsorted-revoked-ids", unsorted_ids, ("InvalidDataException",)),
        ("oversized", oversized, ("InvalidDataException",)),
    ):
        copy = copy_state(base, harness.new_state(f"{ctx.name}-{label}"))
        mutator(copy / "revocations" / "domains" / "acme.json")
        check = open_check(harness, copy)
        assert_open_check_refused(
            ctx,
            check,
            "revocations",
            label,
            errors,
            expected_refusal="revocation.invalid",
        )
        gate = harness.run(copy, "revocation-gate", ["--domain", "acme", "--module", "acme/game"])
        ctx.check(
            f"{label}-gate-refuses-invalid",
            gate.get("allowed") is False and refusal_code(gate) == "revocation.invalid",
            str(gate),
        )


def case_torn_temp_files_ignored(harness: Harness, ctx: CaseContext) -> None:
    state = harness.new_state(ctx.name)
    first = harness.run(state, "run-operation")
    ctx.check("first-completed", first.get("status") == "Completed", str(first))
    ctx.check("first-effect-one", direct_effect_count(state) == 1)
    stale = {
        "ledger.json.deadbeef.tmp": b'{"schemaVersion":2,"entries":',
        "approvals.json.deadbeef.tmp": b'{"schemaVersion":2',
        "policy-epoch.json.deadbeef.tmp": b'{"schemaVersion":1',
        "checkpoints.json.deadbeef.tmp": b'{"schemaVersion":1',
    }
    for name, content in stale.items():
        (state / name).write_bytes(content)
    domain_dir = state / "revocations" / "domains"
    if domain_dir.is_dir():
        (domain_dir / "acme.json.deadbeef.tmp").write_bytes(b'{"schemaVersion":1')
    check = open_check(harness, state)
    ctx.check("open-check-opened", check.get("outcome") == "opened", str(check))
    retry = harness.run(state, "execute-operation")
    ctx.check("retry-existing-success", retry.get("status") == "ExistingSuccess", str(retry))
    ctx.check("retry-dispatched-zero", retry.get("dispatched") == 0)
    ctx.check("effect-still-one", direct_effect_count(state) == 1)


def determinism_sequence(harness: Harness, state: Path) -> dict:
    harness.run(state, "run-operation", crash_point="effect-after", expect_crash=True)
    recovered = harness.run(state, "recover")
    retry = harness.run(state, "execute-operation")
    data = inspect_state(harness, state)
    return {
        "state": data,
        "recovered": recovered.get("recovered"),
        "retry": {
            "status": retry.get("status"),
            "refusal": refusal_code(retry),
            "dispatched": retry.get("dispatched"),
            "entry": retry.get("entry"),
        },
    }


def case_determinism_replay(harness: Harness, ctx: CaseContext) -> None:
    first = determinism_sequence(harness, harness.new_state(ctx.name, trial=0))
    second = determinism_sequence(harness, harness.new_state(ctx.name, trial=1))
    ctx.check("retry-existing-indeterminate", first["retry"]["status"] == "ExistingIndeterminate", str(first["retry"]))
    ctx.check(
        "deterministic-durable-state",
        json.dumps(first, sort_keys=True, separators=(",", ":"))
        == json.dumps(second, sort_keys=True, separators=(",", ":")),
        "two identical crash/recovery sequences produced different normalized state",
    )


# --------------------------------------------------------------------------------------
# Case registry, probe resolution and report
# --------------------------------------------------------------------------------------


def build_cases():
    cases = [
        ("lifecycle-normal", "lifecycle", case_lifecycle_normal),
        ("approval-ticket-crash-before-persist", "crash", make_approval_ticket_case("approval-ticket-write-before", False)),
        ("approval-ticket-crash-after-persist", "crash", make_approval_ticket_case("approval-ticket-write-after", True)),
        ("approval-ticket-crash-after-return", "crash", make_approval_ticket_case("approval-ticket-after-return", True)),
        ("plan-prepare-crash-after-return", "crash", make_plan_crash_case("plan-prepare-after-return", "Prepared", False)),
        ("plan-freeze-crash-before-persist", "crash", make_plan_crash_case("plan-freeze-write-before", "Prepared", False)),
        ("plan-freeze-crash-after-persist", "crash", make_plan_crash_case("plan-freeze-write-after", "Frozen", False)),
        ("plan-freeze-crash-after-return", "crash", make_plan_crash_case("plan-freeze-after-return", "Frozen", False)),
        ("plan-approve-crash-before-persist", "crash", make_plan_crash_case("plan-approve-write-before", "Frozen", False)),
        ("plan-approve-crash-after-persist", "crash", make_plan_crash_case("plan-approve-write-after", "Approved", True)),
        ("plan-approve-crash-after-return", "crash", make_plan_crash_case("plan-approve-after-return", "Approved", True)),
        ("claim-crash-before-commit", "crash", case_claim_crash_before_commit),
        ("claim-crash-after-commit", "crash", case_claim_crash_after_commit),
        ("journal-intent-crash-before", "crash", case_journal_intent_before),
        ("journal-intent-crash-after", "crash", case_journal_intent_after),
        ("ticket-reuse-after-intent-crash", "finding", case_ticket_reuse_after_intent_crash),
        ("effect-crash-before", "crash", make_effect_crash_case("effect-before", 0)),
        ("effect-crash-after", "crash", make_effect_crash_case("effect-after", 1)),
        ("terminal-crash-before-write", "crash", make_terminal_crash_case("terminal-write-before", "Intent", ["Intent"], True, ("terminal-before-write-journal", True))),
        ("terminal-crash-after-write", "crash", make_terminal_crash_case("terminal-write-after", "Success", ["Intent"], False, ("terminal-ledger-success-journal-gap", True))),
        ("terminal-crash-before-journal", "crash", make_terminal_crash_case("terminal-journal-before", "Success", ["Intent"], False, ("terminal-journal-success-gap", True))),
        ("terminal-crash-after-journal", "crash", make_terminal_crash_case("terminal-journal-after", "Success", ["Intent", "Success"], False, None)),
        ("terminal-crash-after-return", "crash", make_terminal_crash_case("terminal-after-return", "Success", ["Intent", "Success"], False, None)),
        ("recovery-crash-before", "recovery", make_recovery_crash_case("recovery-before", ["Intent"], False)),
        ("recovery-crash-after-ledger-mark", "recovery", make_recovery_crash_case("recovery-mark-after", ["Intent"], True)),
        ("recovery-crash-before-journal", "recovery", make_recovery_crash_case("recovery-journal-before", ["Intent"], True)),
        ("recovery-crash-after-journal", "recovery", make_recovery_crash_case("recovery-journal-after", ["Intent", "Indeterminate"], False)),
        ("recovery-crash-after", "recovery", make_recovery_crash_case("recovery-after", ["Intent", "Indeterminate"], False)),
        ("continuation-consume-crash-before", "checkpoint", make_consume_crash_case("continuation-consume-before", False, True)),
        ("continuation-consume-crash-before-write", "checkpoint", make_consume_crash_case("continuation-consume-write-before", False, True)),
        ("continuation-consume-crash-after-write", "checkpoint", make_consume_crash_case("continuation-consume-write-after", True, False)),
        ("continuation-consume-crash-after-return", "checkpoint", make_consume_crash_case("continuation-consume-after", True, False)),
        ("race-continuation-consume", "race", case_race_continuation_consume),
        ("race-continuation-issue", "race", case_race_continuation_issue),
        ("race-revoke-vs-consume", "race", case_race_revoke_vs_consume),
        ("revocation-crash-before-accept", "revocation", make_revocation_crash_case("revocation-before", 1, False)),
        ("revocation-crash-before-persist", "revocation", make_revocation_crash_case("revocation-before-persist", 1, True)),
        ("revocation-crash-after-persist", "revocation", make_revocation_crash_case("revocation-after-persist", 2, True)),
        ("revocation-crash-after-return", "revocation", make_revocation_crash_case("revocation-after", 2, True)),
        ("race-revocation-same-metadata", "race", case_race_revocation_same_metadata),
        ("race-revocation-conflicting", "race", case_race_revocation_conflicting),
        ("race-revocation-cross-domain", "race", case_race_revocation_cross_domain),
        ("epoch-crash-before-persist", "epoch", make_epoch_crash_case("epoch-advance-before-persist", 1)),
        ("epoch-crash-after-persist", "epoch", make_epoch_crash_case("epoch-advance-after-persist", 2)),
        ("epoch-crash-after-return", "epoch", make_epoch_crash_case("epoch-advance-after", 2)),
        ("race-epoch-advance", "race", case_race_epoch_advance),
        ("epoch-fence-inflight-operation", "fencing", case_epoch_fence_inflight_operation),
        ("revocation-fence-inflight-operation", "fencing", case_revocation_fence_inflight_operation),
        ("race-claim-same-request", "race", case_race_claim_same_request),
        ("race-ticket-different-steps", "race", case_race_ticket_different_steps),
        ("torture-ledger", "torture", case_torture_ledger),
        ("torture-journal", "torture", case_torture_journal),
        ("gap-journal-malformed-recovery", "finding", case_gap_journal_malformed_recovery),
        ("torture-epoch", "torture", case_torture_epoch),
        ("torture-approvals", "torture", case_torture_approvals),
        ("torture-checkpoints", "torture", case_torture_checkpoints),
        ("torture-revocations", "torture", case_torture_revocations),
        ("torn-temp-files-ignored", "torture", case_torn_temp_files_ignored),
        ("determinism-replay", "determinism", case_determinism_replay),
    ]
    return cases


def resolve_probe(args: argparse.Namespace) -> Path:
    repo_root = args.repo_root.resolve()
    if args.probe is not None:
        probe = Path(args.probe)
        if not probe.is_absolute():
            probe = repo_root / probe
        if not probe.is_file():
            raise UnavailableError(f"probe not found at {probe}")
        return probe.resolve()
    config = args.configuration
    dll = repo_root / "tools" / "Re.SandboxCrashProbe" / "bin" / config / "net10.0" / "Re.SandboxCrashProbe.dll"
    exe = repo_root / "tools" / "Re.SandboxCrashProbe" / "bin" / config / "net10.0" / "Re.SandboxCrashProbe"
    for candidate in (dll, exe):
        if candidate.is_file():
            return candidate.resolve()
    if args.no_build:
        raise UnavailableError(f"probe is not built at {dll} and --no-build was supplied")
    dotnet = shutil.which("dotnet")
    if dotnet is None:
        raise UnavailableError("dotnet SDK is required to build Re.SandboxCrashProbe")
    project = repo_root / "tools" / "Re.SandboxCrashProbe" / "Re.SandboxCrashProbe.csproj"
    build = subprocess.run(
        [dotnet, "build", str(project), "-c", config, "--nologo"],
        cwd=repo_root,
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        timeout=args.build_timeout,
    )
    if build.returncode != 0:
        raise HarnessFailure(
            "building Re.SandboxCrashProbe failed:\n" + bounded(build.stdout, 2000)
        )
    if not dll.is_file() and not exe.is_file():
        raise HarnessFailure(f"probe build did not produce {dll}")
    return (dll if dll.is_file() else exe).resolve()


def parse_args(argv: list[str]) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo-root", type=Path, required=True)
    parser.add_argument("--probe", type=Path, default=None, help="explicit probe dll/apphost path")
    parser.add_argument("--configuration", default="Debug", choices=("Debug", "Release"))
    parser.add_argument("--no-build", action="store_true")
    parser.add_argument("--report", type=Path, default=None)
    parser.add_argument("--case", action="append", default=[], help="run only cases matching prefix")
    parser.add_argument("--list-cases", action="store_true")
    parser.add_argument("--keep-state", action="store_true")
    parser.add_argument("--marker-timeout", type=float, default=15.0)
    parser.add_argument("--process-timeout", type=float, default=45.0)
    parser.add_argument("--build-timeout", type=float, default=300.0)
    return parser.parse_args(argv)


def write_report(report_path: Path, report: dict) -> None:
    report_path.parent.mkdir(parents=True, exist_ok=True)
    temporary = report_path.with_name(report_path.name + f".{uuid.uuid4().hex[:8]}.tmp")
    temporary.write_text(json.dumps(report, indent=2, sort_keys=False) + "\n", encoding="utf-8")
    temporary.replace(report_path)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(sys.argv[1:] if argv is None else argv)
    repo_root = args.repo_root.resolve()
    report_path = args.report or (repo_root / "artifacts" / "sandbox-crash-matrix.json")
    cases = build_cases()

    if args.list_cases:
        for name, category, _ in cases:
            print(f"{category:12} {name}")
        return 0

    if not sys.platform.startswith("linux"):
        report = {
            "schema": SCHEMA,
            "generatedAt": utc_timestamp(),
            "repoRoot": str(repo_root),
            "outcome": "unavailable",
            "reason": "SIGKILL-based crash matrix requires a POSIX/Linux host",
            "cases": [],
        }
        write_report(report_path, report)
        return 3

    selected = cases
    if args.case:
        selected = [
            item
            for item in cases
            if any(item[0].startswith(prefix) or prefix in item[0] for prefix in args.case)
        ]
        if not selected:
            print("sandbox-crash-matrix: no cases matched --case filters", file=sys.stderr)
            return 1

    try:
        probe = resolve_probe(args)
        harness = Harness(
            repo_root,
            probe,
            keep_state=args.keep_state,
            marker_timeout=args.marker_timeout,
            process_timeout=args.process_timeout,
        )
    except UnavailableError as exc:
        report = {
            "schema": SCHEMA,
            "generatedAt": utc_timestamp(),
            "repoRoot": str(repo_root),
            "outcome": "unavailable",
            "reason": str(exc),
            "cases": [],
        }
        write_report(report_path, report)
        print(f"sandbox-crash-matrix: unavailable: {exc}", file=sys.stderr)
        return 3
    except HarnessFailure as exc:
        report = {
            "schema": SCHEMA,
            "generatedAt": utc_timestamp(),
            "repoRoot": str(repo_root),
            "outcome": "failed",
            "reason": str(exc),
            "cases": [],
        }
        write_report(report_path, report)
        print(f"sandbox-crash-matrix: failed: {exc}", file=sys.stderr)
        return 1

    case_records: list[dict] = []
    top_findings: list[dict] = []
    try:
        for name, category, func in selected:
            ctx = CaseContext(name, category)
            try:
                func(harness, ctx)
                ctx.status = "pass"
            except CaseFailure as exc:
                ctx.status = "fail"
                ctx.error = bounded(str(exc))
            except Exception as exc:  # noqa: BLE001 - record any probe/harness failure
                ctx.status = "fail"
                ctx.error = bounded(f"{type(exc).__name__}: {exc}")
            finally:
                harness.kill_all_live()
            for finding in ctx.findings:
                top_findings.append(
                    {
                        "case": name,
                        "name": finding.get("name"),
                        "detail": finding.get("detail"),
                    }
                )
            record = {
                "name": name,
                "category": category,
                "status": ctx.status,
                "checks": ctx.checks,
                "notes": ctx.notes,
            }
            if ctx.error is not None:
                record["error"] = ctx.error
            case_records.append(record)
            print(
                f"{ctx.status.upper():4} {category:10} {name}"
                + (f" :: {ctx.error}" if ctx.error else ""),
                flush=True,
            )

        orphan_ok, cgroup_ok, orphan_problems = harness.orphan_report()
        cleaned, cleanup_detail = harness.cleanup_temp()
        cleanup_checks = [
            {
                "name": "no-orphan-processes",
                "status": "pass" if orphan_ok else "fail",
                "detail": bounded("; ".join(orphan_problems)) if orphan_problems else "all tracked process groups reaped",
            },
            {
                "name": "no-cgroup-residue",
                "status": "pass" if cgroup_ok else "fail",
                "detail": "no tracked pids remain in the harness cgroup"
                if cgroup_ok
                else "tracked pids remain in cgroup",
            },
            {
                "name": "temporary-state-cleanup",
                "status": "pass" if cleaned else "fail",
                "detail": bounded(cleanup_detail),
            },
        ]
        case_records.append(
            {
                "name": "cleanup",
                "category": "cleanup",
                "status": "pass" if all(item["status"] == "pass" for item in cleanup_checks) else "fail",
                "checks": cleanup_checks,
                "notes": [],
            }
        )
    finally:
        harness.kill_all_live()

    passed_cases = sum(1 for item in case_records if item["status"] == "pass")
    failed_cases = sum(1 for item in case_records if item["status"] != "pass")
    all_checks = [check for case in case_records for check in case.get("checks", [])]
    failed_checks = [check for check in all_checks if check.get("status") == "fail"]
    passed_checks = [check for check in all_checks if check.get("status") == "pass"]
    outcome = "qualified" if failed_cases == 0 and not top_findings else "failed"
    categories: dict[str, dict] = {}
    for case in case_records:
        cat = categories.setdefault(case["category"], {"cases": 0, "passed": 0, "failed": 0})
        cat["cases"] += 1
        cat["passed" if case["status"] == "pass" else "failed"] += 1
    report = {
        "schema": SCHEMA,
        "generatedAt": utc_timestamp(),
        "repoRoot": str(repo_root),
        "probe": str(probe),
        "outcome": outcome,
        "summary": {
            "cases": len(case_records),
            "casesPassed": passed_cases,
            "casesFailed": failed_cases,
            "checksPassed": len(passed_checks),
            "checksFailed": len(failed_checks),
            "checksInfo": len(all_checks) - len(passed_checks) - len(failed_checks),
            "categories": categories,
            "phases": sorted(
                {
                    "approval-ticket",
                    "plan-prepare",
                    "plan-freeze",
                    "plan-approve",
                    "claim",
                    "journal-intent",
                    "effect",
                    "terminal",
                    "recovery",
                    "continuation-consume",
                    "revocation",
                    "epoch-advance",
                }
            ),
            "races": [
                "race-claim-same-request",
                "race-ticket-different-steps",
                "race-epoch-advance",
                "race-revocation-same-metadata",
                "race-revocation-conflicting",
                "race-revocation-cross-domain",
                "race-continuation-consume",
                "race-continuation-issue",
                "race-revoke-vs-consume",
            ],
            "torture": [
                "ledger",
                "journal",
                "epoch",
                "approvals",
                "checkpoints",
                "revocations",
                "temp-files",
            ],
        },
        "findings": top_findings,
        "cases": case_records,
    }
    write_report(report_path, report)
    print(
        f"sandbox-crash-matrix: {outcome} ({passed_cases}/{len(case_records)} cases, "
        f"{len(passed_checks)} checks passed, {len(failed_checks)} failed, "
        f"{len(top_findings)} findings) -> {report_path}",
        flush=True,
    )
    return 0 if outcome == "qualified" else 1


if __name__ == "__main__":
    sys.exit(main())
