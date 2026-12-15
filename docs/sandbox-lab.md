# Module activation experiments

Status: experimental, trusted fixtures only · Owner: rook · Read next: [Performance targets](sandbox-performance.md), [platform qualification](sandbox-platforms.md)

## Reproduce

From the launcher checkout on Linux with the workspace .NET SDK, Python 3.10+ and SQLite
support in Python, run the deterministic checks or the full benchmark. The benchmark also
requires bubblewrap, user namespaces and readable process memory statistics in procfs.
The script takes the workspace build lock and builds a separate Release executable.

```bash
./scripts/sandbox-lab.sh check
./scripts/sandbox-lab.sh bench
```

Use `bench --rounds 2` for a smoke run. The default benchmark discards five warm-ups, then
randomizes the order of variants within each of 100 rounds using seed 42. Run on an idle
machine. The last lines identify an ignored `artifacts/sandbox-lab/<timestamp>.json` file with
fixture and binary digests, build context, raw rows, timings in milliseconds and nearest-rank
percentiles. Compare runs with matching inputs and runtime. A failure stops the run and returns
a nonzero exit. Never use a partial report to judge a target.

[The gate](../gate.sh) runs `check` without timing thresholds or a bubblewrap dependency.
It covers signature rejection, indexed reads, the first and last pages, duplicate keys,
a pinned reader during generation replacement, missing, corrupt and incompatible databases,
truncated and oversized frames, incorrect graphs and result order, and a second assignment
on a single-use channel. Each experiment has a private temporary directory.

## What the numbers mean

- [Catalog](../tools/Re.SandboxLab/Catalog.cs) creates four fixed descriptors plus 0, 10, 100
  or 1,000 optional descriptors. Each has 16 routes. Every seventh optional slot by global
  index is disabled. A temporary P-256 key signs the synthetic descriptors. The builder checks
  signatures before projecting into SQLite. The input digest excludes randomized signatures.
  Build time includes fixture generation and signing, so it is only a setup diagnostic.
- `catalog.cli` starts a .NET reader for one page. `catalog.page` queries a resident reader.
  Both return the same 50 rows as JSON through pipes. `catalog.scan` forces a sort across
  eligible rows in the resident reader as a sensitivity control. The harness verifies the
  query plan and fails if a passive request loads the active planner assembly.
- [Worker](../tools/Re.SandboxLab/SortExperiment.cs) invokes the real
  [ContentSortPlanner](../src/Re.GameKit/ContentSortPlanner.cs) on a chain of 1,000 or 10,000
  items. A host-side oracle checks each index and precedence edge. The active path must load
  Re.GameKit. No third-party modules or user profiles participate.
- `plain` runs the trusted worker directly. `ns` asks bubblewrap for separate namespaces, a
  read-only runtime and fixture, private temporary storage and a private process view. The
  harness refuses to replace this variant with a plain worker. Both run one assignment and exit.
- `fresh` covers spawn through validated reply. `assigned` starts at the same worker's ready
  frame after runtime and serializer startup. It estimates the latency after reservation.
  `total` also includes teardown. `upload` ends at the final chunk acknowledgement. Compare
  1, 10 and 100 acknowledged frames of the same graph with one sort per invocation.
  The optional `primed` variant first encodes and decodes 1,000 synthetic zeros. The planner
  must stay unloaded through readiness in both variants.
- `local` times the same computation and validation inside a resident trusted process.
  `extra` subtracts the matching local duration within each round before computing percentiles.
  Inputs are prepared ahead of time. The Python client reads and validates the reply. The
  [driver](../tools/Re.SandboxLab/lab.py) samples five other process trees at readiness for
  summed RSS and proportional memory (PSS), outside the timed rounds.

## Scope of the evidence

This is a cost model for an indexed projection and a small managed operation. The reader is a
separate test executable. The installed CLI and daemon still compose live modules. The generated
routes have short keys, a fixed shape and a stable first page. Full listings and migration are
different workloads. The test checks the planner assembly as a sentinel. It does not instrument
every package open or prove that the production launcher can skip startup callbacks.

The worker accepts a bounded test format over standard streams and runs only the compiled
fixture. The benchmark includes neither external package admission nor the broker, a production
channel, a real idle queue, Landlock, seccomp or dedicated resource controls. Never feed untrusted
packages to this tool. Full [qualification](sandbox-platforms.md#qualification-suite) remains
necessary. Timing comparisons with the [budgets](sandbox-performance.md#proposed-acceptance-budgets)
can rule out an approach early. Matching a target here cannot certify the product.

## Reference experiment

Local Release build on a Ryzen 5 7500F, Linux 7.2.11-arch1-1 x86-64, .NET 10.0.13,
Python 3.14.8 and bubblewrap 0.13.1. The source was the uncommitted lab over launcher
`8701ad1` with core `f68dba5`. The table uses the expanded matrix with 100 measured rounds
and no failures. The 1,000-module descriptor digest starts with `538D57E0E69B49C6`.
All timings are milliseconds. These observations are machine-specific.

| Additional modules | Fresh reader p50 / p95 | Resident indexed p50 / p95 | Resident forced sort p50 / p95 |
|---:|---:|---:|---:|
| 0 | 71.48 / 76.61 | 0.238 / 0.329 | 0.256 / 0.384 |
| 10 | 70.90 / 76.89 | 0.246 / 0.348 | 0.279 / 0.384 |
| 100 | 70.79 / 77.11 | 0.241 / 0.318 | 0.563 / 0.687 |
| 1,000 | 70.52 / 76.53 | 0.237 / 0.344 | 3.454 / 3.973 |

An indexed first page stayed nearly flat. The control slowed as rows grew. Prioritize a
resident read path for interactive clients. A fresh reader spends most of its time outside
the query. The 1,004-descriptor projection contains 16,064 routes and occupies 1,667,072 bytes.

| Sort 1,000 items | p50 | p95 | p99 |
|---|---:|---:|---:|
| Local reference | 0.38 | 1.24 | 15.63 |
| Plain worker from spawn | 38.58 | 41.44 | 43.01 |
| Namespaced worker from spawn | 40.96 | 43.87 | 46.50 |
| Same worker measured after readiness | 15.59 | 16.66 | 18.01 |
| Decoder primed, measured after readiness | 13.66 | 14.88 | 15.62 |
| Decoder primed, measured from spawn | 41.33 | 43.62 | 45.10 |

The ready process tree had median RSS/PSS of 36.0/13.8 MiB, or 36.8/14.4 MiB with decoder
priming. PSS varies with other processes sharing pages. Moving initialization ahead of demand
reduced observed waiting time but retained the startup cost. The paired p95 overhead was
43.44 ms fresh, 16.38 ms after readiness and 14.52 ms with decoder priming after readiness.
An initial 100-round run with a smaller matrix measured 22.90 ms after readiness without
decoder priming. The 20 ms target is sensitive to run conditions. Keep reservation optional.

| Graph of 10,000 items | Upload p50 / p95 | Spawn to validated result p50 / p95 |
|---|---:|---:|
| 1 frame | 6.56 / 7.38 | 81.97 / 87.40 |
| 10 frames | 6.74 / 7.79 | 82.04 / 86.60 |
| 100 frames | 3.80 / 4.29 | 79.24 / 84.83 |

The 100-frame transfer beat one large frame in all 100 rounds for upload and 76 rounds
end to end. Preserve a single logical operation while tuning frame size independently.
This result covers one specific JSON shape and pipe implementation. Repeat with representative
graphs, real broker checks, callbacks and concurrent clients before choosing transport defaults.
