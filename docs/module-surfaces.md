# Module surfaces

Status: current · Owner: rook · Read next: [module-sdk.md](module-sdk.md), [ADR 0011](adr/0011-module-surfaces.md)

A module can add a desktop screen or supply the shared game catalog without UI code. The shell owns
navigation, layout preferences and confirmation; the bundled [Play presentation](desktop-modules-roadmap.md)
renders the same catalog as Library. The daemon carries data only ([ADR 0011](adr/0011-module-surfaces.md)).

## Author contribution

Records live in `Re.Module.Contracts` (`Re.Product`): `ModuleSurface`, `SurfaceSection`,
`SurfaceItem`, `SurfaceCatalog`, `SurfaceGame`, `SurfaceCollection`. Implement
`IModuleSurfaceProvider` and register during `Configure` (`builder.Services.Find<IModuleSurfaceRegistry>()?.Register(provider)`).
`ReadAsync` returns `ModuleSurface` with `Version = 1`, `Title`, titled `Sections`, and qualified `Id`
starting with the admitted owner namespace (`<owner>.<name>`). Ordinary modules supply `Catalog`-null
surfaces with sections, informational items, optional package offers and `GameId` links that open a
game workspace. Surface mounts use `SurfaceMount(id, surfaceSlot) { Glyph, SectionId, ... }` with
`SurfaceSlots.Sidebar`/`AppBar`/`Group`/`Game`; glyphs are built-in `GlyphKind` (`Store`, `Layers`,
`Gamepad`; unknown → `Modules`) or 24×24 outline paths (`M L H V Q C Z`, decimal 0–24, ≤1024 chars
per path, optional detail layer; `Rotation`/`DetailRotation` −360..360; `Lift` −4..4 units; host
drives motion).

A catalog provider may carry sections plus `Catalog`: `SurfaceGame` links canonical `Id` to an
existing card `GameId` with `Title`, optional `Aliases`/`Hidden`/`Favorite`/`Image`/`Branding`
overrides; `SurfaceCollection` maps a name to ordered canonical entry ids; absent `Catalog` = no
shared catalog, present empty = authoritative.

Catalog role is admission policy, not a hardcoded id: loader derives organizer eligibility from
`library:catalog` + `library:organize` capabilities, `library` in `contributes.commandRoots`, runtime
`module.Groups` entry `library`, and trusted in-process placement (rechecked at invocation). Exactly
one candidate gets `CanOrganizeCatalog`; multiple candidates get no stamp + ambiguity warning.
Host-owned explicit registration (`owner` null, host/tests only) is trusted. Multiple valid catalog
surfaces → `surface.ambiguous` (omitted with diagnostic, refused on edit); duplicate surface ids
denied. Guest/sandboxed contributions fail closed (no forwarding).

Catalog providers implement `EditAsync` for `SurfaceEdit` (`SetFavorite`, `CreateCollection`,
`RenameCollection`, `DeleteCollection`, `SetMember`, `Import`). `Import` merges additively and
idempotently, preserving missing keys/prior data. Read-only providers refuse (`surface.edit-unsupported`);
errors: `surface.not-found`, `surface.not-editable`, `surface.version-unsupported`. Provider owns
storage; host owns routing/authorization/validation/redaction/invalidation. Successful edit returns
authoritative surface and invalidates `surfaces`. Clients read overview surfaces only with
`IncludeSurfaces` and call `ISurfaceApi.EditSurfaceAsync` when available, replacing view with the
returned snapshot. CLI and Play see the same overlay/aliases.

Bundled `library` (`library.catalog`, owner `library`) owns the writable shared catalog over the
overlay and collections. `steam` registers `steam.status` (owner `steam`, title `Steam`, v1,
`Catalog = null`): read-only screen with `Steam`/`Installed games` sections from the shared discovery
snapshot only (no scan, disk/network work, paths, account/session data or tool/uninstalled apps);
links ≤128 installed games to `steam:<appid>` cards, adds summary when truncated or info when empty,
bounds/sanitizes text, non-editable (`SteamModuleTests`); contributes sidebar link, optional
installed-games group and workspace link. `proton` supplies `proton.tools` (local tools, managed
builds, catalog offers, optional app-bar shortcut); opening never installs/updates/launches.

## Native views and package offers

Keep backend + optional Desktop project under one module with one id/manifest/version. Implement
`IDesktopSurface` in the [Desktop SDK](../apps/desktop/Rook.Desktop.Sdk/) against existing
`SurfaceId`; return false from `CanRender` for unsupported snapshots. Use `DesktopSurfaceContext`
to build a view, go back and refresh; release subscriptions on disposal. Backend still declares
placement; view registers no second link. For links/groups `IDesktopPlacements.CreatePlacement`
supplies a custom control or null for standard; default data context is `IDesktopDestination`
(`Screen`, `IsCurrent`, `Open`). App-bar/game actions use the host renderer.

Start from the [companion template](../apps/desktop/Examples/Sample.Shelf/Desktop/) and
[independent control library](../apps/desktop/Examples/Sample.Controls/). Project name
`Desktop/<module folder>.Desktop.csproj`; exclude `Desktop/**` from backend; set `DesktopRoot` to the
launcher `apps/desktop` when building outside this tree; match .NET/Desktop SDK/Respect/Avalonia
identities. `Desktop/desktop.json` names one qualified surface, one public `IDesktopSurface` type
with parameterless constructor, its assembly and every private managed DLL; package files at root
before signing, never bundle host copies. See [bundled views](adr/0012-bundled-desktop-views.md) and
[session approval](adr/0013-desktop-session-trust.md).

For an eligible installed module open **Manage modules → Installed → Details**, review publisher,
DLL names/digests, acknowledge the warning and select **Run view until exit**. Leaving it clear keeps
the standard screen; restart returns to data-only. Native-code approval is not persisted and grants
no backend privileges.

An `ISurfacePackageInstaller` provider attaches `SurfacePackage` to an offer's `SurfaceItem` with a
revision identifying exact install inputs, display metadata and availability. Keep sources/paths/
execution in the provider; views pass only an item id to `RequestInstall`. The shell requests an
`ISurfaceInstallApi` plan, confirms and tracks the operation; recheck revision/eligibility, refuse
replacement, honor cancellation. It grants no catalog edits. Without the native view, sections stay
readable and the CLI stays independent. `Target` distinguishes destinations, `ReleaseTag` gives
version notes, `UpdateFrom` marks a newer side-by-side offer, `RelatedItemId` links usage rows. For
removal implement `ISurfacePackageRemover`, set `CanRemove` only on eligible installed items;
`RequestRemove` opens separate review (install consent never authorizes deletion) and rechecks
ownership/usage/revision.

## Placements and limitations

**More options → Customize layout…** shows/hides/reorders/resets sidebar entries, app-bar tools and
game links; Play/Library stay available; Favorites, Recently played and the module manager are
opt-in; hiding Pinned/Collections keeps contents; recovery menu is not customizable. A screen
declares up to 16 `Mounts` (omit = single sidebar link; empty = none), unique stable `Id` per
surface, `Title` defaults to screen/section title, `Order` 0–1000 default 300 before user ordering,
`HiddenByDefault` makes a placement opt-in; providers cannot require placements. `Sidebar`/`AppBar`
open the screen (optional `SectionId`); first two visible provider tools fit app bar, others go to
**More options**. `Group` turns a required section into a collapsible sidebar group (game rows open
workspace; info rows select on screen). `Game` appears only in workspaces referenced by `GameId` in
the required section and opens the matching row.

- Surfaces are data, not UI: no XAML/Avalonia/assembly refs/command lines/launch args/account data/bytecode/arbitrary navigation; host owns controls.
- Only the single stamped in-process organizer (or trusted host registration) owns the writable catalog; no hardcoded owner/surface id; multiple catalog surfaces `surface.ambiguous`, duplicate ids denied, guests fail closed. One catalog store, not a second library DB/preferences copy.
- Version 1 covers placements, sections, game links, package offers and catalog; no new bindings/dialogs/consent/layout primitives/routes/commands. A catalog surface is not an ordinary sidebar screen; its sections render with Library.
- Local preferences stay local (window/theme/route, Desktop/Play mode, layout/sort/density/captions, collapsed sections, placement visibility/order, pins); shared catalog covers membership, order, hidden/title/image/branding overrides, favorites and named collections. Registry discovery/install and Play launch targets stay outside.
- Missing/disabled/failing provider keeps installed-game access and local preferences; no alternate store written. Legacy favorites/collections migrate only through the admitted library catalog provider's explicit additive import, normalizing row keys/game ids/aliases once.

## Desktop behavior and compatibility

Version-1 non-catalog surfaces render as host-placed screens: titled sections/items, `GameId` opens
workspace, info items select in place, Back/Refresh host-owned; arrows/Home/End/PageUp/PageDown +
Enter/Space and Escape-back plus gamepad d-pad/Previous/Next/Accept/Back navigate; focus moves on
show. A game keeps the parent shelf while available, else Back returns to Library. Missing/
unsupported route returns to Overview and clears stale history with a diagnostic.

The first supported v1 catalog surface drives shared Library/Play catalogs (favorites, collections,
ordering, hidden entries, aliases), is not a sidebar screen; sections render above Library and hide
when empty, never overlay Play. Favorite/collection actions use `ISurfaceApi` + returned snapshot;
layout/filters/sort/density/sidebar/presentation/pins stay local. Desktop/Play are persisted shell
presentations over the single Library route: switching adds no history and preserves route, parent
shelf, selections, query and other screens; management/other screens keep Play mode when opened from
it. A legacy `lastRoute = play` restores as `library` route in Play presentation without diagnostic.
With catalog + daemon, Library shows app-bar **Presentation** (management) / **Manage library**
(Play shelf); explicit Desktop/Play switch is in **More options**, independent of Couch/controllers.
Play stays reachable without Couch/controller; rail/app bar stay visible outside Couch; controller
navigation reaches management/other/surface screens with Play mode retained; selection, shelf group
and query intent survive routes. Missing/failing catalog keeps installed cards/preferences. Gallery
preview renders an isolated sample via `ISurfaceApi` with temporary state.

Surface data is additive within host contract 5 (no new API generation): `Version = 1`; unknown
versions skipped in overview and refused on edit (`surface.version-unsupported`); clients render only
supported versions. Older module/client without provider/`IncludeSurfaces` keeps existing experience.
Provider read failure isolates as `surface.unavailable`; malformed/dangerous/ambiguous surfaces skip
with `surface.invalid`/`surface.ambiguous`; `ISurfaceApi` optional (absence → capability-unavailable);
guests fail closed; removed/unsupported route returns to Overview with diagnostic; no provider change
removes existing cards/shelves/consent/targets/branding.
