# ADR 0009 — One game-module model with host-owned placement

Status: accepted · Owner: rook · Read next: [Module isolation](../module-sandbox.md), [Security](../security.md), [Known gaps](../known-gaps.md)

## Decision

1. **One model.** Every game module (official and third-party) uses declarative commands/
   descriptors plus typed host-owned capabilities. Ungranted third-party modules run in-process
   with the full `IModuleConfiguration` API; signed `sandbox.grants.json` opts into guest placement
   and acceptance. Official status changes admission, trust and placement only, never the API;
   in-process execution is a placement adapter. Privileged effects (launch/process, content deploy,
   accounts/session material, HTTP, selected files) stay host-owned for both.
2. **Grants are declarations.** `sandbox.grants.json` is a signed least-privilege capability
   declaration, not a placement mode or authority grant. Official packages are accepted with or
   without it; consent/admission/placement decide use.
3. **Placement policy** (`modules.placement`, `RL_MODULE_PLACEMENT`) applies one ladder:
   - `official-guest` (default): granted modules run guest when available; ungranted and
     guest-unavailable run in-process; a valid per-module unsandboxed grant overrides that identity.
   - `official-in-process`: official modules run trusted in-process even with grants; third-party
     keeps the grant ladder.
   - `in-process`: guest disabled for every admitted module; grants ignored; host-trusted components
     allowed.
   - `force-guest`: all modules need signed grants + guest; missing grants/runtime and unsandboxed
     grants refused with no fallback.
   Protected release members stay in-process; guest is Linux x86-64 only; Windows/macOS non-strict
   policies resolve in-process while `force-guest` refuses; missing Linux controls fail closed.
   Policy is host-owned, no module/guest toggle, changes apply on startup/next generation.
4. **Same package, either placement.** One signed grants-bearing package runs in-process under
   `in-process`/`official-in-process` or guest under policy/emergency. New/migrated official games
   ship grants and pass guest acceptance; CI exercises both placements. Official packages without
   grants are transition in-process only, not `force-guest` eligible. In-process code is trusted and
   can bypass conventions; guest is the enforced boundary. Current migrated set and explicit root
   settings live in [security.md](../security.md).
5. **Generic guest seams** replace game-specific branches: bounded launch `Arguments` through the
   launch workflow; `IExternalHandoff` for declared `store-app`/`external-uri` with one-shot
   consent; host proxies for share/server-browser(+join)/netplay/attachments; `ISelectedFileAccess`
   for exact selected file stage/export (consent from `ParamControl.File|Directory`, write requires
   `ParamEffect.Write|Delete`; direct plugin has `IImportStaging` for directories); credential
   grants for `http` (host header injection per hop, never guest-visible) and `launch`/`tool`
   (host secret placeholders; launch merged with account material, tool substitute/censor at
   `process-session.start`; `launchable.process-start` injects none); `IAccountLaunchWorkflow` for
   account-derived material (manifest-declared capability, selected/authorized account, one-shot
   consent, only `Secret: false` visible facts; direct broker calls refused). See [security.md](../security.md)
   and [sandbox-protocol.md](../sandbox-protocol.md).
6. **Per-module unsandboxed opt-in** is the dangerous exception: durable profile-scoped grant in
   product store, bound to exact module id/version/descriptor/tree/package digests/verification/signer/
   RID/profile; any change invalidates; reviewed plan hash + `--yes` (`ConsentGrant` with `Write` +
   `Execute`); stale plans, `force-guest`, protected modules, malformed rows and failed checks are
   refused; `force-guest` ignores grants; no fallback on guest failure; revocation keeps a tombstone;
   `module list/show/audit` show state. Desktop UI implements reviewed plan/grant/revoke. In-process
   module has full launcher-user rights; signatures are admission, not sandbox.
7. **Contract extension points** are additive: modules declare `ExtensionPointContractDeclaration`
   + `ExtensionContractContribution` with bounded opaque strict JSON; host broker owns ordering,
   priority, cardinality, conflict, min trust, ownership and status verdicts; stable ids
   `<pluginId>/<localKey>`; consumers use `IExtensionContractRuntime` and `IExtensionContractPoint`.
   Guest calls use `extension.resolve`/`extension.invoke`; guest provider ops run a fresh worker
   with outer consent forwarded. Guest→in-process provider calls enter `ExtensionOperationScope`
   (symlink-safe read/write path resolution confined to caller's granted roots; null for trusted
   in-process). Limits: descriptor ≤16 KiB, request/reply ≤48 KiB, host-call envelope ≤64 KiB,
   strict UTF-8 JSON, no duplicate keys, bounded depth/counts. Legacy CLR generic points stay
   in-process only (`guest.legacy-extension-point`). ContractGen schema v2 generates typed adapters
   for declared `extensionPoints`; generic lane still carries opaque strict JSON; `grants.exports`
   is a declaration, not generic enforcement.
8. **Migration status**: Sunrise, SS14, HoYo family, RimWorld, Terraria, Minecraft, Hytale and DRG
   ship signed grants and guest tests. RimWorld/Terraria/Hytale use handoff, selected-file and
   launch-argument seams; Minecraft uses selected-file staging and account launch material;
   persistent roots require explicit settings (see [support-matrix.md](../support-matrix.md)).
   `drg-codec` and `accounts.hytale`/`accounts.ss14` are host-trusted components inside their game
   packages; `force-guest` refuses/skips them (DRG pak operations fail closed; main guest loads).
   `drg-mint` is an independent optional `drg/integration@2` package, refused under `force-guest`.
   Account providers are not guest contributions.

## Consequences

Official and third-party modules share one contract, test path and guest acceptance path; official
packages get no richer API or privileged bypass. Placement policy selects transport/trust for the
same descriptors. Third-party modules without grants run in-process like ungranted official
add-ons; moving between placements changes no module code, and CI covers both for grants-bearing
official games. The enforced boundary is the Linux x86-64 guest runtime; in-process code is trusted.
The unsandboxed grant is a deliberately dangerous consented escape hatch with identity binding and
tombstones; `modules.placement=in-process` is the explicit global compatibility switch. The
extension-point lane adds module-defined operations without a host allowlist while legacy guest CLR
extension points remain disabled.
