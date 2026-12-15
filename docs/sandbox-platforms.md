# Qualifying sandbox profiles

Status: proposed, no profile qualified · Owner: rook · Read next: [Module isolation](module-sandbox.md)

The [guest protocol](sandbox-protocol.md) remains identical across platforms. Each adapter must
establish the required guarantees before any package-controlled code, loader initializer, compiler
input or configuration reaches the runner. These are engineering targets, not platform support
claims. See [current platforms](../STATUS.md).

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
   controls before passing untrusted input. A managed guest is equivalent to native code.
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
view if required. No host home, inherited sockets, host procfs, display or session bus. Drop
capabilities, set no-new-privileges and apply [Landlock](https://docs.kernel.org/userspace-api/landlock.html)
with all required rights verified against the available ABI. Do not silently omit unsupported rights.

Apply an architecture-specific [seccomp allowlist](https://docs.kernel.org/userspace-api/seccomp_filter.html)
across threads before guest loading. Permit the runtime's required threading and memory operations
under measured constraints. Deny process creation beyond necessary threads, new execution, network
and IPC creation, process inspection, namespace changes and privileged kernel interfaces. Validate
the actual JIT, GC, diagnostics and error paths. A filter alone is insufficient. Put the worker
in a [cgroup v2](https://docs.kernel.org/admin-guide/cgroup-v2.html) subtree with CPU, memory,
swap and task ceilings, independent deadlines and group teardown. Disabled user namespaces,
missing delegation or incompatible runtime requirements disqualify this profile.

For a systemd deployment evaluate a delegated user service or scope for supervision.
[Delegation](https://systemd.io/CGROUP_DELEGATION/) is a request. Verify the actual subtree,
controllers, writable limits and group teardown with an ordinary user. Test a desktop session,
headless service, SSH shell, container, Flatpak and a system without systemd separately. Report
the missing control when delegation is unavailable. Neither a service manager nor a specific
packaging format is evidence of qualification.

## Windows

Create a fresh [Less Privileged AppContainer](https://learn.microsoft.com/en-us/windows/win32/secauthz/implementing-an-appcontainer)
identity with no ambient network or broad capabilities. Grant only the required runtime and
snapshot reads, bounded disposable storage and private communication. Audit effective ACLs,
including broadly shared resources, registry, named objects and loopback exemptions. See
[AppContainer isolation](https://learn.microsoft.com/en-us/windows/win32/secauthz/appcontainer-isolation).
Restrict child creation, interactive access and inherited handles. Start suspended and attach
a non-breakaway [Job Object](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)
with kill-on-close, active process, CPU and memory limits before resuming. Keep the job handle
only in the supervisor. Prove nesting, storage limits and cleanup on installed Windows builds.
A job controls lifetime and resources. It cannot substitute for access checks. If LPAC still
permits access to protected data or activation of external programs, require a VM or refuse.

## macOS

Use a separately signed, hardened helper with minimal
[App Sandbox entitlements](https://developer.apple.com/documentation/xcode/configuring-the-macos-app-sandbox)
for the component candidate. No network, app groups, keychain sharing, file picker, automation,
bookmarks or inherited launcher access. Prefer an interpreter or verified build without JIT
entitlements. Do not relax library validation to load downloaded native code. An app container
can persist between launches. Never equate it with a fresh identity per module. Keep guest bytes
and state out of shared writable storage. Require independent resource limits and evidence of
cross-run isolation. If unavailable, keep this candidate disabled.

For hostile managed code, evaluate [Virtualization.framework](https://developer.apple.com/documentation/virtualization/running-linux-in-a-virtual-machine).
Ship a pinned minimal Linux image with a compatible payload and runtime. Use bounded vCPU, memory,
disposable disk, no host shares, clipboard, network or device passthrough and one private broker
transport. Verify host eligibility, signing, entitlement, image updates and cleanup. A macOS-only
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

Evaluate a pinned [Wasmtime](https://docs.wasmtime.dev/security.html) runner in a separate
process. Parse, validate, compile, instantiate and execute inside the selected outer confinement.
Never deserialize package-supplied native caches. Limit component size and complexity before
compilation. Use fresh stores, limits on [memories, tables and instances](https://docs.wasmtime.dev/api/wasmtime/struct.StoreLimitsBuilder.html),
stack and aggregate process memory including compiler and host allocations. Use
[fuel and epoch interruption](https://docs.wasmtime.dev/examples-interrupting-wasm.html) where
supported. Independently time out host imports and kill a wedged runner. Test traps, start
functions, memory growth, resource leaks and blocking calls. An engine compromise leaves only
the outer profile's protections. On macOS that residual protection can be weaker than the native
profile demands. Require a VM for workloads that cannot accept that difference.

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

Include a successful control for every denial, verify identical policy verdicts across adapters
and fuzz bounded decoders independently. Preserve denial codes and redacted host observations as
CI artifacts. Requalify after runtime or policy changes. Report absent hardware as unverified.
