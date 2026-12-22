# ADR 0008 — Package mutation is data-only and legacy isolated execution is not a sandbox

Status: accepted · Owner: rook · Read next: [Module isolation](../module-sandbox.md), [Guest protocol](../sandbox-protocol.md), [Security](../security.md)

## Decision

1. Installing, updating, rolling back, verifying, checking, staging, indexing, removing and
   startup inspection are data-only mutations. They parse bounded metadata and archives, compute
   file trees and digests, verify signatures, trust, revocation, dependencies and compatibility
   through one shared data-only inspector, and publish catalog data without instantiating a
   package, running its initializers or handlers, or loading its assemblies into the host.
   Complex archive decoding and binary inspection stay behind the bounded inspector boundary;
   no decoder verdict can grant admission, and package data cannot authorize itself.
2. `execution: isolated`, `ModuleExecution.Isolated` and the `RL_MODULE_WORKER` self-hosted
   process wrapper are legacy compatibility labels with the same user rights as the launcher.
   They are not an OS profile, broker, guest protocol or sandbox, confer no isolation or
   privilege, and must not be reported or relied on as such. A manifest or descriptor can
   declare supported execution targets, never select its own privilege or execution mode.
3. Legacy executable entries and packages lacking required evidence are refused before
   placement. Only the protected release inventory grants in-process execution, and every
   external executable package is a guest under the qualified profile. Do not translate old
   trust history, prompts, cached routes, settings or grants into new authority, and never
   recover a failed cutover by executing a legacy entry.
4. Keep policy management, passive local inspection, removal and diagnostics available even
   when all runners are disabled or unavailable. Host-owned approval, recovery, process launch,
   credential exchange and kernel handles remain in host code rather than module interfaces.

## Consequences

Package management and passive inspection can be tested with sentinel packages that would act
if executed; any execution during those paths is a failure. Callers that treated isolated mode
or a worker environment variable as confinement must migrate to the broker and qualified runner
or report `sandbox.unavailable`.

Refinement (ADR 0009): official first-party optional packages are admitted through the signed
official-addon snapshot, and host placement policy `modules.placement` selects guest versus
in-process for all admitted modules. Third-party packages use the same grant/no-grant ladder as
official add-ons, and `modules.placement=in-process` disables the guest sandbox for every admitted
module. Protected release members remain in-process.
