# ADR 0006 — Host-owned authority, broker and shared revocation ordering

Status: accepted · Owner: rook · Read next: [Guest protocol](../sandbox-protocol.md), [Module isolation](../module-sandbox.md), [Security](../security.md)

## Decision

1. **Host owns authority through a broker.** Guest calls are stateless between invocations: durable state, caches, clients, credentials, subscriptions and long-lived handles stay host-side or are rebuilt from bounded input within one invocation. Each call is checked at use against the intersection of declared imports, deployment/runtime ceilings, profile grants, invocation scope and delegation ceilings; empty/unknown/conflicting decisions deny, explicit denies override.
2. **Opaque resource ids.** Resources cross only as host-issued ids into a host table (principal, generation, policy epoch, session, invocation, operation, object identity, access mode, expiry, usage, parent). Reject foreign, guessed, expired, exhausted or replayed ids. Never expose kernel handles, credential projections or raw secrets.
3. **Plan-bound approval.** Bind sensitive effects to the exact canonical plan: prepare/freeze, present in trusted UI, issue a single-use ticket bound to plan digest; commit consumes it once into a host-owned operation with durable per-step claims. Any changed input needs a new plan/decision. Guest DTO flags, command annotations, guest prompt answers or generic yes switches cannot supply approval; no guest/fetch/update/recovery runs between approve and commit. Irreversible effects never replay; lost outcome after durable intent is indeterminate.
4. **Shared policy epoch and durable ledger.** Record every principal, trust domain, revision, invocation, policy epoch, grant, expiry and remaining budget; recheck authority, approval, expiry, predecessors and held identities at each dispatch. Closing an ancestor or a policy change invalidates outstanding grants and descendants (including queued work). One canonical cross-profile lock order prevents deadlock or partial authority transitions.
5. **Per-domain signed revocation.** Each trust domain has signed metadata with sequence, issue and expiry times. Persist highest accepted sequence/digest outside guest storage; reject rollback, same-sequence changes and implausible clock regressions. Use a valid local copy offline only until its signed deadline (or shorter deployment limit), no implicit grace. Expiry blocks new starts/pending effects including queued jobs; invalid refresh cannot erase a valid copy or extend its deadline. Ship a signed initial list with the release; refresh separately from help/startup.
6. **Data-flow labels and delegation.** Propagate sensitivity labels through inputs, results, blobs, caches, checkpoints, journals and nested calls. Delegation creates a fresh child handle restricted by parent remaining scope, callee grants and both policies; charge both budgets, reject cycles, cap depth. No guest-to-guest channel or shared mutable directory.

## Ownership and storage

`rook` host platform owns per-profile policy epoch, operation ledger, cross-profile lock order and
local revocation-watermark storage; offline revocation custodian owns signed per-domain metadata.
See [key custody ownership gaps](../key-custody.md#sandbox-plan-ownership-gaps-proposed-not-implemented).

## Consequences

Module providers cannot retain authority in objects or callbacks. Features relying on warm state
split into host-owned state plus invocation-scoped logic before becoming guests. Revocation, policy
changes and crash recovery are serialized by host state rather than best-effort checks in module code.
