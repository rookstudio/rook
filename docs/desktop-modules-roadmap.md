# Desktop modules: one shell, one authoring model

Status: in progress, source builds only · Owner: rook / Desktop · Read next: [Module surfaces](module-surfaces.md), [ADR 0011](adr/0011-module-surfaces.md), [GUI contract](gui-contract.md)

**Build Rook's screens as if their authors worked outside the launcher.** Give authors a short path
to a screen that looks and behaves like Rook, and allow a custom control when standard ones do not
fit. Replacing the shell is not a goal.

## What stays common

| Owner | Responsibility |
|---|---|
| Desktop shell | Window, navigation/Back history, focus between regions, input, theme, layout preferences, recovery and consent; decides required contributions |
| Desktop SDK | One way to register a page, link, group or action; one lifetime for views/subscriptions; exposes only needed context, not window, internal view models or a service locator |
| Respect UI | Shared tokens, controls and interaction patterns across built-ins, examples and modules |
| Feature module | Content, local state, custom views and domain interactions; product operations still use the typed daemon interface |

**Required is policy, not a privileged interface.** Play must remain available but compiles against
the same public references as an independently built module. Pinned and Collections remain optional
placements. Related features may ship together and still toggle independently.

## The author's path

1. **Use existing surfaces when data is enough.** Keep [the data-only contract](module-surfaces.md) for sections, links, groups and glyphs.
2. **Compose a native page when interaction needs it.** An optional desktop assembly in the module package supplies compiled Avalonia views; start from the same page frame, toolbar, rows, states and operation feedback. Both kinds share placement identity, ordering, visibility and navigation; the same destination must not appear twice.
3. **Customize locally.** Inherit theme tokens, spacing, typography, focus indicators and motion preferences; scope resources to the view; never replace global styles, intercept unrelated shortcuts or reach into another module's tree.
4. **Share by ordinary dependency.** Reusable controls/styles/helpers may ship as a versioned UI library referenced at build time, with no launcher entry point. Keep host-owned SDK, Avalonia and Respect identities shared; no second plugin registry. Promote a pattern into the common kit only after two real consumers need it, it can be named without a provider or game, and migration removes duplicates.

## Delivery order and exit criteria

1. **Prove the smallest interface with Play.** Bundled [Play](../apps/desktop/Rook.Desktop.Play/) supplies the view, selection and controller interactions through the [desktop SDK](../apps/desktop/Rook.Desktop.Sdk/). The shell supplies catalog, launch review, the required placement, Back, focus and Couch mode. Presentation session survives view replacement; a detached view releases subscriptions. Build-time reference only.
2. **Prove a second author with Proton.** The Linux `proton` module supplies the backend and a sibling Desktop project grouping builds, installed runners and host-confirmed installation. The route falls back to sections without a compatible view; CLI has no Desktop dependency. [ADR 0012](adr/0012-bundled-desktop-views.md) limits this to trusted builds.
3. **Admit optional desktop code deliberately.** [Session trust](adr/0013-desktop-session-trust.md) binds approval to a signed companion and private dependencies; unapproved code stays inert. Restart for a clean session, including after a broken view.
4. **Migrate by feature, not file.** [Library](../apps/desktop/Rook.Desktop.Library/) owns its view, Pinned and Collections; [Discover](../apps/desktop/Rook.Desktop.Discover/) owns search/offers and shares catalog components. Placement keys, user order, hidden groups and the shared catalog are independent of assembly boundaries.
5. **Prove reuse outside the host.** The [author template](../apps/desktop/Examples/Sample.Shelf/Desktop/) consumes a [standalone control](../apps/desktop/Examples/Sample.Controls/) without referencing the launcher app. Preview `desktop-queues` in `Rook.Desktop.Gallery`; check light/dark, narrow/wide, keyboard, pointer, controller and reduced motion. Source-build SDK, not a published binary promise.

**Stop condition:** a new author can build a coherent interactive page, share a specialized control
and place it beside built-ins without changing the launcher, while Rook retains navigation, recovery
and recognition. No universal UI language, replaceable window manager or public hook for every
internal control is needed.
