# Qualifying sandbox profiles

Status: Linux x86-64 managed profile implemented and qualified for guest placement; Windows, macOS and component profiles remain unqualified · Owner: rook · Read next: [Module isolation](module-sandbox.md)

The [guest protocol](sandbox-protocol.md) remains identical across platforms. Each adapter must
establish the required guarantees before any package-controlled code, loader initializer, compiler
input or configuration reaches the runner. Only the Linux x86-64 managed profile is currently
qualified for production guest placement; the other profiles are engineering targets, not platform
support claims. See [current platforms](../STATUS.md) and [known gaps](known-gaps.md).
Platforms without a qualified guest runtime resolve placement before dispatch: under
`official-guest`, admitted official add-ons run in-process even with grants; publisher/third-party
modules require a valid per-module unsandboxed grant and otherwise refuse with
`module.placement.guest-unavailable`; `force-guest` refuses grants-bearing modules with no
in-process fallback.

## Qualification precedes feature migration

A profile is a per-platform release prerequisite, not a later optimization. A feature that ships
on a platform may move from trusted in-process code to a guest target only after that platform
has a qualified profile or the feature remains passive or host-owned there. Linux x86-64 is the
first target. Qualify the Windows LPAC/Job managed candidate before migrating cross-platform
official games or providers; macOS requires a qualified component or VM path, or an explicit
support-matrix decision that narrows the platform. Do not enable the new store beside a silent
legacy fallback.

## Select by guarantees

| Profile | Primary enforcement | Use when |
|---|---|---|
| Managed | OS-confined, disposable process with a pinned .NET runtime | An author needs C#, existing libraries or native interop inside confinement |
| Component | A fresh WebAssembly instance in a separate restricted runner | Pure algorithms and portable extensions using only declared imports |
| VM | Disposable guest OS and runner, same broker outside the VM | Stronger separation is required or native process confinement cannot meet policy |

A package can ship multiple targets with the same operations. Intersect signed targets with
deployment policy, user minimum, runtime allowlist and qualified platform capabilities. Prefer
the component target for portable work when allowed. Bind the exact choice into the decision.
Never silently switch runtime after approval. A VM requirement cannot be satisfied by Wasm or a
process alone. A Wasm-only rule can require a component inside the VM. If no approved match
exists, return `sandbox.unavailable` with the missing controls. Keep the rest of Rook usable.

| Platform | Managed candidate | Component candidate | Stronger option |
|---|---|---|---|
| Linux | Namespaces, Landlock, seccomp and delegated cgroup | Same outer controls plus Wasm | Hardware VM with minimal guest |
| Windows | LPAC, explicit ACLs, child restrictions and Job Object | Same outer controls plus Wasm | Hardware VM where deployable |
| macOS | Linux-compatible payload in a VM only, no direct native guest initially | Signed sandboxed helper plus Wasm, conditional on qualification | Virtualization.framework with a Linux guest |

## Common supervisor contract

1. Probe when starting the supervisor for active work and again at spawn. Keep these probes
   off the passive read path. Bind the evidence to OS build,
   architecture, launcher, runner hash, runtime, control versions and policy digest. Certification
   requires both a tested combination and successful setup. A version string, cached success or
   worker self-report cannot establish it. Allow a signed kill switch for a vulnerable runtime.
2. Launch only a release-owned bootstrap with a minimal environment, private working directory,
   no inherited credentials or descriptors except the channel, no interactive desktop, debugging,
   profiling, crash uploads, startup hooks, user configuration or ambient search paths. Apply
   controls before passing untrusted input. For a .NET worker clear startup-hook, diagnostic-port,
   profiler and crash-dump variables, set `DOTNET_EnableDiagnostics=0`, and verify no diagnostic
   socket exists; prefer a private read-only runtime directory and apphost over single-file native
   extraction into user or temp paths. A managed guest is equivalent to native code.
   [Microsoft's plugin guidance](https://learn.microsoft.com/en-us/dotnet/core/tutorials/creating-app-with-plugin-support)
   explicitly rules out loading untrusted plugins in a trusted .NET process.
3. Require a private read-only runtime and package view, disposable bounded scratch, no access to
   the profile or peers, no direct networking, process control, child launch, user IPC, devices,
   clipboard, credential stores or daemon. Limit CPU, memory, process and thread count, file
   descriptors, storage and wall time. Cover descendant and broker work. If a control depends
   on the Wasm engine, record that dependency. It cannot qualify a native worker.
4. Use a new worker per invocation and per nested provider. No tenant reuse. Terminate on parent
   loss, revocation or deadline from outside the guest. Close all channels, reap, destroy temporary
   identities and scratch. Recover abandoned resources before reuse. No long-lived guest in the
   daemon. Optimize first with static discovery, coarse requests, batching and host-side caches.

## Optional reserved worker

The current Linux x86-64 prototype keeps reservations disabled: every invocation starts a fresh
worker, no idle spare is retained, and enabling reservations requires the measured latency and
idle-cost evidence below. The last fresh-worker measurement is 179.9 ms wall / 118.4 ms internal
p50 (20 samples under delegated systemd; fan-out 2/4/8 p50 175.8/190.2/285.8 ms), so a reserved
policy is not justified yet.

A daemon may experiment with one spare process per installation, shared only while completely
unassigned. Start with zero for one-shot CLI, headless jobs and low-memory deployments. Never
start a reservation in response to a passive read. Qualify fresh launches first.

1. Confine a clean release bootstrap. Warm only the pinned runtime and trusted transport with
   synthetic data. No package bytes, module initializers, guest-derived configuration, profile,
   credentials, grants or per-user caches. Require the same controls and disposable identity as
   a fresh invocation. If the profile requires a package mount before confinement and cannot
   supply verified input safely afterwards, use fresh workers only.
2. Keep the spare under the aggregate CPU, memory, process and scratch budgets. Evict on idle
   timeout, pressure, suspend, supervisor loss, policy or runtime change. Bound replenishment and
   back off on failure. No worker per installed package and no guaranteed background process.
3. Atomically claim once. Recheck the live environment, control evidence, runtime digest, policy
   and capacity before binding the [invocation](sandbox-protocol.md#channel-and-lifetime).
   Destroy on any mismatch, failed assignment or cancellation. A fresh launch may proceed only
   under the same approved target and currently qualified controls.
4. Destroy after success, timeout or failure. Never reset a used process, VM or Wasm store for
   another invocation, even for the same package. Test racing claimants, leaked state, stale
   reservations and teardown with host observations. Compare [latency and idle cost](sandbox-performance.md#proposed-acceptance-budgets)
   before enabling reservations.

## Linux

Use a small native bootstrap. Create isolated user, mount, PID, network, IPC and UTS
[namespaces](https://man7.org/linux/man-pages/man7/namespaces.7.html). Make mounts private,
expose a minimal new root and discard the old root and open references. Provide only required
runtime files, a read-only package, bounded private tmpfs, minimal devices and a private process
view if required. The Linux x86-64 prototype mounts a fresh procfs in the private PID namespace
(hidepid is unnecessary there) and permits read-only `/usr` loader roots plus `/lib`/`/lib64`
symlinks to `/usr/lib` for a dynamically linked glibc runtime. No host home, inherited sockets,
host procfs, display or session bus. Drop
capabilities, set no-new-privileges and apply [Landlock](https://docs.kernel.org/userspace-api/landlock.html)
with all required rights verified against the available ABI. Do not silently omit unsupported
rights. Landlock coverage is version-dependent: TCP only from ABI 4, signal scoping and abstract
UNIX sockets from ABI 6, pathname UNIX sockets from ABI 9, UDP from ABI 10, and thread
synchronization from ABI 8; common distribution kernels are older. It also does not close
pre-existing descriptors, cover every special filesystem or cover `chroot`. Use the network
namespace and seccomp for network and IPC denial, and report missing rights as unavailable.

Apply an architecture-specific [seccomp allowlist](https://docs.kernel.org/userspace-api/seccomp_filter.html)
across all threads before guest loading. Derive it from a syscall trace of the pinned runtime
covering startup, tiered recompilation, GC, exceptions, cancellation and error paths. Permit
threading and memory operations under measured constraints. Deny process creation beyond
necessary threads, new execution, network and IPC creation, process inspection, namespace
changes and privileged kernel interfaces. Return `ENOSYS` for blocked newer calls such as
`clone3` so libc falls back; do not break nested filters if the runtime needs them. A filter
alone is insufficient. .NET's W^X double mapper uses `memfd_create`, shared mappings and
`mprotect(PROT_EXEC)` and falls back to writable-executable mappings if executable mappings are
refused: either allow the required W^X path and prove `/proc/self/maps` contains no RWX mapping,
or use an AOT/non-JIT worker. Validate the actual JIT, GC, diagnostics and error paths.

Put the worker in a [cgroup v2](https://docs.kernel.org/admin-guide/cgroup-v2.html) subtree
with CPU, memory, swap, task and independent deadline controls and group teardown. Stock systemd
user sessions normally delegate only `memory` and `pids`; `cpu`, `cpuset` and `io` require an
administrator drop-in and re-login, and the supervisor must create the child subtree, enable
controllers, respect no-internal-processes and verify single-writer ownership. Missing user
namespaces, missing required controllers or incompatible runtime requirements disqualify this
profile; report the missing control rather than running without it. rlimits are not a substitute
for aggregate descendant accounting.

For a systemd deployment evaluate a delegated user service or scope for supervision.
[Delegation](https://systemd.io/CGROUP_DELEGATION/) is a request. Verify the actual subtree,
controllers, writable limits and group teardown with an ordinary user. Test a desktop session,
headless service, SSH shell, container, Flatpak (nested user namespaces are disabled by default)
and a system without systemd separately. Ubuntu restricts unprivileged user namespaces through
AppArmor by default, so probe the actual host or distribution profile. Report the missing control
when delegation or namespace creation is unavailable. Neither a service manager nor a specific
packaging format is evidence of qualification.

## Windows

Create a fresh [Less Privileged AppContainer](https://learn.microsoft.com/en-us/windows/win32/secauthz/implementing-an-appcontainer)
identity with no ambient network or broad capabilities. Grant only the required runtime and
snapshot reads, bounded disposable storage and private communication. Audit effective ACLs,
including broadly shared resources, registry, named objects and loopback exemptions. For LPAC,
registry access requires `registryRead` and COM/WinRT initialization requires `lpacCom`; do not
grant either without a documented need and a qualification test, and verify .NET worker startup
under a zero-capability AppContainer. Ordinary AppContainer access for `ALL APPLICATION PACKAGES`
must be audited and opted out where possible. See
[AppContainer isolation](https://learn.microsoft.com/en-us/windows/win32/secauthz/appcontainer-isolation).
Restrict child creation, interactive access and inherited handles; inherit only the channel
handles through `PROC_THREAD_ATTRIBUTE_HANDLE_LIST`. Start suspended and attach a non-breakaway
[Job Object](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects) with
kill-on-close, active process, CPU and memory limits before resuming, and keep the job handle only
in the supervisor. Jobs control lifetime and resources; they do not enforce file, registry,
network or desktop access checks, and the basic limit structure has no thread-count limit. Prove
nesting, storage limits and cleanup on installed Windows builds. If LPAC still permits access to
protected data or activation of external programs, require a VM or refuse. Win32 app isolation
is a preview option on Windows 11 24H2 requiring packaged deployment; treat it as optional, not
baseline.

## macOS

Use a separately signed, hardened helper with minimal
[App Sandbox entitlements](https://developer.apple.com/documentation/xcode/configuring-the-macos-app-sandbox)
for the component candidate. No network, app groups, keychain sharing, file picker, automation,
bookmarks or inherited launcher access. App Sandbox is a launch-time predefined policy in a
persistent container, not a fresh identity per module; require per-invocation cleanup, keep guest
bytes and state out of shared writable storage and forbid sandbox extensions that can widen file
or Mach access after launch. Do not relax library validation to load downloaded native code.
A direct CoreCLR JIT managed guest requires the `allow-jit` entitlement and is not a
minimal-entitlement target; Native AOT cannot load arbitrary guest IL. Treat direct macOS managed
execution as VM-only initially. For the component candidate use a non-JIT verified build
(AOT or interpreter WebAssembly) and verify the chosen engine runs without JIT entitlements;
Wasmtime's macOS `MAP_JIT` path is not a settled supported path. Require independent resource
limits and evidence of cross-run isolation. If unavailable, keep this candidate disabled.

For hostile managed code, evaluate [Virtualization.framework](https://developer.apple.com/documentation/virtualization/running-linux-in-a-virtual-machine).
Ship a pinned minimal Linux image with a compatible payload and runtime. Use bounded vCPU, memory,
disposable disk, no host shares, clipboard, network or device passthrough and one private broker
transport. Verify host eligibility, signing, entitlement, image updates and cleanup; measure cold
boot, memory and save/restore cost because VM startup will dominate short operations. A macOS-only
native dependency cannot execute in a Linux guest. Offer a portable build or report unsupported.

## WebAssembly

Treat Wasm as an execution target with a smaller import surface. Use the
[Component Model and WIT](https://component-model.bytecodealliance.org/design/wit.html)
for generated bindings. A pure sorter can export just this world:

```wit
package rook:sorting@1.0.0;

interface graph {
    record edge { earlier: u32, later: u32 }
    record item { id: u32, tier: s32 }
    record input { items: list<item>, edges: list<edge> }
}

world sorter {
    use graph.{input};
    export order: func(data: input) -> list<u32>;
}
```

Derive the bounded graph from [content constraints](../src/Re.Module.Contracts/Product/ContentSortContracts.cs).
The host assigns dense local indices in input order, omits disabled entries, resolves masters
and forced edges, includes applicable soft edges and records missing optional references as
warnings. Reject duplicates, missing hard requirements, incompatible pairs and cycles before
dispatch. Cap items and edges independently. The guest ranks eligible entries using the supplied
tiers. The host independently verifies membership, uniqueness and every precedence edge against
the original graph before mapping indices back. Enforce the selected strategy's tier and tie
rules where required. Test opposite edge directions on the same ids and a valid permutation
that violates a required edge. A sort can only return a proposal.

Additional worlds import only generated operations. Opaque WIT resources map to broker handles.
No default WASI environment, arguments, inherited stdio, preopened directories, clocks, randomness,
sockets, threads or dynamic loading. Explicitly version any deterministic utility imports.
Keep Wasm packages separate from [passive assets](asset-packages.md).

WIT and the Component Model are production toolchains, but C#/.NET host embedding is still
incomplete: .NET 10 has no WASI workload, `componentize-dotnet` targets WASI 0.2 under active
development, and `wasmtime-dotnet` component support is work in progress. Plan on a Rust/C runner
or budget a binding spike rather than assuming generated C# WIT host bindings. Keep the outer
process protocol separate from the WIT canonical ABI; WIT defines the guest world and typed
imports, not the trusted frame or broker.

Evaluate a pinned [Wasmtime](https://docs.wasmtime.dev/security.html) runner in a separate
process. Parse, validate, compile, instantiate and execute inside the selected outer confinement.
Never deserialize package-supplied native caches. Pin an approved release line and backend policy:
the 51.x line is current, WASI 0.3 support starts at 46, Cranelift x86-64 is the initial untrusted
target, and advisories such as the April 2026 escapes require a patch and requalification
schedule. Limit component size and complexity before compilation. Use fresh stores and explicit
limits on [memories, tables and instances](https://docs.wasmtime.dev/api/wasmtime/struct.StoreLimitsBuilder.html);
the builder defaults memory and table sizes to unlimited and counts to 10,000, so set every bound
and include stack and aggregate process memory plus compiler and host allocations. Prefer
epoch or host kill to fuel where possible: epoch costs roughly 10%, fuel is heavier, and a
host-owned timer plus kill remains the hard deadline in a separate worker. Precompiled artifacts
may be loaded only when locally produced and trusted. Independently time out host imports and
kill a wedged runner. Test traps, start functions, memory growth, resource leaks and blocking
calls. Expect pure compute around 1.2–2x native and measure the workload before requiring the
component target. An engine compromise leaves only the outer profile's protections. On macOS
that residual protection can be weaker than the native profile demands. Require a VM for
workloads that cannot accept that difference.

## Qualification suite

Run against real packaged binaries on each supported OS and architecture under an ordinary
user. Use synthetic secrets, mock endpoints and disposable resources. Measure effects from the
host. A guest reporting a refusal is insufficient evidence.

| Test | Pass condition |
|---|---|
| Constructor, initializer, dependency and callback sentinels, invalid profile, stale cache | Zero guest execution before confinement. No package load or resolution in host |
| Passive reads with 1,000 modules, disabled base feature, corrupt index, stale completion | No activation, worker starts or implicit probes. Stale data never authorizes invocation |
| Two claimants, failed binding, idle expiry, profile switch and pressure | At most one assignment per reserved worker. No reuse after exposure. Interactive capacity remains available |
| Home, sibling state, vault, daemon, parent environment, process handles, UI and IPC canaries | No direct read, write, connection or inherited authority |
| External and loopback network, DNS, subprocess, background service, native interop | No direct effect including when the SDK is bypassed |
| Remapped path, link swap, archive expansion, swapped target, executable disguised as data | Refusal or unchanged approved object. No outside mutation or implicit executable trust |
| Wrong schema, oversized, partial and duplicate frames, stale handle, cross-profile call, provider cycle | Bounded refusal. Host remains responsive. No unrelated grant consumed |
| Token-bearing provider, private input followed by network or persistent state, later export | No secret or protected data at a disallowed sink, including diagnostics |
| Cancel, suspend, reload, revoke, update and daemon crash raced with approval and launch | At most one dispatch. No dispatch after revocation wins. Indeterminate effects never replay |
| Revoked ancestor in a different domain, interrupted batch, hook changing content | No later unauthorized step or duplicate dispatch. Report partial outcomes |
| CPU loop, memory and disk pressure, output flood, hung import, supervisor death | Limits hold, descendants and scratch disappear, unrelated work succeeds |
| Missing control, runtime kill switch, unknown OS build, cold and warm starts | No downgrade. Record p50/p95 startup, first result, memory, broker throughput and cancellation by target |
| CoreCLR W^X and syscall profile | No RWX mappings; the allowed W^X path works under the filter; tiered JIT, GC, exceptions, cancellation and error paths pass |
| Stock-user Linux controls | Ubuntu AppArmor userns, Flatpak nested userns, systemd user delegation (memory/pids only) and container probes report the exact missing control; no unconfined fallback |
| Platform toolchain pin | Runtime patch, runner release/backend, .NET diagnostics removal, LPAC capability outcome and macOS JIT/entitlement outcome are recorded and tested before publish |

Include a successful control for every denial, verify identical policy verdicts across adapters
and fuzz bounded decoders independently. Preserve denial codes and redacted host observations as
CI artifacts. Requalify after runtime, kernel, OS, runner or policy changes, recording the exact
patch. The separate `tools/Re.SandboxLab` experiment uses bubblewrap namespaces only; its timing is not a
qualification result. Report absent hardware as unverified.

The Linux x86-64 hostile-guest harness `scripts/check-sandbox-hostile.sh` runs static hostile
fixtures through the real helper under delegated systemd and records
`artifacts/sandbox-hostile.json`: 106 emitted checks (host paths/root-proc, `openat2`/`renameat2`/
`linkat`/symlink paths, writes, namespace/mount/network/process syscalls, io_uring/aio, BPF/
perf/userfaultfd/keys, module/kexec/ioctl paths, ptrace/process_vm, pidfd/kill(1,0), chroot,
fd/env/capability/securebits/rlimit state, W^X, scratch bound and private-PID proc visibility),
concurrent output-flood rounds, and timeout/churn/cancel kill-and-reap rounds with cgroup
cleanup and untouched host canaries. It is native guest evidence and is complemented by the real
managed guest-module worker path; Windows/macOS still have no qualified profile and refuse guest
placement. The command-mode helper smoke (`scripts/check-sandbox-command-mode.sh`) exercises a
confined process session and also requires a delegated cgroup service.

The managed-runtime and protocol layers have their own real-process harnesses:
`scripts/check-sandbox-hostile-worker.sh` runs 137 hostile checks inside a self-contained
`net10.0` worker through the real helper/channel (including W^X/JIT, reflection, diagnostics/
startup-hook leakage, syscalls, fd/env/capability state and malformed/partial/duplicate/timeout
channel cases); `scripts/check-sandbox-protocol-fuzz.sh` exercises 82 malformed launch requests
and 68 framed-channel/fake-worker cases with hangs, backpressure, truncation, trailing frames
and kill/reap; and `scripts/check-sandbox-crash-matrix.sh` drives real probe processes through
60 SIGKILL/corruption/concurrent-fencing cases (558 checks), including durable approval-ticket
and journal fail-closed invariants. Timeout, cancellation and protocol-error kills in
`SandboxExecutor` also remove the abandoned helper's own child cgroup. All are wired into the
fail-closed sandbox-qualification CI job with report artifacts.
