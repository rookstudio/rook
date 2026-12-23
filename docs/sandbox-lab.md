# Module activation experiments

Status: experiment results and scope, not a qualified platform profile · Owner: rook · Read next: [sandbox-performance.md](sandbox-performance.md), [sandbox-platforms.md](sandbox-platforms.md)

`tools/Re.SandboxLab` measures descriptor activation/read cost and a constrained sort through a real
worker. It is outside the production sandbox profile: it uses bubblewrap namespaces only and its
numbers inform [performance targets](sandbox-performance.md#proposed-acceptance-budgets), not a
security or release claim.

## Reproduce

```bash
python3 tools/Re.SandboxLab/lab.py
# or individual experiments
python3 tools/Re.SandboxLab/lab.py catalog
python3 tools/Re.SandboxLab/lab.py sort
python3 tools/Re.SandboxLab/lab.py concurrent
```

The lab builds/uses the fixture under `tools/Re.SandboxLab` and the compiled sorter; results are
written to `artifacts/`. See `tools/Re.SandboxLab/Catalog.cs`, `SortExperiment.cs` and
[`../gate.sh`](../gate.sh). No game, network or user profile is touched.

## Concurrent load

The lab runs simultaneous fresh readers/workers at 1, 4, 8 and 16 clients, with and without CPU
pinning, and records interruption cleanup. It measures wall clock for spawn → validated reply;
queueing/contention are reported separately.

## What the numbers mean

- [Catalog](../tools/Re.SandboxLab/Catalog.cs) creates 4 fixed descriptors plus 0/10/100/1,000 additional modules.
- `catalog.cli` starts a .NET reader for one page; `catalog.page` queries a resident reader.
- [Worker](../tools/Re.SandboxLab/SortExperiment.cs) invokes the real constrained sorter through the channel.
- `plain` runs a trusted worker directly; `ns` adds bubblewrap namespaces; `fresh` is spawn through validated reply; `assigned` starts at the worker's ready signal; `local` runs the same computation/validation resident.
- Reader/service costs are reported separately from payload size and decoder/JIT warmup.

## Scope of the evidence

These are single-host measurements of a lab fixture, not the production Linux helper/profile, and not
a qualification of namespaces-only confinement. They show that descriptor reads can be sub-ms once
resident and that spawn/decoder costs dominate fresh workers; they do **not** replace the production
scale matrix in [sandbox-roadmap.md](sandbox-roadmap.md) or [performance targets](sandbox-performance.md#proposed-acceptance-budgets).
Numbers are host-specific; treat with concurrency/CPU-pinning sensitivity.

## Reference experiment

Additional modules vs fresh reader p50/p95 (ms), resident indexed p50/p95, resident forced sort
p50/p95:

| Additional modules | Fresh p50/p95 | Resident indexed p50/p95 | Resident forced sort p50/p95 |
|---:|---:|---:|---:|
| 0 | 70.48 / 76.62 | 0.234 / 0.310 | 0.254 / 0.354 |
| 10 | 71.07 / 76.76 | 0.244 / 0.340 | 0.278 / 0.375 |
| 100 | 70.20 / 76.08 | 0.233 / 0.328 | 0.551 / 0.704 |
| 1,000 | 69.66 / 78.01 | 0.235 / 0.341 | 3.493 / 4.309 |

Sort 1,000 items (ms):

| Path | p50 | p95 | p99 |
|---|---:|---:|---:|
| Local reference | 0.38 | 1.18 | 14.37 |
| Plain worker from spawn | 38.66 | 40.98 | 42.72 |
| Namespaced worker from spawn | 41.48 | 44.56 | 46.10 |
| Same worker after readiness | 15.66 | 17.30 | 18.13 |
| Decoder primed after readiness | 13.53 | 14.79 | 15.36 |
| Decoder primed from spawn | 41.58 | 43.72 | 46.18 |

Graph of 10,000 items (ms):

| Frames | Upload p50/p95 | Spawn→validated result p50/p95 |
|---:|---:|---:|
| 1 | 6.56 / 7.41 | 82.22 / 85.69 |
| 10 | 6.66 / 7.47 | 82.22 / 86.16 |
| 100 | 3.80 / 4.39 | 80.56 / 83.54 |

A fresh worker costs ~40 ms + decoder; reserved reuse would remove spawn but still pays JIT/decoder
warmup unless primed. The reserved-worker 20 ms budget therefore needs stronger evidence before
enabling reservations ([platform profiles](sandbox-platforms.md#optional-reserved-worker)).

## Concurrent results

| Clients | Rounds | Pinned page | 1k fresh | 1k after ready | 1k primed after ready | 10k fresh | Interruption cleanup |
|---|---:|---:|---:|---:|---:|---:|---:|
| 4 | 100 | 0.236 | 48.38 | 18.79 | 17.51 | 87.92 | 6.85 |
| 8 | 100 | 0.272 | 63.14 | 25.26 | 22.13 | 106.05 | 9.99 |
| 16 | 100 | 0.446 | 123.33 | 45.73 | 37.80 | 168.23 | 20.97 |
| 4 on two CPUs | 100 | 2.183 | 157.35 | 53.32 | 47.45 | 235.59 | 28.12 |

Latency rises sharply with concurrency and pinning; treat budgets as idle single-worker goals, not
contention guarantees. The lab is a regression aid, not a CI threshold; production scale evidence
lives in [sandbox-roadmap.md](sandbox-roadmap.md).
