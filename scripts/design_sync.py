#!/usr/bin/env python3
"""Generate Avalonia theme resources and OpenPencil design pages from design/tokens.json.

The canonical source is rook/design/tokens.json. Generated outputs:
- apps/desktop/Respect.Avalonia.UI/Tokens.axaml (checked in gate with --check)
- design/rook.fig variables plus generated Foundations and Current pages (--fig / --current)

Authored frames live on the Proposals page and are never modified by this script.
"""

from __future__ import annotations

import argparse
import base64
import difflib
import json
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
TOKENS_PATH = ROOT / "design" / "tokens.json"
XAML_PATH = ROOT / "apps" / "desktop" / "Respect.Avalonia.UI" / "Tokens.axaml"
FIG_PATH = ROOT / "design" / "rook.fig"

DESIGN_EXT = "com.rookstudio.design"
MODES_EXT = "com.rookstudio.modes"

FONT_WEIGHT_ENUMS = {
    100: "Thin",
    200: "ExtraLight",
    300: "Light",
    400: "Normal",
    500: "Medium",
    600: "SemiBold",
    700: "Bold",
    800: "ExtraBold",
    900: "Black",
}

OPENPENCIL_GROUPS = {
    "color": "color",
    "radius": "radius",
    "spacing": "spacing",
    "fontSize": "font-size",
    "fontWeight": "font-weight",
    "fontFamily": "font-family",
}

OPENPENCIL_TYPES = {
    "color": "COLOR",
    "dimension": "FLOAT",
    "fontWeight": "FLOAT",
    "fontFamily": "STRING",
}

HEX = re.compile(r"^#[0-9A-Fa-f]{6}(?:[0-9A-Fa-f]{2})?$")
DIMENSION_UNITS = {"px"}


class TokenError(Exception):
    """Raised when design/tokens.json does not match the expected token contract."""


def load_tokens() -> dict:
    try:
        data = json.loads(TOKENS_PATH.read_text(encoding="utf-8"))
    except FileNotFoundError as error:
        raise TokenError(f"missing token source: {TOKENS_PATH}") from error
    except json.JSONDecodeError as error:
        raise TokenError(f"invalid JSON in {TOKENS_PATH}: {error}") from error
    if not isinstance(data, dict):
        raise TokenError("tokens.json must contain a JSON object")
    return data


def design_config(data: dict) -> tuple[list[str], str, str]:
    config = data.get("$extensions", {}).get(DESIGN_EXT)
    if not isinstance(config, dict):
        raise TokenError(f"missing $extensions.{DESIGN_EXT}")
    modes = config.get("modes")
    if (
        not isinstance(modes, list)
        or not modes
        or any(not isinstance(mode, str) or not mode for mode in modes)
        or len(set(modes)) != len(modes)
    ):
        raise TokenError(f"$extensions.{DESIGN_EXT}.modes must be a non-empty unique string array")
    default_mode = config.get("defaultMode", modes[0])
    if default_mode not in modes:
        raise TokenError(f"defaultMode {default_mode!r} is not in modes")
    collection = config.get("figmaCollection", "Rook")
    if not isinstance(collection, str) or not collection:
        raise TokenError(f"$extensions.{DESIGN_EXT}.figmaCollection must be a non-empty string")
    return modes, default_mode, collection


def flatten_tokens(data: dict) -> list[tuple[tuple[str, ...], dict]]:
    tokens: list[tuple[tuple[str, ...], dict]] = []

    def visit(node: object, path: tuple[str, ...]) -> None:
        if not isinstance(node, dict):
            raise TokenError(f"{'.'.join(path)} must be an object")
        if "$type" in node or "$value" in node:
            if "$type" not in node or "$value" not in node:
                raise TokenError(f"{'.'.join(path)} must carry both $type and $value")
            tokens.append((path, node))
            return
        children = [key for key in node if not key.startswith("$")]
        if not children:
            raise TokenError(f"{'.'.join(path)} is an empty group")
        for key in children:
            visit(node[key], path + (key,))

    for group, value in data.items():
        if group.startswith("$"):
            continue
        visit(value, (group,))
    if not tokens:
        raise TokenError("tokens.json has no tokens")
    return tokens


def validate_tokens(data: dict, tokens: list[tuple[tuple[str, ...], dict]]) -> tuple[list[str], str]:
    modes, default_mode, _ = design_config(data)
    seen: set[str] = set()
    for path, token in tokens:
        token_type = token.get("$type")
        if token_type not in OPENPENCIL_TYPES:
            raise TokenError(f"{'.'.join(path)} has unsupported $type {token_type!r}")
        if path[0] not in OPENPENCIL_GROUPS:
            raise TokenError(f"{'.'.join(path)} uses unsupported token group {path[0]!r}")
        if len(path) != 2:
            raise TokenError(f"{'.'.join(path)} must use exactly two path segments")
        name = variable_name(path)
        if name in seen:
            raise TokenError(f"duplicate generated name {name}")
        seen.add(name)
        overrides = token.get("$extensions", {}).get(MODES_EXT, {})
        if not isinstance(overrides, dict):
            raise TokenError(f"{'.'.join(path)} modes override must be an object")
        for mode in overrides:
            if mode not in modes:
                raise TokenError(f"{'.'.join(path)} overrides unknown mode {mode!r}")
        for mode in [default_mode, *[m for m in modes if m != default_mode]]:
            raw = token_value(token, mode, default_mode)
            validate_value(path, token_type, raw)
    return modes, default_mode


def token_value(token: dict, mode: str, default_mode: str) -> object:
    overrides = token.get("$extensions", {}).get(MODES_EXT, {})
    if mode == default_mode:
        return overrides.get(mode, token["$value"])
    return overrides.get(mode, token["$value"])


def validate_value(path: tuple[str, ...], token_type: str, raw: object) -> None:
    name = ".".join(path)
    if token_type == "color":
        if not isinstance(raw, str) or not HEX.match(raw):
            raise TokenError(f"{name} must be a #RRGGBB or #RRGGBBAA color, got {raw!r}")
    elif token_type == "dimension":
        if not isinstance(raw, dict):
            raise TokenError(f"{name} dimension must be an object with value and unit")
        value = raw.get("value")
        unit = raw.get("unit")
        if isinstance(value, bool) or not isinstance(value, (int, float)) or value < 0:
            raise TokenError(f"{name} dimension value must be a non-negative number")
        if unit not in DIMENSION_UNITS:
            raise TokenError(f"{name} dimension unit must be one of {sorted(DIMENSION_UNITS)}")
    elif token_type == "fontWeight":
        if isinstance(raw, bool) or not isinstance(raw, int) or not 1 <= raw <= 1000:
            raise TokenError(f"{name} fontWeight must be an integer from 1 to 1000")
    elif token_type == "fontFamily":
        if isinstance(raw, str):
            if not raw:
                raise TokenError(f"{name} fontFamily must not be empty")
        elif (
            not isinstance(raw, list)
            or not raw
            or any(not isinstance(item, str) or not item for item in raw)
        ):
            raise TokenError(f"{name} fontFamily must be a string or non-empty string array")
    else:
        raise TokenError(f"{name} has unsupported type {token_type!r}")


def dimension_px(raw: object) -> float | int:
    assert isinstance(raw, dict)
    value = raw["value"]
    return int(value) if float(value).is_integer() else float(value)


def number_text(value: float | int) -> str:
    if float(value).is_integer():
        return str(int(value))
    return format(value, "g")


def pascal(name: str) -> str:
    parts = [part for part in re.split(r"[^A-Za-z0-9]+", name) if part]
    return "".join(part[:1].upper() + part[1:] for part in parts)


def kebab(name: str) -> str:
    return re.sub(r"([a-z0-9])([A-Z])", r"\1-\2", name).lower()


def variable_name(path: tuple[str, ...]) -> str:
    group, name = path
    suffix = name if group in {"spacing", "fontSize"} and name[:1].isdigit() else kebab(name)
    return f"{OPENPENCIL_GROUPS[group]}-{suffix}"


def xaml_key(path: tuple[str, ...]) -> str:
    group, name = path
    if group == "color":
        role = "MutedText" if name == "textMuted" else pascal(name)
        return "Respect" + role + "Brush"
    prefix = "Space" if group == "spacing" else pascal(group)
    return "Respect" + prefix + pascal(name)


def font_weight_enum(value: int) -> str:
    try:
        return FONT_WEIGHT_ENUMS[value]
    except KeyError as error:
        raise TokenError(f"fontWeight {value} has no Avalonia enum mapping") from error


def render_xaml(data: dict) -> str:
    tokens = flatten_tokens(data)
    modes, default_mode = validate_tokens(data, tokens)
    colors = [(path, token) for path, token in tokens if token["$type"] == "color"]

    lines: list[str] = [
        "<!-- Generated by rook/scripts/design_sync.py from design/tokens.json. Do not edit by hand. -->",
        '<ResourceDictionary xmlns="https://github.com/avaloniaui"',
        '                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">',
    ]
    theme_keys: list[tuple[str, str]] = [(mode.capitalize(), mode) for mode in modes]
    theme_keys.append(("Default", default_mode))
    if colors:
        lines.append("  <ResourceDictionary.ThemeDictionaries>")
        for key, mode in theme_keys:
            lines.append(f'    <ResourceDictionary x:Key="{key}">')
            for path, token in colors:
                raw = str(token_value(token, mode, default_mode)).upper()
                # The design source uses CSS RGBA, Avalonia uses ARGB.
                if len(raw) == 9:
                    raw = "#" + raw[7:] + raw[1:7]
                lines.append(
                    f'      <SolidColorBrush x:Key="{xaml_key(path)}" Color="{raw}" />'
                )
            lines.append("    </ResourceDictionary>")
        lines.append("  </ResourceDictionary.ThemeDictionaries>")
        lines.append("")

    static_tokens = [(path, token) for path, token in tokens if token["$type"] != "color"]
    for path, token in static_tokens:
        token_type = token["$type"]
        key = xaml_key(path)
        raw = token_value(token, default_mode, default_mode)
        if token_type == "dimension":
            value = dimension_px(raw)
            if path[0] == "radius":
                lines.append(f'  <CornerRadius x:Key="{key}">{number_text(value)}</CornerRadius>')
            else:
                lines.append(f'  <x:Double x:Key="{key}">{number_text(value)}</x:Double>')
        elif token_type == "fontWeight":
            assert isinstance(raw, int)
            lines.append(f'  <FontWeight x:Key="{key}">{font_weight_enum(raw)}</FontWeight>')
        elif token_type == "fontFamily":
            names = [raw] if isinstance(raw, str) else raw
            family = ", ".join("avares://Avalonia.Fonts.Inter/Assets#Inter" if name == "Inter" else name
                               for name in names)
            lines.append(f'  <FontFamily x:Key="{key}">{family}</FontFamily>')
    lines.append("</ResourceDictionary>")
    return "\n".join(lines) + "\n"


def color_payload(raw: str) -> dict[str, float]:
    value = raw.lstrip("#")
    red = int(value[0:2], 16) / 255.0
    green = int(value[2:4], 16) / 255.0
    blue = int(value[4:6], 16) / 255.0
    alpha = int(value[6:8], 16) / 255.0 if len(value) == 8 else 1.0
    return {"r": red, "g": green, "b": blue, "a": alpha}


def fig_spec(data: dict) -> dict:
    tokens = flatten_tokens(data)
    modes, default_mode, collection = design_config(data)
    validate_tokens(data, tokens)

    variables = []
    for path, token in tokens:
        token_type = token["$type"]
        values = {}
        for mode in modes:
            raw = token_value(token, mode, default_mode)
            if token_type == "color":
                values[mode.capitalize()] = color_payload(str(raw))
            elif token_type in {"dimension", "fontWeight"}:
                values[mode.capitalize()] = dimension_px(raw) if token_type == "dimension" else raw
            elif token_type == "fontFamily":
                values[mode.capitalize()] = raw if isinstance(raw, str) else ", ".join(raw)
            else:
                raise TokenError(f"unsupported token type {token_type!r}")
        variables.append(
            {
                "name": variable_name(path),
                "type": OPENPENCIL_TYPES[token_type],
                "values": values,
            }
        )

    color_tokens = []
    radius_tokens = []
    spacing_tokens = []
    font_size_tokens = []
    font_weights = []
    font_family = ""
    radius_md = 6
    radius_lg = 8
    for path, token in tokens:
        token_type = token["$type"]
        group, name = path
        label = f"{group}.{name}"
        raw = token_value(token, default_mode, default_mode)
        if token_type == "color":
            dark = token_value(token, "dark", default_mode) if "dark" in modes else raw
            color_tokens.append(
                {
                    "name": variable_name(path),
                    "label": label,
                    "light": str(raw).upper(),
                    "dark": str(dark).upper(),
                }
            )
        elif group == "radius":
            value = dimension_px(raw)
            radius_tokens.append({"name": variable_name(path), "label": label, "value": value})
            if name == "md":
                radius_md = value
            elif name == "lg":
                radius_lg = value
        elif group == "spacing":
            spacing_tokens.append(
                {"name": variable_name(path), "label": label, "value": dimension_px(raw)}
            )
        elif group == "fontSize":
            font_size_tokens.append(
                {"name": variable_name(path), "label": label, "value": dimension_px(raw)}
            )
        elif group == "fontWeight":
            font_weights.append({"label": label, "value": raw})
        elif group == "fontFamily":
            font_family = raw if isinstance(raw, str) else ", ".join(raw)

    return {
        "collection": collection,
        "modes": [mode.capitalize() for mode in modes],
        "variables": variables,
        "colorTokens": color_tokens,
        "radiusTokens": radius_tokens,
        "spacingTokens": spacing_tokens,
        "fontSizeTokens": font_size_tokens,
        "fontWeights": font_weights,
        "fontFamily": font_family,
        "helpers": {"radiusMd": radius_md, "radiusLg": radius_lg},
    }


def run_openpencil(args: list[str], stdin_text: str | None = None) -> str:
    executable = shutil.which("openpencil")
    if executable is None:
        raise TokenError(
            "openpencil CLI is not installed (npm install -g @open-pencil/cli)"
        )
    completed = subprocess.run(
        [executable, *args],
        input=stdin_text,
        text=True,
        capture_output=True,
        check=False,
    )
    if completed.returncode != 0:
        detail = (completed.stderr or completed.stdout).strip()
        raise TokenError(f"openpencil {' '.join(args)} failed: {detail}")
    return completed.stdout.strip()


def sync_fig(data: dict) -> str:
    if not FIG_PATH.exists():
        raise TokenError(
            f"{FIG_PATH} does not exist; run scripts/design-sync.sh --init once to bootstrap it"
        )
    spec = fig_spec(data)
    script = FIG_SYNC_TEMPLATE.replace("__SPEC__", json.dumps(spec, ensure_ascii=True))
    return run_openpencil(["eval", str(FIG_PATH), "--stdin", "--write"], script)


def sync_current(images: list[Path]) -> str:
    if not FIG_PATH.exists():
        raise TokenError(f"{FIG_PATH} does not exist; create the design file first")
    entries = []
    for image in images:
        match = re.match(r"^(?P<story>.+)-(?P<theme>light|dark)\.png$", image.name)
        story = match.group("story") if match else image.stem
        theme = match.group("theme") if match else ""
        entries.append(
            {
                "name": image.stem,
                "story": story,
                "theme": theme,
                "data": base64.b64encode(image.read_bytes()).decode("ascii"),
            }
        )
    entries.sort(key=lambda item: (item["story"], {"light": 0, "dark": 1}.get(item["theme"], 2)))
    if not entries:
        raise TokenError("no PNG screenshots found for the Current page")
    payload = {
        "cellWidth": 1280,
        "cellHeight": 800,
        "gapX": 48,
        "gapY": 88,
        "margin": 40,
        "columns": 2,
        "images": entries,
    }
    script = CURRENT_TEMPLATE.replace("__SPEC__", json.dumps(payload, ensure_ascii=True))
    return run_openpencil(["eval", str(FIG_PATH), "--stdin", "--write"], script)


def bootstrap_fig() -> None:
    if FIG_PATH.exists():
        return
    FIG_PATH.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as temp:
        seed = Path(temp) / "seed.html"
        seed.write_text(
            "<!doctype html><html><head><meta charset=\"utf-8\"><title>Rook</title></head>"
            "<body><div>Rook design seed</div></body></html>",
            encoding="utf-8",
        )
        run_openpencil(
            [
                "import",
                str(seed),
                "--pageName",
                "Foundations",
                "-o",
                str(FIG_PATH),
            ]
        )


def write_xaml(rendered: str) -> bool:
    current = XAML_PATH.read_text(encoding="utf-8") if XAML_PATH.exists() else ""
    if current == rendered:
        return False
    XAML_PATH.write_text(rendered, encoding="utf-8")
    return True


def check_xaml(rendered: str) -> int:
    current = XAML_PATH.read_text(encoding="utf-8") if XAML_PATH.exists() else ""
    if current == rendered:
        print("design tokens in sync")
        return 0
    diff = difflib.unified_diff(
        current.splitlines(),
        rendered.splitlines(),
        fromfile=str(XAML_PATH.relative_to(ROOT)),
        tofile="generated from design/tokens.json",
        lineterm="",
    )
    print(
        "Tokens.axaml is stale. Run ./scripts/design-sync.sh and commit the generated file.",
        file=sys.stderr,
    )
    for index, line in enumerate(diff):
        if index >= 120:
            print("... diff truncated ...", file=sys.stderr)
            break
        print(line, file=sys.stderr)
    return 1


FIG_SYNC_TEMPLATE = r"""
const spec = __SPEC__;

const varsApi = figma.variables;
const collections = varsApi.getLocalVariableCollections();
let collection = collections.find((item) => item.name === spec.collection);
if (!collection) {
  collection = varsApi.createVariableCollection(spec.collection);
}

const defaultMode = collection.modes.find((mode) => mode.modeId === collection.defaultModeId);
if (defaultMode && !spec.modes.includes(defaultMode.name)) {
  collection.renameMode(collection.defaultModeId, spec.modes[0]);
}

const modes = {};
for (const modeName of spec.modes) {
  let mode = collection.modes.find((item) => item.name === modeName);
  if (!mode) {
    collection.addMode(modeName);
    mode = collection.modes.find((item) => item.name === modeName);
  }
  modes[modeName] = mode.modeId;
}

const collectionVars = varsApi
  .getLocalVariables()
  .filter((variable) => variable.variableCollectionId === collection.id);
const varsByName = {};
let created = 0;
for (const token of spec.variables) {
  let variable = collectionVars.find((item) => item.name === token.name);
  if (!variable) {
    variable = varsApi.createVariable(token.name, collection, token.type);
    created += 1;
  } else if (variable.resolvedType !== token.type) {
    throw new Error(
      "Variable " + token.name + " has type " + variable.resolvedType + ", expected " + token.type
    );
  }
  for (const modeName of spec.modes) {
    variable.setValueForMode(modes[modeName], token.values[modeName]);
  }
  varsByName[token.name] = variable;
}

function getOrCreatePage(name) {
  let page = figma.root.children.find((item) => item.name === name);
  if (!page) {
    page = figma.createPage();
    page.name = name;
  }
  return page;
}

function solid(hex) {
  const value = hex.replace("#", "");
  return {
    type: "SOLID",
    color: {
      r: parseInt(value.slice(0, 2), 16) / 255,
      g: parseInt(value.slice(2, 4), 16) / 255,
      b: parseInt(value.slice(4, 6), 16) / 255,
    },
    opacity: value.length === 8 ? parseInt(value.slice(6), 16) / 255 : 1,
  };
}

function boundPaint(variableName, fallback) {
  const base = solid(fallback || "#1B2433");
  const variable = varsByName[variableName];
  if (!variable) {
    return base;
  }
  return varsApi.setBoundVariableForPaint(base, "color", variable);
}

function addText(parent, text, x, y, size, variableName, fallback) {
  const node = figma.createText();
  node.characters = text;
  node.fontSize = size;
  node.name = text;
  node.fills = [boundPaint(variableName, fallback)];
  parent.appendChild(node);
  node.x = x;
  node.y = y;
  return node;
}

function addRect(parent, x, y, width, height, radius, variableName, fallback) {
  const node = figma.createRectangle();
  node.resize(width, height);
  node.cornerRadius = radius;
  node.fills = [boundPaint(variableName, fallback)];
  const border = varsByName["color-border"];
  if (border) {
    node.strokes = [boundPaint("color-border", "#D3DAE6")];
    node.strokeWeight = 1;
  }
  parent.appendChild(node);
  node.x = x;
  node.y = y;
  return node;
}

function addCard(parent, name, x, y, width, height, radius) {
  const card = figma.createFrame();
  card.name = name;
  card.resize(width, height);
  card.cornerRadius = radius;
  card.fills = [boundPaint("color-surface", "#FFFFFF")];
  parent.appendChild(card);
  card.x = x;
  card.y = y;
  return card;
}

const foundations = getOrCreatePage("Foundations");
getOrCreatePage("Proposals");
figma.currentPage = foundations;
for (const child of [...foundations.children]) {
  child.remove();
}

const board = figma.createFrame();
board.name = "Foundations board";
const extraHeight = Math.max(0, Math.ceil(spec.colorTokens.length / 5) - 2) * 130;
board.resize(1280, 1320 + extraHeight);
board.x = 0;
board.y = 0;
board.fills = [boundPaint("color-background", "#F4F6FA")];
foundations.appendChild(board);

addText(board, "Rook foundations", 40, 32, 28, "color-text", "#1B2433");
addText(
  board,
  "Generated from design/tokens.json. Do not edit; run scripts/design-sync.sh --fig.",
  40,
  76,
  12,
  "color-text-muted",
  "#566378"
);
addText(board, "Modes: " + spec.modes.join(" / "), 1010, 44, 12, "color-text-muted", "#566378");

const colorCard = addCard(board, "Color", 40, 120, 1200, 340 + extraHeight, spec.helpers.radiusLg);
addText(colorCard, "Color", 24, 18, 16, "color-text", "#1B2433");
spec.colorTokens.forEach((token, index) => {
  const column = index % 5;
  const row = Math.floor(index / 5);
  const x = 24 + column * 232;
  const y = 58 + row * 130;
  addRect(colorCard, x, y, 204, 52, spec.helpers.radiusMd, token.name, token.light);
  addText(colorCard, token.label, x, y + 58, 12, "color-text", "#1B2433");
  addText(
    colorCard,
    token.light + " / " + token.dark,
    x,
    y + 76,
    11,
    "color-text-muted",
    "#566378"
  );
});

const radiusCard = addCard(board, "Radius", 40, 480 + extraHeight, 1200, 170, spec.helpers.radiusLg);
addText(radiusCard, "Radius", 24, 18, 16, "color-text", "#1B2433");
spec.radiusTokens.forEach((token, index) => {
  const x = 24 + index * 232;
  const swatchRadius = Math.min(token.value, 28);
  addRect(radiusCard, x, 62, 104, 52, swatchRadius, "color-surface-alt", "#EEF2F8");
  addText(radiusCard, token.label + " = " + token.value + "px", x, 124, 11, "color-text-muted", "#566378");
});

const spacingCard = addCard(board, "Spacing", 40, 670 + extraHeight, 1200, 150, spec.helpers.radiusLg);
addText(spacingCard, "Spacing", 24, 18, 16, "color-text", "#1B2433");
spec.spacingTokens.forEach((token, index) => {
  const x = 24 + index * 112;
  const bar = figma.createRectangle();
  bar.name = token.label;
  bar.resize(Math.max(token.value, 1), 20);
  bar.cornerRadius = 2;
  bar.fills = [boundPaint("color-accent", "#2563EB")];
  spacingCard.appendChild(bar);
  bar.x = x;
  bar.y = 66;
  addText(spacingCard, token.label, x, 96, 10, "color-text", "#1B2433");
  addText(spacingCard, token.value + "px", x, 110, 10, "color-text-muted", "#566378");
});

const typographyCard = addCard(board, "Typography", 40, 840 + extraHeight, 1200, 430, spec.helpers.radiusLg);
addText(typographyCard, "Typography", 24, 18, 16, "color-text", "#1B2433");
let rowY = 56;
spec.fontSizeTokens.forEach((token) => {
  addText(typographyCard, "Aa " + token.value + "px", 24, rowY, token.value, "color-text", "#1B2433");
  addText(typographyCard, token.label + " = " + token.value + "px", 340, rowY + 4, 11, "color-text-muted", "#566378");
  rowY += Math.max(24, token.value + 14);
});

const weights = spec.fontWeights.map((item) => item.label + " " + item.value).join(", ");
addText(typographyCard, "Font family: " + spec.fontFamily, 24, rowY + 8, 12, "color-text", "#1B2433");
addText(typographyCard, "Font weights: " + weights, 24, rowY + 28, 12, "color-text-muted", "#566378");

try {
  const darkCard = addCard(board, "Dark preview", 900, 32, 340, 72, spec.helpers.radiusMd);
  darkCard.setExplicitVariableModeForCollection(collection, modes["Dark"]);
  addText(darkCard, "Dark mode preview", 14, 10, 12, "color-text", "#E6ECF5");
  addRect(darkCard, 14, 38, 48, 20, 4, "color-accent", "#60A5FA");
  addRect(darkCard, 72, 38, 48, 20, 4, "color-positive", "#4ADE80");
  addRect(darkCard, 130, 38, 48, 20, 4, "color-warning", "#FBBF24");
  addRect(darkCard, 188, 38, 48, 20, 4, "color-danger", "#F87171");
} catch (error) {
  addText(board, "Dark preview unavailable: " + String(error), 900, 44, 10, "color-text-muted", "#566378");
}

return {
  collection: collection.name,
  modes: collection.modes.map((mode) => mode.name),
  variables: spec.variables.length,
  created,
  pages: figma.root.children.map((page) => page.name),
};
"""

CURRENT_TEMPLATE = r"""
const spec = __SPEC__;

function getOrCreatePage(name) {
  let page = figma.root.children.find((item) => item.name === name);
  if (!page) {
    page = figma.createPage();
    page.name = name;
  }
  return page;
}

const current = getOrCreatePage("Current");
figma.currentPage = current;
for (const child of [...current.children]) {
  child.remove();
}

function label(text, x, y) {
  const node = figma.createText();
  node.characters = text;
  node.fontSize = 14;
  node.name = text;
  node.fills = [{ type: "SOLID", color: { r: 0.105, g: 0.141, b: 0.2 }, opacity: 1 }];
  current.appendChild(node);
  node.x = x;
  node.y = y;
}

spec.images.forEach((entry, index) => {
  const column = index % spec.columns;
  const row = Math.floor(index / spec.columns);
  const x = spec.margin + column * (spec.cellWidth + spec.gapX);
  const y = spec.margin + row * (spec.cellHeight + spec.gapY);
  label(entry.name, x, y - 26);
  const image = figma.createImage(figma.base64Decode(entry.data));
  const frame = figma.createFrame();
  frame.name = entry.name;
  frame.resize(spec.cellWidth, spec.cellHeight);
  frame.fills = [{ type: "IMAGE", imageHash: image.hash, scaleMode: "FILL" }];
  current.appendChild(frame);
  frame.x = x;
  frame.y = y;
});

return { page: "Current", images: spec.images.length };
"""


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="verify generated Tokens.axaml")
    parser.add_argument("--fig", action="store_true", help="sync variables and generated Foundations page")
    parser.add_argument("--init", action="store_true", help="bootstrap design/rook.fig when missing, then sync it")
    parser.add_argument("--current", metavar="DIR", help="replace generated Current page from PNG files")
    args = parser.parse_args(argv)

    try:
        data = load_tokens()
        rendered = render_xaml(data)
        if args.check:
            return check_xaml(rendered)
        if args.current:
            directory = Path(args.current)
            if not directory.is_dir():
                raise TokenError(f"screenshots directory does not exist: {directory}")
            written = write_xaml(rendered)
            if written:
                print(f"wrote {XAML_PATH.relative_to(ROOT)}")
            result = sync_current(sorted(directory.glob("*.png")))
            print(result)
            return 0
        written = write_xaml(rendered)
        if written:
            print(f"wrote {XAML_PATH.relative_to(ROOT)}")
        if args.init:
            bootstrap_fig()
        if args.fig or args.init:
            result = sync_fig(data)
            print(result)
        if not written and not (args.fig or args.init):
            print("design tokens already up to date")
        return 0
    except TokenError as error:
        print(f"design sync: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
