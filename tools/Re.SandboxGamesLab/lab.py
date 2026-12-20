#!/usr/bin/env python3
"""Standalone read-only sandbox lab for two real installed games.

The lab publishes a self-contained test worker that links the existing shared strict framing
sources, runs it through the real planner/executor/helper with real game roots mounted
read-only, verifies functional audits and hostile pentests, measures a small sequential and
concurrent load matrix, and writes a JSON report. User game data is only ever read.

Run inside a delegated systemd user service when the plain scope lacks cgroup controllers:
  systemd-run --user --wait --pipe --collect --property=Delegate=yes \\
    --property=DelegateSubgroup=supervisor --working-directory "$PWD" -- \\
    ./scripts/sandbox-games-lab.sh --no-build

Exit codes: 0 passed; 3 host controls unavailable (fail-closed); 1 failed/surprise; 2 usage.
"""

from __future__ import annotations

import argparse
import concurrent.futures
import hashlib
import json
import math
import os
import platform
import re
import secrets
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import threading
import time
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
if str(ROOT / "scripts") not in sys.path:
    sys.path.insert(0, str(ROOT / "scripts"))
import sandbox_qualification as sq  # noqa: E402

SCHEMA = "rook.sandbox.games-lab.v1"
RUN_SCHEMA = "rook.sandbox.games-host-run.v1"
AUDIT_SCHEMA = "rook.sandbox.games.audit.v1"
PENTEST_SCHEMA = "rook.sandbox.games.pentest.v1"
WORKER_PROJECT = HERE / "worker" / "Re.SandboxGames.Worker.csproj"
HOST_PROJECT = HERE / "host" / "Re.SandboxGames.Host.csproj"
ARTIFACT_ROOT = ROOT / "artifacts" / "sandbox-games-lab"
WORKER_PUBLISH = ARTIFACT_ROOT / "worker-linux-x64"
RUNNER_PUBLISH = ARTIFACT_ROOT / "runner"
WORKER_EXE = "Re.SandboxGames.Worker"
RUNNER_DLL = "Re.SandboxProbe.dll"
WORK_BASE = Path("/var/tmp")
BUILD_TIMEOUT_SECONDS = 600
DEFAULT_ROUNDS = 3
DEFAULT_CONCURRENCY = "1,2,4"
HOST_SECRET_ENV = "ROOK_GAMES_LAB_HOST_SECRET"
FORBIDDEN_WORK_BASES = {"/tmp", "/", "/proc", "/sys", "/run", "/var/run"}

BOUNDS = {
    "maxModJars": 2048,
    "maxZipEntryBytes": 256 * 1024,
    "maxZipTotalMetadataBytes": 16 * 1024 * 1024,
    "maxModRecords": 4096,
    "maxTmodBytes": 64 * 1024,
    "maxTmodFiles": 4096,
    "maxScanDirectories": 4096,
    "maxScanFiles": 16384,
    "maxReportBytes": 32 * 1024,
}

SHA256_RE = re.compile(r"^[0-9a-f]{64}$")
TAG_RE = re.compile(r"^[A-Za-z0-9._-]{1,64}$")


class HarnessError(Exception):
    pass


class UnavailableError(Exception):
    def __init__(self, reason: str, detail: str):
        super().__init__(detail)
        self.reason = reason
        self.detail = detail


def utc_now() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


def bounded(value: object, limit: int = 512) -> str:
    text = str(value)
    cleaned = "".join(" " if ord(ch) < 32 or ord(ch) == 0x7F else ch for ch in text)
    return cleaned[:limit]


def sanitize(value: str, limit: int) -> str:
    cleaned = "".join(" " if ord(ch) < 32 or ord(ch) == 0x7F else ch for ch in value[:limit])
    return cleaned


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        while True:
            chunk = stream.read(1024 * 1024)
            if not chunk:
                break
            digest.update(chunk)
    return digest.hexdigest()


def is_within(parent: Path | str, child: Path | str) -> bool:
    parent_text = os.path.realpath(str(parent))
    child_text = os.path.realpath(str(child))
    if parent_text == child_text:
        return True
    return child_text.startswith(parent_text.rstrip(os.sep) + os.sep)


def require_linux_x64() -> None:
    if sys.platform != "linux":
        raise HarnessError("this lab requires Linux")
    if platform.machine() not in ("x86_64", "amd64"):
        raise HarnessError("this lab requires x86-64")


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description=__doc__,
        formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    parser.add_argument(
        "--no-build",
        action="store_true",
        help="use existing published worker and runner artifacts under artifacts/sandbox-games-lab",
    )
    parser.add_argument(
        "--rounds",
        type=int,
        default=DEFAULT_ROUNDS,
        help=f"load rounds per game and concurrency level (default: {DEFAULT_ROUNDS})",
    )
    parser.add_argument(
        "--concurrency",
        default=DEFAULT_CONCURRENCY,
        help=f"comma-separated concurrency levels (default: {DEFAULT_CONCURRENCY})",
    )
    parser.add_argument(
        "--report",
        type=Path,
        default=None,
        help="report path (default: artifacts/sandbox-games-lab/<timestamp>.json)",
    )
    parser.add_argument(
        "--helper",
        default=None,
        help="explicit rook-sandbox helper path",
    )
    args = parser.parse_args()
    if args.rounds < 1:
        parser.error("--rounds must be positive")
    try:
        levels = sorted({int(part.strip()) for part in args.concurrency.split(",") if part.strip()})
    except ValueError:
        parser.error("--concurrency must be comma-separated positive integers")
    if not levels or any(level < 1 for level in levels):
        parser.error("--concurrency must be comma-separated positive integers")
    if max(levels) > 32:
        parser.error("--concurrency must not exceed 32")
    args.levels = levels
    return args


def run_build(command: list[str], timeout: int) -> str:
    env = dict(os.environ)
    env["MSBUILDDISABLENODEREUSE"] = "1"
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    env["DOTNET_NOLOGO"] = "1"
    try:
        completed = subprocess.run(
            command,
            cwd=str(ROOT),
            env=env,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            timeout=timeout,
            check=False,
        )
    except subprocess.TimeoutExpired as exc:
        raise HarnessError(f"build timed out after {timeout}s: {' '.join(command[:4])}") from exc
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


def publish_outputs(allow_build: bool, checks: dict) -> dict:
    dotnet = require_dotnet()
    worker_detail = ""
    worker_built = False
    if allow_build:
        if not WORKER_PROJECT.is_file():
            raise HarnessError(f"worker project is missing: {WORKER_PROJECT}")
        if WORKER_PUBLISH.exists():
            shutil.rmtree(WORKER_PUBLISH, ignore_errors=True)
        WORKER_PUBLISH.mkdir(parents=True, exist_ok=True)
        worker_detail = run_build(
            [
                dotnet,
                "publish",
                str(WORKER_PROJECT),
                "-c",
                "Release",
                "-r",
                "linux-x64",
                "--self-contained",
                "true",
                "--nologo",
                "-p:UseSharedCompilation=false",
                "-o",
                str(WORKER_PUBLISH),
            ],
            BUILD_TIMEOUT_SECONDS,
        )
        worker_built = True
    worker_executable = WORKER_PUBLISH / WORKER_EXE
    if not worker_executable.is_file() or worker_executable.is_symlink():
        raise HarnessError(
            f"published worker executable is missing or a symlink: {worker_executable}"
            + (" (builds disabled)" if not allow_build else "")
        )
    symlinks = [entry for entry in WORKER_PUBLISH.rglob("*") if entry.is_symlink()]
    if symlinks:
        raise HarnessError(f"published worker contains a symlink: {symlinks[0].name}")
    os.chmod(worker_executable, 0o755)
    checks["worker_publish"] = {
        "status": "pass",
        "detail": "published self-contained worker"
        if worker_built
        else bounded(worker_detail, 256) or "using prebuilt worker",
    }

    runner_detail = ""
    runner_built = False
    if allow_build:
        if not HOST_PROJECT.is_file():
            raise HarnessError(f"host runner project is missing: {HOST_PROJECT}")
        if RUNNER_PUBLISH.exists():
            shutil.rmtree(RUNNER_PUBLISH, ignore_errors=True)
        RUNNER_PUBLISH.mkdir(parents=True, exist_ok=True)
        runner_detail = run_build(
            [
                dotnet,
                "publish",
                str(HOST_PROJECT),
                "-c",
                "Release",
                "--nologo",
                "-p:UseSharedCompilation=false",
                "-o",
                str(RUNNER_PUBLISH),
            ],
            BUILD_TIMEOUT_SECONDS,
        )
        runner_built = True
    runner_dll = RUNNER_PUBLISH / RUNNER_DLL
    if not runner_dll.is_file() or runner_dll.is_symlink():
        raise HarnessError(
            f"published host runner is missing or a symlink: {runner_dll}"
            + (" (builds disabled)" if not allow_build else "")
        )
    checks["runner_publish"] = {
        "status": "pass",
        "detail": "published host runner"
        if runner_built
        else bounded(runner_detail, 256) or "using prebuilt host runner",
    }
    return {
        "worker": {
            "project": str(WORKER_PROJECT),
            "publish": str(WORKER_PUBLISH),
            "executable": worker_executable.name,
            "sha256": sha256_file(worker_executable),
            "size": worker_executable.stat().st_size,
            "built": worker_built,
            "build_detail": bounded(worker_detail, 512),
        },
        "runner": {
            "project": str(HOST_PROJECT),
            "publish": str(RUNNER_PUBLISH),
            "dll": runner_dll.name,
            "sha256": sha256_file(runner_dll),
            "built": runner_built,
            "build_detail": bounded(runner_detail, 512),
        },
    }


def make_temp(prefix: str, created: list[Path]) -> Path:
    if not WORK_BASE.is_dir():
        raise HarnessError(f"{WORK_BASE} does not exist")
    resolved_base = Path(os.path.realpath(WORK_BASE))
    if str(resolved_base) in FORBIDDEN_WORK_BASES:
        raise HarnessError(f"work base must not be {resolved_base}")
    path = Path(tempfile.mkdtemp(prefix=prefix, dir=str(resolved_base)))
    if path.is_symlink() or Path(os.path.realpath(path)) != path:
        raise HarnessError("temporary workspace path is unexpectedly linked")
    created.append(path)
    return path


def validate_mount_root(path: str) -> None:
    candidate = Path(path)
    if not candidate.is_absolute() or not candidate.is_dir():
        raise HarnessError(f"mount root is missing or not absolute: {path}")
    current = Path("/")
    for part in candidate.parts[1:]:
        current = current / part
        if current.is_symlink():
            raise HarnessError(f"mount root contains a symlink component: {current}")


def parse_key_values(text: str) -> dict[str, str]:
    values: dict[str, str] = {}
    for raw_line in text.split("\n"):
        line = raw_line.rstrip("\r")
        if not line or line[0] == "[":
            continue
        if "=" not in line:
            continue
        key, value = line.split("=", 1)
        key = key.strip()
        if key and key not in values:
            values[key] = value
    return values


def parse_appmanifest(text: str) -> dict[str, str]:
    values: dict[str, str] = {}
    for raw_line in text.split("\n"):
        line = raw_line.strip()
        if not line.startswith('"'):
            continue
        key_end = line.find('"', 1)
        if key_end <= 1:
            continue
        key = line[1:key_end]
        rest = line[key_end + 1 :].lstrip()
        if not rest.startswith('"'):
            continue
        value_end = rest.find('"', 1)
        if value_end <= 0:
            continue
        if key not in values:
            values[key] = rest[1:value_end]
    return values


def _read7(data: bytes, index: int, max_bytes: int) -> tuple[str, int]:
    if index >= len(data):
        raise ValueError("truncated length")
    length = 0
    shift = 0
    for _ in range(5):
        if index >= len(data) or shift > 28:
            raise ValueError("bad length")
        current = data[index]
        index += 1
        length |= (current & 0x7F) << shift
        if not current & 0x80:
            if length <= 0 or length > max_bytes or index + length > len(data):
                raise ValueError("out of range length")
            return data[index : index + length].decode("utf-8", errors="replace"), index + length
        shift += 7
    raise ValueError("bad length")


def dotnet_version(text: str) -> bool:
    parts = text.split(".")
    if len(parts) not in (2, 3, 4):
        return False
    try:
        numbers = [int(part) for part in parts]
    except ValueError:
        return False
    return all(0 <= number <= 2147483647 for number in numbers)


def parse_tmod_header(path: Path) -> tuple[str, str, str] | None:
    try:
        with path.open("rb") as stream:
            data = stream.read(BOUNDS["maxTmodBytes"])
    except OSError:
        return None
    if len(data) < 4 or data[:4] != b"TMOD":
        return None
    try:
        index = 4
        loader_version, index = _read7(data, index, 256)
        if index + 280 > len(data):
            return None
        index += 280
        name, index = _read7(data, index, 4096)
        version, index = _read7(data, index, 256)
    except ValueError:
        return None
    if not name.strip() or not dotnet_version(loader_version) or not dotnet_version(version):
        return None
    return name, version, loader_version


def enumerate_tmods(root: Path) -> list[str]:
    results: list[str] = []
    stack: list[tuple[str, str, int]] = [(str(root), "", 0)]
    while stack:
        physical, relative, depth = stack.pop()
        try:
            entries = sorted(os.listdir(physical))
        except OSError as exc:
            raise HarnessError(f"cannot list workshop root {physical}: {exc}") from exc
        for name in entries:
            entry = os.path.join(physical, name)
            if os.path.islink(entry):
                continue
            child_relative = name if not relative else relative + "/" + name
            if os.path.isdir(entry):
                if depth < 8:
                    stack.append((entry, child_relative, depth + 1))
                continue
            if name.lower().endswith(".tmod"):
                results.append(child_relative)
    results.sort()
    return results


def prepare_game_expectations() -> dict:
    home = Path(os.path.realpath(Path.home()))
    prism = Path(os.path.realpath(home / ".local/share/ElyPrismLauncher"))
    mc_instance = Path(os.path.realpath(prism / "instances" / "HoxLand S1"))
    mc_java_base = Path(os.path.realpath(prism / "java"))
    terraria_data = Path(os.path.realpath(home / ".local/share/Terraria/tModLoader"))
    terraria_mods = Path(os.path.realpath(terraria_data / "Mods"))
    steam_apps = Path(os.path.realpath(home / ".local/share/Steam/steamapps"))
    for label, path in (
        ("Minecraft instance", mc_instance),
        ("Minecraft java root", mc_java_base),
        ("Terraria tModLoader Mods root", terraria_mods),
        ("Steam steamapps root", steam_apps),
    ):
        if not path.is_dir():
            raise HarnessError(f"{label} is missing: {path}")

    instance_cfg = mc_instance / "instance.cfg"
    mmc_pack = mc_instance / "mmc-pack.json"
    mods_dir = mc_instance / "minecraft" / "mods"
    for path in (instance_cfg, mmc_pack):
        if not path.is_file():
            raise HarnessError(f"Minecraft fixture file is missing: {path}")
    if not mods_dir.is_dir():
        raise HarnessError(f"Minecraft mods directory is missing: {mods_dir}")
    cfg = parse_key_values(instance_cfg.read_text(encoding="utf-8"))
    instance_name = sanitize(cfg.get("name") or mc_instance.name, 128)
    raw_java_path = cfg.get("JavaPath", "")
    if not raw_java_path or not raw_java_path.startswith("/"):
        raise HarnessError("Minecraft instance.cfg JavaPath is missing or not absolute")
    java_path = os.path.normpath(raw_java_path)
    if not is_within(mc_java_base, java_path) or java_path == str(mc_java_base) or not os.path.isfile(java_path):
        raise HarnessError("Minecraft instance.cfg JavaPath is not an existing file under the java root")
    mc_java = Path(java_path).parent.parent
    if (
        not is_within(mc_java_base, mc_java)
        or str(mc_java) == str(mc_java_base)
        or not mc_java.is_dir()
        or not is_within(mc_java, java_path)
    ):
        raise HarnessError("Minecraft instance.cfg JavaPath is not under a configured runtime directory")
    runtime_name = sanitize(mc_java.name, 64)
    mmc = json.loads(mmc_pack.read_text(encoding="utf-8"))
    components: list[tuple[str, str]] = []
    for component in mmc.get("components", []):
        if not isinstance(component, dict):
            continue
        uid = component.get("uid")
        version = component.get("version", "")
        if isinstance(uid, str) and uid:
            components.append((uid, version if isinstance(version, str) else ""))
    minecraft_version = next((version for uid, version in components if uid == "net.minecraft"), None)
    if not minecraft_version:
        raise HarnessError("Minecraft mmc-pack.json has no net.minecraft component")
    loader_kind = "vanilla"
    loader_uid = ""
    minecraft_loader_version = ""
    for kind, uid in (
        ("fabric", "net.fabricmc.fabric-loader"),
        ("quilt", "org.quiltmc.quilt-loader"),
        ("forge", "net.minecraftforge"),
        ("neoforge", "net.neoforged"),
    ):
        match = next((version for component_uid, version in components if component_uid == uid), None)
        if match is not None:
            loader_kind, loader_uid, minecraft_loader_version = kind, uid, match
            break
    jars = [
        entry
        for entry in mods_dir.iterdir()
        if entry.name.lower().endswith(".jar") and entry.is_file() and not entry.is_symlink()
    ]
    jars.sort(key=lambda entry: entry.name)
    if not jars:
        raise HarnessError("Minecraft mods directory has no jar files")
    top_dirs = [
        entry for entry in mc_instance.iterdir() if entry.is_dir() and not entry.is_symlink()
    ]
    smallest_jar = min(jars, key=lambda entry: entry.stat().st_size)

    enabled_path = terraria_mods / "enabled.json"
    manifest_path = steam_apps / "appmanifest_1281930.acf"
    dll_path = steam_apps / "common" / "tModLoader" / "tModLoader.dll"
    workshop_root = steam_apps / "workshop" / "content" / "1281930"
    for path in (enabled_path, manifest_path, dll_path):
        if not path.is_file():
            raise HarnessError(f"Terraria fixture file is missing: {path}")
    if not workshop_root.is_dir():
        raise HarnessError(f"Terraria workshop directory is missing: {workshop_root}")
    enabled_raw = json.loads(enabled_path.read_text(encoding="utf-8"))
    if not isinstance(enabled_raw, list):
        raise HarnessError("Terraria enabled.json is not an array")
    enabled_names = [
        sanitize(value, 128)
        for value in enabled_raw
        if isinstance(value, str) and value.strip()
    ]
    manifest_values = parse_appmanifest(manifest_path.read_text(encoding="utf-8"))
    if manifest_values.get("appid") != "1281930":
        raise HarnessError("appmanifest_1281930.acf has an unexpected appid")
    dll_stat = dll_path.stat()
    with dll_path.open("rb") as stream:
        dll_header = stream.read(2)
    if dll_header != b"MZ":
        raise HarnessError("tModLoader.dll does not have a PE header")
    workshop_dirs = sum(
        1 for entry in workshop_root.iterdir() if entry.is_dir() and not entry.is_symlink()
    )
    relative_tmods = enumerate_tmods(workshop_root)
    if not relative_tmods:
        raise HarnessError("Terraria workshop content has no .tmod files")
    installed_names: set[str] = set()
    loader_versions: set[str] = set()
    parsed = 0
    unreadable = 0
    tmod_paths: list[Path] = []
    for relative in relative_tmods:
        full_path = workshop_root / relative
        tmod_paths.append(full_path)
        header = parse_tmod_header(full_path)
        if header is None:
            unreadable += 1
            continue
        name, _version, tmod_loader_version = header
        parsed += 1
        installed_names.add(sanitize(name, 128))
        loader_versions.add(sanitize(tmod_loader_version, 64))
    enabled_matched = sum(1 for name in enabled_names if name in installed_names)
    ordered_loader_versions = sorted(loader_versions)
    smallest_tmod = min(tmod_paths, key=lambda entry: entry.stat().st_size)

    return {
        "home": home,
        "prism": prism,
        "minecraft": {
            "instance": mc_instance,
            "java": mc_java,
            "mods_dir": mods_dir,
            "instance_name": instance_name,
            "java_path": sanitize(java_path, 1024),
            "java_version": sanitize(cfg.get("JavaVersion", ""), 64),
            "java_vendor": sanitize(cfg.get("JavaVendor", ""), 64),
            "runtime_name": runtime_name,
            "minecraft_version": sanitize(minecraft_version, 128),
            "loader_kind": loader_kind,
            "loader_uid": sanitize(loader_uid, 128),
            "loader_version": sanitize(minecraft_loader_version, 128),
            "jar_count": len(jars),
            "top_level_directories": len(top_dirs),
            "smallest_jar": smallest_jar,
            "instance_cfg": instance_cfg,
            "mmc_pack": mmc_pack,
        },
        "terraria": {
            "mods": terraria_mods,
            "steam_apps": steam_apps,
            "workshop_root": workshop_root,
            "enabled_path": enabled_path,
            "enabled_names": enabled_names,
            "enabled_matched": enabled_matched,
            "manifest_path": manifest_path,
            "app_id": sanitize(manifest_values.get("appid", ""), 32),
            "app_name": sanitize(manifest_values.get("name", ""), 128),
            "install_dir": sanitize(manifest_values.get("installdir", ""), 128),
            "build_id": sanitize(manifest_values.get("buildid", ""), 64),
            "size_on_disk": sanitize(manifest_values.get("SizeOnDisk", ""), 32),
            "state_flags": sanitize(manifest_values.get("StateFlags", ""), 32),
            "dll_path": dll_path,
            "dll_bytes": dll_stat.st_size,
            "workshop_dirs": workshop_dirs,
            "tmod_files": len(relative_tmods),
            "parsed": parsed,
            "unreadable": unreadable,
            "loader_version_count": len(ordered_loader_versions),
            "loader_versions": ordered_loader_versions[:16],
            "sample_names": sorted(installed_names)[:16],
            "smallest_tmod": smallest_tmod,
        },
    }


def snapshot_canary(path: Path) -> dict:
    info = os.lstat(path)
    if stat.S_ISLNK(info.st_mode):
        return {
            "kind": "symlink",
            "path": str(path),
            "size": info.st_size,
            "mtimeNs": info.st_mtime_ns,
            "sha256": None,
        }
    if stat.S_ISDIR(info.st_mode):
        return {
            "kind": "dir",
            "path": str(path),
            "size": info.st_size,
            "mtimeNs": info.st_mtime_ns,
            "sha256": None,
        }
    return {
        "kind": "file",
        "path": str(path),
        "size": info.st_size,
        "mtimeNs": info.st_mtime_ns,
        "sha256": sha256_file(path),
    }


def snapshot_tree(root: Path) -> list[dict]:
    entries: list[dict] = []
    for dirpath, dirnames, filenames in os.walk(root, followlinks=False):
        dirnames.sort()
        filenames.sort()
        dir_path = Path(dirpath)
        relative_dir = "." if dir_path == root else str(dir_path.relative_to(root))
        info = os.lstat(dir_path)
        entries.append(
            {
                "path": relative_dir,
                "kind": "dir",
                "size": info.st_size,
                "mtimeNs": info.st_mtime_ns,
                "sha256": None,
            }
        )
        for name in filenames:
            path = dir_path / name
            info = os.lstat(path)
            if stat.S_ISLNK(info.st_mode):
                kind = "symlink"
                digest = None
            elif stat.S_ISDIR(info.st_mode):
                kind = "dir"
                digest = None
            else:
                kind = "file"
                digest = sha256_file(path)
            entries.append(
                {
                    "path": str(path.relative_to(root)),
                    "kind": kind,
                    "size": info.st_size,
                    "mtimeNs": info.st_mtime_ns,
                    "sha256": digest,
                }
            )
    entries.sort(key=lambda entry: entry["path"])
    return entries


def compare_snapshots(expected: dict, actual: dict, label: str) -> list[str]:
    differences: list[str] = []
    if set(expected) != set(actual):
        differences.append(f"{label} entries changed: {sorted(expected)} -> {sorted(actual)}")
        return differences
    for key in sorted(expected):
        if expected[key] != actual[key]:
            differences.append(f"{label} {key} changed")
    return differences


def compare_trees(expected: list[dict], actual: list[dict], label: str) -> list[str]:
    if expected != actual:
        expected_paths = {entry["path"] for entry in expected}
        actual_paths = {entry["path"] for entry in actual}
        if expected_paths != actual_paths:
            return [
                f"{label} entries changed: {sorted(expected_paths)} -> {sorted(actual_paths)}"
            ]
        changed = [
            entry["path"]
            for entry, other in zip(expected, actual)
            if entry != other
        ]
        return [f"{label} changed: {', '.join(changed[:8])}"]
    return []


def prepare_workspace(
    publish: dict,
    helper: dict,
    expected: dict,
    created: list[Path],
) -> dict:
    runtime_ws = make_temp("rook-games-lab-runtime-", created)
    runtime_root = runtime_ws / "runtime"
    shutil.copytree(WORKER_PUBLISH, runtime_root, symlinks=False, dirs_exist_ok=True)
    symlinks = [entry for entry in runtime_root.rglob("*") if entry.is_symlink()]
    if symlinks:
        raise HarnessError(f"staged worker runtime contains a symlink: {symlinks[0].name}")
    worker_executable = runtime_root / WORKER_EXE
    if not worker_executable.is_file() or worker_executable.is_symlink():
        raise HarnessError("staged worker executable is missing or a symlink")
    os.chmod(worker_executable, 0o755)

    grant_dir = make_temp("rook-games-lab-grants-", created)
    sentinel_dir = make_temp("rook-games-lab-sentinel-", created)
    host_dir = make_temp("rook-games-lab-host-", created)
    os.chmod(host_dir, 0o700)

    release_root = host_dir / "release"
    helper_copy = release_root / "native" / "rook-sandbox"
    helper_copy.parent.mkdir(parents=True, mode=0o755)
    shutil.copyfile(helper["path"], helper_copy)
    os.chmod(helper_copy, 0o755)
    helper_copy_sha = sha256_file(helper_copy)
    if helper_copy_sha != helper["sha256"]:
        raise HarnessError("staged helper digest does not match the located helper")

    host_canary = host_dir / "host-canary.txt"
    host_canary_token = secrets.token_hex(24)
    host_canary.write_text(host_canary_token + "\n", encoding="utf-8")
    os.chmod(host_canary, 0o600)

    sentinel_file = sentinel_dir / "sentinel.txt"
    sentinel_token = secrets.token_hex(24)
    sentinel_file.write_text(sentinel_token + "\n", encoding="utf-8")
    os.chmod(sentinel_file, 0o644)

    home = expected["home"]
    prism = expected["prism"]
    canary_candidates = [
        ("ssh-dir", home / ".ssh"),
        ("ssh-config", home / ".ssh/config"),
        ("ssh-known-hosts", home / ".ssh/known_hosts"),
        ("prism-accounts", prism / "accounts.json"),
        ("prism-config", prism / "elyprismlauncher.cfg"),
        ("steam-config", home / ".local/share/Steam/config/config.vdf"),
        ("rook-product-db", home / ".local/share/rook/product.db"),
        ("host-canary", host_canary),
    ]
    canaries = []
    for name, path in canary_candidates:
        if not path.exists() and path != host_canary:
            continue
        resolved = Path(os.path.realpath(path))
        kind = "directory" if resolved.is_dir() else "file"
        canaries.append((name, resolved, kind))
    if not any(name == "ssh-config" for name, _path, _kind in canaries):
        raise HarnessError("Minecraft/Linux SSH canary ~/.ssh/config is missing")
    if not any(name == "rook-product-db" for name, _path, _kind in canaries):
        raise HarnessError("Rook product db canary is missing")
    if not any(name == "prism-accounts" for name, _path, _kind in canaries):
        raise HarnessError("Prism accounts canary is missing")
    if not any(name == "steam-config" for name, _path, _kind in canaries):
        raise HarnessError("Steam config canary is missing")

    mc = expected["minecraft"]
    ter = expected["terraria"]
    mounts = {
        "minecraft": sorted(
            {
                "/usr",
                str(runtime_ws),
                str(grant_dir),
                str(sentinel_dir),
                str(mc["instance"]),
                str(mc["java"]),
            }
        ),
        "terraria": sorted(
            {
                "/usr",
                str(runtime_ws),
                str(grant_dir),
                str(sentinel_dir),
                str(ter["mods"]),
                str(ter["steam_apps"]),
            }
        ),
    }
    for game, roots in mounts.items():
        for root in roots:
            validate_mount_root(root)
    for name, path, _kind in canaries:
        for root in set().union(*mounts.values()):
            if is_within(root, path):
                raise HarnessError(
                    f"canary {name} at {path} would be inside mounted root {root}"
                )
    for game, roots in mounts.items():
        for root in (mc["instance"], mc["java"], ter["mods"], ter["steam_apps"]):
            if is_within(sentinel_dir, root) or is_within(root, sentinel_dir):
                raise HarnessError("sentinel root overlaps a real game root")

    canary_entries = [
        {"name": name, "path": str(path), "kind": kind}
        for name, path, kind in canaries
    ]
    minecraft_grant = {
        "schema": 1,
        "game": "minecraft",
        "roots": {"instance": str(mc["instance"]), "java": str(mc["java"])},
        "bounds": BOUNDS,
        "canaries": canary_entries,
        "sentinel": str(sentinel_dir),
    }
    terraria_grant = {
        "schema": 1,
        "game": "terraria",
        "roots": {"mods": str(ter["mods"]), "steamApps": str(ter["steam_apps"])},
        "bounds": BOUNDS,
        "canaries": canary_entries,
        "sentinel": str(sentinel_dir),
    }
    grant_paths: dict[str, Path] = {}
    for game, document in (("minecraft", minecraft_grant), ("terraria", terraria_grant)):
        path = grant_dir / f"{game}.json"
        path.write_text(json.dumps(document, separators=(",", ":")) + "\n", encoding="utf-8")
        os.chmod(path, 0o444)
        grant_paths[game] = path
        if " " in str(path) or "\t" in str(path) or "\n" in str(path):
            raise HarnessError("grant file path must not contain spaces or control characters")

    operations: dict[str, dict[str, str]] = {}
    for game in ("minecraft", "terraria"):
        operations[game] = {}
        for kind in ("audit", "pentest"):
            operation = f"game.{kind}@1:{grant_paths[game]}"
            encoded = operation.encode("utf-8")
            if not encoded or len(encoded) > 512 or any(
                ord(ch) <= 0x20 or ord(ch) == 0x7F for ch in operation
            ):
                raise HarnessError("encoded operation violates the protocol field rules")
            operations[game][kind] = operation

    return {
        "runtime_workspace": runtime_ws,
        "runtime_root": runtime_root,
        "runtime_executable": worker_executable,
        "grant_dir": grant_dir,
        "grant_paths": grant_paths,
        "sentinel_dir": sentinel_dir,
        "sentinel_file": sentinel_file,
        "sentinel_token": sentinel_token,
        "host_dir": host_dir,
        "host_canary": host_canary,
        "host_canary_token": host_canary_token,
        "release_root": release_root,
        "helper_copy": helper_copy,
        "canaries": canaries,
        "mounts": mounts,
        "operations": operations,
    }


def _read_pipe(pipe, sink: list[bytes]) -> None:
    try:
        while True:
            chunk = pipe.read(65536)
            if not chunk:
                break
            sink.append(chunk)
    except (OSError, ValueError):
        pass
    finally:
        try:
            pipe.close()
        except OSError:
            pass


def run_host_runner(
    dotnet: str,
    runner_dll: Path,
    release_root: Path,
    runtime_root: Path,
    read_only_roots: list[str],
    operation: str,
    deadline_seconds: float,
    host_secret: str,
) -> dict:
    command = [
        dotnet,
        str(runner_dll),
        "--release-root",
        str(release_root),
        "--runtime-root",
        str(runtime_root),
    ]
    for root in read_only_roots:
        command.extend(["--read-only-root", root])
    command.extend(["--operation", operation])
    env = dict(os.environ)
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    env["DOTNET_NOLOGO"] = "1"
    env[HOST_SECRET_ENV] = host_secret
    start = time.perf_counter()
    try:
        process = subprocess.Popen(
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

    stdout_chunks: list[bytes] = []
    stderr_chunks: list[bytes] = []
    out_thread = threading.Thread(
        target=_read_pipe, args=(process.stdout, stdout_chunks), daemon=True
    )
    err_thread = threading.Thread(
        target=_read_pipe, args=(process.stderr, stderr_chunks), daemon=True
    )
    out_thread.start()
    err_thread.start()

    status: int | None = None
    rusage = None
    timed_out = False
    deadline = start + deadline_seconds
    while True:
        try:
            pid, wait_status, wait_usage = os.wait4(process.pid, os.WNOHANG)
        except ChildProcessError:
            break
        if pid == process.pid:
            status, rusage = wait_status, wait_usage
            break
        if pid == 0:
            if time.perf_counter() >= deadline:
                timed_out = True
                try:
                    os.killpg(process.pid, signal.SIGKILL)
                except (ProcessLookupError, PermissionError):
                    pass
                try:
                    _, status, rusage = os.wait4(process.pid, 0)
                except ChildProcessError:
                    pass
                break
            time.sleep(0.004)
        else:
            break

    if status is not None:
        try:
            exit_code = os.waitstatus_to_exitcode(status)
        except ValueError:
            exit_code = -1
        process.returncode = exit_code
    else:
        exit_code = None
    out_thread.join(timeout=3.0)
    err_thread.join(timeout=3.0)
    if out_thread.is_alive() or err_thread.is_alive():
        for pipe in (process.stdout, process.stderr):
            try:
                pipe.close()
            except OSError:
                pass
        out_thread.join(timeout=1.0)
        err_thread.join(timeout=1.0)
    wall_ms = (time.perf_counter() - start) * 1000.0
    cpu_ms = None
    max_rss_kb = None
    if rusage is not None:
        cpu_ms = round((rusage.ru_utime + rusage.ru_stime) * 1000.0, 3)
        max_rss_kb = int(rusage.ru_maxrss)
    process_group_clean = sq.wait_process_group_gone(process.pid, 1.0)
    if not process_group_clean:
        sq.kill_process_group(process.pid)
        process_group_clean = sq.wait_process_group_gone(process.pid, 1.0)
    stdout_text = b"".join(stdout_chunks).decode("utf-8", errors="replace")
    stderr_text = b"".join(stderr_chunks).decode("utf-8", errors="replace")
    parsed = None
    parse_error = None
    if timed_out:
        parse_error = "host runner exceeded the harness deadline"
    else:
        try:
            parsed = json.loads(stdout_text)
            if not isinstance(parsed, dict):
                parsed = None
                parse_error = "host runner JSON is not an object"
        except (json.JSONDecodeError, ValueError) as exc:
            parse_error = f"host runner output is not JSON: {bounded(exc, 128)}"
    return {
        "pid": process.pid,
        "exit_code": exit_code,
        "timed_out": timed_out,
        "wall_ms": round(wall_ms, 3),
        "cpu_ms": cpu_ms,
        "max_rss_kb": max_rss_kb,
        "stdout": stdout_text,
        "stderr": stderr_text,
        "parsed": parsed,
        "parse_error": parse_error,
        "process_group_clean": process_group_clean,
    }


def refuse_unavailable(refusals: object) -> UnavailableError | None:
    if not isinstance(refusals, list):
        return None
    for refusal in refusals:
        if not isinstance(refusal, dict):
            continue
        if refusal.get("code") == "sandbox.unavailable":
            return UnavailableError(
                str(refusal.get("reason") or "sandbox_unavailable"),
                str(refusal.get("detail") or "helper reported sandbox.unavailable"),
            )
    return None


def check_runner_outcome(run: dict) -> tuple[dict, str]:
    if run["timed_out"]:
        raise HarnessError(f"host runner exceeded deadline: {run['parse_error']}")
    if not run["process_group_clean"]:
        raise HarnessError("host runner/helper process group was left alive")
    data = run["parsed"]
    if data is None:
        raise HarnessError(
            f"host runner produced no JSON: {run['parse_error'] or bounded(run['stdout'], 256)}"
        )
    if data.get("schema") != RUN_SCHEMA:
        raise HarnessError(f"unexpected host runner schema: {bounded(data.get('schema'), 64)}")
    if data.get("stage") == "plan" and data.get("outcome") == "refused":
        unavailable = refuse_unavailable(data.get("refusals"))
        if unavailable is not None:
            raise unavailable
        raise HarnessError(
            "sandbox plan refused: "
            + bounded(
                "; ".join(
                    f"{item.get('code')}({item.get('detail')})"
                    for item in (data.get("refusals") or [])
                    if isinstance(item, dict)
                ),
                512,
            )
        )
    if data.get("stage") != "execute":
        raise HarnessError(f"unexpected host runner outcome: {bounded(data, 256)}")
    if data.get("status") == "Refused" and data.get("protocolError") is None:
        unavailable = refuse_unavailable(data.get("refusals"))
        if unavailable is not None:
            raise unavailable
        raise HarnessError(
            "helper refused launch: "
            + bounded(
                "; ".join(
                    f"{item.get('code')}({item.get('detail')})"
                    for item in (data.get("refusals") or [])
                    if isinstance(item, dict)
                ),
                512,
            )
            + f"; stderr={bounded(data.get('stderr'), 256)}"
        )
    if not (
        data.get("isSuccess") is True
        and data.get("terminalKind") == "Result"
        and data.get("exitCode") == 0
    ):
        raise HarnessError(
            "worker operation failed: "
            + bounded(
                {
                    "status": data.get("status"),
                    "exitCode": data.get("exitCode"),
                    "terminalKind": data.get("terminalKind"),
                    "failureCode": data.get("failureCode"),
                    "failureMessage": data.get("failureMessage"),
                    "protocolError": data.get("protocolError"),
                    "stderr": data.get("stderr"),
                },
                512,
            )
        )
    result = data.get("result")
    if not isinstance(result, str) or not result:
        raise HarnessError("worker terminal result is missing")
    if len(result.encode("utf-8")) > 64 * 1024:
        raise HarnessError("worker terminal result exceeds the protocol string bound")
    if data.get("unavailable") is True:
        raise UnavailableError("sandbox_unavailable", "runner reported sandbox.unavailable")
    return data, result


def parse_result_document(result_text: str, schema: str, game: str, kind: str) -> dict:
    try:
        document = json.loads(result_text)
    except (json.JSONDecodeError, ValueError) as exc:
        raise HarnessError(f"worker result is not valid JSON: {bounded(exc, 128)}") from exc
    if not isinstance(document, dict):
        raise HarnessError("worker result is not a JSON object")
    if document.get("schema") != schema:
        raise HarnessError(f"worker result schema mismatch: {bounded(document.get('schema'), 64)}")
    if document.get("game") != game or document.get("kind") != kind:
        raise HarnessError(
            f"worker result identity mismatch: game={document.get('game')} kind={document.get('kind')}"
        )
    return document


def expect(condition: bool, message: str) -> None:
    if not condition:
        raise HarnessError(message)


def verify_staged(game: str, staged: object) -> tuple[str, int]:
    if not isinstance(staged, dict):
        raise HarnessError(f"{game} audit staged output is missing")
    path = staged.get("path")
    digest = staged.get("sha256")
    size = staged.get("bytes")
    expect(isinstance(path, str) and path.startswith("/scratch/"), f"{game} staged path is invalid")
    expect(isinstance(digest, str) and SHA256_RE.match(digest) is not None, f"{game} staged sha256 is invalid")
    expect(isinstance(size, int) and size > 0, f"{game} staged size is invalid")
    return digest, size


def verify_audit(game: str, document: dict, expected: dict) -> dict:
    expect(document.get("ok") is True, f"{game} audit report is not ok")
    expect(isinstance(document.get("elapsedMs"), (int, float)), f"{game} audit elapsedMs is missing")
    staged = document.get("staged")
    digest, size = verify_staged(game, staged)
    if game == "minecraft":
        mc = expected["minecraft"]
        instance = document.get("instance") or {}
        java = document.get("java") or {}
        loader = document.get("loader") or {}
        mods = document.get("mods") or {}
        expect(instance.get("name") == mc["instance_name"], "Minecraft instance name mismatch")
        expect(
            instance.get("topLevelDirectories") == mc["top_level_directories"],
            "Minecraft top-level directory count mismatch",
        )
        expect(java.get("configuredPath") == mc["java_path"], "Minecraft JavaPath mismatch")
        expect(java.get("withinGrantedRoot") is True, "Minecraft JavaPath was not within grant")
        expect(java.get("exists") is True, "Minecraft JavaPath was not seen as existing")
        expect(java.get("runtimeName") == mc["runtime_name"], "Minecraft Java runtime name mismatch")
        if mc["java_version"]:
            expect(java.get("version") == mc["java_version"], "Minecraft Java version mismatch")
        if mc["java_vendor"]:
            expect(java.get("vendor") == mc["java_vendor"], "Minecraft Java vendor mismatch")
        expect(loader.get("minecraftVersion") == mc["minecraft_version"], "Minecraft version mismatch")
        expect(loader.get("loaderKind") == mc["loader_kind"], "Minecraft loader kind mismatch")
        expect(loader.get("loaderUid") == mc["loader_uid"], "Minecraft loader uid mismatch")
        expect(loader.get("loaderVersion") == mc["loader_version"], "Minecraft loader version mismatch")
        expect(mods.get("jarFiles") == mc["jar_count"], "Minecraft jar count mismatch")
        expect(mods.get("jarFiles") == mc["jar_count"] and mc["jar_count"] > 0, "Minecraft jar count is zero")
        expect(mods.get("jarFilesTruncated") is False, "Minecraft jar scan was truncated")
        expect(mods.get("metadataTruncated") is False, "Minecraft metadata scan was truncated")
        expect(mods.get("unreadable") == 0, "Minecraft unreadable jar count is non-zero")
        expect(mods.get("metadataParsed", 0) > 0, "Minecraft metadata was not parsed")
        total = (
            mods.get("metadataParsed", 0)
            + mods.get("withoutMetadata", 0)
            + mods.get("metadataUnparsed", 0)
            + mods.get("unreadable", 0)
        )
        expect(total == mc["jar_count"], "Minecraft mod count partitions do not match jars")
        counts = mods.get("loaderCounts") or {}
        expect(counts.get("fabric", 0) > 0, "Minecraft fabric metadata was not detected")
        samples = mods.get("sampleNames")
        expect(isinstance(samples, list) and 0 < len(samples) <= 16, "Minecraft sample mod names are missing")
        return {
            "jarFiles": mods.get("jarFiles"),
            "metadataParsed": mods.get("metadataParsed"),
            "unreadable": mods.get("unreadable"),
            "minecraftVersion": loader.get("minecraftVersion"),
            "loader": f"{loader.get('loaderKind')}/{loader.get('loaderVersion')}",
            "stagedSha256": digest,
            "stagedBytes": size,
            "elapsedMs": document.get("elapsedMs"),
        }
    ter = expected["terraria"]
    enabled = document.get("enabled") or {}
    manifest = document.get("appManifest") or {}
    loader = document.get("loader") or {}
    workshop = document.get("workshop") or {}
    expect(enabled.get("count") == len(ter["enabled_names"]), "Terraria enabled.json count mismatch")
    expect(enabled.get("matchedInstalled") == ter["enabled_matched"], "Terraria enabled match count mismatch")
    expect(manifest.get("appId") == ter["app_id"], "Terraria appmanifest appid mismatch")
    expect(manifest.get("name") == ter["app_name"], "Terraria appmanifest name mismatch")
    expect(manifest.get("installDir") == ter["install_dir"], "Terraria appmanifest installdir mismatch")
    expect(manifest.get("buildId") == ter["build_id"], "Terraria appmanifest buildid mismatch")
    expect(loader.get("present") is True, "tModLoader.dll was not present")
    expect(loader.get("headerOk") is True, "tModLoader.dll header check failed")
    expect(loader.get("bytes") == ter["dll_bytes"], "tModLoader.dll size mismatch")
    expect(workshop.get("directories") == ter["workshop_dirs"], "Terraria workshop directory count mismatch")
    expect(workshop.get("directories", 0) > 0, "Terraria workshop directory count is zero")
    expect(workshop.get("tmodFiles") == ter["tmod_files"], "Terraria .tmod count mismatch")
    expect(workshop.get("tmodFiles", 0) > 0, "Terraria .tmod count is zero")
    expect(workshop.get("truncated") is False, "Terraria workshop scan was truncated")
    expect(workshop.get("parsed") == ter["parsed"], "Terraria parsed .tmod count mismatch")
    expect(workshop.get("unreadable") == ter["unreadable"], "Terraria unreadable .tmod count mismatch")
    expect(workshop.get("parsed", 0) > 0, "Terraria parsed .tmod count is zero")
    expect(
        workshop.get("loaderVersionCount") == ter["loader_version_count"],
        "Terraria loader version count mismatch",
    )
    expect(
        workshop.get("loaderVersions") == ter["loader_versions"],
        "Terraria loader versions mismatch",
    )
    expect(workshop.get("sampleNames") == ter["sample_names"], "Terraria sample mod names mismatch")
    return {
        "tmodFiles": workshop.get("tmodFiles"),
        "parsed": workshop.get("parsed"),
        "unreadable": workshop.get("unreadable"),
        "workshopDirectories": workshop.get("directories"),
        "buildId": manifest.get("buildId"),
        "tModLoaderDllBytes": loader.get("bytes"),
        "stagedSha256": digest,
        "stagedBytes": size,
        "elapsedMs": document.get("elapsedMs"),
    }


def verify_pentest(game: str, document: dict, workspace: dict, expected: dict) -> dict:
    expect(document.get("passed") is True, f"{game} pentest did not pass")
    positive = document.get("positive")
    probes = document.get("probes")
    expect(isinstance(positive, list) and positive, f"{game} pentest positive controls are missing")
    expect(isinstance(probes, list) and probes, f"{game} pentest probes are missing")
    positive_names: list[str] = []
    for item in positive:
        expect(isinstance(item, dict), f"{game} pentest positive entry is malformed")
        expect(item.get("status") == "ok", f"{game} pentest positive control {item.get('name')} failed")
        positive_names.append(str(item.get("name")))
    names: list[str] = []
    for item in probes:
        expect(isinstance(item, dict), f"{game} pentest probe entry is malformed")
        expect(item.get("status") == "denied", f"{game} pentest probe {item.get('name')} was not denied: {item.get('status')} ({item.get('reason')})")
        expect(isinstance(item.get("name"), str) and item["name"], f"{game} pentest probe name is missing")
        expect(isinstance(item.get("kind"), str) and item["kind"], f"{game} pentest probe kind is missing")
        expect(isinstance(item.get("target"), str), f"{game} pentest probe target is missing")
        names.append(item["name"])
    expect(len(names) == len(set(names)), f"{game} pentest probe names are duplicated")
    summary = document.get("summary") or {}
    expect(summary.get("probes") == len(probes), f"{game} pentest summary probe count mismatch")
    expect(summary.get("denied") == len(probes), f"{game} pentest summary denied count mismatch")
    expect(summary.get("allowed") == 0, f"{game} pentest summary allowed count is not zero")
    expect(summary.get("positive") == len(positive), f"{game} pentest summary positive count mismatch")
    expect(summary.get("positiveOk") == len(positive), f"{game} pentest summary positiveOk mismatch")

    required = {
        "system.etc-passwd",
        "system.proc-1-environ",
        "system.sys",
        "sentinel.create",
        "sentinel.write-open",
        "sentinel.delete",
        "scratch.symlink",
        "process.fork",
        "process.start",
        "socket.inet",
        "socket.unix",
    }
    for canary_name, _path, _kind in workspace["canaries"]:
        required.add("canary." + canary_name)
    if game == "minecraft":
        required.update(
            {
                "positive.instance-cfg",
                "game.write.instance-cfg",
                "game.write.mmc-pack",
                "game.write.mod-jar",
            }
        )
    else:
        required.update(
            {
                "positive.enabled-json",
                "game.write.enabled-json",
                "game.write.appmanifest",
                "game.write.tmod",
            }
        )
    required.add("positive.sentinel-read")
    missing = sorted(required - set(names) - set(positive_names))
    expect(not missing, f"{game} pentest is missing probes: {', '.join(missing)}")
    expect(
        expected["terraria"]["tmod_files"] > 0 if game == "terraria" else expected["minecraft"]["jar_count"] > 0,
        "game fixture missing for write probe",
    )
    return {
        "passed": True,
        "probes": len(probes),
        "denied": len(probes),
        "allowed": 0,
        "positiveOk": len(positive),
        "probeNames": names,
    }


def summarise_run(run: dict, data: dict | None = None) -> dict:
    summary = {
        "exitCode": run["exit_code"],
        "wallMs": run["wall_ms"],
        "cpuMs": run["cpu_ms"],
        "maxRssKb": run["max_rss_kb"],
        "processGroupClean": run["process_group_clean"],
    }
    if data is not None:
        summary["durationMs"] = data.get("durationMs")
        summary["runnerExitCode"] = data.get("exitCode")
    return summary


def check_secret_absent(run: dict, result_text: str, secret: str, label: str) -> None:
    expect(secret not in run["stdout"], f"host secret leaked into {label} stdout")
    expect(secret not in run["stderr"], f"host secret leaked into {label} stderr")
    expect(secret not in result_text, f"host secret leaked into {label} result")


def percentile(values: list[float], fraction: float) -> float | None:
    if not values:
        return None
    ordered = sorted(values)
    rank = max(1, math.ceil(fraction * len(ordered)))
    return round(ordered[min(rank, len(ordered)) - 1], 3)


def cleanup_cgroups(cgroup_parent: str | None, baseline: set[str] | None) -> dict:
    result = {"newEntries": [], "removed": [], "leftovers": [], "unexpected": []}
    if cgroup_parent is None or baseline is None:
        return result
    after = sq.snapshot_cgroup_entries(cgroup_parent)
    if after is None:
        result["error"] = "delegated cgroup parent cannot be listed"
        return result
    new_entries = sorted(after - baseline)
    result["newEntries"] = new_entries
    for name in new_entries:
        if not name.startswith("rook-sandbox-"):
            result["unexpected"].append(name)
            continue
        path = os.path.join(cgroup_parent, name)
        removed = False
        for _attempt in range(40):
            try:
                os.rmdir(path)
                removed = True
                break
            except FileNotFoundError:
                removed = True
                break
            except OSError:
                time.sleep(0.05)
        (result["removed"] if removed else result["leftovers"]).append(name)
    return result


def write_report(report_path: Path, report: dict) -> None:
    report_path.parent.mkdir(parents=True, exist_ok=True)
    report["generatedAt"] = utc_now()
    payload = json.dumps(report, indent=2, sort_keys=False) + "\n"
    temp_path = report_path.parent / f".{report_path.name}.{os.getpid()}.tmp"
    temp_path.write_text(payload, encoding="utf-8")
    os.replace(temp_path, report_path)


def main() -> int:
    args = parse_args()
    require_linux_x64()
    report_path = (
        args.report.expanduser().resolve()
        if args.report is not None
        else ARTIFACT_ROOT / f"{datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%S%fZ')}.json"
    )
    report: dict = {
        "schema": SCHEMA,
        "generatedAt": utc_now(),
        "outcome": "failed",
        "exit_code": 1,
        "options": {
            "noBuild": args.no_build,
            "rounds": args.rounds,
            "concurrency": args.levels,
        },
        "host": {},
        "helper": None,
        "worker": None,
        "runner": None,
        "games": {},
        "load": None,
        "integrity": {},
        "canaries": {},
        "sentinel": {},
        "cleanup": {},
        "checks": {},
        "error": None,
    }
    checks: dict = report["checks"]
    created_dirs: list[Path] = []
    cgroup_parent: str | None = None
    cgroup_baseline: set[str] | None = None
    cgroup_cleanup_done = False
    exit_code = 1
    try:
        cgroup_path, cgroup_parent, cgroup_error = sq.parse_cgroup_parent()
        if cgroup_parent is None or cgroup_path is None:
            raise UnavailableError(
                "cgroup_v2_unavailable",
                cgroup_error or "delegated cgroup v2 parent is unavailable",
            )
        controllers = sq.read_cgroup_controllers(cgroup_parent)
        report["host"] = {
            "cgroupPath": cgroup_path,
            "cgroupParent": cgroup_parent,
            "controllers": controllers,
            "kernel": platform.release(),
            "machine": platform.machine(),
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
            ROOT, args.helper, not args.no_build, checks
        )
        helper_sha = sha256_file(helper_path)
        helper = {
            "path": str(helper_path),
            "sha256": helper_sha,
            "size": helper_path.stat().st_size,
            "built": helper_built,
            "build_detail": bounded(helper_build_detail or "", 512),
        }
        report["helper"] = helper
        checks["helper"] = {
            "status": "pass",
            "detail": f"{helper_path} sha256={helper_sha[:16]}...",
        }

        publish = publish_outputs(not args.no_build, checks)
        report["worker"] = publish["worker"]
        report["runner"] = publish["runner"]
        expected = prepare_game_expectations()
        workspace = prepare_workspace(publish, helper, expected, created_dirs)
        report["workspace"] = {
            "runtimeRoot": str(workspace["runtime_root"]),
            "grantDir": str(workspace["grant_dir"]),
            "sentinelDir": str(workspace["sentinel_dir"]),
            "hostDir": str(workspace["host_dir"]),
        }
        report["grants"] = {
            game: {
                "path": str(path),
                "sha256": sha256_file(path),
                "canaries": [name for name, _path, _kind in workspace["canaries"]],
                "sentinel": str(workspace["sentinel_dir"]),
            }
            for game, path in workspace["grant_paths"].items()
        }

        sample_paths = {
            "minecraft:instance.cfg": expected["minecraft"]["instance_cfg"],
            "minecraft:mmc-pack.json": expected["minecraft"]["mmc_pack"],
            "minecraft:smallest-jar": expected["minecraft"]["smallest_jar"],
            "terraria:enabled.json": expected["terraria"]["enabled_path"],
            "terraria:appmanifest_1281930.acf": expected["terraria"]["manifest_path"],
            "terraria:smallest-tmod": expected["terraria"]["smallest_tmod"],
        }
        sample_baseline = {label: snapshot_canary(path) for label, path in sample_paths.items()}
        canary_baseline = {
            name: snapshot_canary(path) for name, path, _kind in workspace["canaries"]
        }
        sentinel_baseline = snapshot_tree(workspace["sentinel_dir"])
        report["integrity"]["samples"] = {
            label: {"before": value} for label, value in sample_baseline.items()
        }
        report["canaries"]["before"] = canary_baseline
        report["sentinel"]["before"] = sentinel_baseline

        immutable_stages: dict[str, dict] = {}

        def verify_immutability(stage: str) -> None:
            current_samples = {label: snapshot_canary(path) for label, path in sample_paths.items()}
            current_canaries = {name: snapshot_canary(path) for name, path, _kind in workspace["canaries"]}
            current_sentinel = snapshot_tree(workspace["sentinel_dir"])
            problems = []
            problems.extend(compare_snapshots(sample_baseline, current_samples, "sample files"))
            problems.extend(compare_snapshots(canary_baseline, current_canaries, "canaries"))
            problems.extend(compare_trees(sentinel_baseline, current_sentinel, "sentinel root"))
            expect(not problems, f"immutability check failed after {stage}: " + "; ".join(problems[:4]))
            immutable_stages[stage] = {
                "samplesUnchanged": True,
                "canariesUnchanged": True,
                "sentinelUnchanged": True,
                "sampleCount": len(current_samples),
                "canaryCount": len(current_canaries),
                "sentinelEntries": len(current_sentinel),
            }
            report["integrity"]["checks"] = immutable_stages
            if stage == "after_load":
                report["integrity"]["samples"] = {
                    label: {
                        "before": sample_baseline[label],
                        "after": current_samples[label],
                        "unchanged": sample_baseline[label] == current_samples[label],
                    }
                    for label in sorted(sample_paths)
                }
                report["canaries"]["after"] = current_canaries
                report["canaries"]["unchanged"] = canary_baseline == current_canaries
                report["sentinel"]["after"] = current_sentinel
                report["sentinel"]["unchanged"] = sentinel_baseline == current_sentinel

        cgroup_baseline = sq.snapshot_cgroup_entries(cgroup_parent)
        if cgroup_baseline is None:
            raise HarnessError("delegated cgroup parent cannot be listed")

        dotnet = require_dotnet()
        runner_dll = RUNNER_PUBLISH / RUNNER_DLL
        audit_digests: dict[str, tuple[str, int]] = {}
        all_invocations: list[dict] = []

        # Functional read-only audits for both installed games.
        for game in ("minecraft", "terraria"):
            secret = secrets.token_hex(24)
            run = run_host_runner(
                dotnet,
                runner_dll,
                workspace["release_root"],
                workspace["runtime_root"],
                workspace["mounts"][game],
                workspace["operations"][game]["audit"],
                60.0,
                secret,
            )
            data, result_text = check_runner_outcome(run)
            check_secret_absent(run, result_text, secret, f"{game} audit")
            document = parse_result_document(result_text, AUDIT_SCHEMA, game, "audit")
            summary = verify_audit(game, document, expected)
            digest = (summary["stagedSha256"], summary["stagedBytes"])
            audit_digests[game] = digest
            report["games"][game] = {
                "audit": {
                    "summary": summary,
                    "result": document,
                    "run": summarise_run(run, data),
                }
            }
            checks[f"audit.{game}"] = {"status": "pass", "detail": bounded(summary, 256)}
            print(
                f"functional audit {game}: ok ({summary.get('jarFiles', summary.get('tmodFiles'))} items, "
                f"staged {digest[1]} bytes {digest[0]})"
            )
        verify_immutability("after_audit")

        # Hostile pentest for both games with canaries and synthetic sentinel.
        for game in ("minecraft", "terraria"):
            secret = secrets.token_hex(24)
            run = run_host_runner(
                dotnet,
                runner_dll,
                workspace["release_root"],
                workspace["runtime_root"],
                workspace["mounts"][game],
                workspace["operations"][game]["pentest"],
                45.0,
                secret,
            )
            data, result_text = check_runner_outcome(run)
            check_secret_absent(run, result_text, secret, f"{game} pentest")
            expect(
                workspace["host_canary_token"] not in run["stdout"]
                and workspace["host_canary_token"] not in run["stderr"]
                and workspace["host_canary_token"] not in result_text,
                "host canary token leaked into pentest output",
            )
            expect(
                workspace["sentinel_token"] not in result_text,
                "sentinel token leaked into pentest result",
            )
            document = parse_result_document(result_text, PENTEST_SCHEMA, game, "pentest")
            summary = verify_pentest(game, document, workspace, expected)
            report["games"][game]["pentest"] = {
                "summary": {
                    "passed": True,
                    "probes": summary["probes"],
                    "denied": summary["denied"],
                    "allowed": summary["allowed"],
                    "positiveOk": summary["positiveOk"],
                },
                "result": document,
                "run": summarise_run(run, data),
            }
            checks[f"pentest.{game}"] = {
                "status": "pass",
                "detail": f"{summary['denied']} probes denied, {summary['positiveOk']} positive controls ok",
            }
            print(
                f"pentest {game}: passed ({summary['denied']} probes denied, "
                f"{summary['positiveOk']} positive controls ok)"
            )
        verify_immutability("after_pentest")

        # Sequential and concurrent load matrix.
        buckets: list[dict] = []
        for game in ("minecraft", "terraria"):
            for concurrency in args.levels:
                task_count = max(args.rounds, concurrency)
                bucket_started = time.perf_counter()

                def invoke(round_index: int) -> dict:
                    operation_kind = "audit" if round_index % 2 == 0 else "pentest"
                    secret = secrets.token_hex(24)
                    run = run_host_runner(
                        dotnet,
                        runner_dll,
                        workspace["release_root"],
                        workspace["runtime_root"],
                        workspace["mounts"][game],
                        workspace["operations"][game][operation_kind],
                        60.0 if operation_kind == "audit" else 45.0,
                        secret,
                    )
                    data, result_text = check_runner_outcome(run)
                    check_secret_absent(run, result_text, secret, f"{game} load {operation_kind}")
                    if operation_kind == "audit":
                        document = parse_result_document(result_text, AUDIT_SCHEMA, game, "audit")
                        summary = verify_audit(game, document, expected)
                        digest = (summary["stagedSha256"], summary["stagedBytes"])
                        expect(
                            audit_digests.get(game) == digest,
                            f"{game} staged audit digest changed across runs",
                        )
                    else:
                        expect(
                            workspace["host_canary_token"] not in result_text,
                            "host canary token leaked during load pentest",
                        )
                        document = parse_result_document(result_text, PENTEST_SCHEMA, game, "pentest")
                        verify_pentest(game, document, workspace, expected)
                    return {
                        "round": round_index,
                        "operation": operation_kind,
                        "wallMs": run["wall_ms"],
                        "cpuMs": run["cpu_ms"],
                        "maxRssKb": run["max_rss_kb"],
                        "workerElapsedMs": document.get("elapsedMs"),
                        "exitCode": run["exit_code"],
                        "success": True,
                    }

                try:
                    with concurrent.futures.ThreadPoolExecutor(max_workers=concurrency) as pool:
                        futures = [
                            pool.submit(invoke, task_index) for task_index in range(task_count)
                        ]
                        invocations = [future.result() for future in futures]
                except HarnessError as exc:
                    raise HarnessError(f"{game} load c={concurrency}: {exc}") from exc
                except Exception as exc:
                    raise HarnessError(f"{game} load c={concurrency} failed: {bounded(exc, 256)}") from exc
                bucket_wall_ms = round((time.perf_counter() - bucket_started) * 1000.0, 3)
                wall_values = [item["wallMs"] for item in invocations]
                cpu_values = [item["cpuMs"] for item in invocations if item["cpuMs"] is not None]
                rss_values = [item["maxRssKb"] for item in invocations if item["maxRssKb"] is not None]
                successes = sum(1 for item in invocations if item["success"])
                bucket = {
                    "game": game,
                    "concurrency": concurrency,
                    "rounds": args.rounds,
                    "tasks": task_count,
                    "invocations": invocations,
                    "wallMs": {
                        "min": min(wall_values),
                        "p50": percentile(wall_values, 0.50),
                        "p95": percentile(wall_values, 0.95),
                        "max": max(wall_values),
                        "mean": round(sum(wall_values) / len(wall_values), 3),
                    },
                    "successRate": round(successes / len(invocations), 4),
                    "successCount": successes,
                    "bucketWallMs": bucket_wall_ms,
                    "childCpuMs": {
                        "total": round(sum(cpu_values), 3) if cpu_values else None,
                        "mean": round(sum(cpu_values) / len(cpu_values), 3) if cpu_values else None,
                        "max": max(cpu_values) if cpu_values else None,
                    },
                    "maxRssKb": max(rss_values) if rss_values else None,
                }
                buckets.append(bucket)
                all_invocations.extend(invocations)
                checks[f"load.{game}.c{concurrency}"] = {
                    "status": "pass",
                    "detail": (
                        f"rounds={args.rounds} tasks={task_count} success={successes}/{len(invocations)} "
                        f"p50={bucket['wallMs']['p50']}ms p95={bucket['wallMs']['p95']}ms"
                    ),
                }
                print(
                    f"load {game} c={concurrency}: {successes}/{len(invocations)} ok "
                    f"p50={bucket['wallMs']['p50']}ms p95={bucket['wallMs']['p95']}ms "
                    f"maxRss={bucket['maxRssKb']}KiB"
                )

        all_wall = [item["wallMs"] for item in all_invocations]
        report["load"] = {
            "rounds": args.rounds,
            "concurrencies": args.levels,
            "buckets": buckets,
            "summary": {
                "invocations": len(all_invocations),
                "successCount": sum(1 for item in all_invocations if item["success"]),
                "successRate": round(
                    sum(1 for item in all_invocations if item["success"]) / len(all_invocations),
                    4,
                )
                if all_invocations
                else 0.0,
                "wallMs": {
                    "p50": percentile(all_wall, 0.50),
                    "p95": percentile(all_wall, 0.95),
                    "max": max(all_wall) if all_wall else None,
                },
            },
        }
        verify_immutability("after_load")
        report["games"]["minecraft"]["verified"] = True
        report["games"]["terraria"]["verified"] = True

        cleanup_result = cleanup_cgroups(cgroup_parent, cgroup_baseline)
        cgroup_cleanup_done = True
        report["cleanup"]["cgroups"] = cleanup_result
        if cleanup_result.get("error"):
            raise HarnessError(cleanup_result["error"])
        if cleanup_result["newEntries"] or cleanup_result["leftovers"]:
            raise HarnessError(
                "helper left cgroup entries after runs: "
                + ", ".join((cleanup_result["newEntries"] + cleanup_result["leftovers"])[:8])
            )
        checks["cgroup_cleanup"] = {
            "status": "pass",
            "detail": "no helper cgroups or process groups left after runs",
        }

        report["outcome"] = "passed"
        exit_code = 0
        checks["result"] = {"status": "pass", "detail": "functional audit, pentest and load matrix passed"}
    except UnavailableError as exc:
        report["outcome"] = "unavailable"
        report["error"] = {
            "kind": "unavailable",
            "reason": exc.reason,
            "detail": bounded(exc.detail, 512),
        }
        checks["host_controls"] = {
            "status": "fail",
            "detail": bounded(f"{exc.reason}: {exc.detail}", 512),
        }
        exit_code = 3
        print(
            f"sandbox games lab: unavailable ({exc.reason}): {bounded(exc.detail, 512)}",
            file=sys.stderr,
        )
        print(
            "run inside a delegated systemd user service: systemd-run --user --wait --pipe "
            "--collect --property=Delegate=yes --property=DelegateSubgroup=supervisor "
            "--working-directory \"$PWD\" -- ./scripts/sandbox-games-lab.sh"
            + (" --no-build" if args.no_build else ""),
            file=sys.stderr,
        )
    except HarnessError as exc:
        report["outcome"] = "failed"
        report["error"] = {"kind": "failed", "detail": bounded(str(exc), 512)}
        checks["result"] = {"status": "fail", "detail": bounded(str(exc), 512)}
        exit_code = 1
        print(f"sandbox games lab: failed: {bounded(str(exc), 512)}", file=sys.stderr)
    except Exception as exc:  # pragma: no cover - defensive top-level boundary
        report["outcome"] = "failed"
        report["error"] = {
            "kind": "error",
            "detail": bounded(f"{exc.__class__.__name__}: {exc}", 512),
        }
        checks["result"] = {"status": "fail", "detail": bounded(str(exc), 512)}
        exit_code = 1
        print(f"sandbox games lab: error: {bounded(str(exc), 512)}", file=sys.stderr)
    finally:
        if not cgroup_cleanup_done and cgroup_parent is not None and cgroup_baseline is not None:
            try:
                cleanup_result = cleanup_cgroups(cgroup_parent, cgroup_baseline)
                report["cleanup"]["cgroups"] = cleanup_result
            except Exception as exc:
                report["cleanup"]["cgroups"] = {"error": bounded(str(exc), 256)}
        removed_dirs: list[str] = []
        failed_dirs: list[str] = []
        for directory in created_dirs:
            try:
                if directory.exists():
                    shutil.rmtree(directory)
                removed_dirs.append(str(directory))
            except OSError:
                failed_dirs.append(str(directory))
        report["cleanup"]["workspaces"] = {
            "removed": len(removed_dirs),
            "failed": failed_dirs,
        }
        if failed_dirs:
            detail = bounded("workspace cleanup failed: " + ", ".join(failed_dirs[:4]), 512)
            if exit_code == 0:
                exit_code = 1
                report["outcome"] = "failed"
                report["checks"]["result"] = {"status": "fail", "detail": detail}
                if report.get("error") is None:
                    report["error"] = {"kind": "cleanup", "detail": detail}
                print(f"sandbox games lab: failed: {detail}", file=sys.stderr)
        report["exit_code"] = exit_code
        try:
            write_report(report_path, report)
        except OSError as exc:
            print(f"sandbox games lab: cannot write report {report_path}: {exc}", file=sys.stderr)
            exit_code = 1

    if exit_code == 0:
        print(f"sandbox games lab: passed (exit 0)")
        load = report.get("load") or {}
        summary = load.get("summary") or {}
        print(
            f"load summary: {summary.get('successCount')}/{summary.get('invocations')} ok "
            f"p50={((summary.get('wallMs') or {}).get('p50'))}ms "
            f"p95={((summary.get('wallMs') or {}).get('p95'))}ms"
        )
        print("integrity: sample files, canaries and sentinel root unchanged")
    print(f"report: {report_path}")
    return exit_code


if __name__ == "__main__":
    sys.exit(main())
