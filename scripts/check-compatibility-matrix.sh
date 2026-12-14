#!/usr/bin/env bash
# Proves the host/module compatibility matrix is the contract it claims to be. The matrix below
# docs/compatibility-matrix.md carries one marked row per source constant; this script reads the
# C# constants and the marker values, validates the checked-in sample manifests against the same
# limits, and then deliberately mutates a temporary copy of the matrix and constant table to prove
# drift is caught. No network and no external validator: only python3's standard library.
#
# Usage: scripts/check-compatibility-matrix.sh
set -euo pipefail

cd "$(dirname "$0")/.."

python3 - "$@" <<'PY'
import json
import re
import sys
from pathlib import Path

root = Path.cwd()
document = root / "docs" / "compatibility-matrix.md"
failures: list[str] = []


def fail(message: str) -> None:
    failures.append(message)


def source(relative: str) -> str:
    path = root / relative
    try:
        return path.read_text(encoding="utf-8")
    except FileNotFoundError:
        fail(f"{relative}: source file is missing")
        return ""


def constant(text: str, pattern: str, label: str, fallback: str | None = None) -> str | None:
    match = re.search(pattern, text)
    if match is None:
        fail(f"source: cannot read {label}")
        return fallback
    return match.group(1)


contract = source("src/Re.Module.Contracts/ModuleContracts.cs")
manifest = source("src/Re.Modules/ModuleManifest.cs")
template = source("src/Re.Modules/ModuleTemplate.cs")
trust = source("src/Re.Modules/ModuleTrust.cs")
abi = source("src/Re.Modules/ModuleAbi.cs")


def trust_modes(text: str) -> str | None:
    match = re.search(r"public enum ModuleTrustMode\s*\{(.*?)\n\}", text, re.S)
    if match is None:
        fail("source: cannot read ModuleTrustMode members")
        return None
    body = re.sub(r"///.*", "", match.group(1))
    names = re.findall(r"\b([A-Z][A-Za-z0-9]*)\b", body)
    return ",".join(name.lower() for name in names) if names else None


expected: dict[str, str | None] = {
    "module.contract": constant(
        contract, r"public const int Version = (\d+);", "ModuleContract.Version"),
    "module.contract-assembly": constant(
        abi, r'public const string ContractAssembly = "([^"]+)";',
        "ModuleAbi.ContractAssembly"),
    "module.contract-stamp": constant(
        contract,
        r"\[AttributeUsage\(AttributeTargets\.Assembly\)\]\s*"
        r"public sealed class (\w+?)(?:Attribute)?\(",
        "LauncherModuleContractAttribute"),
    "manifest.file": constant(
        manifest, r'public const string FileName = "([^"]+)";', "ModuleManifest.FileName"),
    "manifest.schema.current": constant(
        manifest, r"public const int CurrentSchemaVersion = (\d+);",
        "ModuleManifest.CurrentSchemaVersion"),
    "manifest.schema.minimum": constant(
        manifest, r"public const int MinimumSchemaVersion = (\d+);",
        "ModuleManifest.MinimumSchemaVersion"),
    "manifest.minhostapi.default": constant(
        manifest, r"public int MinHostApi \{ get; init; \} = (\d+);",
        "ModuleManifest.MinHostApi default"),
    "template.minimum-host-api": constant(
        template, r"public const int MinimumHostApi = (\d+);", "ModuleTemplate.MinimumHostApi"),
    "sdk.package-line": constant(
        template, r'public const string DefaultContractsVersion = "([^"]+)";',
        "ModuleTemplate.DefaultContractsVersion"),
    "signature.entry-only": constant(
        trust, r"public const int EntryOnlyVersion = (\d+);",
        "ModuleSignaturePayload.EntryOnlyVersion"),
    "signature.all-files": constant(
        trust, r"public const int AllFilesVersion = (\d+);",
        "ModuleSignaturePayload.AllFilesVersion"),
    "signature.manifest-and-files": constant(
        trust, r"public const int ManifestAndFilesVersion = (\d+);",
        "ModuleSignaturePayload.ManifestAndFilesVersion"),
    "signature.dependency-graph": constant(
        trust, r"public const int DependencyGraphVersion = (\d+);",
        "ModuleSignaturePayload.DependencyGraphVersion"),
    "signature.platforms": constant(
        trust, r"public const int PlatformsVersion = (\d+);",
        "ModuleSignaturePayload.PlatformsVersion"),
    "execution.modes": ",".join(filter(None, [
        constant(manifest, r'public const string InProcess = "([^"]+)";',
                 "ModuleExecution.InProcess"),
        constant(manifest, r'public const string Isolated = "([^"]+)";',
                 "ModuleExecution.Isolated"),
    ])) or None,
    "distribution.values": ",".join(filter(None, [
        constant(manifest, r'public const string Bundled = "([^"]+)";',
                 "ModuleDistributions.Bundled"),
        constant(manifest, r'public const string Registry = "([^"]+)";',
                 "ModuleDistributions.Registry"),
    ])) or None,
    "kind.tokens": ",".join(filter(None, [
        constant(contract, r'public const string Game = "([^"]+)";', "ModuleKinds.Game"),
        constant(contract, r'public const string Extension = "([^"]+)";', "ModuleKinds.Extension"),
    ])) or None,
    "platform.tokens": ",".join(filter(None, [
        constant(manifest, r'internal const string Linux = "([^"]+)";', "ModulePlatforms.Linux"),
        constant(manifest, r'internal const string Windows = "([^"]+)";', "ModulePlatforms.Windows"),
        constant(manifest, r'internal const string MacOs = "([^"]+)";', "ModulePlatforms.MacOs"),
        constant(manifest, r'internal const string FreeBsd = "([^"]+)";', "ModulePlatforms.FreeBsd"),
        constant(manifest, r'internal const string Android = "([^"]+)";', "ModulePlatforms.Android"),
        constant(manifest, r'internal const string Ios = "([^"]+)";', "ModulePlatforms.Ios"),
    ])) or None,
    "trust.modes": trust_modes(trust),
}

lists = {
    "execution.modes",
    "distribution.values",
    "kind.tokens",
    "platform.tokens",
    "trust.modes",
}

MARKER = re.compile(r"<!--\s*check:\s*([A-Za-z0-9._-]+)=([^>]*?)\s*-->")


def normalize(key: str, value: str) -> tuple[str, ...]:
    if key in lists:
        return tuple(part.strip() for part in value.split(",") if part.strip())
    return (value.strip(),)


def check_matrix(text: str, table: dict[str, str]) -> list[str]:
    """Compare the marked doc rows with the expected table; returns named failures."""
    local: list[str] = []
    rows: dict[str, tuple[str, str, int]] = {}
    for number, line in enumerate(text.splitlines(), 1):
        for marker in MARKER.finditer(line):
            key, value = marker.group(1), marker.group(2).strip()
            if key in rows:
                local.append(
                    f"compatibility-matrix.md:{number}: row '{key}' is declared twice")
                continue
            rows[key] = (value, line, number)

    for key, want in table.items():
        if key not in rows:
            local.append(f"compatibility-matrix.md: row '{key}' is missing")
            continue
        got, line, number = rows[key]
        if normalize(key, got) != normalize(key, want):
            local.append(
                f"compatibility-matrix.md:{number}: row '{key}' says '{got}', "
                f"source says '{want}'")
            continue
        visible = line[:line.index("<!-- check:")] if "<!-- check:" in line else line
        shown = normalize(key, want)
        for value in shown:
            if f"`{value}`" not in visible:
                local.append(
                    f"compatibility-matrix.md:{number}: row '{key}' does not show "
                    f"`{value}` next to its marker")

    for key in rows:
        if key not in table:
            local.append(
                f"compatibility-matrix.md:{rows[key][2]}: row '{key}' has no source constant")
    return local


try:
    matrix_text = document.read_text(encoding="utf-8")
except FileNotFoundError:
    fail("docs/compatibility-matrix.md: document is missing")
    matrix_text = ""

table = {key: value for key, value in expected.items() if value is not None}
failures.extend(check_matrix(matrix_text, table))

# Semantic invariants over the constants, independent of the document rows.
if all(expected[key] is not None for key in
       ("module.contract", "template.minimum-host-api")):
    if int(expected["template.minimum-host-api"]) > int(expected["module.contract"]):
        fail("source: ModuleTemplate.MinimumHostApi exceeds ModuleContract.Version")
if all(expected[key] is not None for key in
       ("manifest.schema.minimum", "manifest.schema.current")):
    if int(expected["manifest.schema.minimum"]) > int(expected["manifest.schema.current"]):
        fail("source: ModuleManifest.MinimumSchemaVersion exceeds CurrentSchemaVersion")
signature_numbers = [
    int(expected[key]) for key in
    ("signature.entry-only", "signature.all-files", "signature.manifest-and-files",
     "signature.dependency-graph", "signature.platforms")
    if expected[key] is not None]
if len(signature_numbers) == 5 and (
        signature_numbers != sorted(signature_numbers)
        or len(set(signature_numbers)) != 5):
    fail(f"source: signature versions are not five increasing values: {signature_numbers}")

# The "what a module must declare" table must cover every host API from 1 through the generated
# module default, so a contract bump cannot leave a stale row set behind.
host_api_section = re.search(
    r"## What a module must declare per host API(.*?)(?:\n## |\Z)", matrix_text, re.S)
if host_api_section is None:
    fail("compatibility-matrix.md: the per-host-API declaration table is missing")
elif expected["template.minimum-host-api"] is not None:
    top = int(expected["template.minimum-host-api"])
    rows = sorted(
        int(match.group(1))
        for match in re.finditer(r"^\|\s*(\d+)\s*\|", host_api_section.group(1), re.M))
    if rows != list(range(1, top + 1)):
        fail(f"compatibility-matrix.md: the per-host-API table covers {rows}, "
             f"expected 1..{top}")

manifest_paths = sorted(
    list((root / "samples").glob("*/module.json"))
    + list((root / "modules").glob("*/module.json")))
if not manifest_paths:
    fail("samples/*/module.json and modules/*/module.json: no checked-in manifests found")

contract_version = int(expected["module.contract"]) if expected["module.contract"] else 0
minimum_schema = int(expected["manifest.schema.minimum"]) if expected["manifest.schema.minimum"] else 0
maximum_schema = int(expected["manifest.schema.current"]) if expected["manifest.schema.current"] else 0
platform_tokens = set(normalize("platform.tokens", expected["platform.tokens"] or ""))
kind_tokens = set(normalize("kind.tokens", expected["kind.tokens"] or ""))
distribution_tokens = set(normalize("distribution.values", expected["distribution.values"] or ""))
execution_tokens = set(normalize("execution.modes", expected["execution.modes"] or ""))
signature_tokens = {
    int(expected[key]) for key in
    ("signature.entry-only", "signature.all-files", "signature.manifest-and-files",
     "signature.dependency-graph", "signature.platforms")
    if expected[key]
}

for path in manifest_paths:
    label = str(path.relative_to(root))
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except json.JSONDecodeError as error:
        fail(f"{label}: not valid JSON: {error}")
        continue

    schema = data.get("schemaVersion", minimum_schema)
    if isinstance(schema, bool) or not isinstance(schema, int) \
            or not minimum_schema <= schema <= maximum_schema:
        fail(f"{label}: schemaVersion {schema!r} is outside "
             f"{minimum_schema}..{maximum_schema}")

    min_host_api = data.get("minHostApi", 1)
    if isinstance(min_host_api, bool) or not isinstance(min_host_api, int) \
            or not 1 <= min_host_api <= contract_version:
        fail(f"{label}: minHostApi {min_host_api!r} is outside 1..{contract_version}")

    declared_contract = data.get("contractVersion")
    if declared_contract is not None and declared_contract != contract_version:
        fail(f"{label}: contractVersion {declared_contract!r} does not match host contract "
             f"{contract_version}")

    kind = data.get("kind")
    if kind is not None and str(kind).lower() not in kind_tokens:
        fail(f"{label}: kind {kind!r} is not one of {sorted(kind_tokens)}")

    distribution = data.get("distribution")
    if distribution is not None and str(distribution).lower() not in distribution_tokens:
        fail(f"{label}: distribution {distribution!r} is not one of {sorted(distribution_tokens)}")

    execution = data.get("execution")
    if execution is not None and str(execution).lower() not in execution_tokens:
        fail(f"{label}: execution {execution!r} is not one of {sorted(execution_tokens)}")

    platforms = data.get("platforms")
    if platforms is not None:
        seen: set[str] = set()
        for token in platforms:
            if token not in platform_tokens:
                fail(f"{label}: unknown platform token {token!r}")
            elif token in seen:
                fail(f"{label}: duplicate platform token {token!r}")
            seen.add(token)

    signature = data.get("signatureVersion")
    if signature is not None and (isinstance(signature, bool) or signature not in signature_tokens):
        fail(f"{label}: signatureVersion {signature!r} is not one of {sorted(signature_tokens)}")

    if "afterOptional" in data and isinstance(schema, int) and schema < 2:
        fail(f"{label}: afterOptional requires schemaVersion 2 or newer")

    if data.get("contributes") is not None and isinstance(schema, int) and schema < 3:
        fail(f"{label}: contributes requires schemaVersion 3")

    if data.get("requires") is not None and isinstance(schema, int) and schema < 4:
        fail(f"{label}: requires requires schemaVersion 4")

    if str(kind).lower() == "game" and isinstance(schema, int) and schema >= 3:
        games = (data.get("contributes") or {}).get("games") or []
        if not games:
            fail(f"{label}: a schema-3+ game must declare contributes.games")

# The negative probe mutates only temporary copies; the checked-in documents are never written.
if not failures:
    probe_failures: list[str] = []
    number = expected["module.contract"]
    marker = f"check: module.contract={number}"
    mutated = matrix_text.replace(marker, f"check: module.contract={int(number) + 1}", 1)
    if mutated == matrix_text:
        probe_failures.append("negative probe could not mutate the contract row")
    elif not check_matrix(mutated, table):
        probe_failures.append("mutated contract row passed unexpectedly")

    shifted = dict(table)
    shifted["module.contract"] = str(int(shifted["module.contract"]) + 1)
    if not check_matrix(matrix_text, shifted):
        probe_failures.append("mutated contract constant passed unexpectedly")

    if probe_failures:
        failures.extend(f"negative probe: {message}" for message in probe_failures)
    else:
        print("NEGATIVE PROBE OK - a changed row and a changed constant both fail")

if failures:
    print("COMPATIBILITY MATRIX CHECK FAILED", file=sys.stderr)
    for failure in failures:
        print(f"  {failure}", file=sys.stderr)
    raise SystemExit(1)

rows = len(table)
print(f"COMPATIBILITY MATRIX OK - {rows} checked rows, {len(manifest_paths)} manifests")
for key in expected:
    print(f"  {key:<30} {expected[key]}")
print(f"  {'checked-manifests':<30} {len(manifest_paths)}")
PY
