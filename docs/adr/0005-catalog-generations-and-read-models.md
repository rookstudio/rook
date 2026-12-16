# ADR 0005 — Versioned catalog generations and host-owned read models

Status: accepted · Owner: rook · Read next: [Module isolation](../module-sandbox.md), [Performance targets](../sandbox-performance.md), [Module schema](../module-schema.md)

## Decision

1. Store immutable package revisions, catalog snapshots, read-model observations and dependency
   or conflict graphs in a new catalog store outside every legacy discovery and install root.
   Give the store distinct schema, snapshot and daemon protocol versions, refuse overlapping
   configured roots, and never write guest payloads under a directory an older CLI or daemon
   scans for startup assemblies. Existing installations remain inert migration candidates.
2. Validate a changed closure off the read path, bind the new generation to the release
   inventory, schema, resolver version, platform, policy and package revisions, then publish by
   atomic pointer swap with journal recovery. A failure leaves the prior valid revision intact
   unless it is also denied. Readers pin the generation they are reading; bound retained
   generations, bind cursors to generation and filter, and reject late results for superseded
   generations.
3. Passive requests open only the catalog and read-model store. They never open `product.db`,
   jobs, the vault, `PluginHost`, product services or module code, and they never activate a
   module, create a worker, scan package trees, contact the network or start an implicit refresh.
   Help, completion, list, status, library and other passive surfaces are served as bounded pages
   from the current generation.
4. Host-owned read-model observations record origin, scope, generation, observation time and
   age, validation context, sensitivity and expiry. Queries display stale values as stale and
   unknown values as unknown without starting providers. Explicit refresh is a separate
   operation; missing, corrupt or incompatible indexes are unavailable and repaired only by a
   host-only rebuild from verified inputs.
5. A passive or cached view is never authority for invocation, apply or launch. Action paths
   resolve the selected route again against the current protected catalog and recheck bytes,
   dependencies, revocation, grants, object identities and approval. Check current access
   policy before exposing rows, including cached pages; hide revoked or unauthorized data
   immediately. Never reuse private results across principals, and eviction preserves user
   data, policy, journals and the last valid catalog.

## Consequences

Passive surfaces stay usable with no module runtime and with every runner disabled. Installing
more modules adds indexed declarations without adding startup callbacks. Read-model consumers
must handle age, stale and unknown states explicitly instead of treating cached rows as fresh
evidence.
