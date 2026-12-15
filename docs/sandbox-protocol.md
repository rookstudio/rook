# Guest interface and authority

Status: proposed, examples are design sketches · Owner: rook · Read next: [Platform profiles](sandbox-platforms.md)

This specifies the guest side of [module isolation](module-sandbox.md). Names below are proposed
contract names. They do not describe available SDK types or commands.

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

## Three operations at the host seam

| Interface | Owner and invariant |
|---|---|
| Inspect(snapshot) → catalog entry or refusal | Re.Modules returns inert, verified descriptors. No live object or grant |
| Invoke(entry, export, input, cancellation) → result or refusal | Re.Application binds caller, target and deadlines. Only the supervisor can create a guest channel |
| Request(import, resource, arguments) → value, receipt or denial | The broker accepts only a negotiated operation from this live channel. Every call is checked at use |

Use one restricted schema vocabulary for records, bounded lists, UTF-8 strings, integers, bytes,
enums, tagged results and opaque resources. Generate C# and WIT bindings from it. Version each
operation by owner, name, major and exact schema digest. Reject narrowing or reinterpretation
under an existing digest. No CLR type names, assembly-qualified payloads, unbounded maps, object
deserialization, arbitrary callbacks, reflection or generic service lookup. Business rules stay
in their owner. A new sorting strategy or provider needs no launcher change. A new privileged
effect requires a reviewed broker implementation, permission text, validator and denial tests.

### Composition

- Register host-owned adapters at Re.Host points. Keep ownership, cardinality, conflict and
  minimum-trust checks. Only serializable points can cross the seam. Replace runtime provider
  interfaces with typed requests. A pure sort result must be a permutation of the supplied ids.
  A status result cannot grant launch rights. Keep opaque provider-specific payloads in the
  declared namespace and size limit. The kernel never interprets them.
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
  No guest-to-guest channel or shared mutable directories.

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

### Privileged operations

| Need | Guest receives or proposes | Enforcement at the host |
|---|---|---|
| Settings and state | Declared non-secret values and scoped records | Per-principal quota, schema and revision. No profile enumeration. State migration is a host-mediated import subject to the same flow checks |
| Files, saves and captures | Selected object ids, paged reads, drafts, content hashes | Bind roots to opened directory identities. Handle-relative traversal, regular files only, no links, reparse points, device paths or hard-link writes. Stage new bytes, validate, recheck parent and target at commit, journal and atomically replace or refuse |
| Download and artwork | Catalog source, item and version, bounded blob handle | Fixed HTTPS origins, methods, routes, ports and parameters. Resolve and pin a permitted public address at connect while verifying TLS name. Deny local, private, link-local, metadata and mapped address variants. Disable ambient proxy, cookies and redirects. Cap time, bytes and expansion. Validate digest and media in isolation |
| Accounts | Pseudonymous selection, supported action and success status | Trusted login, refresh and audience-specific credential use. No access token, vault projection, refresh result, credential prompt, raw authenticated response or secret-bearing log goes to a guest |
| Netplay and sharing | Session intent, invitation or structured listing | Host transport owns sockets, relay credentials, peer policy, expiry and rate limits. Join uses the same launch checks. Never pass the daemon token or a generic socket |
| Prompts, UI and diagnostics | Structured progress, choices and bounded plain data | Host labels origin, escapes terminal controls, markup, bidi and links, disables automatic remote content and never treats guest output as commands or trusted consent |
| Installation and launch | A typed draft with approved object references | Separate code trust and a single-use handoff as below. No general shell, process, arbitrary URI, unrestricted file writer or raw network tunnel |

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
3. The host runs [LauncherLaunchGate](../src/Re.Application/Launching/LauncherLaunchGate.cs)
   for every path including store, recipe, daemon and join. Check recovery and update policy.
   Show executable and content identities, effective arguments, environment, paths, secret
   recipient, ownership, detach policy, hooks and external destination. Bind approval to their
   canonical plan hash, principal, epoch and expiry. Never put secret values in the hash input.
   Refuse secret delivery to a user-imported or modified target without independent recipient
   verification. Secrets delivered to a trusted child are exposed to that child.
4. Return a single-use ticket. At the guest's final start request, lock and recheck target
   identities, content, policy, gate and ticket. Consume atomically. Hold the verified image and
   prevent substitution through start or refuse. Adapt to [LaunchWorkflow](../src/Re.Application/Launching/LaunchWorkflow.cs)
   and its exact approved starter for a local process. Journal and dispatch store handoffs through
   a separate fixed adapter. Preserve [ADR 0007](../../rook-core/docs/adr/0007-launch-is-a-handoff-of-trust.md).
   Never accept a guest-created ProcessSpec or assume matching strings establish trust.
5. The host owns supervision. Give the guest a bounded status, never raw process output. Run
   follow-up logic under fresh checks. For long play, persist a continuation id and validated
   inputs, release the worker and resume via a new invocation. A lost outcome after durable intent
   is indeterminate. Never auto-replay a launch, external share or other irreversible effect.

## Channel and lifetime

Use a dedicated inherited pair of unidirectional pipes per invocation, or an equivalently private
VM transport. No listener, public endpoint, environment secret, shared process stdout, CLI prompt
protocol or daemon RPC. Match the worker process or VM to the supervisor launch record. Negotiate
the exact protocol and descriptor hashes under a short deadline. The handshake detects mismatches.
Only supervisor evidence can establish confinement. Send package bytes and input after that check.

```text
supervisor: create -> confine -> verify -> hello -> bind revision -> invoke -> close -> reap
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
8 MiB cumulative messages, 8 concurrent requests, 128 requests total, delegation depth 4, 5 s
bootstrap, 30 s active wall time and 1 s cancellation grace. Use a host-owned deadline independent
of guest progress. Bound prompt waits separately. Long transfers are host jobs with explicit byte
and time ceilings. Test 256 MiB worker memory, 1 CPU equivalent, 64 tasks and 32 MiB scratch as
starting limits. Measure and tune per runtime. Enforce aggregate caps across workers, queues,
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
the operation id and persist intent, then initiate the effect before releasing the lock.
Never wait for a guest, prompt, download or process exit under this lock. Split asynchronous work
at the actual dispatch and commit points. Check each network request and each file commit there.
A crash releases the lock but leaves the intent for recovery. Reject mutations on storage that
cannot support the required locking and durability. Use a separate monotonically increasing
revocation sequence shared across profiles for each trust domain. Acquire domain before profile.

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
