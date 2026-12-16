# ADR 0006 — Host-owned authority, broker and shared revocation ordering

Status: accepted · Owner: rook · Read next: [Guest protocol](../sandbox-protocol.md), [Module isolation](../module-sandbox.md), [Security](../security.md)

## Decision

1. The host owns all authority through a broker. A guest invocation is stateless between calls:
   durable state, caches, open clients, credentials, subscriptions and long-lived handles stay
   with the host or are rebuilt from bounded declared input inside one invocation. Each guest
   call is checked at use against the intersection of declared imports, deployment and runtime
   ceilings, profile grants, invocation scope and delegation ceilings; an empty, unknown or
   conflicting decision denies and explicit denies override.
2. Resources cross the seam only as host-issued opaque ids in a host table containing principal,
   generation, policy epoch, session, invocation, operation, object identity, access mode,
   expiry, usage and parent. Reject foreign, guessed, expired, exhausted or replayed ids. Never
   expose kernel handles, credential projections or raw secrets.
3. Approval binds a sensitive effect to the exact canonical plan the host presented. Prepare
   and freeze the plan, present it in trusted UI, and issue a single-use ticket bound to the
   plan digest; commit consumes the ticket once into a host-owned operation with durable
   per-step claims. Any changed input requires a new plan and decision. A guest DTO flag,
   command annotation, guest prompt answer or generic yes switch cannot supply approval, and
   no guest, fetch, update or recovery runs between approve and commit. Irreversible effects
   never replay; a lost outcome after durable intent is reported as indeterminate.
4. Maintain a shared policy epoch and durable operation ledger. Record every principal, trust
   domain, revision, invocation, policy epoch, grant, expiry and remaining budget; recheck
   authority, approval, expiry, predecessors and held identities at each dispatch. Closing an
   ancestor or policy change invalidates outstanding grants and descendants immediately,
   including queued work. Enforce one canonical cross-profile lock order so concurrent profiles
   cannot deadlock or observe partial authority transitions.
5. Revocation is per trust domain using signed metadata with sequence, issue and expiry times.
   Persist the highest accepted sequence and digest outside guest storage; reject rollback,
   same-sequence changes and implausible clock regressions. Use a valid local copy offline only
   until its signed deadline or shorter deployment limit, with no implicit grace. Expiry blocks
   new guest starts and pending effects, including queued jobs; an invalid refresh cannot erase a
   valid copy or extend its deadline. Ship a signed initial list with the release and refresh
   separately from help and startup.
6. Propagate data-flow sensitivity labels through inputs, results, derived blobs, caches,
   checkpoints, journals and nested calls. Delegation creates a fresh child handle restricted by
   the parent's remaining scope, the callee's grants and both policies; charge both budgets,
   reject cycles and cap depth. No guest-to-guest channel or shared mutable directory exists.

## Ownership and storage

The `rook` host platform owns the per-profile policy epoch, operation ledger, cross-profile lock
order and local revocation-watermark storage in the profile state; the offline revocation-role
custodian owns signed per-domain revocation metadata. See
[key custody](../key-custody.md#sandbox-plan-ownership-gaps-proposed-not-implemented).

## Consequences

Module providers cannot retain authority in objects or callbacks. Features that rely on warm
state split into host-owned state plus invocation-scoped logic before becoming guests. Revocation,
policy changes and crash recovery are serialized by host-owned state rather than best-effort
permission checks in module code.
