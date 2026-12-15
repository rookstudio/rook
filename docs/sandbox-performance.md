# Module performance and activation

Status: proposed targets, no qualified runtime · Owner: rook · Read next: [Experiment results](sandbox-lab.md), [Protocol](sandbox-protocol.md), [qualification](sandbox-platforms.md)

[ADR 0002](adr/0002-module-isolation.md) separates installation, display and execution.
[CLI performance](performance.md) describes the running launcher. The requirements here apply to
CLI, daemon, desktop and headless clients, with or without a running daemon.

## What a request is allowed to cost

| Request | Work on the critical path | Module execution |
|---|---|---|
| Version | Read release identity | None, no profile |
| Home, help, completion, settings schema, command lookup | Indexed route, prefix or page in one catalog generation | None |
| Module list, library, passive status, history | Host query over authorized rows, plus requested formatting | None |
| Live check, refresh, diagnostic probe | Explicitly selected sources, with a work limit and cancellation | Only sources requiring code |
| Sort or plan an edit | Selected snapshot, one batched computation, host validation | One selected export plus explicitly invoked providers |
| Apply or play | Reauthorize the exact plan, execute and journal its steps | Only required logic, no worker waiting for game exit |
| Install, update or remove | Inspect data, update affected entries and publish a generation | No package code, even on failure |

A passive request must not load a module assembly, instantiate a component, run a provider,
create a worker, contact the network, scan package trees or trigger an implicit refresh. Count
release members too. Keep the essential host small enough to answer with all module code absent.
Use a minimal local reader for one-shot CLI commands. Do not start a daemon to serve them.
A running daemon can serve the same queries directly without spawning a full CLI per page.

Keep lookup proportional to index depth plus matches returned. Page large results by stable
cursor bound to the generation and filter. Full exports pay for output volume. Stream them under
backpressure. Never cap an explicitly requested full listing silently.

## Base functionality can remain modular

The host owns storage, indexing, permissions, generic rendering, routing and recovery. Each module
owns its feature declarations and domain logic. The build emits the same descriptors for base and
optional features. Package location, default installation and being a popular dependency convey
neither host privilege nor eager activation.

| Feature | What the host can display while the module sleeps | What can require execution |
|---|---|---|
| Library and local sources | Last observed cards, user overlay, availability and provenance | Explicit discovery, import or resolution |
| Accounts | Authorized display aliases and connection state | User-initiated sign-in or a checked session request through trusted credential code |
| Sharing | Local history and declared formats | Preview, validated export or approved transfer |
| Game providers and recipe packs | Indexed titles, settings schemas and last known status | Live probe, plan, launch preparation or custom computation |

For example, a local source refresh can publish a bounded set of validated observations. The
library module supplies its merge logic during an explicit refresh or mutation. The host checks
ownership and preserves manual fields before committing the resulting view. Opening the library
then reads rows directly, even when the contributing runtime is unavailable. Installing another
provider contributes declarations immediately. Its first unobserved values appear as unknown.

Keep policy management, module removal and diagnostics about disabled modules usable without
any of these features. A missing base module disables its operations. Never substitute a package
by short name. No game-specific code moves into shared layers to meet a latency target.

## Publish once, query by generation

1. **Build.** Generate descriptors and schemas without running packages at discovery time. Index
   signed routes, aliases, declared templates, owner ids, settings and static contributions.
2. **Publish.** The trusted inspector validates the changed closure. Recompute affected reverse
   dependents and conflicts, including absent optional edges. Build a new immutable index off the
   read path. Bind release inventory, schema, resolver version, platform, policy and package
   revisions. Atomically publish one generation with its view references. Keep old data pinned
   for active readers, never their authority. Bound retained generations and cancel stale cursors.
3. **Observe.** Host transactions update affected rows after successful operations. Explicit
   refresh can collect observations from authorized providers. Record source, profile, revision,
   observation time, sensitivity and expiry. Reject late results for superseded generations.
4. **Read.** Check the current access policy before exposing rows, including cached pages.
   Serve a bounded page in one consistent snapshot. Mark stale observations and offer targeted
   refresh. Hide revoked or unauthorized data immediately. Treat missing, corrupt or incompatible
   indexes as unavailable. Provide a host-only repair action that rebuilds from verified inputs.
5. **Act.** Resolve the selected route again against the current protected catalog. Recheck
   the actual selected bytes, dependency evidence, revocation, grants, object identities and
   approval under the [broker rules](sandbox-protocol.md#broker-decision). A stale completion,
   page, alias or provider selection cannot silently redirect an invocation.

| Reusable work | Key and invalidation |
|---|---|
| Parsed descriptors and dependency edges | Verified content digest, parser/schema version, target and resolver inputs. Rebuild impacted entries on change |
| Dynamic routes and visible observations | Profile, owner, revision, template, input, access scope and generation. Withdraw on disable, expiry or policy change |
| Pure public results, optional after profiling | Exact closed input, operation/schema, guest closure, runtime, policy and declared determinism. Validate results again on use |
| Runtime bootstrap | [One-use reservation](sandbox-platforms.md#optional-reserved-worker) for a qualified environment |

Do not cache authority. File size and timestamps can schedule a refresh but cannot prove identity.
No cross-principal reuse of private results or visibility into another profile's cache hits.
Bound bytes and entries per profile and globally. Eviction must preserve user data, policy,
journals and the last valid catalog. A cache miss never relaxes a check.

## Control work as the library grows

- Fetch the visible page and batch host reads. Coalesce identical public refresh requests within
  one authority scope. Never coalesce approvals, private work across callers or irreversible effects.
- Resolve declared dependencies as data. Start an optional provider only when its operation is
  actually requested. Batch per provider and invocation. Keep private libraries in that closure.
- Separate interactive and background queues. Reserve capacity for cancellation, recovery and
  foreground work. Limit concurrent workers, queued bytes and outstanding imports by installation,
  profile and publisher. Include nested work and idle reservations. Shed speculative work first.
- Bound refresh fan-out even for an explicit full scan. Report partial progress, stale rows and
  per-source failures. Stop admission on cancellation. A slow provider cannot stall navigation.

## Proposed acceptance budgets

These are initial p95 targets for an ordinary Linux x86-64 reference desktop with warm filesystem
cache. Establish a named reference machine and a lower-memory comparison before release. No
target permits reduced verification. Count process startup, response transfer and rendering of
CLI output. Measure daemon requests through delivery to the client.

| Workload | Target |
|---|---:|
| Installed completion helper | 15 ms |
| CLI version | 50 ms |
| CLI root help or first 50 modules | 100 ms |
| CLI passive status, first 50 cards | 150 ms |
| Running daemon, first 50 cached library cards | 50 ms |
| Small managed sort, fresh worker, additional overhead | 75 ms |
| Same sort, reserved worker if enabled, additional overhead | 20 ms |
| Increase in p95 for a fixed lookup or identical first page from 10 to 100 and from 100 to 1,000 installed modules | 20 ms per step |

For worker overhead compare paired runs with an equivalent trusted in-process fixture over the
same prebuilt input and validated output. Use 1,000 indices and a fixed dependency graph. Include
queueing, admission, assignment, transport, guest load and result validation. Report teardown
separately and include it in total resource cost. The trusted fixture exists only in benchmarks.

## Evidence before changing the SDK

1. Build reproducible sets of 0, 10, 100 and 1,000 signed fixtures plus a fixed base. Hold the
   first page and command constant. Include disabled entries, duplicate routes, missing providers,
   invalidation of a shared dependency, a corrupt index and a concurrent generation swap.
2. Exercise help, completion, list, status and library with a cold CLI and a running daemon.
   Instrument assemblies, worker starts, module callbacks, package opens, network and database
   queries. Assert zero forbidden work, even with no runner available. Include positive controls
   that activate sentinels through an explicit call.
3. Run a 10,000-item sort, a realistic managed dependency tree, one bounded metadata lookup and
   a large deployment draft. Compare fresh and reserved processes, small and batched calls,
   malformed results, cancellation and repeated revocation during load. Record calls and bytes
   by operation. Item count must not turn into one RPC or one process per item.
4. Use stamped release builds and record machine, OS, runtime, controls, storage, policy and
   dataset digest. Measure cold filesystem and first install separately. For warm tests discard
   five warm-ups, interleave variants and collect at least 100 samples each. Report p50/p95/p99,
   wall and CPU time, peak and idle memory, disk I/O, queue time and teardown. Include concurrent
   refresh, memory pressure and idle drain. Count failures and timeouts in the report.
5. Check idle cost at 10 and 1,000 modules. After work drains, require zero active guests,
   zero periodic per-module polling and at most one clean reservation per installation. After
   idle expiry require zero workers. Measure retained host memory separately from mapped index
   size. Track peak working set and memory after expiry against the same run with no reservation.
6. Gate deterministic work counts and policy tests in CI. Evaluate timing on controlled runners.
   Investigate misses before enabling a target. Publish measured limits and residual costs.
   Disable reservations if idle cost outweighs latency savings. Never pool exposed workers.
