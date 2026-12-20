#!/usr/bin/env python3
"""Extract the exact official add-on allowlist from a staged registry tree.

The allowlist is the sorted set of enabled, non-developer, non-external child registry module
entries. Developer-only/disabled sources (including ``registries/dev``) are skipped entirely:
they are never published with the normal release and never enter the official add-on snapshot.
Each referenced archive is digest-checked against its generated schema-3 child registry, safely
extracted into its own directory, and checked against the manifest and host release reserved ids.
Unlisted archives, missing archives, symlinks, path escapes, substituted bytes and bundled-id
collisions fail closed. No package code is loaded and no directory is discovered implicitly.

Usage:
    scripts/official-addons-allowlist.py --registry-trust-key PEM <registry-root> \
        <host-release.json> <module-output-dir> <allowlist-file>
"""
from __future__ import annotations

import base64
import hashlib
import json
import re
import subprocess
import sys
import tarfile
import tempfile
from datetime import datetime, timezone
from pathlib import Path

_SAFE_ID = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")
_SHA256 = re.compile(r"^[0-9a-f]{64}$")
_REGISTRY_SIGNATURE_ALGORITHM = "ecdsa-p256-sha256"


def fail(message: str) -> None:
    print(f"official-addons-allowlist: {message}", file=sys.stderr)
    raise SystemExit(1)


def load_json(path: Path, label: str) -> dict:
    try:
        value = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, UnicodeDecodeError, json.JSONDecodeError) as error:
        fail(f"{label} '{path}' could not be read as JSON: {error}")
    if not isinstance(value, dict):
        fail(f"{label} '{path}' must be a JSON object")
    return value


def is_skipped_source(source: dict, directory: str) -> tuple[bool, str]:
    """Disabled or developer-only sources are outside the normal release and allowlist."""
    if directory == "dev" or source.get("id") == "dev":
        return True, "developer registry"
    if source.get("developerOnly") is True:
        return True, "developer-only registry"
    if source.get("channel") == "developer":
        return True, "developer channel"
    if source.get("enabled", True) is False:
        return True, "disabled registry"
    return False, ""


def read_reserved_ids(path: Path) -> tuple[str, set[str]]:
    document = load_json(path, "host release inventory")
    rid = document.get("rid")
    if not isinstance(rid, str) or not rid:
        fail(f"host release inventory '{path}' has no rid")
    entries = document.get("entries")
    if not isinstance(entries, list) or not entries:
        fail(f"host release inventory '{path}' has no entries array")
    reserved: set[str] = set()
    for index, entry in enumerate(entries):
        if not isinstance(entry, dict):
            fail(f"host release inventory '{path}' entry {index} must be an object")
        identifier = entry.get("id")
        if not isinstance(identifier, str) or not _SAFE_ID.fullmatch(identifier):
            fail(f"host release inventory '{path}' entry {index} has an invalid id")
        if entry.get("role") not in (None, "host"):
            fail(f"host release inventory '{path}' entry '{identifier}' is not a host release member")
        if identifier in reserved:
            fail(f"host release inventory '{path}' repeats id '{identifier}'")
        reserved.add(identifier)
    return rid, reserved


def extract_archive(archive: Path, module_id: str, target: Path) -> None:
    try:
        with tarfile.open(archive, "r:gz") as handle:
            members = handle.getmembers()
            if not members:
                fail(f"package archive '{archive}' is empty")
            seen: set[str] = set()
            for member in members:
                name = member.name
                if member.isdir() and name.endswith("/"):
                    name = name[:-1]
                if (
                    not name
                    or "\0" in name
                    or name.startswith("/")
                    or any(part in ("", ".", "..") for part in name.split("/"))
                ):
                    fail(f"package archive '{archive}' has unsafe member {member.name!r}")
                if not (member.isfile() or member.isdir()):
                    fail(f"package archive '{archive}' member {name!r} is not a regular file or directory")
                parts = name.split("/")
                if parts[0] != module_id:
                    fail(
                        f"package archive '{archive}' member {name!r} is outside top-level "
                        f"'{module_id}/'"
                    )
                if name in seen:
                    fail(f"package archive '{archive}' repeats member {name!r}")
                seen.add(name)
                if member.isdir():
                    if len(parts) > 1:
                        target.joinpath(*parts[1:]).mkdir(parents=True, exist_ok=True)
                    continue
                if len(parts) < 2:
                    fail(f"package archive '{archive}' has a file where a directory is expected")
                destination = target.joinpath(*parts[1:])
                destination.parent.mkdir(parents=True, exist_ok=True)
                source = handle.extractfile(member)
                if source is None:
                    fail(f"package archive '{archive}' member {name!r} could not be read")
                with destination.open("wb") as output:
                    while True:
                        chunk = source.read(1 << 20)
                        if not chunk:
                            break
                        output.write(chunk)
            if not (target / "module.json").is_file():
                fail(f"package archive '{archive}' has no {module_id}/module.json")
    except (OSError, tarfile.TarError) as error:
        fail(f"package archive '{archive}' could not be extracted: {error}")


def _csharp_timestamp(value: str) -> str:
    moment = datetime.fromisoformat(value.replace("Z", "+00:00")).astimezone(timezone.utc)
    return moment.strftime("%Y-%m-%dT%H:%M:%S") + f".{moment.microsecond:06d}0+00:00"


def canonical_registry(document: dict) -> bytes:
    lines = [
        document["kind"],
        str(document["schemaVersion"]),
        document["name"],
        _csharp_timestamp(document["issuedAt"]),
        _csharp_timestamp(document["expiresAt"]),
    ]
    modules = sorted(document["modules"], key=lambda entry: (entry["id"], entry["version"]))
    for entry in modules:
        package = entry["package"]
        dependencies = ",".join(
            f"{dependency['id']}={dependency['range']}"
            for dependency in sorted(
                entry.get("dependencies") or [],
                key=lambda dependency: (dependency["id"], dependency["range"]),
            )
        )
        values = [
            entry["id"],
            entry["version"],
            entry["kind"],
            entry["displayName"],
            entry["summary"],
            package["url"],
            package["sha256"].lower(),
            "true" if entry.get("optional", False) else "false",
            "true" if entry.get("default", False) else "false",
            entry.get("group") or "",
            str(entry.get("minHostApi", 1)),
            dependencies,
            ",".join(sorted(entry.get("tags") or [])),
            entry.get("homepage") or "",
            entry.get("source") or "",
            entry.get("license") or "",
            ",".join(sorted(entry.get("platforms") or [])),
            ",".join(sorted(entry.get("triggers") or [])),
        ]
        for value in values:
            if "\t" in value or "\n" in value or "\r" in value:
                raise ValueError("entry contains a tab or newline")
        lines.append("\t".join(values))
    return ("\n".join(lines) + "\n").encode("utf-8")


def _raw_to_der(signature: bytes) -> bytes:
    if len(signature) != 64:
        raise ValueError("signature is neither DER nor a 64-byte P-1363 value")

    def encode_integer(raw: bytes) -> bytes:
        raw = raw.lstrip(b"\x00") or b"\x00"
        if raw[0] & 0x80:
            raw = b"\x00" + raw
        return b"\x02" + _der_length(len(raw)) + raw

    def encode_length(length: int) -> bytes:
        if length < 0x80:
            return bytes([length])
        encoded = length.to_bytes((length.bit_length() + 7) // 8, "big")
        return bytes([0x80 | len(encoded)]) + encoded

    body = encode_integer(signature[:32]) + encode_integer(signature[32:])
    return b"\x30" + encode_length(len(body)) + body


def _der_length(length: int) -> bytes:
    if length < 0x80:
        return bytes([length])
    encoded = length.to_bytes((length.bit_length() + 7) // 8, "big")
    return bytes([0x80 | len(encoded)]) + encoded


def verify_registry_signature(document: dict, public_key: Path, label: str) -> None:
    if document.get("kind") != "re.module-registry" or document.get("schemaVersion") != 3:
        fail(f"{label}: expected a schema-3 re.module-registry document")
    if document.get("signatureAlgorithm") != _REGISTRY_SIGNATURE_ALGORITHM:
        fail(f"{label}: signatureAlgorithm must be {_REGISTRY_SIGNATURE_ALGORITHM}")
    signature_text = document.get("signature")
    if not isinstance(signature_text, str) or not signature_text.strip():
        fail(f"{label}: signature is missing")
    try:
        signature = base64.b64decode(signature_text.strip(), validate=True)
        if len(signature) == 64:
            signature = _raw_to_der(signature)
        canonical = canonical_registry(document)
    except (KeyError, TypeError, ValueError, base64.binascii.Error) as error:
        fail(f"{label}: registry signature payload could not be canonicalized: {error}")
    with tempfile.TemporaryDirectory(prefix="official-addon-registry-verify-") as temporary:
        directory = Path(temporary)
        signature_path = directory / "registry.sig"
        canonical_path = directory / "registry.canonical"
        signature_path.write_bytes(signature)
        canonical_path.write_bytes(canonical)
        result = subprocess.run(
            [
                "openssl",
                "dgst",
                "-sha256",
                "-verify",
                str(public_key),
                "-signature",
                str(signature_path),
                str(canonical_path),
            ],
            capture_output=True,
            check=False,
        )
        if result.returncode != 0:
            fail(
                f"{label}: child registry signature does not verify under {public_key}: "
                + result.stderr.decode("utf-8", "replace").strip()
            )


def main() -> int:
    arguments = sys.argv[1:]
    registry_trust_key: str | None = None
    positional: list[str] = []
    index = 0
    while index < len(arguments):
        value = arguments[index]
        if value == "--registry-trust-key":
            if index + 1 >= len(arguments):
                fail("--registry-trust-key needs a PEM path")
            registry_trust_key = arguments[index + 1]
            index += 2
            continue
        if value.startswith("--"):
            fail(f"unknown option '{value}'")
        positional.append(value)
        index += 1
    if len(positional) != 4:
        fail(
            "usage: official-addons-allowlist.py --registry-trust-key PEM "
            "<registry-root> <host-release.json> <module-output-dir> <allowlist-file>"
        )
    if not registry_trust_key:
        fail("--registry-trust-key is required to verify child registry signatures")
    registry_key_path = Path(registry_trust_key).resolve()
    if not registry_key_path.is_file():
        fail(f"registry public key '{registry_trust_key}' is missing")
    registry_root = Path(positional[0]).resolve()
    host_release = Path(positional[1]).resolve()
    modules_out = Path(positional[2]).resolve()
    allowlist_file = Path(positional[3]).resolve()
    if not (registry_root / "registries").is_dir():
        fail(f"registry root '{registry_root}' has no registries/ directory")

    _, reserved = read_reserved_ids(host_release)
    modules_out.mkdir(parents=True, exist_ok=True)

    entries: list[tuple[str, str, Path, Path]] = []
    seen_ids: dict[str, str] = {}
    skipped: list[str] = []

    for source_path in sorted((registry_root / "registries").glob("*/source.json")):
        registry_dir = source_path.parent
        registry_id = registry_dir.name
        source = load_json(source_path, f"registry source '{source_path}'")
        if source.get("id") != registry_id:
            fail(f"{source_path}: id '{source.get('id')}' does not match directory '{registry_id}'")
        developer_only = source.get("developerOnly", False)
        channel = source.get("channel")
        if not isinstance(developer_only, bool):
            fail(f"{source_path}: developerOnly must be a boolean")
        if channel is not None and channel != "developer":
            fail(f"{source_path}: channel may only be 'developer'")
        if bool(developer_only) != (channel == "developer"):
            fail(f"{source_path}: developerOnly true and channel developer must be paired")
        enabled = source.get("enabled", True)
        if not isinstance(enabled, bool):
            fail(f"{source_path}: enabled must be a boolean")
        is_developer = developer_only or channel == "developer" or registry_id == "dev"
        if is_developer and enabled is not False:
            fail(
                f"{source_path}: developer registry '{registry_id}' must stay disabled and "
                "outside the normal official allowlist"
            )
        skip, reason = is_skipped_source(source, registry_id)
        if skip:
            skipped.append(f"{registry_id} ({reason})")
            continue
        if source.get("external") is True:
            fail(
                f"{source_path}: external registry '{registry_id}' cannot be inventoried from "
                "local staged packages"
            )

        registry_document_path = registry_dir / "registry.json"
        if not registry_document_path.is_file():
            fail(
                f"{source_path}: generated child registry '{registry_document_path}' is missing; "
                "build and sign the child registries before the official-addons allowlist"
            )
        registry_document = load_json(registry_document_path, f"child registry '{registry_document_path}'")
        if registry_document.get("schemaVersion") != 3:
            fail(
                f"{registry_document_path}: child registry schemaVersion is "
                f"{registry_document.get('schemaVersion')!r}, expected 3"
            )
        verify_registry_signature(
            registry_document,
            registry_key_path,
            str(registry_document_path),
        )
        generated_modules = registry_document.get("modules")
        if not isinstance(generated_modules, list):
            fail(f"{registry_document_path}: modules is not an array")

        module_files = sorted((registry_dir / "modules").glob("*.json"))
        if not module_files:
            fail(f"{source_path}: registry '{registry_id}' has no modules/*.json entries")

        source_entries: dict[tuple[str, str], dict] = {}
        archive_names: set[str] = set()
        for module_path in module_files:
            entry = load_json(module_path, f"module entry '{module_path}'")
            module_id = entry.get("id")
            version = entry.get("version")
            kind = entry.get("kind")
            package = entry.get("package")
            if not isinstance(module_id, str) or not _SAFE_ID.fullmatch(module_id):
                fail(f"{module_path}: id is not a safe module id")
            if module_path.name != f"{module_id}.json":
                fail(f"{module_path}: file name must equal '{module_id}.json'")
            if not isinstance(version, str) or not version:
                fail(f"{module_path}: version is missing")
            if kind not in ("game", "extension"):
                fail(f"{module_path}: kind {kind!r} is not an executable module kind")
            if not isinstance(package, dict) or not isinstance(package.get("url"), str):
                fail(f"{module_path}: package.url is missing")
            url = package["url"]
            if "://" in url:
                fail(
                    f"{module_path}: package.url '{url}' is absolute; the source registry must "
                    "point at the staged local archive"
                )
            relative = Path(url)
            if relative.is_absolute() or ".." in relative.parts:
                fail(f"{module_path}: package.url '{url}' escapes the registry directory")
            archive = (registry_dir / relative).resolve()
            try:
                archive.relative_to(registry_dir.resolve())
            except ValueError:
                fail(f"{module_path}: package.url '{url}' escapes the registry directory")
            expected_name = f"{module_id}-{version}.tar.gz"
            if archive.name != expected_name or relative.as_posix() != f"packages/{expected_name}":
                fail(
                    f"{module_path}: package.url must be 'packages/{expected_name}', got '{url}'"
                )
            if not archive.is_file() or archive.is_symlink():
                fail(f"{module_path}: staged archive '{relative}' is missing or not a regular file")
            key = (module_id, version)
            if key in source_entries:
                fail(f"{module_path}: duplicate entry {module_id}@{version} in registry '{registry_id}'")
            if module_id in seen_ids:
                fail(
                    f"{module_path}: module id '{module_id}' is listed in registry '{seen_ids[module_id]}' "
                    f"and again in registry '{registry_id}'"
                )
            if module_id == "dev":
                fail(f"{module_path}: developer module 'dev' must not appear in an official registry")
            if module_id in reserved:
                fail(
                    f"{module_path}: module id '{module_id}' collides with a reserved host release "
                    "id (bundled modules must not be official add-ons)"
                )
            digest = hashlib.sha256(archive.read_bytes()).hexdigest()
            declared = package.get("sha256")
            if isinstance(declared, str) and _SHA256.fullmatch(declared.lower()):
                if declared.lower() != digest:
                    fail(
                        f"{module_path}: package.sha256 {declared.lower()} does not match "
                        f"staged archive digest {digest}"
                    )
            source_entries[key] = entry
            archive_names.add(expected_name)
            entries.append((module_id, version, archive, registry_dir))
            seen_ids[module_id] = registry_id

        packages_dir = registry_dir / "packages"
        expected_files = {archive.name for (_, _, archive, _) in entries if archive.parent == packages_dir}
        actual_files: set[str] = set()
        if packages_dir.exists():
            if not packages_dir.is_dir() or packages_dir.is_symlink():
                fail(f"{registry_dir}: packages is not a directory")
            for child in sorted(packages_dir.iterdir()):
                if child.is_symlink() or not child.is_file():
                    fail(f"{packages_dir}: '{child.name}' is not a regular package file")
                actual_files.add(child.name)
        missing = expected_files - actual_files
        extra = actual_files - expected_files
        if missing:
            fail(f"{packages_dir}: staged archive(s) missing for referenced entries: {', '.join(sorted(missing))}")
        if extra:
            fail(f"{packages_dir}: unreferenced package file(s) not in the allowlist: {', '.join(sorted(extra))}")

        # The generated child registry must describe exactly the source entries and archive
        # bytes; a stale or substituted document must not seed the official allowlist.
        generated: dict[tuple[str, str], dict] = {}
        for entry in generated_modules:
            if not isinstance(entry, dict):
                fail(f"{registry_document_path}: module entry is not an object")
            module_id = entry.get("id")
            version = entry.get("version")
            if not isinstance(module_id, str) or not isinstance(version, str):
                fail(f"{registry_document_path}: module entry has no id or version")
            key = (module_id, version)
            if key in generated:
                fail(f"{registry_document_path}: duplicate entry {module_id}@{version}")
            generated[key] = entry
        if set(generated) != set(source_entries):
            fail(
                f"{registry_document_path}: generated child registry entries do not match the "
                "staged source entries; rebuild the child registry"
            )
        for (module_id, version), source_entry in sorted(source_entries.items()):
            generated_entry = generated[(module_id, version)]
            expected_archive = registry_dir / "packages" / f"{module_id}-{version}.tar.gz"
            digest = hashlib.sha256(expected_archive.read_bytes()).hexdigest()
            package = generated_entry.get("package")
            if not isinstance(package, dict):
                fail(f"{registry_document_path}: entry '{module_id}' has no package")
            url = package.get("url")
            declared = package.get("sha256")
            if not isinstance(url, str) or not url.endswith("/" + expected_archive.name) and url != f"packages/{expected_archive.name}":
                fail(
                    f"{registry_document_path}: entry '{module_id}' package.url '{url}' does not "
                    f"name '{expected_archive.name}'"
                )
            if not isinstance(declared, str) or declared.lower() != digest:
                fail(
                    f"{registry_document_path}: entry '{module_id}' package.sha256 does not match "
                    f"staged archive digest {digest}"
                )
            if generated_entry.get("kind") != source_entry.get("kind") or (
                generated_entry.get("minHostApi") != source_entry.get("minHostApi")
            ):
                fail(
                    f"{registry_document_path}: entry '{module_id}' kind/minHostApi disagrees with "
                    "its source entry"
                )

    if not entries:
        fail(f"registry root '{registry_root}' has no published official add-on modules")

    entries.sort(key=lambda item: item[0])
    paths: list[str] = []
    for module_id, version, archive, _ in entries:
        target = modules_out / module_id
        if target.exists():
            fail(f"allowlist output directory '{target}' already exists")
        target.mkdir(parents=True)
        extract_archive(archive, module_id, target)
        manifest = load_json(target / "module.json", f"package manifest '{target / 'module.json'}'")
        if manifest.get("id") != module_id:
            fail(f"{target / 'module.json'}: id {manifest.get('id')!r} does not match entry '{module_id}'")
        if manifest.get("version") != version:
            fail(
                f"{target / 'module.json'}: version {manifest.get('version')!r} does not match "
                f"entry version '{version}'"
            )
        if manifest.get("distribution") != "registry":
            fail(f"{target / 'module.json'}: distribution must be 'registry', bundled modules are not add-ons")
        if manifest.get("signatureVersion") != 6:
            fail(f"{target / 'module.json'}: signatureVersion must be 6 (package is not signed v6)")
        if manifest.get("signatureAlgorithm") != "ecdsa-p256-sha256":
            fail(f"{target / 'module.json'}: unexpected signatureAlgorithm")
        signature = manifest.get("signature")
        if not isinstance(signature, str) or not signature:
            fail(f"{target / 'module.json'}: package signature is missing")
        paths.append(str(target))

    allowlist_file.parent.mkdir(parents=True, exist_ok=True)
    allowlist_file.write_text("\n".join(paths) + "\n", encoding="utf-8")
    if skipped:
        print(
            "official-addons-allowlist: skipped " + ", ".join(sorted(skipped)),
            file=sys.stderr,
        )
    print(
        f"official-addons-allowlist: extracted {len(paths)} module directory(ies) for "
        f"{registry_root}",
        file=sys.stderr,
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
