# ADR 0011 — Modules supply surface data, the host owns its controls

Status: accepted · Owner: rook · Read next: [Module surfaces](../module-surfaces.md), [ADR 0010](0010-game-branding.md)

A module can add a desktop screen and one module can own the shared game catalog, but the desktop
shell still owns layout, focus, input, navigation and safety. The catalog is product data shared
with the CLI, not a private widget tree for one client.

## Decision

1. A module contributes a versioned data-only `ModuleSurface`: titled sections with informational
   items, plus an optional `SurfaceCatalog` of game entries and named collections. A section item
   may name an existing `GameId` to open its workspace; otherwise it is display-only. The catalog
   links entries to existing game cards by id, carries canonical entry ids, aliases, hidden and
   favorite state, membership order, and presentation overrides. It never supplies a command line,
   XAML or UI code.
2. The host owns rendering, layout, focus, input hints, navigation, safety and Play mode. No host
   switch names a module or surface id. Ordinary version 1 screens may place links, groups and
   bounded vector glyphs in host-defined slots. Built-ins register through the same layout;
   only the host can require a placement or supply a control factory. The first version 1
   surface with a catalog supplies Library and Play catalog data.
   A catalog surface is not also an ordinary screen; optional sections on it render with Library
   and never replace Play's layout. Desktop and Play are persisted presentation modes over the
   single Library route, so switching presentations preserves the route, history, selections and
   other screens instead of navigating. Game ids, canonical catalog ids and client row keys stay
   distinct and aliases resolve in the owning provider.
3. A module registers `IModuleSurfaceProvider` for its generation and reads or edits through the
   typed `ISurfaceApi` capability. Ordinary modules supply `Catalog`-null version-1 surfaces with
   sections, informational items and links to existing games; a provider's surface id must start
   with its admitted owner namespace. The catalog role is admission policy, not a module or
   surface id literal: the loader derives it from validated manifest metadata (both
   `library:catalog` and `library:organize` capabilities, `library` in `contributes.commandRoots`,
   a runtime `module.Groups` entry named `library`, and trusted in-process placement rechecked at
   invocation) and stamps at most one admitted candidate; ambiguity stamps none and warns. A
   host-owned explicit registration (owner null, host/tests only) is trusted. Only the stamped
   organizer or host registration may declare a catalog; multiple catalog surfaces are denied as
   `surface.ambiguous`, and duplicate surface ids are denied. Only that catalog surface receives
   catalog edits (`SurfaceEdit`) and imports; read-only surfaces decline them (`surface.edit-unsupported`).
   There is no guest forwarding: guest or sandboxed contributions are refused fail-closed. The
   catalog owns shared favorites, named collections and membership. The desktop keeps local view
   preferences, layout, sidebar pins, registry discovery/install and launch targets. Legacy local
   favorites and collections migrate explicitly as an additive, idempotent import through the
   admitted library catalog provider, never as a second writable store or a silent fallback
   write.
4. Surfaces carry their own `Version` (`1`). The host skips an unknown version and refuses edits
   to it; an absent catalog differs from an authoritative empty catalog. The surface contract is
   additive within host contract 5: a module without a provider, a disabled provider or an older
   client keeps the installed-game Library and its local preferences.

## Consequences

The CLI, daemon, Library and Play read one overlay and one alias set. A new screen or catalog
provider is data and registration, not a host edit. Arbitrary UI, unrestricted commands, account
data, launch arguments and bytecode remain outside the contract; the author surface and limits are
in [module surfaces](../module-surfaces.md).
