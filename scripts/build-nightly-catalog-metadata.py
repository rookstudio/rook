#!/usr/bin/env python3
"""Prepare and validate metadata for the local Nightly module registry.

This helper is called by build-nightly-catalog.sh.  ``prepare`` reads the enabled,
non-developer sibling registry sources and their module manifests, writes the staged child
registry entries and source descriptor, and emits a tab-separated build plan.  ``validate``
checks the finished signed registry, the package hashes and the signed archive contents, including
the exact grant and component descriptors from each module source.

It never loads module assemblies or copies build output from another staging area.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
import tarfile
from datetime import datetime, timedelta
from pathlib import Path
from typing import Any

SAFE_ID = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")
VERSION = re.compile(
    r"^[0-9]+\.[0-9]+\.[0-9]+"
    r"(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?"
    r"(?:\+[0-9A-Za-z.-]+)?$"
)
SHA256 = re.compile(r"^[0-9a-f]{64}$")
KINDS = ("game", "extension", "assets")
DESCRIPTORS = ("components.json", "sandbox.grants.json")
SOURCE_DOCUMENT = {
    "id": "nightly",
    "displayName": "Rook Nightly",
    "publisher": "Local Nightly",
    "tier": "official",
    "enabled": True,
    "registryName": "Rook Nightly",
}


def fail(message: str) -> None:
    raise SystemExit(f"nightly-catalog: {message}")


def load_json(path: Path) -> Any:
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, UnicodeDecodeError, ValueError) as error:
        fail(f"cannot read {path}: {error}")


def prepare(args: argparse.Namespace) -> int:
    workspace = Path(args.workspace).resolve()
    registry_repo = Path(args.registry_repo).resolve()
    modules_out = Path(args.modules_out).resolve()
    source_out = Path(args.source_out).resolve()
    plan_path = Path(args.plan).resolve()

    manifest_paths: list[Path] = []
    for pattern in (
        "rook/modules/*/module.json",
        "rook-modules/modules/*/module.json",
        "rook-games/games/*/modules/*/module.json",
    ):
        manifest_paths.extend(sorted(workspace.glob(pattern)))
    if not manifest_paths:
        fail(f"no module manifests found under {workspace}")

    modules: dict[str, dict[str, Any]] = {}
    for manifest_path in manifest_paths:
        manifest = load_json(manifest_path)
        if not isinstance(manifest, dict):
            fail(f"{manifest_path} must contain a JSON object")
        module_id = manifest.get("id")
        version = manifest.get("version")
        kind = manifest.get("kind")
        if not isinstance(module_id, str) or not SAFE_ID.fullmatch(module_id):
            fail(f"{manifest_path} has an invalid module id")
        if not isinstance(version, str) or not VERSION.fullmatch(version):
            fail(f"{manifest_path} has an invalid module version")
        if kind not in KINDS:
            fail(f"{manifest_path} has an invalid module kind")
        distribution = manifest.get("distribution") or "registry"
        if distribution not in ("registry", "bundled"):
            fail(f"{manifest_path} has an unsupported distribution {distribution!r}")
        if module_id in modules:
            fail(
                f"duplicate module id {module_id} in {manifest_path} and "
                f"{modules[module_id]['manifest_path']}"
            )
        modules[module_id] = {
            "manifest_path": manifest_path,
            "module_dir": manifest_path.parent,
            "projects": sorted(manifest_path.parent.glob("*.csproj")),
            "version": version,
            "kind": kind,
            "distribution": distribution,
        }

    entries: dict[str, dict[str, Any]] = {}
    source_paths = sorted((registry_repo / "registries").glob("*/source.json"))
    if not source_paths:
        fail(f"no registry sources found under {registry_repo}")
    seen_sources: set[str] = set()
    for source_path in source_paths:
        source_dir = source_path.parent
        source = load_json(source_path)
        if not isinstance(source, dict):
            fail(f"{source_path} must contain a JSON object")
        registry_id = source.get("id")
        if not isinstance(registry_id, str) or not SAFE_ID.fullmatch(registry_id):
            fail(f"{source_path} has an invalid id")
        if registry_id != source_dir.name:
            fail(f"{source_path} id {registry_id!r} does not match its directory")
        if registry_id in seen_sources:
            fail(f"duplicate registry source id {registry_id}")
        seen_sources.add(registry_id)
        enabled = source.get("enabled", True)
        if not isinstance(enabled, bool):
            fail(f"{source_path} enabled must be a boolean")
        developer_only = source.get("developerOnly", False)
        if not isinstance(developer_only, bool):
            fail(f"{source_path} developerOnly must be a boolean")
        channel = source.get("channel")
        if channel is not None and channel != "developer":
            fail(f"{source_path} channel may only be developer")
        developer_channel = developer_only or channel == "developer"
        if developer_channel and enabled:
            fail(f"{source_path} developer sources must set enabled false")
        if not enabled or developer_channel:
            continue
        for entry_path in sorted((source_dir / "modules").glob("*.json")):
            entry = load_json(entry_path)
            if not isinstance(entry, dict):
                fail(f"{entry_path} must contain a JSON object")
            module_id = entry.get("id")
            version = entry.get("version")
            if not isinstance(module_id, str) or not SAFE_ID.fullmatch(module_id):
                fail(f"{entry_path} has an invalid id")
            if module_id in entries:
                fail(f"duplicate registry metadata for {module_id}")
            if not isinstance(version, str) or not VERSION.fullmatch(version):
                fail(f"{entry_path} has an invalid version")
            if entry.get("kind") not in KINDS:
                fail(f"{entry_path} has an invalid kind")
            package = entry.get("package")
            if not isinstance(package, dict) or not isinstance(package.get("url"), str):
                fail(f"{entry_path} must declare package.url")
            expected_archive = f"{module_id}-{version}.tar.gz"
            if not package["url"].endswith(expected_archive):
                fail(f"{entry_path} package.url must end with {expected_archive}")
            entries[module_id] = entry

    selected: list[tuple[str, dict[str, Any], dict[str, Any]]] = []
    for module_id in sorted(entries):
        entry = entries[module_id]
        manifest = modules.get(module_id)
        if manifest is None:
            fail(f"enabled registry metadata for {module_id} has no source module manifest")
        if manifest["distribution"] == "bundled":
            fail(f"enabled registry metadata for {module_id} names a bundled module")
        if len(manifest["projects"]) != 1:
            fail(
                f"module {module_id} must have exactly one project file in "
                f"{manifest['module_dir']}"
            )
        if entry["version"] != manifest["version"]:
            fail(
                f"registry metadata version {entry['version']} does not match module.json "
                f"version {manifest['version']} for {module_id}"
            )
        if entry["kind"] != manifest["kind"]:
            fail(
                f"registry metadata kind {entry['kind']} does not match module.json "
                f"kind {manifest['kind']} for {module_id}"
            )
        selected.append((module_id, manifest, entry))
    if not selected:
        fail("no enabled nondeveloper modules with registry metadata were found")

    if modules_out.exists() and any(modules_out.iterdir()):
        fail(f"staging modules directory is not empty: {modules_out}")
    modules_out.mkdir(parents=True, exist_ok=True)

    plan_lines: list[str] = []
    for module_id, manifest, entry in selected:
        version = manifest["version"]
        document = dict(entry)
        document["version"] = version
        document["package"] = {"url": f"packages/{module_id}-{version}.tar.gz"}
        document.pop("signature", None)
        for field, limit in (("displayName", 120), ("summary", 512)):
            value = document.get(field)
            if not isinstance(value, str) or not value.strip() or len(value) > limit:
                fail(f"{module_id} metadata has an invalid {field}")
        target = modules_out / f"{module_id}.json"
        target.write_text(
            json.dumps(document, indent=2, ensure_ascii=False) + "\n",
            encoding="utf-8",
        )
        module_dir = str(manifest["module_dir"])
        project = str(manifest["projects"][0])
        for value in (module_id, version, module_dir, project):
            if any(character in value for character in "\t\r\n"):
                fail(f"unsafe plan text for module {module_id}")
        plan_lines.append("\t".join((module_id, version, module_dir, project)))

    plan_path.parent.mkdir(parents=True, exist_ok=True)
    plan_path.write_text("\n".join(plan_lines) + "\n", encoding="utf-8")
    source_out.parent.mkdir(parents=True, exist_ok=True)
    source_out.write_text(
        json.dumps(SOURCE_DOCUMENT, indent=2, ensure_ascii=False) + "\n",
        encoding="utf-8",
    )
    print(f"selected {len(selected)} enabled nondeveloper registry modules")
    return 0


def load_plan(path: Path) -> list[dict[str, str]]:
    try:
        text = path.read_text(encoding="utf-8")
    except OSError as error:
        fail(f"cannot read plan {path}: {error}")
    rows: list[dict[str, str]] = []
    for number, line in enumerate(text.splitlines(), 1):
        if not line:
            continue
        parts = line.split("\t")
        if len(parts) != 4:
            fail(f"{path}:{number} must have four tab-separated columns")
        module_id, version, module_dir, project = parts
        if not SAFE_ID.fullmatch(module_id):
            fail(f"{path}:{number} has an invalid module id")
        if not VERSION.fullmatch(version):
            fail(f"{path}:{number} has an invalid module version")
        rows.append(
            {
                "id": module_id,
                "version": version,
                "module_dir": module_dir,
                "project": project,
            }
        )
    if not rows:
        fail(f"{path} contains no modules")
    if len({row["id"] for row in rows}) != len(rows):
        fail(f"{path} repeats a module id")
    return rows


def validate(args: argparse.Namespace) -> int:
    registry_dir = Path(args.registry_dir).resolve()
    plan = load_plan(Path(args.plan).resolve())
    plan_by_id = {row["id"]: row for row in plan}

    source = load_json(registry_dir / "source.json")
    if source != SOURCE_DOCUMENT:
        fail("source.json does not match the Nightly source descriptor")
    top_entries = {path.name for path in registry_dir.iterdir()}
    if top_entries != {"modules", "packages", "registry.json", "source.json"}:
        fail(f"nightly registry directory has unexpected entries: {sorted(top_entries)}")

    registry = load_json(registry_dir / "registry.json")
    if not isinstance(registry, dict):
        fail("registry.json must contain a JSON object")
    if registry.get("kind") != "re.module-registry" or registry.get("schemaVersion") != 3:
        fail("registry.json must be a schema 3 module registry")
    if registry.get("name") != "Rook Nightly":
        fail("registry.json name must be Rook Nightly")
    if registry.get("signatureAlgorithm") != "ecdsa-p256-sha256":
        fail("registry.json has an unexpected signature algorithm")
    signature = registry.get("signature")
    if not isinstance(signature, str) or not signature:
        fail("registry.json is not signed")
    try:
        issued = datetime.fromisoformat(registry["issuedAt"].replace("Z", "+00:00"))
        expires = datetime.fromisoformat(registry["expiresAt"].replace("Z", "+00:00"))
    except (KeyError, AttributeError, ValueError):
        fail("registry.json has an invalid validity window")
    if expires - issued != timedelta(days=90):
        fail(f"registry.json validity is {expires - issued}, expected 90 days")

    modules = registry.get("modules")
    if not isinstance(modules, list) or len(modules) != len(plan):
        fail("registry.json does not list every planned module")
    expected_archives: set[str] = set()
    seen_modules: set[str] = set()
    previous: tuple[str, str] | None = None
    for entry in modules:
        if not isinstance(entry, dict):
            fail("registry.json module entry must be an object")
        module_id = entry.get("id")
        version = entry.get("version")
        row = plan_by_id.get(module_id)
        if row is None or version != row["version"]:
            fail(f"registry.json carries unexpected module {module_id} {version}")
        if module_id in seen_modules:
            fail(f"registry.json repeats module {module_id}")
        seen_modules.add(module_id)
        key = (module_id, version)
        if previous is not None and key < previous:
            fail("registry.json modules are not sorted by id and version")
        previous = key
        if not isinstance(entry.get("displayName"), str) or not entry["displayName"].strip():
            fail(f"registry.json module {module_id} has no displayName")
        if not isinstance(entry.get("summary"), str) or not entry["summary"].strip():
            fail(f"registry.json module {module_id} has no summary")

        package = entry.get("package")
        if not isinstance(package, dict) or set(package) != {"url", "sha256"}:
            fail(f"registry.json module {module_id} has an invalid package")
        archive_name = f"{module_id}-{version}.tar.gz"
        if package["url"] != f"packages/{archive_name}":
            fail(f"registry.json module {module_id} has an unexpected package url")
        digest = package["sha256"]
        if not isinstance(digest, str) or not SHA256.fullmatch(digest):
            fail(f"registry.json module {module_id} has an invalid package sha256")
        expected_archives.add(archive_name)

        archive = registry_dir / "packages" / archive_name
        if archive.is_symlink() or not archive.is_file():
            fail(f"package archive is missing: {archive}")
        hasher = hashlib.sha256()
        try:
            with archive.open("rb") as stream:
                for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                    hasher.update(chunk)
        except OSError as error:
            fail(f"cannot hash {archive}: {error}")
        if hasher.hexdigest() != digest:
            fail(f"package archive digest does not match registry.json: {archive}")

        metadata = load_json(registry_dir / "modules" / f"{module_id}.json")
        if not isinstance(metadata, dict) or set(metadata) != set(entry):
            fail(f"registry entry fields for {module_id} differ from modules/{module_id}.json")
        for field in metadata:
            if field == "package":
                continue
            if metadata[field] != entry[field]:
                fail(f"registry entry {field} for {module_id} was not preserved")
        meta_package = metadata.get("package")
        if (
            not isinstance(meta_package, dict)
            or set(meta_package) != {"url"}
            or meta_package["url"] != package["url"]
        ):
            fail(f"registry entry package for {module_id} does not match its source metadata")

        expected_descriptors: dict[str, bytes] = {}
        module_dir = Path(row["module_dir"])
        for descriptor in DESCRIPTORS:
            source_descriptor = module_dir / descriptor
            if source_descriptor.is_file():
                try:
                    expected_descriptors[descriptor] = source_descriptor.read_bytes()
                except OSError as error:
                    fail(f"cannot read {source_descriptor}: {error}")

        seen_files: dict[str, tuple[str, int]] = {}
        archived_descriptors: dict[str, bytes] = {}
        manifest_bytes: bytes | None = None
        try:
            with tarfile.open(archive, mode="r:gz") as package:
                for member in package:
                    name = member.name
                    if name in (module_id, module_id + "/"):
                        if not member.isdir():
                            fail(f"{archive}: {name} is not a directory entry")
                        continue
                    prefix = module_id + "/"
                    if not name.startswith(prefix):
                        fail(f"{archive}: member {name!r} escapes top-level {module_id}/")
                    relative = name[len(prefix):]
                    parts = relative.split("/")
                    if not relative or any(part in ("", ".", "..") for part in parts):
                        fail(f"{archive}: member {name!r} has an unsafe path")
                    if member.isdir():
                        continue
                    if not member.isfile():
                        fail(f"{archive}: member {name!r} is not a regular file")
                    stream = package.extractfile(member)
                    if stream is None:
                        fail(f"{archive}: cannot read member {name!r}")
                    if relative == "module.json":
                        if manifest_bytes is not None:
                            fail(f"{archive}: contains more than one module.json")
                        manifest_bytes = stream.read()
                        continue
                    file_hash = hashlib.sha256()
                    size = 0
                    pieces: list[bytes] = []
                    while True:
                        chunk = stream.read(1024 * 1024)
                        if not chunk:
                            break
                        file_hash.update(chunk)
                        size += len(chunk)
                        if relative in DESCRIPTORS:
                            pieces.append(chunk)
                    if relative in seen_files:
                        fail(f"{archive}: contains duplicate file {relative}")
                    seen_files[relative] = (file_hash.hexdigest(), size)
                    if relative in DESCRIPTORS:
                        archived_descriptors[relative] = b"".join(pieces)
        except (tarfile.TarError, OSError, EOFError) as error:
            fail(f"cannot read package archive {archive}: {error}")

        if manifest_bytes is None:
            fail(f"{archive}: module.json is missing")
        try:
            manifest = json.loads(manifest_bytes.decode("utf-8"))
        except (UnicodeDecodeError, ValueError) as error:
            fail(f"{archive}: module.json is invalid: {error}")
        if not isinstance(manifest, dict):
            fail(f"{archive}: module.json must contain a JSON object")
        if manifest.get("id") != module_id or manifest.get("version") != version:
            fail(f"{archive}: module.json identity does not match registry.json")
        if manifest.get("distribution") == "bundled":
            fail(f"{archive}: module.json declares a bundled distribution")
        if manifest.get("signatureVersion") != 6 or manifest.get("packageFormat") != 2:
            fail(f"{archive}: module.json is not signature version 6 package format 2")
        if manifest.get("signatureAlgorithm") != "ecdsa-p256-sha256":
            fail(f"{archive}: module.json has an unexpected signature algorithm")
        if not isinstance(manifest.get("signature"), str) or not manifest["signature"]:
            fail(f"{archive}: module.json is unsigned")

        signed_files: dict[str, tuple[str, int]] = {}
        files = manifest.get("files")
        if not isinstance(files, list) or not files:
            fail(f"{archive}: module.json has no signed file list")
        for item in files:
            if not isinstance(item, dict) or set(item) != {"path", "sha256", "bytes"}:
                fail(f"{archive}: module.json has an invalid signed file entry")
            path = item["path"]
            file_digest = item["sha256"]
            byte_count = item["bytes"]
            if not isinstance(path, str) or not path or path == "module.json" or path in signed_files:
                fail(f"{archive}: module.json has an invalid signed file path")
            if not isinstance(file_digest, str) or not SHA256.fullmatch(file_digest):
                fail(f"{archive}: module.json has an invalid digest for {path}")
            if not isinstance(byte_count, int) or isinstance(byte_count, bool) or byte_count < 0:
                fail(f"{archive}: module.json has an invalid size for {path}")
            signed_files[path] = (file_digest, byte_count)
        if signed_files != seen_files:
            missing = sorted(set(signed_files) - set(seen_files))
            extra = sorted(set(seen_files) - set(signed_files))
            fail(
                f"{archive}: archive files do not match the signed file list "
                f"(missing={missing}, extra={extra})"
            )
        for path, signed in signed_files.items():
            if seen_files[path] != signed:
                fail(f"{archive}: signed digest or size differs for {path}")
        if archived_descriptors != expected_descriptors:
            fail(f"{archive}: component or grant descriptors differ from the module source")

    packages_dir = registry_dir / "packages"
    if {path.name for path in packages_dir.iterdir()} != expected_archives:
        fail(f"{packages_dir} contains unexpected package files")
    modules_dir = registry_dir / "modules"
    expected_metadata = {f"{module_id}.json" for module_id in plan_by_id}
    if {path.name for path in modules_dir.iterdir()} != expected_metadata:
        fail(f"{modules_dir} contains unexpected metadata files")
    for path in registry_dir.rglob("*.pem"):
        fail(f"private key material must not be copied into the catalog: {path}")

    print(f"validated {len(plan)} signed modules in {registry_dir}")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    subparsers = parser.add_subparsers(dest="command", required=True)

    prepare_parser = subparsers.add_parser("prepare")
    prepare_parser.add_argument("--workspace", required=True)
    prepare_parser.add_argument("--registry-repo", required=True)
    prepare_parser.add_argument("--modules-out", required=True)
    prepare_parser.add_argument("--source-out", required=True)
    prepare_parser.add_argument("--plan", required=True)
    prepare_parser.set_defaults(handler=prepare)

    validate_parser = subparsers.add_parser("validate")
    validate_parser.add_argument("--registry-dir", required=True)
    validate_parser.add_argument("--plan", required=True)
    validate_parser.set_defaults(handler=validate)

    args = parser.parse_args()
    return int(args.handler(args))


if __name__ == "__main__":
    sys.exit(main())
