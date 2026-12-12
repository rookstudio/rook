# FR-0044: one module's configure failure aborted resolution for every module

- **Status:** fixed
- **Severity:** p1
- **Area:** module
- **Found:** 2026-12-11
- **Fixed:** 2026-12-11
- **Guard:** test: rook/tests/Re.Host.Tests/TransactionalResolutionTests.cs
- **Source:** `src/Re.Host/PluginHost.cs`

## Symptom

A module that threw from `Configure` escaped `PluginHost.BuildAsync` and stopped resolution of
every other module. A required import that could not be satisfied left the failed module's declared
extension points and static contributions in host state, so a healthy sibling could contribute to a
point whose owner had failed, or depend on an export that would never be committed.

## Cause

Resolution was a single pass over all plugins: `Configure` had no per-plugin failure boundary, and
declarations were written into shared host dictionaries before imports were validated. The failure
was all-or-nothing at the host level instead of transactional at the module level.

## Next

Stage each module's configure output, resolve imports against the staged exports, then commit only
survivors. A failure must withdraw the failed module's exports, components, extension points and
static contributions, and cascade to modules whose required imports depended on them.

## Resolution

`EnsureResolvedAsync` now configures every module into a fresh `PluginBuilder`, builds its
container, and stages its exports. Import resolvers read the staged export map while excluding the
failed set, and a fixed-point pass fails every module whose required import cannot be satisfied by a
survivor. Only survivors are committed: exports, components, extension point declarations, static
contributions and final import resolvers. A configure failure discards the partial builder and
records a `re.configure` diagnostic; a failed module's imports report unavailable.

## Prevention

`TransactionalResolutionTests` locks four behaviors: a throwing configurer leaves a healthy
sibling's declarations intact, a missing required import withdraws that module's contributions,
an importer resolves an exporter registered later, and a failed exporter cascades to its
dependants.
