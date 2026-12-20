#!/usr/bin/env python3
"""Validate a destructive output path before a release builder removes or writes it.

The helper canonicalizes the output path and rejects paths that could destroy source checkouts,
the caller's working directory, the home or temp root, filesystem root, or any supplied key or
input file/directory (in either ancestor direction). On success it prints the canonical output
path; every rejection exits non-zero without touching the filesystem.
"""

from __future__ import annotations

import argparse
import os
import sys
from pathlib import Path


def canonical(value: str) -> Path:
    return Path(os.path.realpath(os.path.abspath(value)))


def same_or_ancestor(candidate: Path, target: Path) -> bool:
    return candidate == target or candidate in target.parents


def fail(label: str, message: str) -> None:
    print(f"{label}: {message}", file=sys.stderr)
    raise SystemExit(1)


def main() -> int:
    parser = argparse.ArgumentParser(add_help=False)
    parser.add_argument("--label", required=True)
    parser.add_argument("--output", required=True)
    parser.add_argument("--cwd", required=True)
    parser.add_argument("--protect", action="append", default=[])
    parser.add_argument("--input", action="append", default=[])
    try:
        args = parser.parse_args()
    except SystemExit:
        print("path-safety: invalid arguments", file=sys.stderr)
        return 2

    label = args.label
    raw_output = args.output.strip()
    if not raw_output:
        fail(label, "output path cannot be empty")
    raw_path = Path(raw_output)
    if raw_path.is_symlink():
        fail(label, f"output path '{raw_output}' must not be a symlink")
    output = canonical(raw_output)
    if output == Path("/"):
        fail(label, "output path must not be the filesystem root")
    try:
        exists = output.exists()
    except OSError as error:
        fail(label, f"output path '{output}' could not be checked: {error}")
    if exists and not output.is_dir():
        fail(label, f"output path '{output}' exists and is not a directory")

    protected: list[Path] = [canonical(args.cwd), Path("/")]
    home = os.environ.get("HOME")
    if home:
        protected.append(canonical(home))
    # Scripts use ${TMPDIR:-/tmp}, so the default temp roots are protected even when TMPDIR is
    # unset; also treat the common alternative temp root as protected.
    for temp_root in (os.environ.get("TMPDIR") or "/tmp", "/tmp", "/var/tmp"):
        protected.append(canonical(temp_root))
    for value in args.protect:
        if value:
            protected.append(canonical(value))
    for path in protected:
        if same_or_ancestor(output, path):
            fail(
                label,
                f"output path '{output}' must not equal or be an ancestor of protected path '{path}'",
            )

    for value in args.input:
        if not value:
            continue
        input_path = canonical(value)
        if same_or_ancestor(output, input_path) or same_or_ancestor(input_path, output):
            fail(
                label,
                f"output path '{output}' overlaps key or input path '{input_path}'",
            )

    print(output)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
