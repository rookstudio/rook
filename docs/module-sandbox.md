# Module isolation and trust

Status: proposed design, no runtime protection shipped · Owner: rook · Read next: [Guest protocol](sandbox-protocol.md), [platform profiles](sandbox-platforms.md)

[ADR 0002](adr/0002-module-isolation.md) defines the decision. [Vocabulary](../CONTEXT.md)
defines the terms. [Security](security.md) describes the running product. All rules below are
implementation requirements, including those written in the present tense.

**Installing a package must never execute it.** Listing a command must be safe even if its handler
would immediately read the user's home, impersonate the daemon or exit the process. Calling it must
expose only the selected inputs and approved operations. The same rules apply to CLI, desktop,
headless use, daemon jobs and every dependency.

## What must change in Rook

| Existing path | Risk | Replacement |
|---|---|---|
| [ValidatePackage](../src/Re.Modules/Management/ModuleManagementOperations.cs) invokes the production loader on staging | Installation, update and rollback can execute the candidate | One data-only inspector shared with verify, registry install and startup |
| [LauncherModuleLoader](../src/Re.Modules/LauncherModuleLoader.cs) builds one resolver over admitted paths before constructing entries and calling Register | Filtering callbacks leaves dependency resolution and initializers exposed | Partition before identity caching, conflict resolution or any CLR probing. Only release members reach the host resolver |
| [Program](../src/Re.Cli.App/Program.cs) loads modules on startup and daemon reload, builds the host before serving isolated commands | Command routing covers only part of execution | Share a catalog and supervisor. Replace the self-hosted CLI worker with a dedicated runner |
| [Builder and services](../src/Re.Module.Contracts/ModuleContracts.cs), [command scanning](../src/Re.Module.Contracts/CommandRegistration.cs) and plugin activation pass live objects | Settings filtering and service forks cannot constrain arbitrary code | Generate descriptors at build time. Register host-owned adapters only |
| [PlatformTrust](../src/Re.Cli/PlatformTrust.cs) and point minimum trust restrict contributions | A signature level says nothing about a particular effect | Keep contribution eligibility separate from execution and authority |
| [Account sessions](../src/Re.Accounts/Directory.cs) and [provider refresh](../src/Re.Module.Contracts/Accounts/ProviderContracts.cs) can carry credentials | A mechanical RPC wrapper would export secrets | Host-owned credential use with a fixed recipient and purpose |
| [Kernel capabilities](../src/Re.Kernel/Capabilities.cs) can authorize a declared realm | A guest-selected realm would grant itself access | Only the host opens realms, derives effects and issues kernel handles |

## Threat model

Assume a malicious package author, compromised signing key or registry, hostile dependency,
archive, cache, provider response, game metadata and worker. Treat every message, including a
well-typed result and a worker's assertion of isolation, as attacker-controlled. Protect home and
profile files, other modules, saves, tokens, daemon sockets, release integrity, user consent,
availability and the integrity of plans after approval. Include colluding guests and delayed
execution through generated content.

Trust the installed launcher and update root, explicitly reviewed release members, policy store,
broker, supervisor, required OS or hypervisor controls and the selected runtime's enforcement.
Reduce that set by keeping format-specific parsers and guest compilers outside the launcher.
A malicious release member has the launcher's full rights. A compromised OS, arbitrary existing
malware under the user's account, a compromised launcher installation, physical rollback of all
local state and covert timing channels are outside the guarantee. Treat an approved game running
as the user as equally powerful. Confining its module cannot protect the host from that game.

## Decide independently

1. **Admission** verifies bytes, publisher, revocation, source, namespace and compatibility.
2. **Execution** chooses which code can run and where. A package can specify supported targets,
   never select its own privilege.
3. **Authority** decides which operations on which objects are permitted now.
4. **Approval** binds a sensitive effect to the exact plan the host presented.

| Host decision | Required evidence | Maximum execution | Default authority |
|---|---|---|---|
| Refused | Invalid, ambiguous, revoked, stale beyond policy, legacy executable or missing required evidence | None, inert diagnostic only | None |
| Passive | Closed data schema with a bounded interpreter and accepted origin | Host reads validated values only | No independent effects |
| Local guest | Explicit local developer import in a separate disposable profile, unsigned or self-signed | Confined guest | Supplied fixtures and pure computation |
| Publisher guest | Verified publisher for this namespace and package, including official registry installs | Confined guest | Public invocation input and bounded result |
| Release member | Exact match against the launcher's protected release inventory, authorized for host execution | In-process | Full launcher privileges |

Apply refusal first. The inspector assigns the origin from the verified installation transaction.
A release may also ship ordinary guest packages without the host role. A passive recipe containing a launch instruction
still needs the same host checks as a guest proposal. Never interpret scripts, expressions with
I/O, native libraries or Wasm as passive data. Local development uses the same runner, limits and
broker with synthetic accounts and a separate daemon. Explicit fixture grants may enable test
effects. Building a source project runs the author's build tools outside this model. Rook never
builds downloaded projects during installation.

### Publisher identity

Pin a trust domain and publisher key fingerprint to a namespace at enrollment. Reserve launcher
names globally. A registry can distribute an enrollment statement signed by a separately trusted
namespace authority. A user can also enroll a community key after verifying its fingerprint.
Record the decision outside the package tree. A directory name, a registry row and a package's
self-description cannot enroll a key. Resolve identifiers within the pinned domain and refuse
ambiguous short names. Keep verification and revocation policy per domain. Adding a community
domain cannot authorize official replacements. Never let an environment override or guest request
alter the host role, disable mandatory checks or consume production credentials in a dev profile.

### Release identity

Embed an inventory or its digest in the verified launcher artifact under the
[update role](key-custody.md). Bind release id, RID, module id, exact descriptor and file tree,
allowed entry, transitive managed and native dependencies, runners and policy versions. Require
both an inventory entry marked for in-process execution and origin in this install's verified
release image. Keep the inventory small and review changes like launcher code. Never derive it
from a directory scan at startup. No registry key, module signer, id prefix, manifest field,
profile setting, environment override, portable root, cached receipt or copied file can add a member.

Resolve from the verified release image and pinned runtime only. Block probing from current
directory, user roots, shared caches and guest paths, including native search and startup hooks.
Bind verification to the bytes actually opened. If that cannot be guaranteed, disable the member.
A mismatching member never falls through to another package with the same id. Reserve its names
even when disabled. Replace release members by launcher update and restart. On known compromise
stop the affected host and require a clean restart. In-process revocation cannot recall executed code.

### One inspection path

```text
untrusted archive / directory
    -> bounded staging -> immutable snapshot -> inspect -> catalog revision
                                                 |          |
                                         refused reason     +-- passive values
                                                            +-- verified release composition
explicit operation -> current policy + catalog + profile -> confined guest
                                                            | typed requests
                                    host approval <- broker -> kernel -> receipt
```

- Cap compressed and expanded bytes, file count, path depth and per-file size before allocation.
  Reject links, devices, special files, alternate streams, path escapes, duplicate or colliding
  names under target filesystem rules and unlisted files. Copy by opened handles to fresh private
  storage. Parse only bounded metadata in the host. Confine complex archive decoding and binary
  inspection, including PE or component validation. Never instantiate to discover features.
- Replace the executable manifest and signature together. Sign a domain-separated
  [canonical JSON](https://www.rfc-editor.org/rfc/rfc8785.html) descriptor with the existing
  module role. Exclude only the detached signature. Bind publisher, id, version, host generation,
  targets, entry, all file sizes and SHA-256 values, dependencies, schemas, routes, imports,
  exports, requested scopes, optionality and limits. Reject duplicate keys, unknown fields,
  noncanonical identifiers and ambiguous encodings. Require exact schema and protocol versions.
  Validate registry archive digest separately. A broken signature cannot become an unsigned import.
- Pin the resolved dependency graph by publisher, id, revision and schema digest. Refuse cycles,
  missing required edges, owner conflicts and substitution. Optional absence disables the related
  feature. Private libraries belong to one package closure. Cross-package calls use typed exports.
  Neither dependency order nor a shared publisher transfers authority.
- Publish by atomic pointer change after validation. Recheck the selected snapshot and dependency
  digests before each activation. Execute only from sealed bytes or protected read-only images
  held for that generation. Never verify by path and later reopen a mutable original. Caches,
  completion data, receipts and history are hints. A failure leaves the prior valid revision intact
  unless it too is denied. Removal and inspection remain possible with all runners disabled.

### Offline and update semantics

Keep separate update, registry, module and revocation roles. For publisher guests require verified
revocation metadata for their trust domain, with signed sequence, issue and expiry times. Persist
the highest accepted sequence and digest outside guest storage. Reject rollback, same-sequence
changes and implausible clock regressions. Use a valid local copy offline until its signed deadline
or the shorter deployment limit. No implicit grace. Block new guest starts and effects on expiry,
including queued jobs. Refresh separately from help and startup. An invalid refresh cannot erase a
valid copy or extend its deadline. Record the last check and next required refresh. Offline use
cannot detect a newly published revocation until refresh. Ship a signed initial list with a release.
Keep base recovery, policy management and passive local inspection available.

A change of signer, package bytes, dependency graph, target runtime, policy or profile invalidates
active grants. Show a host-computed diff before activation. By default require a new decision for
sensitive access on each revision. An explicit subscription can renew only low-risk grants for
the same publisher, namespace, schemas, destinations and equal or smaller scope. A key rotation
requires verified continuity and fresh consent. Rollback re-enters inspection under today's policy.
Never restore grants from backups or migrate private state to a different principal implicitly.

## What survives the contract break

| Integration | Guest-owned behavior | Host-owned behavior |
|---|---|---|
| [Sort provider](../src/Re.Module.Contracts/Product/ContentSortContracts.cs) | Compute an ordering offline | Project items and verify all membership and ordering constraints |
| [Library metadata](../../rook-modules/modules/Re.Module.Library.Metadata/MetadataLibraryModule.cs) | Combine records, propose typed fields | [Recipe authority](../src/Re.Product/Library/LibraryRecipeAuthority.cs) retains write ownership and merge policy |
| [Extension points](../workspace/extension-model.md) | Publish and consume versioned operations | Resolve conflicts, pin provider identities, enforce delegation and withdraw adapters |
| Game engines and loaders | Resolve versions, choose strategies, prepare deployment drafts, execute guest hooks | Own artifact quarantine, commit, credential delivery, process start and recovery |
| Account providers | Describe a supported login flow and display capabilities | Validate issuer and audience independently, own trusted UI and exchange secrets. Bespoke credential code needs release review |
| [Daemon jobs](../src/Re.Module.Contracts/Application/SubmitContracts.cs) | Export a resumable operation and validated checkpoint | Persist work, reauthorize, supervise, attach and cancel |

Start with the sorter on Linux x86-64. It exercises discovery, dispatch, a hostile result and
worker teardown without needing filesystem or network grants. Add the metadata preview next
to prove an optional network import and host-owned commit. Use a game with an external handoff
and a game with a managed runtime as the next two tests of expressive power. Do not paper over
missing operations with an unrestricted compatibility bridge.

## Implementation order and release criteria

This is a breaking cut. Develop behind a closed admission path. Never expose a temporary mode
that runs external packages as trusted legacy entries.

| Order | Owner and deliverable | Required evidence before enabling |
|---|---|---|
| 1 | Rook release tooling, Re.Modules and CLI separate inventory, inspection and catalog. Remove permissive external loading and the command-only isolation switch | A sentinel package stays inert through install, verify, update, rollback, help, completion, list, status, reload and refusal. A guest dependency cannot resolve in the launcher |
| 2 | Re.Host binds descriptor-backed contributions. Re.Application owns policy, approvals and typed operations. Re.Platform.Local supervises runners. Re.Kernel remains domain-neutral | Pure sorting and a metadata preview work end to end. Refused plans leave no effect. Pass the [platform tests](sandbox-platforms.md) per runtime and RID |
| 3 | SDK, analyzers, testing package and rook-devkit generate descriptors, clients, fixtures and diagnostics. rook-registry verifies package and index agreement | The same guest fixtures work through CLI, daemon and desktop. No runtime reflection on guests in the host |
| 4 | rook-modules and rook-games migrate providers and games, including recipes, authentication, deployment, external handoff and netplay | Negative tests cover every [privileged operation](sandbox-protocol.md), withdrawal, interrupted effects and recovery. No game-specific branch in shared code |
| 5 | Qualify additional managed, Wasm and VM targets independently | Publish only measured combinations with limits, support status, security review and a tested emergency disable path |

Before merging the contract change, follow [versioning](../../rook-core/docs/versioning.md),
rebuild all consumers and regenerate approvals and locks with recorded reasons. Replace current
assumptions in security, vision, invariants, schema, compatibility, developer and release docs
when behavior changes. Keep unported features explicitly unavailable. No legacy execution adapter.

Run the [executable policy model](../workspace/sandbox-model.py) with
`python3 workspace/sandbox-model.py` from rook. It enumerates placement evidence, attenuated
delegations and interleavings of a single launch ticket. It assumes verified inputs and serialized
transitions. Testing those assumptions requires the production inspector, broker and OS suite.
