# Platform generations

The dated shifts the register points at. Each row is a release-era change, not a per-game claim.

| Date | Shift | Evidence |
|---|---|---|
| 2026-11-28 | The base launcher became game-free; official games moved to `rook-games`. | `rook` `57a6d888` |
| 2026-11-29 | Contract 1.0 frozen: approval baselines, the carrier rule, closed vocabularies. | `rook-core` `af35177` |
| 2026-12-03 | Durable writes: `IStoreAtomic` and SQLite CAS replaced process-local read-modify-write. | `rook-core` `77289f4`, `rook` `d218ef5` |
| 2026-12-04 | Contract 2: pre-load ABI admission, multi-key trust, one neutral `IGameStatus`, typed launch refusals, approved launch environment. | `rook` `5dac8e1`, `rook-modules` `eebacd2` |
| 2026-12-05 | The first full game module (SS14) and a single ReLib repository replaced per-game discovery and seven pinned packages. | `rook-games` `6728c29`, `ReLib` `2688a5e` |
| 2026-12-06 | A native Windows daemon and daemon-owned netplay sessions replaced a Unix-only host and process-local tunnels. | `rook` `e8b024b`, `ff7d065` |
| 2026-12-07 | Durable sessions, dynamic games, portable roots, per-game backups and a signed relay directory. | `rook` `ba1d3fe`, `374748a`, `3e3293b`, `rook-modules` `1d44797` |
| 2026-12-08 | Data-driven recipe packs, dynamic command sources, and a gate that installs the generated module. | `rook-modules` `4eaff9c`, `rook-core` `6601790`, `rook` `a7b5f13` |

The register records the frictions behind these shifts. The reports in `reports/` reconstruct the
two game integrations that exposed most of them.
