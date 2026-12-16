# Module activation experiments

Status: experimental, trusted fixtures only · Owner: rook · Read next: [Performance targets](sandbox-performance.md), [platform qualification](sandbox-platforms.md)

## Reproduce

From the launcher checkout on Linux with the workspace .NET SDK, Python 3.10+ and SQLite
support in Python, run the deterministic checks, benchmark or stress test. Both measurements
require bubblewrap and user namespaces. The benchmark also reads memory statistics in procfs.
The script takes the workspace build lock and builds a separate Release executable.

```bash
./scripts/sandbox-lab.sh check
./scripts/sandbox-lab.sh bench
./scripts/sandbox-lab.sh stress --clients 4 --rounds 100
```

Use `bench --rounds 2` for a smoke run. The default benchmark discards five warm-ups, then
randomizes the order of variants within each of 100 rounds using seed 42. Run on an idle
machine. The last lines identify an ignored `artifacts/sandbox-lab/<timestamp>.json` file with
fixture and binary digests, build context, raw rows, timings in milliseconds and nearest-rank
percentiles. Compare runs with matching inputs and runtime. A failure stops the run and returns
a nonzero exit. Never use a partial report to judge a target.

[The gate](../gate.sh) runs `check` without timing thresholds or a bubblewrap dependency.
It checks signature rejection, all projected rows, indexed reads, duplicate keys, a pinned
reader during generation replacement and missing, corrupt or incompatible databases.
Worker controls cover frame limits, short reads, integer cursors, all 100 chunk counts at
both graph sizes, invalid graphs and orders, interrupted uploads and a second assignment
on a single-use channel. Each experiment has a private temporary directory.

## Concurrent load

`stress` submits 1–16 concurrent sorts per burst (default 4). After five warm-ups, every
400 consecutive jobs cover both graph sizes, normal and primed workers and 1–100 chunks
in a seeded shuffle. Only Python drivers persist across assignments. Each burst also runs
one interruption and atomically switches between copies of the 0 and 1,000 optional module
catalogs. A pinned reader checks 16 first pages and its original tail. A new reader checks
the published generation's tail and first page.

Three interruption cases close the input at readiness, after the header or inside a chunk.
The namespaced worker must report EOF, emit no further frame and exit with code 1. The
fourth case kills a direct trusted worker mid-upload and checks its exit signal. A final
namespaced sort checks recovery. The run stops on any unexpected response, exit or timeout.

The report excludes warm-ups and the final recovery sort from totals and percentiles.
`queue` times submission to driver entry. `interruption.drain` measures cleanup after the
interruption. `burst` includes the concurrent jobs, publication, readers and interruption.
Elapsed and child CPU seconds include setup and warm-ups. Child CPU counts only usage
returned to the driver through `RUSAGE_CHILDREN`. It can miss descendants and excludes
the main driver. Stress timings are absolute latencies. Use `bench` for paired overhead
against the local planner.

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
  frame after runtime and serializer startup. It estimates the latency after reservation, but it
  also includes guest assembly load/JIT, planner work, reply transfer and the Python driver's
  decode/validation; priming only warms the JSON codec. Do not read it as pure transport cost.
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
fixture. It measures one export over one channel at a time with a Python driver; it covers
neither multi-provider fan-out nor representative deployment and metadata payloads, generated
schema validation, a C# host codec, external package admission, the broker, a production channel,
a real idle queue, Landlock, seccomp or dedicated resource controls. The `assigned`/`fresh`
timings include the Python driver's reply decode and validation. Never feed untrusted packages
to this tool. Full [qualification](sandbox-platforms.md#qualification-suite) remains necessary.
Timing comparisons with the [budgets](sandbox-performance.md#proposed-acceptance-budgets) can rule
out an approach early. Matching a target here cannot certify the product.

## Reference experiment

Local Release lab over launcher `db43b0b` and core `f68dba5` on a Ryzen 5 7500F,
Linux 7.2.11-arch1-1 x86-64, .NET 10.0.13, Python 3.14.8 and bubblewrap 0.13.1. The
table uses the expanded matrix with 100 measured rounds and no failures. The 1,000-module
descriptor digest starts with `538D57E0E69B49C6`. All timings are milliseconds. These
observations are machine-specific.

| Additional modules | Fresh reader p50 / p95 | Resident indexed p50 / p95 | Resident forced sort p50 / p95 |
|---:|---:|---:|---:|
| 0 | 70.48 / 76.62 | 0.234 / 0.310 | 0.254 / 0.354 |
| 10 | 71.07 / 76.76 | 0.244 / 0.340 | 0.278 / 0.375 |
| 100 | 70.20 / 76.08 | 0.233 / 0.328 | 0.551 / 0.704 |
| 1,000 | 69.66 / 78.01 | 0.235 / 0.341 | 3.493 / 4.309 |

An indexed first page stayed nearly flat. The control slowed as rows grew. Prioritize a
resident read path for interactive clients. A fresh reader spends most of its time outside
the query. The 1,004-descriptor projection contains 16,064 routes and occupies 1,667,072 bytes.

| Sort 1,000 items | p50 | p95 | p99 |
|---|---:|---:|---:|
| Local reference | 0.38 | 1.18 | 14.37 |
| Plain worker from spawn | 38.66 | 40.98 | 42.72 |
| Namespaced worker from spawn | 41.48 | 44.56 | 46.10 |
| Same worker measured after readiness | 15.66 | 17.30 | 18.13 |
| Decoder primed, measured after readiness | 13.53 | 14.79 | 15.36 |
| Decoder primed, measured from spawn | 41.58 | 43.72 | 46.18 |

The ready process tree had median RSS/PSS of 36.0/16.8 MiB, or 36.8/17.4 MiB with decoder
priming. PSS varies with other processes sharing pages. Moving initialization ahead of demand
reduced observed waiting time but retained the startup cost. The paired p95 overhead was
44.34 ms fresh, 16.87 ms after readiness and 14.40 ms with decoder priming after readiness.
The 20 ms target is sensitive to run conditions. Keep reservation optional.

| Graph of 10,000 items | Upload p50 / p95 | Spawn to validated result p50 / p95 |
|---|---:|---:|
| 1 frame | 6.56 / 7.41 | 82.22 / 85.69 |
| 10 frames | 6.66 / 7.47 | 82.22 / 86.16 |
| 100 frames | 3.80 / 4.39 | 80.56 / 83.54 |

The 100-frame transfer beat one large frame in all 100 rounds for upload and 82 rounds
end to end. Preserve a single logical operation while tuning frame size independently.
This result covers one specific JSON shape and pipe implementation. Repeat with representative
graphs, real broker checks, callbacks and concurrent clients before choosing transport defaults.

## Concurrent results

On the reference machine above, the same lab build and driver SHA-256 prefix
`1a05291c9003898f` used these runs. Repeat with
`./scripts/sandbox-lab.sh stress --clients N --rounds R` using the table values.
The last run prefixes the command with `taskset -c 0,1` to restrict the entire experiment
to two logical CPUs. All columns after rounds are p95 milliseconds.

| Clients | Rounds | Pinned page | 1k fresh | 1k after ready | 1k primed after ready | 10k fresh | Interruption cleanup |
|---|---:|---:|---:|---:|---:|---:|---:|
| 4 | 100 | 0.236 | 48.38 | 18.79 | 17.51 | 87.92 | 6.85 |
| 8 | 100 | 0.272 | 63.14 | 25.26 | 22.13 | 106.05 | 9.99 |
| 16 | 100 | 0.446 | 123.33 | 45.73 | 37.80 | 168.23 | 20.97 |
| 4 on two CPUs | 100 | 2.183 | 157.35 | 53.32 | 47.45 | 235.59 | 28.12 |

Across the four measured runs, 3,200 validated sorts covered 17.6 million items and 161,600
acknowledged chunks. All 400 generation swaps and 400 deliberate interruptions completed
without an unexpected exit, timeout or mismatched response. Each interruption case ran 100
times. Latency rose sharply with CPU contention even with decoder priming. Evaluate
a concurrency limit against foreground latency on each target before enabling reservations.
