# ADR 0009 — One game-module model with host-owned placement

Status: accepted · Owner: rook · Read next: [Module isolation](../module-sandbox.md), [Security](../security.md), [Known gaps](../known-gaps.md)

## Decision

1. Every game module — official and third-party — uses one authoring and integration model:
   declarative commands and descriptors plus typed host-owned capabilities and operations. The
   same code must pass guest-runtime registration and acceptance. Official status changes
   admission, trust and placement only, never the module API surface. In-process official execution
   is a host placement adapter, not a second module model. Privileged effects — launch/process,
   content deploy, accounts/session material, HTTP and selected files — stay host-owned for both
   placements.
2. `sandbox.grants.json` is a signed capability declaration for guest execution, not a
   module-selected mode and not an authority grant. It declares least privilege; host consent,
   admission and placement decide whether and how it is used. Official packages are accepted with
   or without a signed `sandbox.grants.json`; the declaration does not switch placement.
3. Placement is host policy configured by `modules.placement` with the `RL_MODULE_PLACEMENT`
   environment override:
   - `official-guest` (default): official modules with grants are placed in the guest; official
     modules without grants run in-process; an explicit per-module unsandboxed grant overrides
     guest placement for that exact module identity.
   - `official-in-process`: official modules run as trusted in-process code even when they carry
     grants, as the fast path; a valid per-module unsandboxed grant also authorizes an eligible
     publisher/third-party registry module in-process.
   - `force-guest` (emergency/strict): all official and publisher-registry modules must run as
     guests; packages without grants are refused with no in-process fallback; every unsandboxed
     grant is ignored.

   Publisher/third-party registry modules are guest-only by default — guest placement is the only
   non-grant placement — and an explicit per-module unsandboxed grant is the sole exception outside
   `force-guest`. Protected release members stay in-process. Guest placement is qualified on Linux
   x86-64 only. On platforms without a guest runtime (Windows/macOS), `official-guest` resolves
   admitted official add-ons in-process even with grants, publisher/third-party modules require a
   valid per-module unsandboxed grant or refuse with `module.placement.guest-unavailable`, and
   `force-guest` refuses grants-bearing modules with no in-process fallback. Missing guest controls
   on Linux still fail closed. Policy is host-owned; there is no module or guest toggle. Changes
   apply on startup or the next generation, never per invocation.
4. One signed official package carrying grants can run in-process under normal policy or in the
   guest under policy/emergency without a different codebase. Official packages without grants
   remain accepted in transition (in-process only, not force-guest eligible), but all new or
   migrated official games must ship signed grants and pass guest acceptance; CI must exercise both
   placements for grants-bearing official games. In-process official code remains trusted and can
   technically bypass API conventions; the guest placement is the enforced boundary.
5. Generic guest seams are implemented rather than per-game host branches:
   - launch requests carry optional bounded `Arguments` through the host launch workflow;
   - `IExternalHandoff` is the generic host-owned handoff for declared `store-app` and
     `external-uri` launchables (`sandbox.grants.json` `launchables`), consumed with one-shot
     per-dispatch process consent;
   - share adapters, server browsers (including `IServerBrowserJoin`), netplay adapters and plugin
     attachments are forwarded from guest modules through host-owned proxies that validate bounded
     DTOs and dispatch a fresh confined worker per operation;
   - `ISelectedFileAccess` provides host-owned selected-file staging (`StageInputAsync`) and export
     (`ExportOutputAsync`) with exact per-dispatch read/write consent derived from CLI path
     parameters (`ParamControl.File`/`Directory`; output/write consent requires
     `ParamEffect.Write` or `ParamEffect.Delete`). Directory import staging remains
     `IImportStaging`; a module never receives ambient host path access.
   - `sandbox.grants.json` credential grants with `usage: http` bind a host-held, secret-looking
     declared module setting to a required `header`, optional printable-ASCII `prefix` and declared
     origin set; the host injects the value per request/redirect hop only for matching granted
     origins and never exposes it to the guest. `usage: launch` and `usage: tool` credential grants
     remain unsupported (no injection path; required ones refused, optional ones skipped).
   - `IAccountLaunchWorkflow` is the generic account launch-material seam: a guest supplies only a
     bounded account id, a capability declared in manifest `capabilities`, bounded parameters and a
     material-name to placeholder map; the host authorizes/acquires material, injects
     `LaunchSecretMaterial` placeholders at the process boundary, returns only values the provider
     explicitly marked `Secret: false` as visible facts, and disposes the lease. Direct guest
     `IAccountSessionBroker` material/token calls remain refused.
6. Dangerous per-module unsandboxed opt-in is implemented in the backend, CLI and typed API as the
   explicit exception to guest-only placement:
   - A durable per-profile grant is stored in the profile's product store (never a module
     directory), scoped to one profile and bound to the exact module id, version, canonical
     descriptor digest, file-tree digest, package/assembly digest, verification and signer
     evidence, platform RID and profile; any update, repackage, identity, signer, platform or
     profile change invalidates it and it never falls back to in-process on its own.
   - CLI: `rl module unsandboxed plan <id>` is read-only and prints a deterministic plan hash plus
     the exact identity, risks and current placement; `rl module unsandboxed grant <id>
     --plan-hash <hash> --yes` and `rl module unsandboxed revoke <id> --yes` require the reviewed
     plan hash and explicit confirmation (double confirmation). The plan is re-checked under the
     mutation lock; a stale plan, `force-guest`, protected host/bundled module, malformed grant
     store or failed package/trust/revocation check is refused with a typed error. A running
     daemon reloads after the command; a new grant is rolled back if that reload fails, while a
     revocation stays durable as an audited tombstone even if the reload is deferred.
   - Typed API: `IModulesApi.PlanModuleUnsandboxedGrantAsync`, `GrantModuleUnsandboxedAsync`,
     `PlanModuleUnsandboxedRevokeAsync` and `RevokeModuleUnsandboxedAsync` use a `ConsentGrant`
     matching the reviewed plan id/hash and explicitly granting both `Write` and `Execute`
     effects; missing/mismatched consent, `force-guest`, or an unwired grant source fails closed.
   - `force-guest` ignores all grants and fails closed; malformed grant-store rows fail closed and
     refuse overwrite; there is no automatic fallback when guest placement or execution fails.
     `module list`, `module show` and `module audit` include the grant state and warnings.
   - Desktop UI implements reviewed plan, grant and revoke flows with plan facts, raw plan and
     exact plan-hash acknowledgement alongside the CLI and typed API/daemon backend.
   - Semantics are deliberately dangerous: an unsandboxed in-process module has the launcher user's
     full filesystem, network and process rights, including bypassing module API conventions. A
     package signature is admission control, not a sandbox, and `sandbox.grants.json` is not
     enforced for in-process execution.
7. A generic contract extension-point lane is implemented through additive ABI/runtime:
   - Modules declare their own contract points with `ExtensionPointContractDeclaration` (point id,
     contract id/version/digest, bounded operation names) through
     `IPluginBuilder.DefineExtensionPoint(...)` and contribute with
     `ExtensionContractContribution` via `IPluginBuilder.Contribute(...)`. Operations carry bounded
     opaque strict JSON; the broker never switches on a point id or operation id and there is no
     fixed allowlist of points or operations.
   - Host-owned broker state decides ordering, priority, cardinality, conflicts, minimum trust,
     ownership and status verdicts; contribution ids are stable (`<pluginId>/<localKey>`).
     In-process and guest consumers resolve/invoke through `IExtensionContractRuntime`
     (`Resolve`, `TryResolve`, `InvokeAsync`); a guest consumer uses host-mediated
     `extension.resolve`/`extension.invoke` calls, and a guest provider contribution is replayed
     as a host-owned proxy that dispatches a fresh confined worker per invocation. The current
     outer dispatch consent is forwarded to a nested guest provider, never minted by guest code.
     When a guest consumer invokes an in-process provider, the host enters an
     `ExtensionOperationScope` for the handler call; `ExtensionOperationScope.Current` exposes
     symlink-safe `ResolveReadableFile`/`ResolveReadableDirectory`/`ResolveWritableFile`/
     `ResolveWritableDirectory` confined to the calling guest module's granted roots (null for
     trusted in-process callers). Large or binary payloads stay on disk; JSON carries paths and
     bounded metadata.
   - Bounds: descriptors <=16 KiB, operation request/reply <=48 KiB, host-call envelope <=64 KiB,
     strict UTF-8 JSON with no duplicate properties and bounded depth/counts. Failure codes are
     typed (`extension.point-unknown`, `extension.operation-unknown`,
     `extension.contribution-unknown`, `extension.request-too-large`, `extension.reply-invalid`,
     etc.).
   - Legacy CLR generic extension points (`DefineExtensionPoint<T>`/`Contribute<T>`) remain
     in-process only. Guest registration explicitly rejects a module that declares a legacy CLR
     extension point with `guest.legacy-extension-point`; guest modules must use the contract lane.
   - ContractGen schema v2 accepts optional `extensionPoints` declarations and generates typed
     provider/client adapters with payload validation for their named operations; the generic lane
     still accepts bounded opaque strict JSON for operations without a generated schema. The
     `sandbox.grants.json` `exports` noun remains a declaration surface, not a generic
     contract-enforcement mechanism.
8. Migration status: Sunrise, SS14, the HoYo family (Genshin, Honkai, HSR, ZZZ), RimWorld,
   Terraria, Minecraft and Hytale carry signed `sandbox.grants.json` and guest-runtime tests and
   are guest-migrated. RimWorld, Terraria and Hytale use the generic `IExternalHandoff`,
   `ISelectedFileAccess` and launch argument seams; Minecraft uses selected-file staging and
   account launch material; persistent setup roots require explicit module settings listed in
   [game-module.md](../game-module.md) (for example `RL_RIMWORLD_DIR`, `RL_RIMWORLD_CONFIG`,
   `RL_TERRARIA_DATA`, `RL_PRISM_INSTANCES`, `RL_HYTALE_ROOT`, `RL_HYTALE_GAME_DIR`,
   `RL_HYTALE_USER_DATA`, `RL_GENSHIN_DIR`, `RL_HONKAI_DIR`, `RL_HSR_DIR`, `RL_ZZZ_DIR`,
   `RL_HOYOPLAY_DIR`, `RL_DRG_DIR`, `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`). All official game modules
   carry grants and guest acceptance. DRG's required `drg-codec` pak codec is a host-trusted
   component inside the single `drg` package (`components.json`), not a separate official add-on
   or registry entry; it is invoked through the generic contract lane (`drg/pak-codec@1`) with
   on-disk file exchange resolved by `ExtensionOperationScope`. Optional Mint integration is an
   independent package contributing through the public `drg/integration@2` point without
   modifying DRG source. `force-guest` refuses/skips host-trusted components, so DRG pak
   operations fail closed there while the main guest module still loads; the independent Mint
   package is refused under `force-guest` as well. The official `accounts.hytale` and `accounts.ss14` account
   providers are host-trusted components inside the single `hytale` and `ss14` game packages
   (`components.json`), not separate add-ons; account providers are not a guest contribution and
   those components are refused/skipped under `force-guest`.

## Consequences

Official and third-party modules share one contract, test path and guest acceptance path. Official
packages get no separate rich API or bypass for privileged effects; placement policy selects a
transport and trust level for the same descriptors. Moving between in-process and guest placement
changes no module code, and CI covers both placements for grants-bearing official games. The
enforced security boundary remains the Linux x86-64 guest runtime, not the in-process adapter. The
per-module unsandboxed grant is a deliberately dangerous, explicitly consented escape hatch with
durable identity binding and tombstones, not a sandbox bypass that can be enabled silently. The
contract extension-point lane adds module-defined operations without a host point allowlist, but
still relies on opaque bounded JSON rather than generated schemas and keeps legacy guest CLR
extension points disabled.
