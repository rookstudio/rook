# Licensing

Rook is multi-licensed by component. The SPDX identifier in this table is authoritative for a
path; a more specific path wins over a broader one.

| Path | SPDX | Why |
|---|---|---|
| `src/`, `daemon/`, `modules/`, `net/`, `protocol/`, `samples/`, `tests/`, `tools/`, `scripts/`, `workspace/` | MPL-2.0 | Platform implementation |
| `src/Re.Module.Contracts/` | Apache-2.0 | Public module contract package; no implementation |
| `apps/desktop/*.md` | CC-BY-4.0 | Desktop prose |
| `apps/desktop/` | GPL-3.0-only | Compiles the GPL-3.0-only `prism_ui` submodule into the bundle |
| `docs/`, `README.md`, `STATUS.md`, `CONTRIBUTING.md`, `SECURITY.md`, `*.md` | CC-BY-4.0 | Prose, not code |
| `artifacts/` | generated | Not source; covered by the license of its inputs |
| `LICENSES/` | license texts | Not licensed content |

The full texts are in [`LICENSE`](LICENSE) (MPL-2.0) and [`LICENSES/`](LICENSES/).

NuGet packages declare their own `PackageLicenseExpression`: `MPL-2.0` by default, `Apache-2.0`
for `Re.Module.Contracts`, and `MPL-2.0 AND Apache-2.0` for `Re.Module.Sdk`, which bundles the
contract assemblies together with the implementation.
