Status: in progress, source builds only · Owner: rook / Desktop · Read next: [Module surfaces](module-surfaces.md), [ADR 0011](adr/0011-module-surfaces.md), [GUI contract](gui-contract.md)

# Desktop modules: one shell, one authoring model

**Build Rook's screens as if their authors worked outside the launcher.** Give authors a short path
to a screen that looks and behaves like Rook, and allow a custom control when standard ones do not
fit. Replacing the shell is not a goal.

## What stays common

| Owner | Responsibility |
|---|---|
| Desktop shell | Window, navigation/Back history, focus between regions, input, Appearance (theme, accent, icon style, icon animation), layout preferences, sidebar navigation indicators and module status, recovery and consent; decides required contributions |
| Desktop SDK | One way to register a page, link, group or action; one lifetime for views/subscriptions; optional `IDesktopNavigationStatus` for native sidebar badge/activity; exposes only needed context, not window, internal view models or a service locator |
| Respect UI | Shared tokens, the public `Respect.Avalonia.UI` controls and interaction patterns across built-ins, examples and modules |
| Feature module | Content, local state, custom views and domain interactions; product operations still use the typed daemon interface |

**Required is policy, not a privileged interface.** Play must remain available but compiles against
the same public references as an independently built module. Pinned and Collections remain optional
placements. Related features may ship together and still toggle independently.

**Data and native code carry separate decisions.** A data-only surface, bounded `SurfaceForm` value
or `GameTab`/`GameMenu` placement renders through host controls and needs no Desktop assembly or
native-view approval. An editable form still requires a reviewed plan and a per-submission
`ConsentGrant` bound to that change and its effects. A separately installed native view needs
explicit session approval of its reviewed files ([ADR 0013](adr/0013-desktop-session-trust.md));
that approval is not persisted and does not authorize form changes.

## The author's path

1. **Use existing surfaces when data is enough.** Keep [the data-only contract](module-surfaces.md) for sections, links, groups, glyphs, bounded forms and workspace game tabs.
2. **Compose a native page when interaction needs it.** An optional desktop assembly in the module package supplies compiled Avalonia views; start from the public `Respect.Avalonia.UI` controls (`ui:PageHeader`, `ui:PageToolbar`, `ui:PageTab`, `ui:DetailCard`, `ui:ActionRow`) and the same states and operation feedback. Include `avares://Respect.Avalonia.UI/Theme.axaml` after `FluentTheme`; inherited data context, responsive reflow, accessible labels and light/dark tokens need no app-local styles for basics. Page navigation and scope stay distinct: a `ui:PageTab` marks the current page with an accent underline `SelectionMarker`, while mutually exclusive scope switches (Library layout modes, Proton's Steam/Rook scopes, Sharing's Received/My shares scopes) use the shared segmented style with a filled accent `SelectionMarker`, in both themes. Both kinds share placement identity, ordering, visibility and navigation; the same destination must not appear twice. Native sidebar status belongs on the existing destination link, not a page bar: implement `IDesktopNavigationStatus` (`Badge`, `IsBusy`) on the view or its data context, and the shell mirrors it onto `ui:NavigationItem` (`Badge`, `IsBusy`) while that route is active, clearing it on deactivation, detach or view replacement.
3. **Customize locally.** Inherit theme tokens (including the host's accent, icon style and icon animation), spacing, typography, focus indicators and motion preferences; scope resources to the view; never replace global styles, intercept unrelated shortcuts or reach into another module's tree.
4. **Share by ordinary dependency.** Reusable controls live in `Respect.Avalonia.UI`; additional styles/helpers may ship as a versioned UI library referenced at build time, with no launcher entry point. Keep host-owned SDK, Avalonia and Respect identities shared; no second plugin registry. Promote a pattern into the common kit only after two real consumers need it, it can be named without a provider or game, and migration removes duplicates. Gallery previews the controls; Library, Play, Discover, Proton and Sharing use them.

## Desktop UX checklist

Before adding a view, find its closest working consumer and inspect the shared component in
[Respect.Avalonia.UI](../apps/desktop/Respect.Avalonia.UI/). Reuse behavior, not just colors.
If something is missing, name the missing capability before adding a local control. Keep
single-use composition local; extend the kit for a second consumer and migrate both.

| Decision | Start here | Avoid |
|---|---|---|
| Page and navigation | `PageHeader`, `PageToolbar`, `PageTab` as in Library. Align Back and title with the tools they govern; reflow at compact widths. | Stacked empty header bands, a new tab for each action. |
| One scope or layout at a time | Library's segmented switch and `SelectionMarker`; use the same pattern for source or owner. | Treating a filter as navigation, drawing selection with the focus outline. |
| Input and feedback | Themed search fields, dropdowns, `Glyph`, `NavigationItem` and `IDesktopNavigationStatus`. Keep focus visible and shortcuts centered. | Hard-coded black/white states, a loading bar shifting the page, scaling an entire pressed row. |
| Manage many items | `DetailCard` and `ActionRow` for related controls; selectable groups, search and an inspector for collections. | One tall list of expanded forms or a dialog per row. |
| Choose a workflow | A page with sources for create/import/browse, a modal for one bounded decision, a menu for short commands. | A context menu acting as an editor, or duplicating the same information on several levels. |

- Let the game describe its terminology, presentation, sources and supported actions through
  the [desktop SDK](../apps/desktop/Rook.Desktop.Sdk/). Do not infer capabilities from IDs.
  Exercise the empty, one-instance and many-instance paths. Keep creation by the selector,
  launch by the selected instance, sharing on that instance, and view settings by the view.
- Default to a direct everyday action. Keep technical review under **Detailed**; never bypass
  trust, destructive choices or required consent. Route long work through host operations
  with game and target context where available. Closing a view must not cancel work.
- Retain selection, artwork and focus across refreshes. Offer a visible drop target, cancel
  and a non-drag alternative. Check keyboard navigation, controller where supported, reduced
  motion, long names, light/dark and narrow/wide layouts on the actual consuming surface.
  Verify busy, empty, error and retry states, not just the populated gallery preview.

## Delivery order and exit criteria

1. **Prove the smallest interface with Play.** Bundled [Play](../apps/desktop/Rook.Desktop.Play/) supplies the view, selection and controller interactions through the [desktop SDK](../apps/desktop/Rook.Desktop.Sdk/). The shell supplies catalog, launch review, the required placement, Back, focus and Couch mode. Presentation session survives view replacement; a detached view releases subscriptions. Build-time reference only.
2. **Prove a second author with Proton.** The Linux `proton` module supplies the backend and a sibling Desktop project grouping builds, installed runners and host-confirmed installation. The route falls back to sections without a compatible view; CLI has no Desktop dependency. [ADR 0012](adr/0012-bundled-desktop-views.md) limits this to trusted builds.
3. **Admit optional desktop code deliberately.** [Session trust](adr/0013-desktop-session-trust.md) binds approval to a signed companion and private dependencies; unapproved code stays inert. Restart for a clean session, including after a broken view.
4. **Migrate by feature, not file.** [Library](../apps/desktop/Rook.Desktop.Library/) owns its view, Pinned and Collections; [Discover](../apps/desktop/Rook.Desktop.Discover/) owns search/offers and shares catalog components. Placement keys, user order, hidden groups and the shared catalog are independent of assembly boundaries.
5. **Prove reuse outside the host.** The [author template](../apps/desktop/Examples/Sample.Shelf/Desktop/) consumes a [standalone control](../apps/desktop/Examples/Sample.Controls/) without referencing the launcher app. Preview `desktop-queues` in `Rook.Desktop.Gallery`; check light/dark, accent and icon styles, narrow/wide, keyboard, pointer, controller and reduced motion. Source-build SDK, not a published binary promise.

**Stop condition:** a new author can build a coherent interactive page, share a specialized control
and place it beside built-ins without changing the launcher, while Rook retains navigation, recovery
and recognition. No universal UI language, replaceable window manager or public hook for every
internal control is needed.
