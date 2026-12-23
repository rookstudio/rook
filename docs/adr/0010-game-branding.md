# ADR 0010 — Games describe their identity, not their controls

Status: accepted · Owner: rook · Read next: [Module SDK](../module-sdk.md), [Game modules](../game-module.md)

A cover is not a wordmark. Local recipes and store catalogs can provide both, while a game
module may want distinctive lettering without shipping an image. The game chooses its assets
and an optional shared text treatment. The host chooses layout, typography, input and focus.
No surface selects a treatment by game id or loads a module's UI code.

The canonical display name remains usable without graphics. An older surface can ignore
branding, and a missing asset or unfamiliar hint must not prevent selection or launch.
