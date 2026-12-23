# Rook product ADR index

Status: current · Owner: rook · Read next: [Rook documentation](../README.md)

Accepted decisions for the product host. Requirements and implementation order live in the
linked specifications; ADRs record choices, not status.

| ADR | Decision |
|---|---|
| [0001](0001-local-first-identity.md) | Local identity is product data; Rook ID is reserved for an optional account |
| [0002](0002-module-isolation.md) | Discover modules as data and execute them on demand |
| [0003](0003-generated-contract-and-descriptors.md) | One generated contract and canonical descriptor for guests and release members |
| [0004](0004-protected-release-inventory.md) | Protected release inventory and update-key-signed official add-on allowlist are the in-process execution authorities; external packages are guest-only |
| [0005](0005-catalog-generations-and-read-models.md) | Versioned catalog generations and host-owned read models |
| [0006](0006-host-owned-authority-and-broker.md) | Host-owned authority, broker, approval tickets and shared revocation ordering |
| [0007](0007-linux-first-platform-qualification.md) | Qualify Linux x86-64 first and report unavailable profiles honestly |
| [0008](0008-data-only-mutation-and-legacy-execution.md) | Package mutation is data-only; legacy isolated execution is not a sandbox |
| [0009](0009-unified-game-module-contract.md) | One game-module model for official and third-party modules; signed grants declare guest capability and host placement policy selects placement |
| [0010](0010-game-branding.md) | Games supply title artwork and lettering hints; surfaces render them |
| [0011](0011-module-surfaces.md) | Modules supply versioned surface data and one shared catalog; the host owns controls, focus, navigation and edits |
| [0012](0012-bundled-desktop-views.md) | One module can supply its own build-time Desktop view; typed package offers require host review |
| [0013](0013-desktop-session-trust.md) | Optional native views require current package admission and explicit session approval of every private assembly |

Specifications: [Module isolation](../module-sandbox.md), [Guest protocol](../sandbox-protocol.md),
[Platform profiles](../sandbox-platforms.md), [Performance](../sandbox-performance.md),
[Implementation roadmap](../sandbox-roadmap.md).
