#!/usr/bin/env bash
# Proves the published module manifest schema is the contract it claims to be: valid JSON, draft
# 2020-12, closed to unknown fields, and carrying every ModuleManifest field with only the required
# identity keys mandatory. The checked-in sample manifests must satisfy the same subset of JSON
# Schema the script evaluates, so a field rename or a tightened rule cannot drift silently from the
# host reader. No network and no external validator: only python3's json module.
#
# Usage: scripts/check-module-schema.sh
set -euo pipefail

cd "$(dirname "$0")/.."

python3 - "$@" <<'PY'
import json
import re
import sys
from pathlib import Path

root = Path.cwd()
schema_path = root / "protocol" / "module.schema.json"
failures: list[str] = []


def fail(message: str) -> None:
    failures.append(message)


try:
    schema = json.loads(schema_path.read_text(encoding="utf-8"))
except FileNotFoundError:
    print(f"module schema check failed: {schema_path} is missing", file=sys.stderr)
    raise SystemExit(1)
except json.JSONDecodeError as error:
    print(f"module schema check failed: {schema_path} is not valid JSON: {error}", file=sys.stderr)
    raise SystemExit(1)

if schema.get("$schema") != "https://json-schema.org/draft/2020-12/schema":
    fail(f"{schema_path}: $schema is not the draft 2020-12 dialect")
if schema.get("type") != "object":
    fail(f"{schema_path}: the root type must be object")
if schema.get("additionalProperties") is not False:
    fail(f"{schema_path}: the root additionalProperties must be false")

required = schema.get("required")
if required != ["schemaVersion", "id", "assembly", "entry"]:
    fail(
        f"{schema_path}: required must be exactly "
        f"['schemaVersion', 'id', 'assembly', 'entry'], got {required!r}")

properties = schema.get("properties", {})
fields = [
    "id", "assembly", "entry", "after", "afterOptional", "requires", "packageFormat", "schemaVersion", "kind",
    "distribution", "execution", "version", "minHostApi", "contractVersion", "permissions",
    "settings", "platforms", "capabilities", "contributes", "sha256", "signature",
    "signatureAlgorithm", "signatureVersion", "files",
]
missing = [field for field in fields if field not in properties]
if missing:
    fail(f"{schema_path}: properties missing {', '.join(missing)}")
extra = sorted(set(properties) - set(fields))
if extra:
    fail(f"{schema_path}: properties carry undocumented fields {', '.join(extra)}")

defs = schema.get("$defs", {})
for name in ("dependency", "requirement", "settingName", "signedFile", "game", "catalogPath"):
    if name not in defs:
        fail(f"{schema_path}: $defs.{name} is missing")

package_format = properties.get("packageFormat", {})
if package_format.get("const") != 2 or package_format.get("default") != 2:
    fail(f"{schema_path}: packageFormat must declare const 2 and default 2")

schema_version = properties.get("schemaVersion", {})
if schema_version.get("const") != 5:
    fail(f"{schema_path}: schemaVersion must declare const 5")

execution = properties.get("execution", {})
if "isolated" in execution.get("enum", []):
    fail(f"{schema_path}: execution must not accept the removed isolated mode")

signature_version = properties.get("signatureVersion", {})
if signature_version.get("const") != 6:
    fail(
        f"{schema_path}: signatureVersion must declare const 6, "
        f"got {signature_version.get('const')!r}")

signed_file = defs.get("signedFile", {})
signed_properties = signed_file.get("properties", {})
signed_bytes = signed_properties.get("bytes")
if not isinstance(signed_bytes, dict) or signed_bytes.get("minimum") != 0:
    fail(f"{schema_path}: $defs.signedFile.bytes must be a non-negative integer")
if signed_bytes.get("maximum") != 268435456:
    fail(f"{schema_path}: $defs.signedFile.bytes maximum must be 268435456")
if set(signed_file.get("required", [])) != {"path", "sha256"}:
    fail(f"{schema_path}: $defs.signedFile required must be ['path', 'sha256']")

v6_rule = False
for rule in schema.get("allOf", []):
    condition = rule.get("if", {})
    if condition.get("properties", {}).get("signatureVersion", {}).get("const") != 6:
        continue
    then = rule.get("then", {})
    files_node = then.get("properties", {}).get("files", {})
    items = files_node.get("items", {})
    required = items.get("required", [])
    bytes_type = items.get("properties", {}).get("bytes", {}).get("type")
    files_required = "files" in then.get("required", [])
    if not files_required:
        fail(f"{schema_path}: signatureVersion 6 then.required must include 'files'")
    if set(required) != {"path", "sha256", "bytes"}:
        fail(f"{schema_path}: signatureVersion 6 files items must require path, sha256 and bytes")
    if bytes_type != "integer":
        fail(
            f"{schema_path}: signatureVersion 6 files items must constrain bytes to an integer, "
            f"got {bytes_type!r}")
    if files_required and set(required) == {"path", "sha256", "bytes"} and bytes_type == "integer":
        v6_rule = True
if not v6_rule:
    fail(f"{schema_path}: allOf must require files and signed file integer bytes for signatureVersion 6")


def resolve(node):
    while isinstance(node, dict) and "$ref" in node:
        ref = node["$ref"]
        if not ref.startswith("#/$defs/"):
            raise ValueError(f"unsupported $ref {ref}")
        node = defs[ref[len("#/$defs/"):]]
    return node


def type_ok(value, name: str) -> bool:
    if name == "object":
        return isinstance(value, dict)
    if name == "array":
        return isinstance(value, list)
    if name == "string":
        return isinstance(value, str)
    if name == "integer":
        return isinstance(value, int) and not isinstance(value, bool)
    if name == "number":
        return isinstance(value, (int, float)) and not isinstance(value, bool)
    if name == "boolean":
        return isinstance(value, bool)
    if name == "null":
        return value is None
    raise ValueError(f"unknown JSON Schema type {name}")


def validate(value, node, path: str, errors: list[str]) -> None:
    node = resolve(node)
    if not isinstance(node, dict):
        return

    def report(message: str) -> None:
        errors.append(message)

    for rule in node.get("allOf", []):
        validate(value, rule, path, errors)

    if "if" in node:
        probe: list[str] = []
        validate(value, node["if"], path, probe)
        if not probe:
            if "then" in node:
                validate(value, node["then"], path, errors)
        elif "else" in node:
            validate(value, node["else"], path, errors)

    if "const" in node and value != node["const"]:
        report(f"{path}: expected {node['const']!r}, got {value!r}")
        return

    if "enum" in node and value not in node["enum"]:
        report(f"{path}: {value!r} is not one of {node['enum']!r}")
        return

    declared = node.get("type")
    if declared is not None:
        allowed = declared if isinstance(declared, list) else [declared]
        if not any(type_ok(value, name) for name in allowed):
            report(f"{path}: expected {'/'.join(allowed)}, got {type(value).__name__}")
            return

    if isinstance(value, dict):
        for name in node.get("required", []):
            if name not in value:
                report(f"{path}: required property '{name}' is missing")
        props = node.get("properties", {})
        additional = node.get("additionalProperties", True)
        for name, child in value.items():
            child_path = f"{path}.{name}"
            names = node.get("propertyNames")
            if names is not None:
                validate(name, names, f"{child_path} (propertyName)", errors)
            if name in props:
                validate(child, props[name], child_path, errors)
            elif additional is False:
                report(f"{child_path}: property is not declared and additionalProperties is false")
            elif isinstance(additional, dict):
                validate(child, additional, child_path, errors)
        if isinstance(node.get("maxProperties"), int) and len(value) > node["maxProperties"]:
            report(f"{path}: more than {node['maxProperties']} properties")
        return

    if isinstance(value, list):
        if isinstance(node.get("maxItems"), int) and len(value) > node["maxItems"]:
            report(f"{path}: more than {node['maxItems']} items")
        if isinstance(node.get("minItems"), int) and len(value) < node["minItems"]:
            report(f"{path}: fewer than {node['minItems']} items")
        if node.get("uniqueItems") is True:
            seen = []
            for item in value:
                if item in seen:
                    report(f"{path}: duplicate item {item!r}")
                    break
                seen.append(item)
        if "items" in node:
            for index, item in enumerate(value):
                validate(item, node["items"], f"{path}[{index}]", errors)
        return

    if isinstance(value, str):
        if isinstance(node.get("minLength"), int) and len(value) < node["minLength"]:
            report(f"{path}: shorter than {node['minLength']} characters")
        if isinstance(node.get("maxLength"), int) and len(value) > node["maxLength"]:
            report(f"{path}: longer than {node['maxLength']} characters")
        pattern = node.get("pattern")
        if pattern is not None and re.search(pattern, value) is None:
            report(f"{path}: does not match {pattern}")
        return

    if isinstance(value, int) and not isinstance(value, bool):
        if isinstance(node.get("minimum"), (int, float)) and value < node["minimum"]:
            report(f"{path}: below minimum {node['minimum']}")
        if isinstance(node.get("maximum"), (int, float)) and value > node["maximum"]:
            report(f"{path}: above maximum {node['maximum']}")

samples = [
    root / "samples" / "Re.Sample.ExternalModule" / "module.json",
    root / "samples" / "Re.Sample.Game" / "module.json",
]
for sample in samples:
    try:
        manifest = json.loads(sample.read_text(encoding="utf-8"))
    except FileNotFoundError:
        fail(f"{sample}: sample manifest is missing")
        continue
    except json.JSONDecodeError as error:
        fail(f"{sample}: sample manifest is not valid JSON: {error}")
        continue
    validate(manifest, schema, str(sample.relative_to(root)), failures)

def check_fixture(name: str, manifest: dict, should_pass: bool) -> None:
    errors: list[str] = []
    validate(manifest, schema, name, errors)
    if should_pass and errors:
        for error in errors:
            fail(f"{name}: expected schema-valid fixture failed: {error}")
    if not should_pass and not errors:
        fail(f"{name}: expected schema rejection but the manifest passed")


digest = "a" * 64
v6_manifest = {
    "schemaVersion": 5,
    "packageFormat": 2,
    "id": "test-module",
    "assembly": "Test.dll",
    "entry": "Test.Module",
    "signatureVersion": 6,
    "files": [{"path": "Test.dll", "sha256": digest, "bytes": 1}],
}
check_fixture("v6-positive", v6_manifest, True)
check_fixture("v6-unsigned", {"schemaVersion": 5, "id": "u", "assembly": "U.dll", "entry": "U"}, True)
check_fixture(
    "legacy-schema-4",
    {**v6_manifest, "schemaVersion": 4},
    False)
check_fixture(
    "legacy-signature-5",
    {**v6_manifest, "signatureVersion": 5},
    False)
check_fixture(
    "legacy-isolated-execution",
    {**v6_manifest, "execution": "isolated"},
    False)
check_fixture(
    "v6-missing-files",
    {key: value for key, value in v6_manifest.items() if key != "files"},
    False)
check_fixture(
    "v6-null-bytes",
    {**v6_manifest, "files": [{"path": "Test.dll", "sha256": digest, "bytes": None}]},
    False)
check_fixture(
    "v6-missing-bytes",
    {**v6_manifest, "files": [{"path": "Test.dll", "sha256": digest}]},
    False)

if failures:
    print("MODULE SCHEMA CHECK FAILED", file=sys.stderr)
    for failure in failures:
        print(f"  {failure}", file=sys.stderr)
    raise SystemExit(1)

print(f"MODULE SCHEMA OK - {len(fields)} fields, {len(samples)} sample manifests")
PY
