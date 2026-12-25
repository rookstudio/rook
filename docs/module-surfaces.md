Status: current · Owner: rook · Read next: [module-sdk.md](module-sdk.md), [ADR 0011](adr/0011-module-surfaces.md)

# Module surfaces

A module can add a desktop screen or supply the shared game catalog without UI code. The shell owns
navigation, layout preferences, confirmation and form review; the bundled
[Play presentation](desktop-modules-roadmap.md) renders the same catalog as Library. The daemon
carries data only ([ADR 0011](adr/0011-module-surfaces.md)).

## Author contribution

Records live in `Re.Module.Contracts` (`Re.Product`): `ModuleSurface`, `SurfaceSection`,
`SurfaceItem`, `SurfaceCatalog`, `SurfaceGame`, `SurfaceCollection`, `SurfaceForm`,
`SurfaceFormRequest`. Implement `IModuleSurfaceProvider` and register during `Configure`
(`builder.Services.Find<IModuleSurfaceRegistry>()?.Register(provider)`).
`ReadAsync` returns `ModuleSurface` with `Version = 1`, `Title`, titled `Sections`, and qualified `Id`
starting with the admitted owner namespace (`<owner>.<name>`). Ordinary modules supply `Catalog`-null
surfaces with sections, informational items, optional package offers, bounded forms and `GameId`
links that open a game workspace. Surface mounts use
`SurfaceMount(id, surfaceSlot) { Glyph, SectionId, ... }` with
`SurfaceSlots.Sidebar`/`AppBar`/`Group`/`Game`/`GameTab`/`GameMenu`; glyphs are built-in `GlyphKind`
(`Store`, `Layers`, `Gamepad`; unknown → `Modules`) or 24×24 outline paths (`M L H V Q C Z`, decimal
0–24, ≤1024 chars per path, optional detail layer; `Rotation`/`DetailRotation` −360..360; `Lift`
−4..4 units; host drives motion).

`SurfaceItem.Form` carries a bounded `SurfaceForm(IReadOnlyList<Re.Vocab.Core.SettingField> Fields,
string? Submit = null, string? Revision = null, IReadOnlyList<string>? Effects = null)`. `GameId`
is allowed alongside `Form`; `Package` never is. Fields reuse `SettingField` types `string`, `int`,
`bool` and `enum`: at most 32 fields and 128 enum choices; editable values are required nonblank
single-line ≤512 chars (`int` invariant `Int32`, `bool` `true`/`false`, `enum` one of `Choices`);
defaults may be null and must satisfy the field type; read-only fields display without editing. No
secrets, tokens, URLs, credentials, init scripts or arbitrary arguments. A null `Submit` makes the
whole form read-only with no revision or effects. A non-null `Submit` is the human action verb;
zero-field actions are allowed and require a non-empty provider-owned `Revision` (≤128 chars
`[A-Za-z0-9._:-]`, a digest of relevant stable state, never a path or data value) and one to four
unique closed effects in `Effects` (`write`, `delete`, `network`, `process`). Item ids are unique
across the surface.

Implement `ISurfaceFormProvider` (an `IModuleSurfaceProvider`) to add
`SubmitAsync(SurfaceFormRequest request, CancellationToken ct)`.
`SurfaceFormRequest(SurfaceId, ItemId, Revision, Values)` carries only exact editable keys. The host
validates shape, re-resolves stale or changed revisions and checks the exact action and grants before calling
the provider; the provider validates semantics, revision and existing permissions before writing and
refuses with `SurfaceEditException`. In Standard mode saving a routine edit is the confirmation;
Detailed mode shows individual permissions first. Read-only checks write nothing and no second store is
created. Host invalidation and a fresh read follow a completed submission. Host refusals use
`surface.form-unsupported`, `surface.form-read-only`, `surface.item-not-found`,
`surface.form-input-invalid`, `surface.form-stale` and `surface.form-rejected`; a provider's safe
`SurfaceEditException` code is preserved.

Optional `ISurfaceExchangeProvider` (an `IModuleSurfaceProvider`) adds private live actions for a
surface. `Exchanges` declares every action and its effect tokens from `SurfaceFormEffects`
(`write`, `delete`, `network`, `process`; empty list means read-only; at most four distinct tokens;
an unknown action or token is refused rather than inferred from the request).
`ExchangeAsync(SurfaceExchangeRequest request, CancellationToken ct)` receives
`SurfaceExchangeRequest(SurfaceId, Action, ItemId, Input, Options, Revision)` with only bounded
fields: action ≤128 token chars, item id and revision ≤128 safe-token chars, input ≤128 Ki chars
and 256 KiB UTF-8, at most 16 options with safe names ≤64 chars and control-free values ≤512
chars. It returns a short-lived `SurfaceExchangeResult(Output, Sections, Revision)`; output is
≤128 Ki chars and 256 KiB UTF-8, the serialized result ≤512 KiB, and returned sections obey the
ordinary surface rules. Provider refusals throw `SurfaceEditException` with a safe code; host
errors use `surface.exchange-unsupported`, `surface.exchange-invalid`,
`surface.exchange-too-large`, `surface.item-not-found` and `surface.exchange-rejected`.

A read-only exchange runs directly through `ISurfaceExchangeApi.ExchangeSurfaceAsync` and returns
its result only to the caller: output and sections never enter overview, history, events, logs,
operations or diagnostics, and raw inputs/options are redacted from errors. An effectful exchange
is refused on that direct path with `consent.required`: the host first resolves
`PlanSurfaceExchangeAsync` (which never calls the provider or echoes inputs) and then submits the
identical request plus a matching `ConsentGrant` through `SubmitSurfaceExchangeAsync`. The plan
binds owner, exact surface/action/item, revision, sorted options, input and the provider's declared
effects and current snapshot; stale state, changed declarations or cancellation refuse without
execution or a persisted operation. Providers recheck semantics, revision and existing permissions
before acting. Desktop native views call the scoped `DesktopSurfaceContext.ExchangeAsync` delegate
for their live surface instead of reaching the daemon; the host handles review, consent and safe
refusal display. Results are never cached as surface state.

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
overlay and collections. `steam` registers `steam.status` (owner `steam`, title `Steam`, v1, `Catalog = null`): one
read-only app-bar status entry from the shared discovery snapshot only (no scan, disk/network work,
paths, account/session data, tool list or game list). Its single row reports `Steam connected` or
`Steam not found` with the installed-game count (or that no games were found / client launch is
unavailable); it carries no `GameId` and no workspace, tab or menu mounts, and refuses edits.
Installed Steam titles stay only the existing Library cards (`steam:<appid>`); the surface adds no
second library or navigation entry (`SteamModuleTests`). `proton` supplies `proton.tools` (local
tools, managed builds, catalog offers, optional app-bar shortcut); opening never
installs/updates/launches. Its
`proton.games.steam` rows carry `GameId=steam:<appid>` and an `Apply mapping` form (write effect)
with one closed enum of `Default` plus discovered tool labels (or an unavailable-current label);
its `proton.games.rook` rows carry `GameId=<recipe id>` and an `Apply runner` form only when
`ILibraryRecipeAuthority` also implements optional `Re.Product.ILibraryProfileRunnerAuthority`;
absent authority leaves `Form` null. That form offers `Default`, installed managed runners and an
unavailable-current label when the saved runner is missing. Its
`SetProfileRunnerAsync(gameId, profileId, expectedRunnerId, runnerId, ct)` clears only `RunnerId`
for a blank target, resolves a nonblank id only from installed managed runners through the existing
compatibility point (never raw executables, arguments or paths), preserves other fields and the
default flag, and refuses stale or invalid/uninstalled targets. Both forms carry a provider-owned
digest revision and validate live state before writing; they accept no paths, launch options,
executable/argument strings or arbitrary ids, and an unavailable current choice is a no-op after
validation. Steam refuses while the client runs; Rook changes go through the library's atomic
profile update. Proton mounts game tools; Sharing and Netplay contribute menu actions, not game
tabs. An empty game section omits those mounts so the rest of the surface stays valid.

## Native views and package offers

Keep backend + optional Desktop project under one module with one id/manifest/version. Implement
`IDesktopSurface` in the [Desktop SDK](../apps/desktop/Rook.Desktop.Sdk/) against existing
`SurfaceId`; return false from `CanRender` for unsupported snapshots. Use `DesktopSurfaceContext`
to build a view, go back and refresh; release subscriptions on disposal. Backend still declares
placement; view registers no second link. For links/groups `IDesktopPlacements.CreatePlacement`
supplies a custom control or null for standard; default data context is `IDesktopDestination`
(`Screen`, `IsCurrent`, `Open`). App-bar/game actions use the host renderer.

`DesktopSurfaceContext` carries only host actions scoped to its live snapshot. `RequestInstall`,
`RequestRemove` and `RequestForm` use live item ids as above. `RefreshAsync` is an awaitable refresh
of the active route (null when unavailable) so module activity stays tracked while the snapshot
reloads, including when the host replaces the view; `Refresh` remains available. `ExchangeAsync`
runs one declared private surface exchange the host plans and requires reviewed consent for any
declared effect, returns only the short-lived direct result, surfaces refusals as typed API
exceptions safe for display, and throws `OperationCanceledException` on host/user cancellation; it
is null when the host has no exchange capability. `OpenGame(itemId)` opens the workspace for a live
item that has a canonical game id; `OpenGameAtTarget(itemId, targetId)` opens it and selects the
supplied local target in desktop session state only when that target exists (never persisted; null
target behaves like `OpenGame`). `OpenModules` and `OpenLibrary` use normal host navigation; each is
null when the host provides no navigation. `Profiles` exposes `IDesktopProfileExchange?` only to
trusted bundled companions and only while the bundled Sharing surface is live and available; it is
null for separately installed third-party views. The bundled Sharing view implements the build-time
`IDesktopProfileExchangeFactory`: `Profiles(gameId)` lists owned profiles, `ReceiveAsync(code,
gameId, ct)` previews through Sharing's own reviewed import and returns true only after explicit
consent (false when declined or cancelled, writing nothing before true), and `ExportAsync(profileId,
ct)` returns a code only for an explicitly selected owned profile. `ReviewHost` exposes
`IDesktopReviewHost?` to trusted views only: `ShowReviewAsync(content, decision, ct)` shows
module-authored review content in a host overlay above the route and below host consent/prompt
dialogs, returning the decision or false on cancellation. Same-surface module views use these
delegates instead of reaching the daemon or another module's provider directly.

Native views may publish optional sidebar status without adding a second placement: implement
`IDesktopNavigationStatus` (`object? Badge` short text or Avalonia content, `bool IsBusy`, and
`event EventHandler? Changed` raised when either changes) on the view or its data context. The host
mirrors the status onto the surface's existing sidebar or group `NavigationItem` (`Badge`, `IsBusy`)
only while that route is active with a live native view, and clears and releases the source when the
route becomes inactive, the view detaches or the snapshot replaces the view; page bars need no
duplicate indicator. Bundled Sharing publishes its shared-profile count and activity, Netplay its
live-session count and activity, and Proton its available-updates count plus reload/update
activity.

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
no backend privileges. Shared controls live in `Respect.Avalonia.UI` (`ui:PageHeader`,
`ui:PageToolbar`, `ui:PageTab`, `ui:DetailCard`, `ui:ActionRow`) and inherit host tokens, theme and
light/dark colors; see the [desktop roadmap](desktop-modules-roadmap.md). Data-only surfaces and
forms need no Desktop assembly or native-view approval; form consent is separate and per submission.

`ISurfaceFormApi` (optional in `Re.Product.Api`, not `IApplicationApi`) mirrors the install surface:
`PlanSurfaceFormAsync(request, ct)` returns an `EffectPlanView`; `SubmitSurfaceFormAsync(request,
consent, idempotencyKey, ct)` starts a cancellable operation. A matching plan binds the owner, exact
form/item, game when present, revision, effect set and canonical inputs. The confirmation shows the
reviewed change and effects before granting; cancellation or a stale revision refuses without
submitting. Raw inputs are never persisted or logged. The shell renders forms generically: read-only
forms show details without submit, editable forms review then confirm, and native views call
`DesktopSurfaceContext.RequestForm(itemId)` only for a present `Form`, with the callback scoped to
that surface's item id, instead of implementing provider logic.

`ISurfaceExchangeApi` (optional in `Re.Product.Api`, also not `IApplicationApi`) exposes the
private exchange described above: `ExchangeSurfaceAsync` runs only a read-only declared action,
`PlanSurfaceExchangeAsync` resolves a reviewed plan without invoking the provider, and
`SubmitSurfaceExchangeAsync` runs the matching action under a bound `ConsentGrant`. Results are
returned directly and never persisted, logged or listed; failures carry stable exchange codes and
redacted reasons. The daemon exposes only these calls plus a negotiated minor capability and
bounded exchange frames; older clients or daemons refuse before sending when the capability/minor
is absent.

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

**Appearance → Customize layout…** (also in **More options**, which stays reachable when Appearance is hidden) shows/hides/reorders/resets sidebar entries, app-bar tools and game links; Play/Library stay available; Favorites, Recently played and the module manager are
opt-in; hiding Pinned/Collections keeps contents; recovery menu is not customizable. A screen
declares up to 16 `Mounts` (omit = single sidebar link; empty = none), unique stable `Id` per
surface, `Title` defaults to screen/section title, `Order` 0–1000 default 300 before user ordering,
`HiddenByDefault` makes a placement opt-in; providers cannot require placements. `Sidebar`/`AppBar`
open the screen (optional `SectionId`); first two visible provider tools fit app bar, others go to
**More options**. A version-1, catalog-less surface whose mounts are all `AppBar` and whose single
section holds one static informational row (no `GameId`, `Form`, `Package` or `RelatedItemId`)
renders as an anchored status flyout on click instead of navigating; `steam.status` uses this for
the Steam connection/count status. `Group` turns a required section into a collapsible sidebar group (game rows open
workspace; info rows select on screen). `Game` appears only in workspaces referenced by `GameId` in
the required section and opens the matching row. `GameTab` (`game-tab`) and `GameMenu` (`game-menu`)
also require `SectionId` naming a section with at least one `GameId` item; providers omit the mount
when that section would have none so the rest of the surface stays valid. At runtime they apply
only to games with matching `GameId` items in that section: `GameTab` embeds the matching items in
the game workspace. An optional `SurfaceItem.TargetId` scopes the item to an exact target within
that game. `GameMenu` contributes actions on the selected instance and its context menu. A matching
editable form takes precedence over a game-wide form; never substitute another instance. Library
and Play open a matching tab, game-wide action, instance chooser or owning section as appropriate.
For a target-specific `GameTab`, an optional `IDesktopGameTab` companion can render that instance
in place. Return null for the standard item view. Use the supplied context for private exchanges:
the host rejects another target's items or a changed selection. In bundled tabs, invoke writes and
network requests only on explicit gestures. Standard mode can submit those ordinary actions
directly; detailed review still prompts. Recheck the target and revision before writing.
`Game` remains a distinct link. `ContentProfile.Categories` declares ordered tabs by kind and
the catalogs offered for each. An unavailable catalog can supply a reason instead of a search.

- Surfaces are data, not UI: no XAML/Avalonia/assembly refs/command lines/launch args/account data/bytecode/arbitrary navigation; host owns controls.
- Only the single stamped in-process organizer (or trusted host registration) owns the writable catalog; no hardcoded owner/surface id; multiple catalog surfaces `surface.ambiguous`, duplicate ids denied, guests fail closed. One catalog store, not a second library DB/preferences copy.
- Version 1 covers placements, sections, game links, package offers, catalog, reviewed forms, declared private exchanges and status-only app-bar flyouts; no XAML/bindings, arbitrary dialogs, routes, commands or blanket grants. A catalog surface is not an ordinary sidebar screen; its sections render with Library. A form or exchange grant covers one reviewed action, not native code or later changes.
- Local preferences stay local (window/route, Desktop/Play mode, Appearance theme/accent/icon style/icon animation, Library layout/view options/sort key and direction, collapsed sections, placement visibility/order, pins); shared catalog covers membership, order, hidden/title/image/branding overrides, favorites and named collections. Registry discovery/install and Play launch targets stay outside.
- Missing/disabled/failing provider keeps installed-game access and local preferences; no alternate store written. Legacy favorites/collections migrate only through the admitted library catalog provider's explicit additive import, normalizing row keys/game ids/aliases once.

## Desktop behavior and compatibility

Version-1 non-catalog surfaces render as host-placed screens: titled sections/items, `GameId` opens
workspace, info items select in place, Back/Refresh host-owned; arrows/Home/End/PageUp/PageDown +
Enter/Space and Escape-back plus gamepad d-pad/Previous/Next/Accept/Back navigate; focus moves on
show. A game keeps the parent shelf while available, else Back returns to Library. Missing/
unsupported route returns to Overview and clears stale history with a diagnostic.

Form rows resolve the authoritative live item: a null `Submit` shows details without submit;
an editable form previews the exact reviewed field changes and effects, then waits for consent and
cancels without submitting. A stale or changed revision refuses before provider execution and
requires refresh; a zero-field action submits empty values. A completed submission invalidates
`surfaces` and refreshes. A declared private exchange behaves the same way: its read-only actions
run directly for the requesting view; effectful actions show the host plan (declared effects and
safe detail, never raw inputs), require explicit confirmation and refuse on stale state, changed
declarations or cancellation without persisting an operation or result. `GameTab` adds workspace tabs only for matching items in the active game,
with the instance grid or overview first and keyboard navigation. Menu entries follow visibility
and order. Removing a provider clears stale tabs and returns to the first page. Surface rows use the shared `Respect.Avalonia.UI`
controls from the [desktop roadmap](desktop-modules-roadmap.md).

The first supported v1 catalog surface drives shared Library/Play catalogs (favorites, collections,
ordering, hidden entries, aliases), is not a sidebar screen; sections render above Library and hide
when empty, never overlay Play. Favorite/collection actions use `ISurfaceApi` + returned snapshot;
layout/filters/sort key and direction/view options/sidebar/presentation/pins stay local.
Desktop/Play are persisted shell presentations over the single Library route: switching adds no
history and preserves route, parent shelf, selections, query and other screens; management/other
screens keep Play mode when opened from it. A legacy `lastRoute = play` restores as `library` route in Play presentation without diagnostic.
With catalog + daemon, Library shows app-bar **Presentation** (management) / **Manage library**
(Play shelf); explicit Desktop/Play switch is in **More options**, independent of Couch/controllers.
Play stays reachable without Couch/controller; rail/app bar stay visible outside Couch; controller
navigation reaches management/other/surface screens with Play mode retained; selection, shelf group
and query intent survive routes. Missing/failing catalog keeps installed cards/preferences. Gallery
preview renders an isolated sample via `ISurfaceApi` with temporary state.

Surface data is additive within host contract 5 (no new API generation): `Version = 1`; unknown
versions skipped in overview and refused on edit (`surface.version-unsupported`); clients render only
supported versions. Older module/client without provider/`IncludeSurfaces` or daemon form/exchange
capability keeps existing experience. Provider read failure isolates as `surface.unavailable`;
malformed/dangerous/ambiguous surfaces skip with `surface.invalid`/`surface.ambiguous`; `ISurfaceApi`,
`ISurfaceFormApi` and `ISurfaceExchangeApi` are optional (absence → capability-unavailable, and
daemon exchange requires its negotiated capability/minor), a form item without
`ISurfaceFormProvider` refuses `surface.form-unsupported`, an undeclared exchange action refuses
`surface.exchange-unsupported`; guests fail closed; removed/unsupported route returns to Overview
with diagnostic; no provider change removes existing cards/shelves/consent/targets/branding.
