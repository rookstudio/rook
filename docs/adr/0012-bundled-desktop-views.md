# ADR 0012 — One module can supply a bundled desktop view

Status: accepted · Owner: rook / Desktop · Read next: [Module surfaces](../module-surfaces.md), [Desktop roadmap](../desktop-modules-roadmap.md)

[ADR 0011](0011-module-surfaces.md) keeps the wire contract data-only. A runner catalog needs
local grouping and version selection, but neither arbitrary markup on the wire nor a second
extension with a separate lifecycle is necessary.

## Decision

A trusted build may register a module's optional Desktop assembly against its existing surface
id. The shell supplies the route, frame and scoped actions. The registered factory owns the
controls inside the frame, using the same Desktop SDK and Respect as built-in presentations.
The module keeps one manifest, package and version. Its backend never references the view.
An absent factory or unsupported snapshot leaves the standard sections available.

A package offer is data. An optional provider capability implements installation, independently
of catalog organization. The desktop requests review by item id; the daemon resolves the owner
and pinned revision, plans effects and requires consent before starting an operation. A view
cannot substitute a URL, command, path or another provider's install recipe in this API.

## Consequences

Registration is part of the trusted application build. No process discovers or executes a view
by scanning an installed module. An assembly compiled into Desktop has the privileges of the
user, not a sandbox. No manifest declaration, remote snapshot or guest grant confers that trust.
Third-party native loading needs a separate admission and recovery decision. A provider can
ship without any UI assembly; neither CLI nor daemon starts Avalonia for a surface.
