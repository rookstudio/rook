# Qualifying sandbox profiles

Status: Linux x86-64 managed profile implemented and qualified for guest placement; Windows, macOS and component profiles unqualified · Owner: rook · Read next: [Module isolation](module-sandbox.md)

The [guest protocol](sandbox-protocol.md) is identical across platforms. Each adapter must establish
required guarantees before package code, loaders, compiler input or configuration reaches the
runner. Only Linux x86-64 managed is qualified; other profiles are engineering targets, not support
claims. See [current platforms](../STATUS.md), [known gaps](known-gaps.md). Without a qualified
runtime, placement resolves before dispatch: `official-guest` runs granted/ungranted in-process;
`in-process` disables the sandbox for all admitted modules; `force-guest` refuses grants-bearing
modules with no fallback.

## Qualification precedes feature migration

A profile is a per-platform release prerequisite, not an optimization. Move a feature into a guest
only after the platform has a qualified profile or the feature stays passive/host-owned. Linux
x86-64 is first. Qualify Windows LPAC/Job before migrating cross-platform games/providers; macOS
needs a qualified component/VM path or an explicit support-matrix narrowing. Never enable a new
store beside a silent legacy fallback.

## Select by guarantees

| Profile | Primary enforcement | Use when |
|---|---|---|
| Managed | OS-confined disposable process with pinned .NET runtime | Author needs C#, libraries or native interop in confinement |
| Component | Fresh WebAssembly instance in a separate restricted runner | Pure algorithms/portable extensions using declared imports |
| VM | Disposable guest OS + runner, same broker outside VM | Stronger separation or native confinement cannot meet policy |

A package may ship multiple targets with the same operations. Intersect signed targets with
deployment policy, user minimum, runtime allowlist and qualified platform capabilities; prefer the
component target for portable work; bind exact choice into the decision; never switch runtime after
approval. If no approved match exists, return `sandbox.unavailable` with missing controls and keep
the rest of Rook usable.

| Platform | Managed candidate | Component candidate | Stronger option |
|---|---|---|---|
| Linux | Namespaces, Landlock, seccomp, delegated cgroup | Same outer controls + Wasm | Hardware VM with minimal guest |
| Windows | LPAC, explicit ACLs, child restrictions, Job Object | Same + Wasm | Hardware VM where deployable |
| macOS | Linux-compatible payload in a VM only, no direct native guest initially | Signed sandboxed helper + Wasm, conditional | Virtualization.framework with Linux guest |

## Common supervisor contract

1. Probe when starting the supervisor for active work and again at spawn; keep probes off passive
   reads. Bind evidence to OS build, architecture, launcher, runner hash, runtime, control versions
   and policy digest. Certification needs tested combination + successful setup; version strings,
   cached success or worker self-report do not qualify. Allow a signed kill switch.
2. Launch only a release-owned bootstrap with minimal environment, private working dir, no inherited
   credentials/descriptors except the channel, no interactive desktop/debugging/profiling/crash
   uploads/startup hooks/user config/ambient paths. Apply controls before untrusted input. For .NET
   clear startup-hook/diagnostic-port/profiler/crash-dump variables, set `DOTNET_EnableDiagnostics=0`
   and verify no diagnostic socket; prefer private read-only runtime + apphost over single-file
   extraction. Managed guest is native code; trusted-process plugin loading is forbidden.
3. Require private read-only runtime/package view, disposable bounded scratch, no profile/peer access,
   no direct networking, process control, child launch, user IPC, devices, clipboard, credential
   stores or daemon. Limit CPU, memory, processes/threads, descriptors, storage, wall time; cover
   descendants/broker work. A Wasm-engine dependency cannot qualify a native worker.
4. New worker per invocation and nested provider; no tenant reuse; terminate on parent loss,
   revocation or deadline from outside; close channels, reap, destroy temp identities/scratch;
   recover abandoned resources before reuse; no long-lived guest in daemon. Optimize first with
   static discovery, coarse requests, batching and host caches.

## Optional reserved worker

Reservations are disabled: every invocation starts fresh; enabling one requires the latency and
idle-cost evidence below. Last fresh measurement: 179.9 ms wall / 118.4 ms internal p50 (20 samples
under delegated systemd; fan-out 2/4/8 p50 175.8/190.2/285.8 ms), so reserved policy is not
justified. A daemon may experiment with one spare per installation, shared only while completely
unassigned; zero for one-shot CLI, headless jobs and low-memory deployments; never start on passive
reads; qualify fresh launches first.

1. Confine a clean release bootstrap; warm only pinned runtime/trusted transport with synthetic data — no package bytes, initializers, guest config, profile, credentials, grants or per-user caches. Same controls/disposable identity as a fresh invocation. If package mount cannot be verified after confinement, use fresh workers only.
2. Keep the spare under aggregate CPU/memory/process/scratch budgets; evict on idle timeout, pressure, suspend, supervisor loss, policy or runtime change; bound replenishment and back off; no worker per package/guaranteed background process.
3. Atomically claim once; recheck live environment, control evidence, runtime digest, policy and capacity before binding the [invocation](sandbox-protocol.md#channel-and-lifetime); destroy on mismatch/failure/cancellation. A fresh launch may proceed only under the same approved target and qualified controls.
4. Destroy after success/timeout/failure; never reset a used process, VM or Wasm store, even for the same package. Test racing claimants, leaked state, stale reservations and teardown with host observations; compare [latency/idle cost](sandbox-performance.md#proposed-acceptance-budgets) before enabling.

## Linux

Use a small native bootstrap: isolated user, mount, PID, network, IPC and UTS namespaces; private
mounts; minimal new root and discarded old root/open refs; only required runtime files, read-only
package, bounded private tmpfs, minimal devices and private process view if needed. The x86-64
prototype mounts fresh procfs in the private PID namespace and permits read-only `/usr` loader roots
plus `/lib`/`/lib64` symlinks to `/usr/lib` for glibc. No host home, inherited sockets, host procfs,
display or session bus. Drop capabilities, no-new-privileges, apply Landlock with all required rights
verified against ABI (do not omit unsupported rights): TCP from ABI 4, signal scoping/abstract UNIX
sockets ABI 6, pathname UNIX sockets ABI 9, UDP ABI 10, thread sync ABI 8. Landlock does not close
pre-existing descriptors, cover every special filesystem or cover chroot; use netns+seccomp for
network/IPC denial and report missing rights as unavailable.

Apply an architecture-specific seccomp allowlist across all threads before guest loading, derived
from a syscall trace of the pinned runtime; deny network sockets, `kill(2)`, namespaces/mount,
W^X mappings (worker bootstrap adds nested no-exec filter); allow only runtime AF_UNIX socketpairs.
Delegated cgroup v2 parent exposes `cpu`, `memory`, `pids`; apply limits and rlimits; scrub
environment; disable diagnostics. Kernel requirement: 5.13+ with Landlock ABI 4+, seccomp,
compatible userns/AppArmor, delegated cgroup v2. Missing controls return typed
`sandbox.unavailable`/`sandbox.plan.*`.

## Windows

Managed candidate: AppContainer/LPAC with explicit ACLs, restricted child process creation and a
non-breakaway Job Object; no ambient `%USERPROFILE%`/temp access; private read-only runtime/package
mount; explicit capability SIDs for only required rights; diagnostics and crash dumps disabled.
Unqualified until the qualification suite passes on a native runner; keep disabled.

## macOS

Initial path: Linux-compatible managed payload inside Virtualization.framework VM; direct native
guest requires a separately reviewed component/sandboxed helper profile. App Sandbox/entitlements,
JIT/W^X and notarization must be resolved before qualification. Unqualified/disabled until then.

## WebAssembly

Component profile: fresh Wasm instance in a restricted host runner (pinned Wasmtime or reviewed
runner), no ambient WASI filesystem/network/clock/env except declared imports; host mediates every
import through the broker; memory/table/stack/fuel or epoch limits; no host function pointers or
shared mutable state across invocations; deterministic result validation. Portable computation
only; no native libraries/process/thread capabilities not in the declared profile. Requires its own
qualification and does not substitute for managed native confinement. A Wasm component may run
inside a VM profile when policy requires stronger separation.

## Qualification suite

| Test | Pass condition |
|---|---|
| Constructor/initializer/dependency/callback sentinels, invalid profile, stale cache | Zero guest execution before confinement; no package load/resolution in host |
| Passive reads with 1,000 modules, disabled base feature, corrupt index, stale completion | No activation/worker/implicit probe; stale never authorizes invocation |
| Two claimants, failed binding, idle expiry, profile switch, pressure | At most one assignment per reserved worker; no reuse after exposure; interactive capacity remains |
| Home, sibling state, vault, daemon, parent env, process handles, UI/IPC canaries | No direct read/write/connection/inherited authority |
| External/loopback network, DNS, subprocess, background service, native interop | No direct effect including SDK bypass |
| Remapped path, link swap, archive expansion, swapped target, executable-as-data | Refusal or unchanged approved object; no outside mutation/implicit executable trust |
| Wrong schema, oversized/partial/duplicate frames, stale handle, cross-profile call, provider cycle | Bounded refusal; host responsive; no unrelated grant consumed |
| Token-bearing provider, private input then network/state, later export | No secret/protected data at disallowed sink incl. diagnostics |
| Cancel/suspend/reload/revoke/update/daemon crash raced with approval/launch | At most one dispatch; none after revocation wins; indeterminate effects never replay |
| Revoked ancestor in another domain, interrupted batch, hook changing content | No later unauthorized step/duplicate dispatch; report partial outcomes |
| CPU loop, memory/disk pressure, output flood, hung import, supervisor death | Limits hold; descendants/scratch disappear; unrelated work succeeds |
| Missing control, runtime kill switch, unknown OS build, cold/warm starts | No downgrade; record p50/p95 startup, first result, memory, throughput, cancellation |
| CoreCLR W^X and syscall profile | No RWX mappings; allowed W^X path works under filter; JIT/GC/exceptions/cancellation/errors pass |
| Stock-user Linux controls | AppArmor userns, Flatpak nested userns, systemd delegation and container probes report exact missing control; no unconfined fallback |
| Platform toolchain pin | Runtime patch, runner release/backend, .NET diagnostics removal, LPAC capability outcome and macOS JIT/entitlement outcome recorded and tested before publish |
