#!/usr/bin/env python3
"""Check the documentation spine.

Fails when an entry document has a broken local link, when rook/docs has an unlisted document,
when an ADR is missing from the SDK canon, when a budget is exceeded, or when entry docs carry
release archaeology. Run from verify.sh; supports the same --root as the other conductor checks.
"""

from __future__ import annotations

import argparse
import re
import sys
from pathlib import Path

LINK = re.compile(r"\[[^\]]*\]\(([^)\s]+)")
FENCE = re.compile(r"^\s*```")
HISTORY = re.compile(r"1\.0\.0")

ENTRY_DOCS = [
    "README.md",
    "docs-map.md",
    "rook/README.md",
    "rook/STATUS.md",
    "rook/docs/vision.md",
    "org-profile/profile/README.md",
]

BUDGETS = {
    "README.md": 90,
    "docs-map.md": 100,
    "rook/README.md": 160,
    "rook/STATUS.md": 80,
    "rook/docs/README.md": 160,
    "rook-core/README.md": 100,
    "rook-games/README.md": 120,
    "org-profile/profile/README.md": 80,
}

LINK_ROOTS = [
    "README.md",
    "docs-map.md",
    "rook/README.md",
    "rook/STATUS.md",
    "rook/workspace/README.md",
    "rook/docs/*.md",
    "rook-core/README.md",
    "rook-core/docs/*.md",
    "rook-games/README.md",
    "rook-games/docs/*.md",
    "rook-modules/README.md",
    "rook-modules/docs/*.md",
    "rook-devkit/README.md",
    "rook-devkit/docs/*.md",
    "rook-registry/README.md",
    "rook-registry/RELEASING.md",
    "rook-registry/docs/*.md",
    "org-profile/profile/README.md",
]


def unquote(target: str) -> str:
    target = target.strip()
    if target.startswith("<") and target.endswith(">"):
        target = target[1:-1]
    return target


def local_target(raw: str) -> str | None:
    target = unquote(raw)
    if not target or target.startswith(("#", "http://", "https://", "mailto:", "local://")):
        return None
    target = target.split("#", 1)[0].split("?", 1)[0]
    if not target or target.startswith("/") or any(ch in target for ch in "<>{}*"):
        return None
    return target


def markdown_files(root: Path) -> list[Path]:
    files: set[Path] = set()
    for pattern in LINK_ROOTS:
        files.update(root.glob(pattern))
    return sorted(files)


def check_links(root: Path, failures: list[str]) -> None:
    for path in markdown_files(root):
        in_fence = False
        for number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
            if FENCE.match(line):
                in_fence = not in_fence
                continue
            if in_fence:
                continue
            for raw in LINK.findall(line):
                target = local_target(raw)
                if target is None:
                    continue
                resolved = (path.parent / target).resolve()
                if not resolved.exists():
                    rel = path.relative_to(root)
                    failures.append(f"{rel}:{number}: missing link target {target}")


def check_index(root: Path, failures: list[str]) -> None:
    index = root / "rook/docs/README.md"
    if not index.exists():
        failures.append("rook/docs/README.md is missing")
        return
    text = index.read_text(encoding="utf-8")
    for path in sorted((root / "rook/docs").glob("*.md")):
        if path.name == "README.md":
            continue
        if path.name not in text:
            failures.append(f"rook/docs/{path.name} is not listed in rook/docs/README.md")


def check_adrs(root: Path, failures: list[str]) -> None:
    canon = root / "rook-core/docs/canon.md"
    if not canon.exists():
        failures.append("rook-core/docs/canon.md is missing")
        return
    text = canon.read_text(encoding="utf-8")
    for path in sorted((root / "rook-core/docs/adr").glob("*.md")):
        if path.name not in text:
            failures.append(f"rook-core/docs/adr/{path.name} is not linked from canon.md")


def check_budgets(root: Path, failures: list[str]) -> None:
    for rel, limit in BUDGETS.items():
        path = root / rel
        if not path.exists():
            continue
        lines = len(path.read_text(encoding="utf-8").splitlines())
        if lines > limit:
            failures.append(f"{rel}: {lines} lines, budget {limit}")


def check_history(root: Path, failures: list[str]) -> None:
    for rel in ENTRY_DOCS:
        path = root / rel
        if path.exists() and HISTORY.search(path.read_text(encoding="utf-8")):
            failures.append(f"{rel}: release archaeology; move history out of the entry document")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", default=str(Path(__file__).resolve().parents[2]))
    args = parser.parse_args()
    root = Path(args.root).resolve()

    failures: list[str] = []
    check_links(root, failures)
    check_index(root, failures)
    check_adrs(root, failures)
    check_budgets(root, failures)
    check_history(root, failures)

    if failures:
        print("DOCS CHECK FAILED")
        for failure in failures:
            print(f"  {failure}")
        return 1

    print(f"DOCS GREEN - {len(markdown_files(root))} documents checked")
    return 0


if __name__ == "__main__":
    sys.exit(main())
