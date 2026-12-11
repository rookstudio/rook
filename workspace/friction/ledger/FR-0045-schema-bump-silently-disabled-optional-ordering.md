# FR-0045: a schema bump silently disabled optional ordering

- **Status:** fixed
- **Severity:** p1
- **Area:** module
- **Found:** 2026-12-11
- **Fixed:** 2026-12-11
- **Guard:** test: rook/tests/Re.Modules.Tests/LauncherModuleLoaderTests.cs
- **Source:** `src/Re.Modules/LauncherModuleLoader.cs`

## Symptom

After `ModuleManifest.CurrentSchemaVersion` became 3, a schema-2 manifest with `afterOptional`
was loaded in registration order instead of after the named present module. Existing tests failed
only because the bump exposed the comparison; a production package could silently change load
order.

## Cause

Optional ordering was gated by `SchemaVersion >= CurrentSchemaVersion`. That comparison was correct
while the current schema was 2, but it tied the feature's introduction version to the newest schema
the host understands.

## Next

Gate a schema feature by the version that introduced it, not by the current maximum. Keep a named
`OptionalOrderingSchemaVersion` constant and test a schema-2 manifest after a newer schema exists.

## Resolution

`ModuleManifest.OptionalOrderingSchemaVersion` is 2; `LauncherModuleLoader.Order` compares against
it. The existing optional-ordering tests now run with the host accepting schema 3 and lock the
behavior.

## Prevention

`LauncherModuleLoaderTests.OptionalOrderingPlacesPresentModulesBeforeTheDependent` and
`OptionalOrderingCycleIsStillRefused` fail if optional edges are ignored or downgraded to
required edges.
