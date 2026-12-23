#!/usr/bin/env python3
"""Friction register: compact entries plus a generated index.

An entry is one Markdown file in ledger/. Metadata and body sections are flat bold list
fields; several fields may share a line separated by ' · '. The checker needs only the
standard library.
"""

from __future__ import annotations

import argparse
import datetime as dt
import json
import re
import sys
from dataclasses import dataclass, field
from pathlib import Path

STATUSES = ("open", "fixed", "accepted")
SEVERITIES = ("p0", "p1", "p2")
AREA_ROOTS = {
    "launcher",
    "contracts",
    "sdk",
    "module",
    "game",
    "conductor",
    "upstream",
    "tooling",
    "docs",
}
GUARD_KINDS = ("test", "gate", "contract", "adr", "check")
LEDGER_REPO = "rook"
REPORTS = (
    ("reports/platform-generations.md", "Platform generations", "the dated shifts behind the register"),
    ("reports/ss14-integration-2026-12-05.md", "SS14 integration", "the first full game module"),
    ("reports/hytale-integration-2026-12-04.md", "Hytale integration", "the module-era seams"),
)

HEADING_RE = re.compile(r"^#\s+(FR-(\d{4})):\s+(.+?)\s*$")
SECTION_RE = re.compile(r"^##\s+(.+?)\s*$")
FILENAME_RE = re.compile(r"^(FR-(\d{4}))-([a-z0-9][a-z0-9-]*)\.md$")
DATE_RE = re.compile(r"^\d{4}-\d{2}-\d{2}$")
GUARD_RE = re.compile(r"^(test|gate|contract|adr|check):\s+(\S+)$")
COMMIT_RE = re.compile(r"^([A-Za-z0-9._/-]+)@([0-9a-f]{7,40})$")
AREA_RE = re.compile(r"^[a-z0-9-]+(?:/[a-z0-9-]+)?$")
SLUG_RE = re.compile(r"[^a-z0-9]+")
BACKTICK_RE = re.compile(r"`([^`]+)`")
INLINE_MARKER_RE = re.compile(r"\*\*([A-Za-z][A-Za-z ]*):\*\*")
PATH_SUFFIX_RE = re.compile(
    r"\.(?:cs|csproj|fsproj|md|sh|py|json|ya?ml|props|targets|ps1|txt|slnx?)$",
    re.IGNORECASE,
)
PATH_PREFIXES = (
    "rook/",
    "rook-core/",
    "rook-games/",
    "rook-modules/",
    "rook-registry/",
    "rook-devkit/",
    "reports/",
    "src/",
    "docs/",
    "scripts/",
    "libs/",
    "modules/",
    "tests/",
)
META_FIELDS = ("Status", "Severity", "Area", "Found", "Fixed", "Guard", "Commit", "Source")
SECTION_NAMES = ("Symptom", "Cause", "Resolution", "Prevention", "Next", "Decision")
# Existing entries outside the current cleanup still cite pre-refactor paths. Accept a missing path
# only when this explicit mapping names an existing replacement; report those entries to their
# owners instead of rewriting them from another change.
LEGACY_SOURCE_PATHS = {
    "rook/src/Re.Application/PlayStatsService.cs": "rook/src/Re.Application/Play/PlayStatsService.cs",
    "rook/src/Re.GameKit/Artifacts/ArtifactSource.cs": "rook/src/Re.GameKit/ArtifactSource.cs",
    "rook/src/Re.Module.Analyzers/build/Re.Module.Analyzers.targets": "rook/src/Re.Module.Analyzers/Re.Module.Analyzers.targets",
    "rook-modules/modules/Re.Module.Recipes/GamePack.cs": "rook-modules/libs/Re.GameFamilies.Recipes/GamePack.cs",
}


def looks_like_source_path(token: str) -> bool:
    if "/" not in token or token.startswith(("/", "~")):
        return False
    if token.startswith(("http://", "https://", "local://", "mailto:")):
        return False
    if any(ch in token for ch in " \t<>$*?{}|"):
        return False
    if ".." in Path(token).parts or ":" in token:
        return False
    if PATH_SUFFIX_RE.search(token):
        return True
    return token.startswith(PATH_PREFIXES)


def source_path_exists(token: str, root: Path, repos: dict[str, tuple[str, str]]) -> bool:
    candidates = [root / token, ledger_dir(root) / token]
    candidates.extend(root / repo_path / token for repo_path in repos)
    return any(candidate.is_file() or candidate.is_dir() for candidate in candidates)


def legacy_source_path_exists(token: str, root: Path) -> bool:
    replacement = LEGACY_SOURCE_PATHS.get(token)
    return replacement is not None and (root / replacement).is_file()


@dataclass
class Entry:
    id: str
    number: int
    slug: str
    title: str
    filename: str
    fields: dict[str, str] = field(default_factory=dict)
    guards: list[str] = field(default_factory=list)
    commits: list[str] = field(default_factory=list)
    sections: dict[str, str] = field(default_factory=dict)

    @property
    def status(self) -> str:
        return self.fields.get("Status", "")

    @property
    def severity(self) -> str:
        return self.fields.get("Severity", "")

    @property
    def area(self) -> str:
        return self.fields.get("Area", "")


def default_root() -> Path:
    return Path(__file__).resolve().parents[3]


def ledger_dir(root: Path) -> Path:
    return root / "rook" / "workspace" / "friction"


def load_repos(root: Path) -> dict[str, tuple[str, str]]:
    manifest_path = root / "rook" / "workspace" / "workspace.json"
    if not manifest_path.is_file():
        raise SystemExit(f"friction: no workspace manifest at {manifest_path}")
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    repos: dict[str, tuple[str, str]] = {}
    for name, spec in manifest.get("repos", {}).items():
        repos[spec["path"]] = (name, spec["url"])
    for name, spec in manifest.get("externalRepos", {}).items():
        repos[spec["path"]] = (name, spec["url"])
    return repos


def repo_for(path: str, repos: dict[str, tuple[str, str]]) -> tuple[str, str, str] | None:
    best: tuple[str, str, str] | None = None
    for prefix, (name, url) in repos.items():
        if path == prefix or path.startswith(prefix + "/"):
            if best is None or len(prefix) > len(best[0]):
                best = (prefix, name, url)
    return best


def guard_url(path: str, repos: dict[str, tuple[str, str]], base: str) -> str:
    found = repo_for(path, repos)
    if found is None:
        return path
    prefix, name, url = found
    rest = path[len(prefix) :].lstrip("/")
    if name == LEDGER_REPO:
        return f"{base}/{rest}" if rest else base
    return url.removesuffix(".git").rstrip("/") + "/blob/main/" + rest


def commit_url(repository: str, sha: str, repos: dict[str, tuple[str, str]]) -> str:
    for name, url in repos.values():
        if name == repository:
            return url.removesuffix(".git").rstrip("/") + "/commit/" + sha
    return ""


def one_line(text: str) -> str:
    paragraph = text.strip().split("\n\n")[0]
    return " ".join(paragraph.split())


def summary(text: str, limit: int = 180) -> str:
    paragraph = one_line(text)
    end = paragraph.find(". ")
    if end != -1:
        paragraph = paragraph[: end + 1]
    if len(paragraph) > limit:
        paragraph = paragraph[:limit].rstrip() + "…"
    return paragraph


def table_cell(text: str) -> str:
    return text.replace("|", r"\|")


def parse_entry(path: Path, rel: str, errors: list[str]) -> Entry | None:
    text = path.read_text(encoding="utf-8")
    lines = text.splitlines()
    first = next((i for i, line in enumerate(lines) if line.strip()), None)
    if first is None:
        errors.append(f"{rel}: empty file")
        return None
    heading = HEADING_RE.match(lines[first].strip())
    if not heading:
        errors.append(f"{rel}:{first + 1}: first line must be '# FR-NNNN: title'")
        return None

    entry_id, number, title = heading.group(1), int(heading.group(2)), heading.group(3)
    fields: dict[str, str] = {}
    guards: list[str] = []
    commits: list[str] = []
    sections: dict[str, list[str]] = {}
    current: str | None = None
    in_sections = False

    for lineno, line in enumerate(lines[first + 1 :], start=first + 2):
        stripped = line.strip()
        if not stripped:
            if in_sections and current is not None:
                sections[current].append("")
            continue
        section = SECTION_RE.match(stripped)
        if section:
            in_sections = True
            current = section.group(1)
            if current in sections:
                errors.append(f"{rel}:{lineno}: duplicate section '## {current}'")
            sections.setdefault(current, [])
            continue
        if in_sections:
            sections[current].append(line)
            continue
        if not stripped.startswith("- **"):
            errors.append(f"{rel}:{lineno}: lines outside a section must be '- **Key:** value'")
            continue
        rest = stripped[2:].strip()
        markers = list(INLINE_MARKER_RE.finditer(rest))
        if not markers or markers[0].start() != 0:
            errors.append(f"{rel}:{lineno}: malformed field line: {stripped}")
            continue
        for index, marker in enumerate(markers):
            key = marker.group(1)
            end = markers[index + 1].start() if index + 1 < len(markers) else len(rest)
            value = rest[marker.end() : end].strip()
            if value.endswith("·"):
                value = value[:-1].rstrip()
            if key in META_FIELDS:
                if key == "Guard":
                    guards.append(value)
                elif key == "Commit":
                    commits.append(value)
                elif key in fields:
                    errors.append(f"{rel}:{lineno}: duplicate field '{key}'")
                else:
                    fields[key] = value
            elif key in SECTION_NAMES:
                if key in sections:
                    errors.append(f"{rel}:{lineno}: duplicate section '{key}'")
                sections[key] = [value]
            else:
                errors.append(f"{rel}:{lineno}: unknown field: **{key}:**")

    filename = path.name
    name_match = FILENAME_RE.match(filename)
    if not name_match:
        errors.append(f"{rel}: file name must be 'FR-NNNN-slug.md'")
        slug = ""
    else:
        slug = name_match.group(3)
        if name_match.group(1) != entry_id:
            errors.append(
                f"{rel}: file name id {name_match.group(1)} does not match heading {entry_id}"
            )

    return Entry(
        id=entry_id,
        number=number,
        slug=slug,
        title=title,
        filename=filename,
        fields=fields,
        guards=guards,
        commits=commits,
        sections={key: "\n".join(value).strip() for key, value in sections.items()},
    )


def validate_entry(
    entry: Entry,
    rel: str,
    root: Path,
    repos: dict[str, tuple[str, str]],
    errors: list[str],
) -> None:
    for key in ("Status", "Severity", "Area", "Found", "Source"):
        if not entry.fields.get(key):
            errors.append(f"{rel}: missing field '{key}'")
    source = entry.fields.get("Source", "")
    if source and "`" not in source and "http" not in source and "no public issue" not in source:
        errors.append(
            f"{rel}: Source must name a backticked path or URL, or say 'no public issue'"
        )
    for token in BACKTICK_RE.findall(source):
        if not looks_like_source_path(token):
            continue
        if source_path_exists(token, root, repos) or legacy_source_path_exists(token, root):
            continue
        errors.append(f"{rel}: Source path does not exist: '{token}'")
    if "TODO" in rel:
        errors.append(f"{rel}: unfinished template")
    for key, value in entry.fields.items():
        if "TODO" in value:
            errors.append(f"{rel}: unfinished value in '{key}'")
    for name, value in entry.sections.items():
        if not value:
            errors.append(f"{rel}: empty section '{name}'")
        elif "TODO" in value:
            errors.append(f"{rel}: unfinished section '{name}'")

    status = entry.status
    if status and status not in STATUSES:
        errors.append(f"{rel}: Status must be one of {', '.join(STATUSES)}, got '{status}'")
    severity = entry.severity
    if severity and severity not in SEVERITIES:
        errors.append(f"{rel}: Severity must be one of {', '.join(SEVERITIES)}, got '{severity}'")

    area = entry.area
    if area:
        if not AREA_RE.match(area):
            errors.append(f"{rel}: Area must be 'root' or 'root/leaf', got '{area}'")
        elif area.split("/")[0] not in AREA_ROOTS:
            errors.append(
                f"{rel}: Area root must be one of {', '.join(sorted(AREA_ROOTS))}, got '{area}'"
            )

    for key in ("Found", "Fixed"):
        value = entry.fields.get(key)
        if not value:
            continue
        if not DATE_RE.match(value):
            errors.append(f"{rel}: {key} must be YYYY-MM-DD, got '{value}'")
            continue
        try:
            dt.date.fromisoformat(value)
        except ValueError:
            errors.append(f"{rel}: {key} is not a real date: '{value}'")

    found = entry.fields.get("Found", "")
    fixed = entry.fields.get("Fixed", "")
    if found and fixed and DATE_RE.match(found) and DATE_RE.match(fixed) and fixed < found:
        errors.append(f"{rel}: Fixed {fixed} is before Found {found}")

    required_sections = ["Symptom", "Cause"]
    if status == "fixed":
        required_sections += ["Resolution", "Prevention"]
        if not fixed:
            errors.append(f"{rel}: fixed entry needs a 'Fixed' date")
    elif status == "open":
        required_sections += ["Next"]
        if fixed:
            errors.append(f"{rel}: open entry must not carry a 'Fixed' date")
    elif status == "accepted":
        required_sections += ["Decision"]
        if fixed:
            errors.append(f"{rel}: accepted entry must not carry a 'Fixed' date")
    for name in required_sections:
        if name not in entry.sections:
            errors.append(f"{rel}: missing section '{name}'")

    if status == "fixed" and not entry.guards:
        errors.append(
            f"{rel}: fixed entry needs at least one 'Guard' — the mechanism that prevents recurrence"
        )

    for raw in entry.commits:
        match = COMMIT_RE.match(raw)
        if not match:
            errors.append(f"{rel}: Commit must be '<repository>@<sha>', got '{raw}'")
            continue
        repository = match.group(1)
        if repository not in {name for name, _ in repos.values()}:
            errors.append(f"{rel}: Commit repository '{repository}' is not in workspace.json")

    for raw in entry.guards:
        match = GUARD_RE.match(raw)
        if not match:
            errors.append(
                f"{rel}: Guard must be '<kind>: <workspace path>', kinds {', '.join(GUARD_KINDS)}; got '{raw}'"
            )
            continue
        path = match.group(2)
        if path.startswith("/") or ".." in Path(path).parts:
            errors.append(f"{rel}: guard path must be workspace-relative: '{path}'")
            continue
        if repo_for(path, repos) is None:
            errors.append(f"{rel}: guard '{path}' is outside the managed repositories")
        if not (root / path).is_file():
            errors.append(f"{rel}: guard path does not exist: '{path}'")


def load_entries(
    root: Path, repos: dict[str, tuple[str, str]]
) -> tuple[list[Entry], list[str]]:
    directory = ledger_dir(root) / "ledger"
    if not directory.is_dir():
        return [], [f"no ledger directory at {directory}"]
    errors: list[str] = []
    entries: list[Entry] = []
    seen: dict[str, str] = {}
    for path in sorted(directory.glob("*.md")):
        rel = str(path.relative_to(root))
        entry = parse_entry(path, rel, errors)
        if entry is None:
            continue
        validate_entry(entry, rel, root, repos, errors)
        if entry.id in seen:
            errors.append(f"{rel}: duplicate id {entry.id}, already in {seen[entry.id]}")
        else:
            seen[entry.id] = rel
        entries.append(entry)
    if not entries and not errors:
        errors.append("the ledger is empty")
    return entries, errors


def render_index(entries: list[Entry], repos: dict[str, tuple[str, str]]) -> str:
    base = "../.."
    fixed = sorted(
        (entry for entry in entries if entry.status == "fixed"),
        key=lambda entry: (entry.fields.get("Fixed", ""), entry.number),
        reverse=True,
    )
    open_entries = sorted(
        (entry for entry in entries if entry.status == "open"),
        key=lambda entry: (entry.severity, entry.number),
    )
    accepted = sorted(
        (entry for entry in entries if entry.status == "accepted"),
        key=lambda entry: (entry.severity, entry.number),
    )
    guard_refs = sum(len(entry.guards) for entry in entries)
    distinct_guards = len({guard for entry in entries for guard in entry.guards})

    def entry_link(entry: Entry) -> str:
        return f"[{entry.id}](ledger/{entry.filename})"

    def commit_links(entry: Entry) -> str:
        cells = []
        for raw in entry.commits:
            match = COMMIT_RE.match(raw)
            if not match:
                continue
            repository, sha = match.group(1), match.group(2)
            cells.append(f"[{sha}]({commit_url(repository, sha, repos)})")
        return " ".join(cells)

    lines = [
        "# Friction register",
        "",
        "<!-- Generated by workspace/friction/friction.py render. Edit ledger entries, not this file. -->",
        "",
        f"{len(entries)} entries: {len(fixed)} fixed, {len(open_entries)} open, {len(accepted)} accepted; "
        f"{guard_refs} guard references ({distinct_guards} distinct guards).",
        "",
        "## Numbers",
        "",
        "| Measure | Value |",
        "|---|---:|",
        f"| Entries | {len(entries)} |",
        f"| Fixed | {len(fixed)} |",
        f"| Open | {len(open_entries)} |",
        f"| Accepted | {len(accepted)} |",
        f"| Open P0 | {sum(1 for entry in open_entries if entry.severity == 'p0')} |",
        f"| Open P1 | {sum(1 for entry in open_entries if entry.severity == 'p1')} |",
        f"| Guard references | {guard_refs} |",
        f"| Distinct guards | {distinct_guards} |",
        "",
        "## Open",
        "",
    ]
    if open_entries:
        lines += [
            "| ID | Severity | Area | Title | Next |",
            "|---|---|---|---|---|",
        ]
        for entry in open_entries:
            lines.append(
                f"| {entry_link(entry)} | {entry.severity} | {entry.area} | "
                f"{table_cell(entry.title)} | {table_cell(summary(entry.sections.get('Next', '')))} |"
            )
    else:
        lines.append("No open entries.")

    if accepted:
        lines += [
            "",
            "## Accepted",
            "",
            "| ID | Severity | Area | Title | Decision |",
            "|---|---|---|---|---|",
        ]
        for entry in accepted:
            lines.append(
                f"| {entry_link(entry)} | {entry.severity} | {entry.area} | "
                f"{table_cell(entry.title)} | "
                f"{table_cell(summary(entry.sections.get('Decision', ''), 120))} |"
            )

    lines += [
        "",
        "## Fixed",
        "",
        "Entries are grouped by area. Each entry links to its ledger record with severity, fixed date",
        "and commit evidence; guard paths live in the ledger and shared guards are linked below.",
        "",
        "| Area | Entries |",
        "|---|---|",
    ]
    groups: dict[str, list[Entry]] = {}
    for entry in fixed:
        groups.setdefault(entry.area, []).append(entry)
    for area, group in sorted(
        groups.items(),
        key=lambda item: (max(entry.fields.get("Fixed", "") for entry in item[1]), item[0]),
        reverse=True,
    ):
        cells = []
        for entry in sorted(group, key=lambda entry: entry.number):
            label = (
                f"{entry_link(entry)} ({entry.severity}, {entry.fields.get('Fixed', '')}) "
                f"{table_cell(entry.title)}"
            )
            commits = commit_links(entry)
            if commits:
                label += f" — {commits}"
            cells.append(label)
        lines.append(f"| {area} | {'; '.join(cells)} |")

    roots: dict[str, list[Entry]] = {}
    for entry in entries:
        roots.setdefault(entry.area.split("/")[0], []).append(entry)
    lines += [
        "",
        "## Areas",
        "",
        "| Root | Entries | Fixed | Open | Accepted |",
        "|---|---:|---:|---:|---:|",
    ]
    for root, group in sorted(roots.items(), key=lambda item: (-len(item[1]), item[0])):
        lines.append(
            f"| {root} | {len(group)} | "
            f"{sum(1 for entry in group if entry.status == 'fixed')} | "
            f"{sum(1 for entry in group if entry.status == 'open')} | "
            f"{sum(1 for entry in group if entry.status == 'accepted')} |"
        )

    mechanisms: dict[str, list[str]] = {}
    for entry in entries:
        for guard in entry.guards:
            mechanisms.setdefault(guard, []).append(entry.id)
    shared = {guard: ids for guard, ids in mechanisms.items() if len(ids) > 1}
    single = sum(1 for ids in mechanisms.values() if len(ids) == 1)
    lines += [
        "",
        "## Shared guards",
        "",
        "| Guard | Kind | Protects |",
        "|---|---|---|",
    ]
    filename_by_id = {entry.id: entry.filename for entry in entries}
    for guard, ids in sorted(shared.items(), key=lambda item: (-len(item[1]), item[0])):
        match = GUARD_RE.match(guard)
        kind, path = (match.group(1), match.group(2)) if match else ("?", guard)
        url = guard_url(path, repos, base)
        linked = ", ".join(
            f"[{entry_id}](ledger/{filename_by_id[entry_id]})" for entry_id in ids
        )
        lines.append(f"| [`{table_cell(path)}`]({url}) | {kind} | {linked} |")
    lines += [
        "",
        f"{single} single-entry guards are recorded in their ledger entries.",
        "",
        "## Reports",
        "",
    ]
    for path, title, description in REPORTS:
        lines.append(f"- [{title}]({path}) — {description}.")

    return "\n".join(lines) + "\n"


def command_check(root: Path, quiet: bool) -> int:
    repos = load_repos(root)
    entries, errors = load_entries(root, repos)
    for report, _, _ in REPORTS:
        if not (ledger_dir(root) / report).is_file():
            errors.append(f"missing report {report}")
    index_path = ledger_dir(root) / "INDEX.md"
    if entries:
        rendered = render_index(entries, repos)
        current = index_path.read_text(encoding="utf-8") if index_path.is_file() else ""
        if current != rendered:
            errors.append(
                f"{index_path.relative_to(root)} is stale; run "
                "rook/workspace/friction/friction.py render"
            )
    if errors:
        for error in errors:
            print(f"friction: {error}", file=sys.stderr)
        return 1
    fixed = sum(1 for entry in entries if entry.status == "fixed")
    open_count = sum(1 for entry in entries if entry.status == "open")
    accepted = sum(1 for entry in entries if entry.status == "accepted")
    guard_refs = sum(len(entry.guards) for entry in entries)
    distinct = len({guard for entry in entries for guard in entry.guards})
    if not quiet:
        print(
            f"friction: {len(entries)} entries, {fixed} fixed, {open_count} open, "
            f"{accepted} accepted, {guard_refs} guard references ({distinct} distinct); "
            "index current"
        )
    return 0


def command_render(root: Path) -> int:
    repos = load_repos(root)
    entries, errors = load_entries(root, repos)
    if errors:
        for error in errors:
            print(f"friction: {error}", file=sys.stderr)
        return 1
    index_path = ledger_dir(root) / "INDEX.md"
    rendered = render_index(entries, repos)
    if not index_path.is_file() or index_path.read_text(encoding="utf-8") != rendered:
        index_path.write_text(rendered, encoding="utf-8")
        print(f"friction: wrote {index_path.relative_to(root)}")
    else:
        print(f"friction: {index_path.relative_to(root)} is current")
    return 0


def command_new(root: Path, title: str, severity: str, area: str) -> int:
    top = area.split("/")[0]
    if top not in AREA_ROOTS or not AREA_RE.match(area):
        print(
            f"friction: Area root must be one of {', '.join(sorted(AREA_ROOTS))}, got '{area}'",
            file=sys.stderr,
        )
        return 1
    directory = ledger_dir(root) / "ledger"
    directory.mkdir(parents=True, exist_ok=True)
    numbers = [
        int(match.group(1))
        for path in directory.glob("FR-*.md")
        if (match := re.match(r"^FR-(\d{4})-", path.name))
    ]
    number = max(numbers, default=0) + 1
    slug = SLUG_RE.sub("-", title.lower()).strip("-")[:60].rstrip("-") or "friction"
    path = directory / f"FR-{number:04d}-{slug}.md"
    if path.exists():
        print(f"friction: {path} already exists", file=sys.stderr)
        return 1
    today = dt.date.today().isoformat()
    path.write_text(
        f"""# FR-{number:04d}: {title}
- **Status:** open · **Severity:** {severity} · **Area:** {area} · **Found:** {today}
- **Source:** TODO: link the report, issue or session
- **Symptom:** TODO
- **Cause:** TODO
- **Next:** TODO
""",
        encoding="utf-8",
    )
    print(path.relative_to(root))
    print("friction: fill every TODO, add the guards when it closes, then run render")
    return 0


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="Friction register checker and index renderer.")
    sub = parser.add_subparsers(dest="command", required=True)

    for name in ("check", "render"):
        command = sub.add_parser(name)
        command.add_argument("--root", type=Path, default=None)
        if name == "check":
            command.add_argument("--quiet", action="store_true")

    new = sub.add_parser("new")
    new.add_argument("--root", type=Path, default=None)
    new.add_argument("--title", required=True)
    new.add_argument("--severity", choices=SEVERITIES, required=True)
    new.add_argument("--area", required=True)

    args = parser.parse_args(argv)
    root = (args.root or default_root()).resolve()
    if not (root / "rook" / "workspace" / "workspace.json").is_file():
        print(f"friction: {root} is not a Rook workspace", file=sys.stderr)
        return 1
    if args.command == "check":
        return command_check(root, args.quiet)
    if args.command == "render":
        return command_render(root)
    return command_new(root, args.title, args.severity, args.area)


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
