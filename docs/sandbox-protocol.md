# Guest interface and authority

Status: current protocol for the Linux x86-64 guest runtime; examples are illustrative, and some sections remain requirements for future targets · Owner: rook · Read next: [Platform profiles](sandbox-platforms.md), [Module isolation](module-sandbox.md)

This specifies the guest side of [module isolation](module-sandbox.md). The Linux x86-64
implementation exists in `src/Re.Sandbox.Guest`, `src/Re.Sandbox.ModuleWorker`,
`src/Re.LauncherHost/Sandbox` and the native helper; some names and examples below describe the
intended closed contract rather than public SDK types.

## Current implementation notes

- Modules are placed by host policy `modules.placement` (`RL_MODULE_PLACEMENT`): `official-guest`
  (default: granted modules -> guest when available; ungranted modules and granted modules without
  a guest runtime -> in-process), `official-in-process` (official add-ons -> trusted in-process;
  third-party modules keep the grant/no-grant ladder), `in-process` (compatibility escape hatch:
  the guest sandbox is disabled for every admitted module) or `force-guest` (all official and
  third-party modules must carry signed grants and run guest; missing grants, missing guest runtime
  and unsandboxed grants are refused with no in-process fallback). Third-party registry modules
  are not guest-only by default: ungranted packages run in-process with the full
  `IModuleConfiguration` API and signed grants opt them into guest placement and acceptance.
  Protected release members stay in-process and are not grant-eligible; guest placement is
  qualified on Linux x86-64 only. `sandbox.grants.json` is a signed capability declaration for
  guest execution, not a module-selected mode or authority grant; official and third-party
  packages are accepted with or without it. A grants-bearing module placed in the guest runs as a fresh confined worker per
  invocation through the native helper and `Re.Sandbox.ModuleWorker`. Missing guest controls on
  Linux refuse with `sandbox.unavailable`; a guest dispatch failure has no unconfined fallback. The
  dangerous per-module unsandboxed opt-in (`rl module unsandboxed plan|grant|revoke` and typed API
  `IModulesApi.*ModuleUnsandboxed*`) is durable, profile-scoped, bound to exact module identity,
  double-confirmed by plan hash + explicit consent, invalidated by update/identity change, ignored
  by `force-guest`, fail-closed on malformed store, and has no guest-failure fallback; desktop UI implements reviewed plan, grant and revoke flows. An unsandboxed in-process module has full launcher-user rights. Every game
  module — official and third-party — uses one authoring/integration model and the same code must
  pass guest-runtime registration and acceptance; official status changes admission, trust and
  placement only, never the API surface. Official packages without grants are accepted in
  transition in-process only (not `force-guest` eligible). Sunrise, SS14, the HoYo family (Genshin,
  Honkai, HSR, ZZZ), RimWorld, Terraria, Minecraft, Hytale and DRG carry grants and guest tests.
  DRG's required `drg-codec` is a host-trusted component inside the single `drg` package
  (`components.json`); `force-guest` refuses/skips it and DRG pak operations fail closed there
  while the main guest module still loads. `drg-mint` is an independent optional package
  contributing through the public `drg/integration@2` contract.
- The host follows HTTP redirects itself (at most five hops), revalidating scheme, user info,
  fragment, granted origin host/port/path prefix and public routable address on every hop. It
  disables ambient proxy/cookies and strips `Authorization` and `Cookie` when a redirect changes
  origin. A `sandbox.grants.json` `usage: http` credential grant binds a host-resolved,
  secret-looking declared module setting to a required `header`, optional printable-ASCII `prefix`
  and declared origin set; the host injects `prefix + value` per request and per redirect hop only
  for matching granted origins, never exposes the value to the guest, refuses a guest-supplied
  header with the same name case-insensitively, and fails closed on missing required/invalid/
  ambiguous/overlapping bindings (`optional: true` skips missing). `usage: launch` and
  `usage: tool` grants bind a declared secret-looking host setting and distinct bounded placeholder:
  launch injects `LaunchSecretMaterial` into approved launch workflows (merged with account launch
  material), and tool substitutes placeholders in `process-session.start` arguments/environment
  with a censor map and post-substitution bound validation; values stay host-side and
  `launchable.process-start` does not inject credentials.
  Guest HTTP is streamed through bounded `http.request`/`http.read`/`http.close` calls with a
  2 GiB cumulative response cap and a per-chunk idle timeout; request bodies are capped at 24 KiB.
- Guest path and process authority is host-derived per dispatch from the host command declaration
  and parsed values. Directory/file input controls (`ParamControl.File`/`Directory`) consent read
  only for the exact selected path; the same controls consent write only when their declared effect
  includes `ParamEffect.Write` or `ParamEffect.Delete`, and never widen to a parent, child or
  prefix. A `ParamEffect.Process` flag/option must be present and non-empty before launch,
  external-handoff or process-session calls are allowed; each process/external-handoff capability is
  consumed once per dispatch. The CLI resolves relative `ParamControl.File`/`Directory` values to
  absolute paths against host cwd before dispatch; daemon-originated relative invocations still
  lack client-cwd consent and are not covered. The guest cannot manufacture, widen or reuse this
  consent.
- Generic host seams: launch requests carry optional bounded `Arguments` through the host launch
  workflow; `IExternalHandoff` validates a declared `store-app` or `external-uri` launchable from
  `sandbox.grants.json` and consumes one-shot dispatch consent; `ISelectedFileAccess` stages or
  exports one exact selected regular file (2 GiB bound, no links/special files); directory import
  staging remains `IImportStaging`. Guest share adapters, server browsers (including join), netplay
  adapters and plugin attachments cross host-owned proxies that validate bounded DTOs and dispatch
  a fresh confined worker per operation; netplay join uses host-created one-shot dispatch consent.
  Large share payloads and documents use host-owned chunked blob staging under the unchanged 48 KiB
  inner request and 64 KiB host-call envelopes; guest share apply receives host-derived one-shot
  dispatch consent only for declared source prefixes and launchables needed by the approved apply,
  and preview never receives process consent.
- Contract extension points cross the seam as bounded opaque strict JSON operations on a
  host-mediated `extension.resolve`/`extension.invoke` lane (descriptors <=16 KiB, request/reply
  <=48 KiB, host-call envelope <=64 KiB). The host broker owns ordering/priority/conflict/trust/
  ownership/status; there is no fixed point/operation allowlist; guest provider operations run in a
  fresh worker with the current outer dispatch consent forwarded (never minted). Legacy CLR
  generic extension points are rejected in guests with `guest.legacy-extension-point`; ContractGen
  schema v2 accepts optional `extensionPoints` declarations and generates typed provider/client
  adapters with payload validation for their named operations, while the generic lane still carries
  bounded opaque strict JSON and `sandbox.grants.json` `exports` is not a generic contract-enforcement
  mechanism. When a guest consumer invokes an in-process
  provider, the host enters an `ExtensionOperationScope` for the handler call: provider handlers
  resolve on-disk paths through `ExtensionOperationScope.Current` (confined to the calling guest
  module's granted read/write roots, symlink-safe; null for trusted in-process callers). Guest
  provider operations do not receive the host scope; binary/large payloads stay on disk rather than
  crossing the 48 KiB JSON envelope.
- Guest process sessions (`process-session.start`) are not the game launch path: they require
  dispatch consent, validate executable/working-directory roots without symlink traversal and run
  through the native helper in command mode under the same namespaces, private mount root,
  Landlock, seccomp, cgroup and rlimit confinement, with a restricted command allowlist (no
  network sockets, no `kill(2)`, no namespaces/mount, no W^X; local AF_UNIX socketpairs are
  permitted for the runtime, and writable roots may execute in command mode). Declared
  `usage: tool` credentials substitute placeholders in session arguments/environment host-side,
  censor resolved values and validate post-substitution bounds; `launchable.process-start` does
  not inject credentials.
  Host `LaunchWorkflow` remains the only approved game launch path; approved game processes are
  trusted as the user.
- Account session material never crosses the guest host-call seam: the guest receives capability
  checks, a host-owned session-file projection path/lease id, and the host-proxied
  `IAccountLaunchWorkflow` seam. On a launch request the host requires a selected/authorized
  account, a capability declared in the module's manifest `capabilities`, broker support and
  one-shot launch dispatch consent for `AllowLaunch`; it acquires the provider material
  host-side, injects secret `LaunchSecretMaterial` placeholders at the process boundary, returns
  only values the provider explicitly marked `Secret: false` as visible facts, and disposes the
  lease after success, refusal, preview or failure. Direct guest `IAccountSessionBroker` token or
  material calls and raw `LaunchSecretMaterial` arguments remain refused. Import staging, Java home
  inspection and the atomic guest store are host-owned/host-proxied as described in
  [security.md](security.md).
- Known limits: no OS filesystem/cgroup quota (state/cache byte budgets are checked before
  dispatch, periodically during dispatch every 30 s by default, at host-call boundaries including
  `process-session.wait`, and after dispatch/failure; overrun cancels the in-flight dispatch with
  `sandbox.storage-limit`, but concurrent writes between checks can overrun), restricted
  command-mode syscall allowlist may fail some JVM/tool features, account launch material requires
  a selected/authorized account and manifest-declared capability and returns only explicitly
  non-secret visible facts, unsupported guest contributions (`accountProvider`, `storeIntegration`,
  `daemonHandler`) are recorded and unavailable, launch extensions are forwarded, large share
  payloads and documents use host-owned chunked blob staging, guest share apply receives
  host-derived one-shot dispatch consent only for declared source prefixes and launchables needed
  by the approved apply, CLI resolves relative selected-file parameters to absolute paths while
  daemon-originated relative invocations remain uncovered by consent, persistent guest setup
  roots need explicit module settings (RimWorld `RL_RIMWORLD_DIR`, `RL_RIMWORLD_CONFIG`; Terraria
  `RL_TERRARIA_DATA`; Minecraft `RL_PRISM_INSTANCES` plus additional content-store roots via
  `RL_KERNEL_STORE_ROOTS` under an approved `kernel-store` grant; Hytale `RL_HYTALE_ROOT`,
  `RL_HYTALE_GAME_DIR`, `RL_HYTALE_USER_DATA`; HoYo family `RL_GENSHIN_DIR`, `RL_HONKAI_DIR`,
  `RL_HSR_DIR`, `RL_ZZZ_DIR`, `RL_HOYOPLAY_DIR`; Steam handoff `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`),
  and legacy CLR generic extension points are in-process only. Pre-release state is clean-slate:
  old in-process SQLite state and pre-release guest state are not migrated or imported.

## Author experience

Start with data if existing operations suffice. For custom logic, write a handler and declare
its dependencies once. For example, the [metadata provider](../../rook-modules/modules/Re.Module.Library.Metadata/MetadataLibraryModule.cs)
needs a lookup and a draft. It can leave credentials, caching and writes to the host.

```csharp
[Command("org.example/catalog.preview")]
sealed class Preview(IOptional<ICatalogLookup> lookup)
    : IGuestCommand<Query, MetadataDraft>
{
    public async Task<MetadataDraft> HandleAsync(Query input, CancellationToken ct)
    {
        if (!lookup.Available) return MetadataDraft.Empty;
        var item = await lookup.Value.ByIdAsync(input.PublicCatalogId, ct);
        return new MetadataDraft(item.Title, item.Year);
    }
}
```

The host binds the selected library entry privately, passes just a public catalog id, accepts
bounded fields, computes a diff, preserves manual fields and offers a separate apply action.
An empty draft changes nothing. A revoked lookup can still return a typed denial mid-call.

An SDK generator emits the static catalog, closed schemas, dispatcher, import clients and a
permission diff for review. Constructor dependencies declare imports. Explicit scoped arguments
narrow them. No scanning packages in the launcher. Example fragment of the generated descriptor:

```json
{
  "targets": [{"runtime":"managed","entry":"Example.dll"}],
  "exports": [{
    "operation":"org.example/catalog.preview@1",
    "input":"PublicCatalogQuery@1",
    "output":"MetadataDraft@1",
    "imports":[{
      "operation":"rook/catalog.lookup@1",
      "scope":{"source":"public-index","id":"selected-public-id"},
      "required":false,
      "maxCalls":1
    }]
  }]
}
```

The scope binds a host-selected source and value. The broker reconstructs the query, so the
guest cannot put arbitrary bytes in an id field. Mandatory missing imports disable that export
with a repair hint. Optional imports expose availability. Unknown privileged imports fail closed.
Use the same fixtures, generated clients and typed errors against a deterministic test broker
and the actual runner. The devkit should explain denied calls, preview grants, simulate offline
and cancellation, and replay sanitized fixtures. Analyzers flag ambient APIs for usability only.

## Batch work inside one invocation

A module author can use ordinary C# libraries, async code and bounded parallel computation inside
a qualified managed guest. The SDK generates clients for domain operations. File loops, downloads,
hashing, caching and journalling stay with the host when they touch host resources. For example,
a sorter can accept a projected graph in its input without requesting a single file.

| Export mode | Inputs and imports | Output |
|---|---|---|
| Pure | Bounded projected values, no imports | Computed result with inherited sensitivity |
| PublicLookup | Public input, fixed host-selected source and parameters | Validated public fields, no ambient network |
| PrivateOffline | Selected private objects, no external calls or shared writes | Private result returned to the authorized host view |
| Draft | Scoped snapshots and bounded host queries consistent with their labels | Proposed changes for independent host review |

These are initial ceilings. A mode never confers access. A draft cannot commit itself or change
mode within an invocation. Split a public fetch from a private computation. Keep the public inputs
independent of private output. Additional modes need a reviewed policy before activation.

For a large collection the host issues a snapshot id tied to the selected object revision and
field set. Project local indices, constraints and only the requested fields. Page or stream under
credits with a total item and byte ceiling. Bind cursors to that invocation, snapshot, order and
filter. Refuse mixed revisions. A descriptor declares an upper bound on page size and calls.
Reject an oversized request before allocating or executing any part. Reserve weighted costs for
items, bytes, provider fan-out and work, even if they arrive in a single frame.

A batch response identifies each item by host-issued index. Reject duplicates, omissions,
unknown indices and results outside the declared schema. Validate all required items before
offering an apply plan. Return typed partial failures only where the operation allows them.
One approval can cover a whole validated diff. Each effect still passes its own commit check.
An interrupted batch reports committed, refused, pending and uncertain steps separately.

## Three operations at the host seam

| Interface | Owner and invariant |
|---|---|
| Inspect(snapshot) → catalog entry or refusal | Re.Modules returns inert, verified descriptors. No live object or grant |
| Invoke(entry, export, input, cancellation) → result or refusal | Re.Application binds caller, target and deadlines. Only the supervisor can create a guest channel |
| Request(import, resource, arguments) → value, receipt or denial | The broker accepts only a negotiated operation from this live channel. Every call is checked at use |

Descriptors and operations are static declarations. Only descriptor-backed points selected from
the current catalog can be read passively or invoked; an `InProcessOnly` point and a runtime
contribution stay with their host generation. A guest declares operation names, schemas and
imports, never registration callbacks, live handles or a provider object that survives an
invocation. The host applies the existing ownership, cardinality, conflict, priority and
minimum-trust policy from the [extension model](../workspace/extension-model.md) and
[keyed provider registries](../src/Re.Module.Contracts/Providers/ProviderRegistry.cs).

A guest holds no state between invocations. Durable data, caches, open files, network sessions,
credentials, subscriptions and long-lived handles belong to the host or are rebuilt from bounded
declared input inside one invocation. Resources cross only as host-issued opaque ids scoped to the
live channel. A current provider that depends on object state or callbacks must split into
host-owned state plus invocation-scoped code before it becomes a guest.

Use one restricted schema vocabulary for records, bounded lists, UTF-8 strings, integers, bytes,
enums, tagged results and opaque resources. Generate C# and WIT bindings from it. Version each
operation by owner, name, major and exact schema digest. Reject narrowing or reinterpretation
under an existing digest. No CLR type names, assembly-qualified payloads, unbounded maps, object
deserialization, arbitrary callbacks, reflection or generic service lookup. Business rules stay
in their owner. A new sorting strategy or provider needs no launcher change. A new privileged
effect requires a reviewed broker implementation, permission text, validator and denial tests.

### Composition

- Resolve the selected provider set from the current catalog as data before starting any worker.
  Name the providers in the host plan, freeze each input once and batch all selected items for a
  provider into one invocation. Cap providers and concurrent workers per request and profile; run
  independent providers concurrently only inside reserved foreground capacity. If a feature would
  need unbounded or one-worker-per-provider fan-out, move its merge or observations to host-owned
  data or a bounded explicit refresh.
- Register host-owned adapters at Re.Host points. Keep ownership, cardinality, conflict and
  minimum-trust checks. Only serializable points can cross the seam. Replace runtime provider
  interfaces with typed requests. The host checks both
  permutation and ordering against the [original graph](sandbox-platforms.md#webassembly).
  A status result cannot grant launch rights. Keep opaque
  provider-specific payloads in the declared namespace and size limit. The kernel never interprets them.
- Reserve platform routes, ids, aliases and security UI. Shared roots require explicit subroute
  ownership. Reject collisions after CLI normalization. Dynamic providers publish bounded,
  validated snapshots under declared templates via an explicit refresh. Help, completion and
  passive status use cached data only. Mark stale values. Run active probes as explicit exports.
  Publish or withdraw a generation atomically, including adapters retained by callers.
- A calling B needs a pinned import, matching export, allowed data transfer and a live session
  for each. The host chooses B. Default to passing public values only. Explicit delegation creates
  a fresh child handle restricted by A's remaining delegable scope, B's grants, both operation
  policies and the selected object. B cannot use its unrelated standing rights on A's behalf.
  Bind returned data to the same flow restrictions. Charge both budgets, reject cycles, cap depth,
  propagate deadlines and revoke descendants. Never hold a host lock across guest execution.
  No guest-to-guest channel or shared mutable directories. Start with one delegated edge.
  Reject deeper calls until the full chain has passed concurrent revocation tests.
- Record every ancestor principal, domain, revision, invocation, policy epoch, grant, expiry
  and remaining budget in the host table. Intersect all ceilings at use. Closing an ancestor
  invalidates descendants immediately, including queued requests. The final broker decision
  rechecks the chain even if worker cancellation has yet to arrive.

## Broker decision

```text
effective = declared export imports ∩ deployment ceiling ∩ runtime ceiling
          ∩ profile grants ∩ invocation scope ∩ delegation ceiling
permit    = live principal and channel and valid resource and current policy
          and request within effective and permitted data flow and budget reserved
          and (no approval required or exact unspent approval)
```

Intersection means matching the operation and resource, intersecting permitted sets and taking
the smallest quota and earliest expiry. Empty, unknown and conflicting decisions deny. Explicit
denies override. Authentication evidence can restrict availability, never mint a grant.
A fresh invocation starts with no ambient permissions. Derive identity from the supervisor's
channel binding. Store random 256-bit resource ids in a host table with principal, generation,
policy epoch, session, invocation, operation, object identity, access mode, expiry, usage and parent.
Reject foreign, guessed, expired, exhausted or replayed ids. Never expose kernel handles.

Separate permission consent from effect approval. Show the verified publisher, action, actual
target, destination, duration and consequences in trusted UI. Allow once, remember low-risk
scope per profile, or deny. Batch the exact changes into one review. Recompute the plan after any
change. Do not prompt on every file or let a guest trigger an unlimited prompt loop. Automated
runs need a host-issued, expiring authorization for the exact operation, input, limits and plan.
A DTO flag, command annotation, prompt answer from a guest or generic yes switch cannot supply it.

| Operation | Suggested default | What the person sees |
|---|---|---|
| Sort a supplied list | No prompt, zero imports | A preview with conflicts and source |
| Look up public metadata | Remember a grant for this source and public field | One destination and the exact kind of data sent |
| Read a selected save | One invocation, offline | The selected object, reader and lifetime |
| Apply a set of edits | Single approval for the entire validated diff | Changed objects, backups, conflicts and recovery options |
| Install executable content | Separate code decision, never implicit in an edit | Publisher, digests, affected program and exposure outside confinement |
| Launch | A fresh approval for the resolved plan. A trusted Play action can provide it if bound to that exact plan | The effective target, changes since review and external ownership |

Offer a single host-controlled view of effective access by module, profile and destination.
Show why a grant exists and which features stop on revocation. A user can revoke one scope,
disable a package or stop all guests without loading them. Deployment policy may restrict
publishers, require a VM, reduce quotas, deny network or force per-call approval. User choice
can only narrow those ceilings.

### Data flow matters

A reader with a network permission can disclose everything it reads. Enforce combinations at
invocation creation and on later grants. Mark a session with the union of input and read
sensitivities before releasing data. Propagate it to results, derived blobs, state and nested
calls. Default private reads to no network, external handoff, provider export, telemetry or
shared persistence. A later call cannot clear the restriction by serializing values. Never let
a guest label data public. A trusted transformation may project a specific approved field to a
fixed sink. Otherwise split work into a public fetch and a separate offline computation with
no return path to the fetcher. A user-directed share requires review of the exact payload and
recipient. Do not promise general information-flow security against covert channels.

Apply the same labels to cache entries, derived ids, errors, progress, checkpoints, journals,
queued requests and continuations. Persist necessary labels and source identity with durable
data. Reauthorize reads after restart and on each page. Missing labels deny release. Serialize
label changes with outstanding transfers. Drain or deny conflicting calls before releasing
private input. Never send private diagnostics, titles or hit indicators to a public sink.

### Privileged operations

| Need | Guest receives or proposes | Enforcement at the host |
|---|---|---|
| Settings and state | Declared non-secret values and scoped records | Per-principal quota, schema and revision. No profile enumeration. State migration is a host-mediated import subject to the same flow checks |
| Files, saves and captures | Selected object ids, paged reads, drafts, content hashes | Bind roots to opened directory identities. Handle-relative traversal, regular files only, no links, reparse points, device paths or hard-link writes. Stage new bytes, validate, recheck parent and target at commit, journal and atomically replace or refuse |
| Download and artwork | Catalog source, item and version, bounded blob handle | Fixed HTTPS origins, methods, routes, ports and parameters. Resolve and pin a permitted public address at connect while verifying TLS name. Deny local, private, link-local, metadata and mapped address variants. Disable ambient proxy and cookies. Follow redirects host-side only, revalidating the scheme, user info, fragment, granted origin/path and public address on every hop (at most five) and stripping `Authorization`/`Cookie` across origins; host-held `usage: http` credential headers are injected per matching origin hop, never exposed to the guest, and conflict with guest-supplied same-name headers. Cap time, bytes and expansion (guest streaming cap 2 GiB with per-chunk idle timeout). Validate digest and media in isolation |
| Accounts | Pseudonymous selection, supported action and success status | Trusted login, refresh and audience-specific credential use. No access token value, raw refresh result, credential prompt, raw authenticated response or secret-bearing log goes to a guest; host-owned session-file projection returns only a path and lease id; `IAccountLaunchWorkflow` injects secret placeholders at the process boundary and returns only explicitly non-secret visible facts |
| Netplay and sharing | Session intent, invitation or structured listing | Host transport owns sockets, relay credentials, peer policy, expiry and rate limits. Join uses the same launch checks. Never pass the daemon token or a generic socket |
| Prompts, UI and diagnostics | Structured progress, choices and bounded plain data | Host labels origin, escapes terminal controls, markup, bidi and links, disables automatic remote content and never treats guest output as commands or trusted consent |
| Installation and launch | A typed draft with approved object references | Separate code trust and a single-use handoff as below. Host `LaunchWorkflow` is the only approved game launch path; no arbitrary host process, general shell, arbitrary URI, unrestricted file writer or raw network tunnel. Guest tool process sessions are a separate host-consented path confined in helper command mode |

## Crossing into executable content

A mod, runtime, native loader, plugin search path, environment file, shortcut, startup option,
script or configuration read by an interpreter can lead to execution outside the sandbox.
Classify by destination and consumer. Unknown writes to a runnable tree count as code. A file
extension, digest from the guest or signed recipe cannot downgrade this classification.

1. Fetch into quarantine. Keep the executable tree, startup configuration and all locations
   later searched for code outside guest write access. Bind artifacts to independently verified
   provenance or an explicit host-managed user import with digest and an unconfined-code warning.
   A separate code-install decision binds the whole executable closure, destination and actions.
   Allow a user to review a batch. Preserve provenance for future launches. Revalidate on change.
2. The guest resolves versions, prepares assets and proposes a launch using a host-selected
   target, trusted runtime template and typed selections. Only a trusted adapter can translate
   them to a process or store request. Validate argument semantics as well as quoting. Reject
   arbitrary switches, response files, executable paths, injection variables, hooks and external
   handlers. New engines can use a reviewed declarative template or a release adapter.

### Prepare, freeze, approve, commit

Use the same sequence for CLI, desktop, daemon, store, recipe and join. The current
[launch gate](../src/Re.Application/Launching/LauncherLaunchGate.cs) can invoke
[deployment recovery](../src/Re.Application/Launching/ContentDeploymentRecoveryGate.cs) and
[automatic updates](../src/Re.Application/ContentUpdates/ContentUpdateWorkflow.cs).
The host `LaunchWorkflow` remains the only approved game launch path for guests; a guest launch
request is host-proxied and requires host launch consent, and separate guest process sessions run
only through host-consented helper command mode.

1. **Prepare.** Resolve recovery first. Give each update its own authorization, required code
   decision and journal. A preview only reports pending work. A stored automatic-update preference
   cannot approve new executable bytes. Recompute inputs after any authorized mutation.
2. **Freeze.** The host resolves a canonical, ordered plan with stable operation and step ids,
   dependencies, executable and content identities, effective arguments, environment, paths,
   trusted hook definitions, ownership, detach policy, target, external destination and secret
   recipient. Bind the chosen runtime, policy epochs, principal and expiry. Hash references only,
   never secret values. Reject an unverified recipient, including modified targets.
3. **Approve.** Present that exact plan in trusted UI. Bind one approval to its digest and issue
   a single-use ticket to request the plan. A changed input requires a new plan and decision.
   No guest-created launch ProcessSpec, arbitrary hook or substitution by matching path strings.
   Guest tool process sessions are not game launches and still require host dispatch consent.
4. **Commit.** Consume the ticket once into a host-owned operation. Give each allowed step
   one durable claim keyed by operation and step. Recheck predecessor outcomes, current authority,
   approval, expiry, recovery state, update requirements and held identities at each dispatch.
   This final check is read-only. Never call a guest, fetch, recover or apply an update here.
   If a hook changes approved content, stop before the next step. Hold verified images through
   start or refuse. Record intent and dispatch under the coordinator below.

Preserve [ADR 0007](../../rook-core/docs/adr/0007-launch-is-a-handoff-of-trust.md).
Adapt [LaunchWorkflow](../src/Re.Application/Launching/LaunchWorkflow.cs) so pre-launch hooks,
the main process and post-exit hooks each use a separate approved starter. Journal a store handoff
through a fixed adapter with the same check. A failed pre-hook blocks the main step. Only a
confirmed supervised exit can satisfy an exit dependency. Never deliver launch secrets to hooks.
A trusted child that receives a secret can access it.

The host owns waiting, cancellation and reporting after accepting the plan. Release the worker
during long play. Return bounded status only. A guest continuation uses a fresh invocation and
reauthorized inputs. Resume an unstarted follow-up only with fresh authority and a known
predecessor outcome. A lost outcome after durable intent is indeterminate. Never replay a launch,
external share or other irreversible effect. Test revocation between hooks, a crash on either
side of main dispatch and a duplicate request from a restarted daemon.

## Channel and lifetime

Use a dedicated inherited pair of unidirectional pipes per invocation, or an equivalently private
VM transport. No listener, public endpoint, environment secret, shared process stdout, CLI prompt
protocol or daemon RPC. Match the worker process or VM to the supervisor launch record. Negotiate
the release protocol under a short deadline. Only supervisor evidence can establish confinement.
At assignment recheck controls, bind one fresh channel identity, principal, invocation, revision
and exact descriptor hash. Exchange package information and inputs only after those checks.
The handshake detects mismatches. A reservation carries no earlier guest channel or authority.

```text
supervisor: create -> confine -> verify -> hello -> [reserve] -> assign -> invoke -> close -> reap
guest:      ready -> [request -> response | progress | chunk]* -> result | failure
host:       may cancel at any point -> invalidate handles -> stop -> force reap on timeout
```

Use a 32-bit big-endian byte length followed by strict UTF-8 JSON with version, frame kind,
monotonic sequence per direction, invocation id, call id and a closed payload. Check limits before
allocation. Reject duplicate fields, unknown tags, non-finite numbers, invalid UTF-8, unsolicited
responses, stale ids, out-of-order transitions and trailing frames. One terminal result. Bound
streaming by receiver credits, per-stream digest and total bytes. No file descriptors or OS handles
on the wire. Cancel pending calls and close on malformed traffic, partial EOF or timeout. Drain
stdout and stderr separately under a discard cap, never parse them as trusted output.

Initial test budgets per interactive invocation are 1 MiB per frame, depth 32, 64 KiB per chunk,
8 MiB cumulative messages, 8 concurrent requests, 128 requests total, one delegated edge, 5 s
bootstrap, 30 s active wall time and 1 s cancellation grace. Guest process sessions in helper
command mode use larger bounded defaults (4 GiB memory, 4 CPU millicores, 512 pids, 1 GiB scratch,
1024 file descriptors and 1 h wall time). Use a host-owned deadline independent
of guest progress. Bound prompt waits separately. Long transfers are host jobs with explicit byte
and time ceilings. Test 256 MiB worker memory, 1 CPU equivalent, 64 tasks and 32 MiB scratch as
starting limits. Managed guest module workers receive 512 open files so the runtime can load the
module and contract assemblies. Measure and tune per runtime. Enforce aggregate caps across workers, queues,
restarts, prompt volume and broker allocations. Refuse work if capacity cannot be reserved.

Maintain a host-owned policy epoch and operation ledger shared by CLI and daemon for the profile.
Serialize revocation and the final dispatch decision with the same authority across processes.
A check followed by an unlocked enqueue is insufficient. Revalidate under that authority at the
actual effect, record intent before dispatch and fence duplicate operation ids. On revocation
advance the epoch durably, reject new effects, invalidate pending tickets, cascade cancellation,
withdraw contributions and kill workers. Poll expiry independently of messages and check on resume.
An effect already dispatched can be irreversible. Abort reversible work where possible, reconcile
through the journal, and report what escaped cancellation. Never retroactively promise rollback.

Use the same profile-scoped coordinator for one-shot commands and daemon work. Acquire an
exclusive process-owned lock for the short dispatch section, reread the durable epoch, claim
the operation and step ids and persist intent, then initiate the effect before releasing the lock.
Make the claim and intent one durable transaction, or use one authoritative journal with equivalent
recovery. A repeated id with changed inputs is refused. Return existing status for an authorized
duplicate. A new channel cannot clear a claim.
Never wait for a guest, prompt, download or process exit under this lock. Split asynchronous work
at the actual dispatch and commit points. Check each network request and each file commit there.
A crash releases the lock but leaves the intent for recovery. Reject mutations on storage that
cannot support the required locking and durability. Use a separate monotonically increasing
revocation sequence shared across profiles for each trust domain. Acquire all distinct domains
in canonical id order before the profile lock. Revalidate every ancestor and the leaf under
these locks, including domain revocations and deadlines. Retry resolution outside the locks if
the chain changed. Test two processes dispatching and revoking across different domains in both
orders. Once any applicable revocation wins, no subsequent step may dispatch.

Persist job owner, operation, input hash, target, revision, state and receipt, never live grants,
callbacks or command closures. On restart or reload reauthorize before resuming. No automatic
rebinding to a new provider. Quarantine repeated failures by revision with bounded backoff.
A guest crash degrades only its contribution. Keep a safe recovery path without guest activation.

Emit stable reasons such as `sandbox.unavailable`, `grant.scope`, `grant.expired`,
`flow.denied`, `approval.changed`, `protocol.invalid`, `quota.exceeded` and `effect.indeterminate`.
Audit verified owner, revision, operation, profile, backend, policy epoch, redacted resource id,
decision, reason, duration and receipt. Keep a bounded, access-controlled local log with retention
and deletion controls. Exclude secrets, guest strings, raw arguments and sensitive paths. Fail
closed on missing required intent or consent evidence.
