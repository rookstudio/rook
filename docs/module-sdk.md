# External module SDK

`Re.Module.Sdk` is the one reference an external game module needs. It now owns the module host
contract itself (`ILauncherModule`, `IModuleBuilder`, `ModuleCommandGroup`, `ModuleServices`,
`ModuleOptions`, `ModuleContract` and the assembly stamp) and adds a conformance check that runs
registration and command declaration without activating a plugin or touching durable state.
Command, product and account contracts remain the core contract assemblies, bundled in the SDK
package so an external module still needs one reference.

It is a **compile and shape boundary**, not a sandbox. Modules are still trusted startup code:
permissions are advisory today, and there is no process isolation or hot unload. Signed manifests,
digest verification and local distribution are implemented; those decide which bytes the host
agrees to execute, not what an executing module is allowed to do. Secrets and configuration are
attenuated per plugin, but the module still runs in-process; see [`security.md`](security.md).

## Contract version

`ModuleContract.Version` is **3**. Version 3 removes the raw `ISecretVault` and foreign-vault
factory from `ModuleServices` and introduces the manifest `settings` allowlist; a plugin gets only
its scoped activation-context vault. Version 2 moved the module host contract out of `Re.Modules`
into this SDK assembly. A module compiled against an older contract stamp is refused before its
contract types are constructed; rebuild it against `Re.Module.Sdk` instead of copying an old binary.

The manifest schema is separate from the assembly contract. `module.json` schema 2 adds declared
capabilities and strict field parsing; schema 1 manifests without `schemaVersion` still load.

## Reference

```xml
<ItemGroup>
  <PackageReference Include="Re.Module.Sdk" Version="…" />
</ItemGroup>
```

The package is **not yet published to a public feed**. Use the project reference below inside the
workspace, or the local feed produced by `scripts/check-sdk-consumer.sh`; the `PackageReference`
form becomes usable when the SDK release workflow publishes `3.0.0`.

The in-tree sample uses a project reference so the repository can build without publishing:

```xml
<ProjectReference Include="..\..\src\Re.Module.Sdk\Re.Module.Sdk.csproj" />
```

`dotnet pack src/Re.Module.Sdk/Re.Module.Sdk.csproj -c Release` produces one package that bundles
the SDK plus the contract assemblies it exposes (`Re.Abi`, `Re.Contracts.Commands`, `Re.Vocab.Core`,
`Re.Kernel.Contracts`, `Re.Accounts`, `Re.Application`, `Re.Cli.UiKit`, `Re.Product`). Modules that
use only these contracts need no extra package reference. Modules that call host-owned workflows
must build against the launcher source in this workspace; the package does not ship `Re.Host` or
`Re.Kernel`, so those workflows are first-party source references, not external SDK API today.

`scripts/check-sdk-consumer.sh` publishes the exact `<Version>` declared in
`src/Re.Module.Sdk/Re.Module.Sdk.csproj` into `artifacts/sdk-feed` and restores that version from a
fresh package cache with source mapping. `tests/Re.Module.Sdk.Tests/PublicApi.Re.Module.Sdk.txt`
locks the public surface; a shape change must update the baseline deliberately (set
`RL_UPDATE_SDK_API_BASELINE=1` for one test run) and bump the package version. This is an API
compatibility gate, not a semantic versioning oracle: runtime behavior still needs the conformance
and acceptance suites.

A module still implements `ILauncherModule`, contributes `IPlugin`s, commands, readiness and
optional launcher games exactly as a first-party module does. The SDK exists so an author does not
have to reference `Re.Cli.App`, `Re.Host`, `Re.Modules` implementation details or the GUI. The
bundled `Re.Product`/`Re.Application` contracts and `Re.Cli.UiKit` renderers are the supported
surface; first-party modules may use additional host utilities that are not part of the SDK
package, but external modules must not rely on them.

See `samples/Re.Sample.ExternalModule/` for a complete one-file module and `module.json`.
`scripts/check-sdk-consumer.sh` packs the SDK and builds a throwaway consumer against that package
alone; `gate.sh` runs it on every full gate, so the package cannot silently lose a bundled contract.

## Conformance

```csharp
using Re.Module.Sdk;

var report = ModuleConformance.Inspect(new ExternalModule());
if (!report.IsValid)
{
    foreach (var issue in report.Issues)
        Console.Error.WriteLine($"{issue.Code}: {issue.Message}");
}
```

A game module passes its manifest kind so the check covers the overview contract:

```csharp
var report = ModuleConformance.Inspect(new AcmeModule(), kind: ModuleKind.Game);
```

The check runs `Register` with a capture builder and `Configure` on every contributed plugin. It
reports:

- a registration or plugin-configuration exception;
- empty or duplicate module groups;
- duplicate plugin, readiness, game or daemon-operation ids;
- a game module that contributes neither readiness nor a launcher game (`game.no-presence`);
- a command type without `[Command]`, an empty id, or a duplicate id;
- a command whose `re.product/<root>.<path>` id routes through a root no module group declares.

It does **not** prove behavior, consent correctness or isolation. Add a module-owned acceptance
journey for those; the repository's `tests/Re.Module.Sdk.Tests` proves the external sample passes
the shape check.

## Test host

`Re.Module.Testing` is the canonical test host for a module. It builds the real `PluginHost`, the
real `ReCliApplication` parser/dispatcher, and an in-memory platform boundary. It is not a second
launcher and it is not a sandbox. It is **project-reference only** today: the project is not
packable because its host closure is not a standalone NuGet contract.

```csharp
using Re.Module.Testing;

await using var host = await ModuleTestHost.StartAsync(new AcmeModule());
host.Commands.Should().ContainSingle()
    .Which.Route.Should().Be("re.product/acme.hello");
host.Readiness.Should().ContainSingle().Which.Id.Should().Be("eco:acme");

var run = await host.RunAsync("acme", "hello", "world");
run.Succeeded.Should().BeTrue(run.StandardError);
```

`ModuleTestHostOptions` allows a module to supply shared `ModuleServices`, a prompt, progress,
machine-readable/prompt-bridge flags and deployment configuration. The defaults are deterministic:
`InMemoryStore`, `InMemoryEvents`, `InMemoryJobs`, `InMemorySecretVault`, a recording progress sink
and a non-interactive `TestPrompt`. A test that needs answers queues them with
`AnswerConfirm`, `AnswerText` or `AnswerSelection`; an empty queue takes the declared default and
never blocks.

Use the host for the module's own acceptance suite as well as the generated happy path: it exposes
the live `Host`, command declarations, readiness, games, doctor probes and claimed daemon kinds.
It does not exercise durable SQLite, a real JVM, Steam, a terminal or a network.

## Scaffold

```bash
rl module new Acme.Game --output ~/src
```

The command writes `<Name>.csproj`, `module.json`, the module class, a README and a test project
under `tests/<Name>.Tests`. The generated tests start with `ModuleConformance.Inspect`; when a
`Re.Module.Testing` project reference is supplied, they also load the module through the real test
host and run one command. The command refuses an existing target instead of merging into it.

By default the generated project references the `Re.Module.Sdk` package and the generated tests use
conformance only. `Re.Module.Testing` is project-reference only (it is not a standalone package).
For development inside this checkout, point at both source projects instead:

```bash
rl module new Acme.Game --output /tmp \
  --sdk-project ./src/Re.Module.Sdk \
  --testing-project ./src/Re.Module.Testing
```

Both project paths may name the project file or its directory. The generated tree deliberately
keeps the module and its tests separate; the module project excludes `tests/**/*.cs` so test code
cannot be compiled into the published module. `scripts/check-module-template.sh` creates the
scaffold through the published CLI, runs its tests, publishes it, and verifies the published folder
with `rl module verify`; `gate.sh` runs it on every full gate.

## Manifest

The minimal manifest still loads in the default permissive mode:

```json
{
  "id": "external-sample",
  "assembly": "Re.Sample.ExternalModule.dll",
  "entry": "Re.Sample.ExternalModule.ExternalModule"
}
```

The extended schema is optional:

```json
{
  "schemaVersion": 2,
  "kind": "game",
  "distribution": "bundled",
  "id": "external-sample",
  "version": "1.0.0",
  "assembly": "Re.Sample.ExternalModule.dll",
  "entry": "Re.Sample.ExternalModule.ExternalModule",
  "after": [],
  "minHostApi": 3,
  "permissions": ["network", "process"],
  "settings": ["RELIB_MY_CLIENT_ID"],
  "capabilities": ["example:hello"],
  "sha256": "<64 lowercase hex chars>",
  "signature": "<base64 ECDSA signature>",
  "signatureAlgorithm": "ecdsa-p256-sha256"
}
```

`minHostApi` is checked against `ModuleContract.Version`; a newer module is refused with a
diagnostic. `permissions` is currently advisory metadata: the loader records it, `module list`
surfaces it, and a deployment can review it, but the host does not enforce it. The trust boundary
is still "trusted startup code". Do not describe a module as sandboxed.

`capabilities` is a schema-2 list of up to 32 lowercase `domain:name` tokens (for example
`minecraft:instances` or `accounts:provider`). It is descriptive metadata for surfaces that must
describe a module before running it: `module list` and `module audit` read it without loading the
assembly. It is **not** a permission grant, not enforced, and not part of the signature payload.
An invalid, duplicate or schema-1 capability declaration is refused before assembly load.

`distribution` is `bundled` (the launcher archive) or `registry` (published separately through the
official registry); absent means bundled. It is descriptive packaging policy, not a trust level.
`kind` is `game` for a playable ecosystem and `extension` (or absent) for account providers, tools
and shared services. A game module must contribute `AddReadiness(...)` or `AddLauncherGame(...)` so
the overview can list it; the loader reports a startup diagnostic when it does not, and
`ModuleConformance.Inspect(module, kind: ModuleKind.Game)` fails with `game.no-presence`. `kind`
requires schema 2, and an unknown token is refused before assembly load. It is a routing hint for
surfaces, not a trust level: official and community modules declare the same field, and
`module list`/`module audit` report it as `kind` so a surface can label a game without a game list.

`settings` is an allowlist, not a declaration of intent. The loader scopes
`ModuleOptions.Configuration` to exactly those names before calling `Register`; absent or empty
means the module sees no deployment settings. The module still reaches credentials only through
its activation-context `ISecretVault`, which refuses another plugin's reference. Neither mechanism
isolates process memory, environment reads or filesystem access; they remove accidental sharing,
not a malicious module.

## Compatibility policy

- Assembly contract: exact match with `ModuleContract.Version`. A mismatch is refused before the
  module type is constructed; rebuild the module against the current SDK.
- Manifest schema: this host accepts schema 1 and 2. A missing `schemaVersion` means 1. An older
  host may reject schema 2; a newer host must add a schema version rather than silently reusing an
  existing one.
- Host API: `minHostApi` is the minimum assembly API a module needs. Values below 1 or above
  `ModuleContract.Version` are refused with a named diagnostic.
- Fields: unknown manifest fields are rejected instead of ignored. Renaming or removing a field is
  a schema change, not a compatibility shim.
- Public SDK API baselines cover the `Re.Module.Sdk` assembly; this page does not claim an API
  compatibility guarantee beyond the assembly stamp and the manifest rules above.

## Signing

The loader can verify an assembly digest and an ECDSA P-256/SHA-256 signature before it calls
`Assembly.LoadFromAssemblyPath`:

- `RL_MODULE_TRUST_MODE=permissive` (default) loads unsigned modules; a present digest or signature
  is still checked, so a tampered claim fails closed.
- `RL_MODULE_TRUST_MODE=pinned` requires every module to carry a matching digest and signature.
- `RL_MODULE_TRUST_KEY=/path/to/public.pem` supplies the trust anchor. A private-key PEM is refused.

The signature covers this exact UTF-8 text, with permissions sorted ordinally:

```text
<id>\n<version>\n<sha256>\n<minHostApi>\n<comma-joined permissions>\n
```

The digest covers the assembly file bytes. The launcher never holds a private key. Once a module
passes, `LoadedModule.Verification` records `Unsigned`, `DigestOnly` or `Signed`, and
`LoadedModule.Permissions` preserves the manifest's advisory permission names. `rl module list`
reports the deployment trust mode plus each module's verified evidence (`unsigned`, `digest-only` or
`signed`) and permissions without loading module code; a manifest that merely declares a signature
is not labelled signed until its digest and signature verify.

For a distributed module set, run the deployment with `RL_MODULE_TRUST_MODE=pinned` and a pinned
public key. The default stays permissive so existing unsigned installations keep loading, but a
pinned launcher installs and starts only signed packages. A module is still administrator-placed
trusted code once admitted; signatures are admission control, not a sandbox.

A pinned deployment can point at a signed revocation list with `RL_MODULE_REVOCATIONS`. The
document has kind `re.module-revocations`, schema 1, `issuedAt`/`expiresAt`, and entries
`{id, version?, sha256?, reason}` signed by the same ECDSA key over its canonical text. The loader
matches the id/version/assembly digest before `LoadFromAssemblyPath`; an id-only entry revokes every
version. A missing, unreadable, badly signed or expired-beyond-grace list refuses pinned startup
instead of silently skipping revocation. `RL_MODULE_REVOCATION_GRACE_DAYS` defaults to 30 and bounds
an offline cache; a list past `expiresAt + grace` is unusable.

`module install`, `update` and `rollback` append accepted manifests to
`<module-root>/.trust/modules.json` under a file lock. This history is audit evidence, not a grant:
a hand-copied digest or a signer change is a finding in `module audit`, but the signature is still
what admits code. The store is intentionally not consulted by the loader so corrupt local history
cannot brick an otherwise valid installation.

## Publishing checklist

- Build the module against `Re.Module.Sdk` and contract version 3; publish package version `3.0.0`;
  declare schema 2 if you use `capabilities`.
- Run `ModuleConformance.Inspect` in CI and keep the report empty.
- Add an acceptance journey with fake external services; do not claim an untested real platform.
- Publish the module folder with `module.json`, its assembly and its private dependencies.
- Do not ship a second copy of a platform assembly; the host's loader shares the platform list.
  Run `scripts/check-module-provenance.sh --strip <publish-root>` after publishing a module set:
  it removes platform-contract copies, writes `provenance.json` beside each module and fails if two
  modules carry different bytes under the same shared assembly name. Game libraries such as
  `Re.Steam` stay module-local; when more than one module carries one, their bytes must agree.
  A module package can still include a shared assembly for a self-contained deployment; the
  provenance check makes the duplication and disagreement visible.
- For a redeployable package, ship `sha256`, `signature` and `signatureAlgorithm` and verify under
  `RL_MODULE_TRUST_MODE=pinned` before distributing it.

## Local distribution

`rl` exposes local package management without hot-loading:

```bash
rl module list
rl --json module list
rl module audit
rl module verify ./Re.Sample.ExternalModule
rl module verify game-1.0.0.tar.gz
rl module install ./Re.Sample.ExternalModule
rl module install game-1.0.0.tar.gz
rl module install ./Re.Sample.ExternalModule --replace
rl module update game-1.0.0.tar.gz
rl module rollback external-sample
rl module remove external-sample --yes
```

`module list` reports the writable root, the bundled roots, trust mode, revocation freshness,
trust-history state, each module's version/entry/assembly, verified trust evidence, declared
permissions and settings, origin (`bundled` or `user`), plus an explicit trusted-code warning.
`module audit` verifies every installed manifest's digest/signature against the same trust policy
without loading module code or calling `Register`; it reports the evidence (`unsigned`,
`digest-only`, `signed`, `revoked`), permissions, revocation and trust-history findings, and exits
non-zero on a finding. `install` accepts a directory or a `.zip`/`.tar`/`.tar.gz`/`.tgz` package
containing `module.json` at its root or inside one top-level directory. It stages the package, runs
the same `LauncherModuleLoader` and trust policy the next startup will use, and only then moves it
under `<writable module root>/<id>`. An existing target requires `--replace`; removal requires
`--yes`. Both print the restart requirement. A package that fails the manifest, contract, digest,
signature or revocation check leaves no installed target and cleans its staging directory.

The writable root defaults to `$XDG_DATA_HOME/relauncher/user-modules` (or
`$RL_MODULES` when set for development). Bundled modules load first and cannot be shadowed by a
user package: install/update/remove report that the launcher update owns them.

`update` requires the module to be installed and atomically replaces it; a failed validation leaves
the old directory untouched. `install --replace` and `update` retain the previous directory under
`<module root>/.backups/<id>/<timestamp>` (the newest three are kept). `rollback` validates the
newest retained directory with the same loader/trust policy before restoring it and retains the
previous current directory as another rollback point.

### Signed index and dependency ranges

A publisher can ship a signed local index instead of asking the user to name every package:

```json
{
  "schemaVersion": 1,
  "kind": "re.module-index",
  "issuedAt": "2026-11-27T00:00:00Z",
  "expiresAt": "2027-02-25T00:00:00Z",
  "modules": [
    {
      "id": "example.game",
      "version": "2.1.0",
      "path": "packages/example.game-2.1.0",
      "sha256": "<sha256 of that package's module.json>",
      "dependencies": [{ "id": "example.core", "range": "^1.4.0" }]
    }
  ],
  "signatureAlgorithm": "ecdsa-p256-sha256",
  "signature": "<base64 over the canonical text>"
}
```

`path` is relative to the index file. The canonical text is `kind`, schema, `issuedAt`,
`expiresAt`, then one tab-separated line per entry ordered by id/version:
`id	version	path	sha256	depId=range,...`. The signature uses the same pinned key as module
manifests. `sha256` covers `module.json`; the manifest's own digest covers the assembly.

`rl module index verify <index>` checks the signature, freshness, package manifest digests and every
range without loading an assembly. `rl module index install <id> --index <index> [--range '<range>']`
resolves the highest version in each range, stages the full dependency set, validates it through the
production loader, then moves it into place with the same backups and trust-history recording as a
directory install. A diamond is accepted only when one selected version satisfies every range.

Supported range tokens are `*`, exact `1.2.3`, comma/space-separated comparisons (`>=1.2.3 <2.0.0`),
`^1.2.3` (same major) and `~1.2.3` (same major/minor). Prerelease identifiers compare
semantically.

### Official registry

`rl module registry` is the discovery layer above the local package/index paths. It reads a signed
`re.module-registry-index` from `RL_REGISTRY`, `--registry`, or the configured default. The index
routes to independently published `re.module-registry` child documents:

```bash
rl module registry list --registry ./index.json
rl module registry verify --registry ./index.json
rl module registry install <game> --registry ./index.json
rl module registry install <game> --with <provider> --registry ./index.json
```

The intended default source is
`https://raw.githubusercontent.com/rookstudio/rook-registry/main/index.json`, but it is **not
published yet**. Until the release workflow is live, registry commands need an explicit local or
community index. Each index and child document is cached separately for five minutes, and the last
verified copies are used during a network outage while inside the offline grace. A broken child is
reported and skipped without taking the whole catalog down.

Optional modules are never selected implicitly. A user who only needs one game installs only that
game; a licensed user can skip provider modules they do not use. Bundled modules are skipped, not
replaced. The package archive digest covers private game libraries as well as the manifest, and the
manifest is still checked by the normal loader and trust policy. A third-party module can bypass
discovery entirely with `rl module install <directory|archive>`.

### Signing a package

Publisher-side key generation and signing (the private key stays outside the launcher):

```bash
openssl ecparam -name prime256v1 -genkey -noout -out publisher-private.pem
openssl ec -in publisher-private.pem -pubout -out publisher-public.pem
scripts/sign-module.sh ./Re.Acme.Game publisher-private.pem
RL_MODULE_TRUST_MODE=pinned RL_MODULE_TRUST_KEY=$PWD/publisher-public.pem \
  rl module verify ./Re.Acme.Game
```

The script computes the assembly SHA-256, writes the canonical identity payload (`id`, `version`,
`sha256`, `minHostApi`, sorted permissions) and stores a base64 ECDSA-P256/SHA-256 signature in
`module.json`. Re-sign after changing any identity field, the assembly or the permissions. A
checked-in private key is never acceptable; the trust history records signer fingerprints so a key
change is visible.
