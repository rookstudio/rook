# External module SDK

`Re.Module.Sdk` is the one reference an external game module needs. It bundles the platform's
public module contracts and adds a conformance check that runs registration and command
declaration without activating a plugin or touching durable state.

It is a **compile and shape boundary**, not a sandbox. Modules are still trusted startup code:
there is no signature verification, permission enforcement, process isolation or hot unload yet.
Those are tracked in `docs/nonstandard-game-integration.md` (NSG-07, NSG-08, NSG-09).

## Reference

```xml
<ItemGroup>
  <PackageReference Include="Re.Module.Sdk" Version="…" />
</ItemGroup>
```

The in-tree sample uses a project reference so the repository can build without publishing:

```xml
<ProjectReference Include="..\..\src\Re.Module.Sdk\Re.Module.Sdk.csproj" />
```

A module still implements `ILauncherModule`, contributes `IPlugin`s, commands, readiness and
optional launcher games exactly as a first-party module does. The SDK exists so an author does not
have to reference `Re.Cli.App`, `Re.Host`, `Re.Platform.Local` implementation details or the GUI.

See `samples/Re.Sample.ExternalModule/` for a complete one-file module and `module.json`.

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

The check runs `Register` with a capture builder and `Configure` on every contributed plugin. It
reports:

- a registration or plugin-configuration exception;
- empty or duplicate module groups;
- duplicate plugin, readiness, game or daemon-operation ids;
- a command type without `[Command]`, an empty id, or a duplicate id;
- a command whose `re.product/<root>.<path>` id routes through a root no module group declares.

It does **not** prove behavior, consent correctness or isolation. Add a module-owned acceptance
journey for those; the repository's `tests/Re.Module.Sdk.Tests` proves the external sample passes
the shape check.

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
  "schemaVersion": 1,
  "id": "external-sample",
  "version": "1.0.0",
  "assembly": "Re.Sample.ExternalModule.dll",
  "entry": "Re.Sample.ExternalModule.ExternalModule",
  "after": [],
  "minHostApi": 1,
  "permissions": ["network", "process"],
  "sha256": "<64 lowercase hex chars>",
  "signature": "<base64 ECDSA signature>",
  "signatureAlgorithm": "ecdsa-p256-sha256"
}
```

`minHostApi` is checked against `ModuleContract.Version`; a newer module is refused with a
diagnostic. `permissions` is currently advisory metadata: the loader records it but does not
enforce it. The trust boundary is still "trusted startup code".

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

The digest covers the assembly file bytes. The launcher never holds a private key. There is no
installer, rollback, revocation list or sandbox yet; a module is still placed under `modules/` by
an administrator and is trusted code once admitted.

## Publishing checklist

- Build the module against `Re.Module.Sdk`.
- Run `ModuleConformance.Inspect` in CI and keep the report empty.
- Add an acceptance journey with fake external services; do not claim an untested real platform.
- Publish the module folder with `module.json`, its assembly and its private dependencies.
- Do not ship a second copy of a platform assembly; the host's loader shares the platform list.

## Local distribution

`rl` now exposes local package management without hot-loading:

```bash
rl module list
rl module verify ./Re.Sample.ExternalModule
rl module install ./Re.Sample.ExternalModule
rl module install ./Re.Sample.ExternalModule --replace
rl module remove external-sample --yes
```

`install` stages the directory, runs the same `LauncherModuleLoader` and trust policy the next
startup will use, and only then moves it under `<module root>/<id>`. An existing target requires
`--replace`; removal requires `--yes`. Both print the restart requirement. A package that fails
the manifest, contract, digest or signature checks leaves no installed target and cleans its
staging directory. This is local distribution only: there is no online index, dependency resolver,
rollback or hot unload yet.
