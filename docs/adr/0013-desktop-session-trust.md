# ADR 0013 — Explicit, session-only trust for optional desktop views

Status: accepted · Owner: rook / Desktop · Read next: [Module surfaces](../module-surfaces.md), [Bundled desktop views](0012-bundled-desktop-views.md)

## Decision

[ADR 0011](0011-module-surfaces.md) remains the default: a surface is data, not a command to
load a DLL. [ADR 0012](0012-bundled-desktop-views.md) covers views compiled into a trusted
Desktop build. A separately installed companion may run only when the host admits the signed
package for in-process execution and the user explicitly approves the view in Desktop.
Installation, an existing backend grant and a valid signature are not Desktop approval.
A guest stays a guest. CLI and daemon may inspect package data but never instantiate the view.

The signed package contains one `desktop.json` descriptor. Its entry is scoped to the module's
namespace. Desktop presents the signer, module version, surface, entry assembly and digests of
all private assemblies. It requests fresh detail after acknowledgement and refuses a changed
package, generation or daemon epoch. The loader checks the exact bytes before execution and
shares framework and SDK identities with the host. A bundled view takes precedence.

## Consequences

A native view has the user's permissions. The load context is for dependency identity, **not a
sandbox**. Data-only surfaces and their reviewed forms are not native views and need no session
approval; a form's plan-bound `ConsentGrant` authorizes one reviewed change, not code execution or a
persistent grant. It cannot stop malicious code, recover from process termination or revoke code that
already ran. Approval lives only in the current session; no hot replacement, auto-start or
persistent grant. Restart Desktop to return to standard controls. A missing, rejected or
incompatible entry leaves the data route available. Changes to backend execution authority
remain a separate decision under [ADR 0009](0009-unified-game-module-contract.md).
