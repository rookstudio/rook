# Module performance and activation

Status: targets; Linux x86-64 guest runtime exists and some passive budgets remain unmet · Owner: rook · Read next: [Experiment results](sandbox-lab.md), [Protocol](sandbox-protocol.md), [qualification](sandbox-platforms.md)

[ADR 0002](adr/0002-module-isolation.md) separates installation, display and execution. [CLI
performance](performance.md) describes the running launcher; requirements here apply to CLI, daemon,
desktop and headless clients with or without a daemon.

## What a request is allowed to cost

| Request | Critical-path work | Module execution |
|---|---|---|
| Version | Read release identity | None, no profile |
| Home, help, completion, settings schema, command lookup | Indexed route/prefix/page in one catalog generation | None |
| Module list, library, passive status, history | Host query over authorized rows + formatting | None |
| Live check, refresh, diagnostic probe | Explicit selected sources with work limit/cancellation | Only sources needing code |
| Sort/plan an edit | Selected snapshot, one batched computation, host validation | One selected export + explicitly invoked providers |
| Apply or play | Reauthorize exact plan, execute and journal steps | Only required logic; no worker waiting for game exit |
| Install/update/remove | Inspect data, update affected entries, publish generation | No package code, even on failure |

A passive request must not load a module assembly, instantiate a component, run a provider, create
a worker, contact the network, scan package trees or trigger an implicit refresh — including release
members. Keep the host small enough to answer with all module code absent; use a minimal local
reader for one-shot CLI and do not start a daemon to serve them. A running daemon serves queries
without spawning a CLI per page. Keep lookup proportional to index depth + matches; page large
results by stable cursor bound to generation/filter; stream full exports under backpressure and
never silently cap an explicitly requested full listing.

## Base functionality can remain modular

Host owns storage, indexing, permissions, generic rendering, routing and recovery; modules own
feature declarations and domain logic. Build emits the same descriptors for base and optional
features; package location, default install and popularity convey no privilege or eager activation.

| Feature | Host can display while module sleeps | Can require execution |
|---|---|---|
| Library/local sources | Last observed cards, user overlay, availability, provenance | Explicit discovery/import/resolution |
| Accounts | Authorized aliases and connection state | User sign-in or checked session request via trusted credential code |
| Sharing | Local history and declared formats | Preview, validated export or approved transfer |
| Game providers/recipe packs | Indexed titles, settings schemas, last known status | Live probe, plan, launch prep or custom computation |

A local refresh can publish validated observations; library supplies merge logic during explicit
refresh/mutation, host checks ownership and preserves manual fields. Opening library reads rows even
when the runtime is unavailable; installing a provider contributes declarations immediately and
unobserved values show unknown. Policy management, removal and diagnostics for disabled modules stay
usable; missing base module disables its operations; never substitute by short name or move
game-specific code into shared layers for latency.

## Publish once, query by generation

1. **Build:** generate descriptors/schemas without running packages; index signed routes, aliases, templates, owner ids, settings and static contributions.
2. **Publish:** trusted inspector validates the changed closure, recomputes reverse dependents/conflicts (including absent optional edges), builds a new immutable index off-path bound to release inventory/schema/resolver/platform/policy/revisions, atomically publishes one generation with view refs. Keep old data for pinned readers, never their authority; bound retained generations and cancel stale cursors.
3. **Observe:** host transactions update rows after success; explicit refresh collects authorized observations recording source/profile/revision/time/sensitivity/expiry; reject late results for superseded generations.
4. **Read:** check current access policy before exposing rows (including cached pages); serve bounded consistent pages; mark stale with targeted refresh; hide revoked/unauthorized immediately; missing/corrupt/incompatible index is unavailable; host-only repair rebuilds from verified inputs.
5. **Act:** resolve route again against current protected catalog; recheck bytes, dependency evidence, revocation, grants, object identities and approval under [broker rules](sandbox-protocol.md#broker-decision); stale completion/page/alias/provider selection cannot redirect invocation.

| Reusable work | Key and invalidation |
|---|---|
| Parsed descriptors/dependency edges | Verified content digest, parser/schema version, target, resolver inputs; rebuild impacted entries |
| Dynamic routes/observations | Profile, owner, revision, template, input, access scope, generation; withdraw on disable/expiry/policy change |
| Pure public results (optional after profiling) | Exact closed input, operation/schema, guest closure, runtime, policy, declared determinism; validate on use |
| Runtime bootstrap | [One-use reservation](sandbox-platforms.md#optional-reserved-worker) for a qualified environment |

Do not cache authority. Size/timestamps schedule refresh but cannot prove identity. No cross-principal
private reuse or visibility into another profile's hits. Bound bytes/entries per profile and
globally; eviction preserves user data, policy, journals and last valid catalog; a miss never relaxes
a check.

## Control work as the library grows

- Fetch visible pages and batch host reads; coalesce identical public refresh within one authority scope; never coalesce approvals, private cross-caller work or irreversible effects.
- Resolve dependencies as data; start optional providers only when requested; batch per provider/invocation; keep private libraries in that closure. Resolve provider set from current catalog before any worker, name providers in request plan, freeze inputs once and batch items per provider. Cap fan-out/concurrent workers per request/profile/installation; run independent providers only in reserved foreground capacity. One worker per provider/item is a DoS, not a latency tradeoff (tens of ms + tens of MiB each).
- Separate interactive/background queues; reserve capacity for cancellation/recovery/foreground; limit concurrent workers, queued bytes and imports per installation/profile/publisher; include nested work and idle reservations; shed speculative work first.
- Bound refresh fan-out even for explicit full scans; report partial progress, stale rows and per-source failures; stop admission on cancellation; slow provider cannot stall navigation.

## Proposed acceptance budgets

Initial p95 targets for one active operation on an ordinary Linux x86-64 reference desktop with warm
filesystem cache. Establish a named reference machine and lower-memory comparison before release. No
target permits reduced verification. Count process startup, transfer and CLI rendering; measure
daemon delivery to client; record runtime patch, OS build and publish mode; report contention,
queueing and low-CPU separately and never waive them into an idle budget.

| Workload | Target |
|---|---:|
| Installed completion helper | 15 ms |
| CLI version | 50 ms |
| CLI root help or first 50 modules | 100 ms |
| CLI passive status, first 50 cards | 150 ms |
| Running daemon, first 50 cached library cards | 50 ms |
| Small managed sort, fresh worker, additional overhead | 75 ms |
| Same sort, reserved worker if enabled, additional overhead | 20 ms |
| Increase in p95 for fixed lookup/identical first page from 10→100 and 100→1,000 modules | 20 ms per step |

For worker overhead compare paired runs with an equivalent trusted in-process fixture over the same
prebuilt input/validated output; use 1,000 indices and a fixed dependency graph; include queueing,
admission, assignment, transport, guest load and result validation; report teardown separately but
include in total resource cost. The trusted fixture exists only in benchmarks. [Experiment
results](sandbox-lab.md#reference-experiment) leave only a few ms p95 headroom for the reserved 20 ms
row and show latency rising sharply with concurrent clients/pinned CPUs: treat it as an idle
single-worker goal, not a contention guarantee. Reservations still need idle-cost and concurrent
evidence. The lab has no budget yet for larger payloads or multi-provider composition; record the
first real workload's distribution before enabling.

## Evidence before changing the SDK

Measure the production one-shot CLI and daemon on the scale matrix (1/11/101/1,001 descriptors),
not only the lab reader; include startup, store, assembly/module load, network/DB work, latency and
memory. Current gaps: `--help` misses 100 ms p95 (~145 ms) pending CLI rewrite; `module audit` grows
at large scale (~601.6 ms at 1,001); module list/show/status/completion pass and stay sentinel-inert.
A planned CLI rewrite or contract change must land only after the matrix records the improvement and
no target is relaxed by reducing verification. Details and experiment numbers:
[`sandbox-lab.md`](sandbox-lab.md); helpers: [`performance.md`](performance.md),
[`sandbox-platforms.md`](sandbox-platforms.md).
