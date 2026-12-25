#!/usr/bin/env python3
"""Fail when packaged files embed build-host private absolute paths.

Reads plain files and gzip-compressed tar members without extracting them, and scans both UTF-8
and UTF-16LE byte forms so managed assemblies, native binaries and archives are covered.
"""

from __future__ import annotations

import argparse
import io
import os
import pwd
import sys
import tarfile
from pathlib import Path

CHUNK = 4 * 1024 * 1024
BROAD_PREFIXES = {
    "/",
    "/home",
    "/root",
    "/tmp",
    "/usr",
    "/var",
    "/var/tmp",
    "C:\\",
    "C:/",
}


def fail(message: str) -> None:
    print(f"check-private-paths: {message}", file=sys.stderr)
    raise SystemExit(1)


def normalize_prefix(value: str) -> str:
    prefix = value.strip().rstrip("/\\")
    if not prefix or prefix in BROAD_PREFIXES:
        return ""
    return prefix


def collect_prefixes(explicit: list[str]) -> list[str]:
    values: list[str] = [*explicit]
    home = os.environ.get("HOME", "")
    if home:
        values.append(home)
    user = os.environ.get("USER", "")
    if user:
        values.extend(
            (
                f"/home/{user}",
                f"/Users/{user}",
                f"C:\\Users\\{user}",
                f"C:/Users/{user}",
            )
        )
    try:
        values.append(pwd.getpwuid(os.getuid()).pw_dir)
    except (KeyError, OSError):
        pass
    for variable in ("CARGO_HOME", "RUSTUP_HOME", "XWIN_CACHE_DIR"):
        value = os.environ.get(variable, "")
        if value:
            values.append(value)
    temp_root = os.environ.get("TMPDIR", "")
    if temp_root and temp_root not in ("/tmp", "/var/tmp"):
        values.append(temp_root)
    cwd = os.getcwd()
    if cwd:
        values.append(cwd)

    prefixes: list[str] = []
    seen: set[str] = set()
    for value in values:
        prefix = normalize_prefix(value)
        if not prefix or prefix in seen:
            continue
        seen.add(prefix)
        prefixes.append(prefix)
    return prefixes


def build_needles(prefixes: list[str]) -> list[tuple[bytes, str]]:
    needles: list[tuple[bytes, str]] = []
    seen: set[bytes] = set()
    for prefix in prefixes:
        variants = {
            prefix,
            prefix.replace("\\", "/"),
            prefix.replace("/", "\\"),
        }
        for variant in variants:
            for encoded in (variant.encode("utf-8"), variant.encode("utf-16le")):
                if encoded in seen:
                    continue
                seen.add(encoded)
                needles.append((encoded, prefix))
    return needles


def scan_stream(
    stream,
    label: str,
    needles: list[tuple[bytes, str]],
    max_needle: int,
    matches: list[tuple[str, str]],
) -> None:
    overlap = max_needle - 1 if max_needle > 1 else 0
    tail = b""
    found: set[str] = set()
    while True:
        chunk = stream.read(CHUNK)
        if not chunk:
            break
        data = tail + chunk
        for needle, prefix in needles:
            if prefix not in found and needle in data:
                found.add(prefix)
        tail = data[-overlap:] if overlap else b""
    for prefix in sorted(found):
        matches.append((label, prefix))


def scan_name(label: str, name: str, needles: list[tuple[bytes, str]], matches: list[tuple[str, str]]) -> None:
    raw = name.encode("utf-8", errors="surrogateescape")
    for needle, prefix in needles:
        if needle in raw:
            matches.append((label, prefix))
            return


def scan_archive(
    path: Path,
    label: str,
    needles: list[tuple[bytes, str]],
    max_needle: int,
    matches: list[tuple[str, str]],
    allowed_embedded: dict[str, bytes],
) -> None:
    try:
        with tarfile.open(path, mode="r:*") as archive:
            for member in archive:
                member_label = f"{label}:{member.name}"
                scan_name(member_label, member.name, needles, matches)
                if not member.isfile():
                    continue
                stream = archive.extractfile(member)
                if stream is None:
                    fail(f"cannot read archive member {member_label}")
                blob = allowed_embedded.get(Path(member.name).name)
                if blob is not None:
                    data = stream.read()
                    if blob not in data:
                        fail(
                            f"{member_label} does not contain the approved embedded resource "
                            f"byte-for-byte"
                        )
                    data = data.replace(blob, b"\0" * len(blob))
                    scan_stream(io.BytesIO(data), member_label, needles, max_needle, matches)
                else:
                    scan_stream(stream, member_label, needles, max_needle, matches)
    except (tarfile.TarError, OSError, EOFError) as error:
        fail(f"cannot read archive {label}: {error}")


def scan_path(
    path: Path,
    label: str,
    needles: list[tuple[bytes, str]],
    max_needle: int,
    matches: list[tuple[str, str]],
    scanned: list[int],
    allowed_embedded: dict[str, bytes],
) -> None:
    if path.is_symlink():
        return
    name = path.name
    if name.endswith(".tar.gz") or name.endswith(".tgz") or name.endswith(".tar"):
        scanned[0] += 1
        scan_archive(path, label, needles, max_needle, matches, allowed_embedded)
        return
    blob = allowed_embedded.get(name)
    if blob is not None:
        try:
            data = path.read_bytes()
        except OSError as error:
            fail(f"cannot read {label}: {error}")
        if blob not in data:
            fail(f"{label} does not contain the approved embedded resource byte-for-byte")
        data = data.replace(blob, b"\0" * len(blob))
        scan_stream(io.BytesIO(data), label, needles, max_needle, matches)
        scanned[0] += 1
        return
    try:
        with path.open("rb") as stream:
            scan_stream(stream, label, needles, max_needle, matches)
    except OSError as error:
        fail(f"cannot read {label}: {error}")
    scanned[0] += 1


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", action="append", required=True)
    parser.add_argument("--forbid-prefix", action="append", default=[])
    parser.add_argument(
        "--allow-embedded",
        action="append",
        default=[],
        metavar="NAME=BLOB",
        help="allow private strings inside an exact copy of BLOB embedded in NAME",
    )
    args = parser.parse_args()

    allowed_embedded: dict[str, bytes] = {}
    for spec in args.allow_embedded:
        name, separator, blob_path = spec.partition("=")
        if not separator or not name or not blob_path:
            fail(f"invalid --allow-embedded value: {spec}")
        try:
            blob = Path(blob_path).read_bytes()
        except OSError as error:
            fail(f"cannot read allowed embedded resource {blob_path}: {error}")
        if not blob:
            fail(f"allowed embedded resource is empty: {blob_path}")
        allowed_embedded[name] = blob

    prefixes = collect_prefixes(args.forbid_prefix)
    if not prefixes:
        fail("no private path prefixes were configured or derived from the environment")
    needles = build_needles(prefixes)
    max_needle = max(len(encoded) for encoded, _ in needles)
    matches: list[tuple[str, str]] = []
    scanned = [0]

    for raw_root in args.root:
        root = Path(raw_root)
        if not root.exists() and not root.is_symlink():
            fail(f"scan root is missing: {raw_root}")
        if root.is_symlink():
            continue
        if root.is_file():
            scan_path(
                root, str(root), needles, max_needle, matches, scanned, allowed_embedded
            )
            continue
        for directory, dirnames, filenames in os.walk(root):
            dirnames.sort()
            filenames.sort()
            for filename in filenames:
                path = Path(directory) / filename
                try:
                    label = str(path.relative_to(root))
                except ValueError:
                    label = str(path)
                scan_path(
                    path, label, needles, max_needle, matches, scanned, allowed_embedded
                )

    if matches:
        for label, prefix in matches:
            print(
                f"check-private-paths: {label} embeds private path prefix {prefix!r}",
                file=sys.stderr,
            )
        print(
            f"check-private-paths: {len(matches)} file(s) embed private build paths",
            file=sys.stderr,
        )
        return 1
    print(f"check-private-paths: scanned {scanned[0]} files; no private paths found")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
