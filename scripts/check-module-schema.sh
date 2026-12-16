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
if required != ["id", "assembly", "entry"]:
    fail(f"{schema_path}: required must be exactly ['id', 'assembly', 'entry'], got {required!r}")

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


def validate(value, node, path: str) -> None:
    node = resolve(node)
    if not isinstance(node, dict):
        return

    if "enum" in node and value not in node["enum"]:
        fail(f"{path}: {value!r} is not one of {node['enum']!r}")
        return

    declared = node.get("type")
    if declared is not None:
        allowed = declared if isinstance(declared, list) else [declared]
        if not any(type_ok(value, name) for name in allowed):
            fail(f"{path}: expected {'/'.join(allowed)}, got {type(value).__name__}")
            return

    if isinstance(value, dict):
        for name in node.get("required", []):
            if name not in value:
                fail(f"{path}: required property '{name}' is missing")
        props = node.get("properties", {})
        additional = node.get("additionalProperties", True)
        for name, child in value.items():
            child_path = f"{path}.{name}"
            names = node.get("propertyNames")
            if names is not None:
                validate(name, names, f"{child_path} (propertyName)")
            if name in props:
                validate(child, props[name], child_path)
            elif additional is False:
                fail(f"{child_path}: property is not declared and additionalProperties is false")
            elif isinstance(additional, dict):
                validate(child, additional, child_path)
        if isinstance(node.get("maxProperties"), int) and len(value) > node["maxProperties"]:
            fail(f"{path}: more than {node['maxProperties']} properties")
        return

    if isinstance(value, list):
        if isinstance(node.get("maxItems"), int) and len(value) > node["maxItems"]:
            fail(f"{path}: more than {node['maxItems']} items")
        if isinstance(node.get("minItems"), int) and len(value) < node["minItems"]:
            fail(f"{path}: fewer than {node['minItems']} items")
        if node.get("uniqueItems") is True:
            seen = []
            for item in value:
                if item in seen:
                    fail(f"{path}: duplicate item {item!r}")
                    break
                seen.append(item)
        if "items" in node:
            for index, item in enumerate(value):
                validate(item, node["items"], f"{path}[{index}]")
        return

    if isinstance(value, str):
        if isinstance(node.get("minLength"), int) and len(value) < node["minLength"]:
            fail(f"{path}: shorter than {node['minLength']} characters")
        if isinstance(node.get("maxLength"), int) and len(value) > node["maxLength"]:
            fail(f"{path}: longer than {node['maxLength']} characters")
        pattern = node.get("pattern")
        if pattern is not None and re.search(pattern, value) is None:
            fail(f"{path}: does not match {pattern}")
        return

    if isinstance(value, int) and not isinstance(value, bool):
        if isinstance(node.get("minimum"), (int, float)) and value < node["minimum"]:
            fail(f"{path}: below minimum {node['minimum']}")
        if isinstance(node.get("maximum"), (int, float)) and value > node["maximum"]:
            fail(f"{path}: above maximum {node['maximum']}")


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
    validate(manifest, schema, str(sample.relative_to(root)))

if failures:
    print("MODULE SCHEMA CHECK FAILED", file=sys.stderr)
    for failure in failures:
        print(f"  {failure}", file=sys.stderr)
    raise SystemExit(1)

print(f"MODULE SCHEMA OK - {len(fields)} fields, {len(samples)} sample manifests")
PY
