# Native candidates

Status: current · Owner: rook · Read next: [performance.md](performance.md), architecture.md

A native helper is justified only when the kernel is large, stable enough to version, and does not
move an admission, signature, path-safety or write decision out of C#. On the current install a new
sidecar has no end-to-end win: process spawn is 2–5 ms and the measured commands are 0.3–0.6 s, while
the largest per-command kernels are module load/JIT and parsing/validating the 2.4 MB signed
embedded pack catalog that a sidecar cannot avoid copying.

## Verdict

| Candidate | Call sites | Current evidence | Boundary | Gain | Verdict |
|---|---|---|---|---|---|
| Module PE metadata scan | `Re.Modules/ModuleAbi.cs`, loader source and snapshot passes | ~72 DLLs, ~300 opens/command before the single-open fix | Helper could return `(path, managed, contractMajor, refs)`; C# still decides admission | 15–30 ms `[inference]`; in-process dedup already removes the double open | **Do not extract now.** Re-measure after the in-process pass |
| Signed-module tree digest | `ModuleTrustVerifier.VerifySignedFiles`, v2–v4 manifests | 0 bytes here (unsigned profile); ~57 MB × two passes if every module were signed | Helper hashes files; C# compares digests, verifies signatures and decides admission | 60–100 ms on fully signed installs `[inference]` | **Extract only after in-process dedup**; no work on this profile |
| Content-tree scan + digest | `ContentDeploymentScanner`, `ContentStore.RootUsage/VerifyAsync` | capped at 200k files / 512 MB / 8 MB per file; real cost on large modded instances | Helper can walk and return packed metadata/digests; all proof comparison and path policy stay in C# | 0.2–2 s on a large content tree `[inference]` | **Defer.** In-process scan already skips untracked hashes and reuses proofs |
| 7z listing/extraction | `Re.GameKit/Archives.cs` | only 7z installs; multi-second on 100 MB+ archives | Helper reads archive bytes; C# validates entry names and limits | 2–5× on those installs only | **Defer** unless 7z installs become common |
| SHA-256 over large files | `AtomicFile.Sha256File`, DRG deep audit, content hashing | .NET SHA-256 uses OpenSSL/SHA-NI on Linux | copy would dominate under ~100 MB | none | **Do not extract** |
| Zip/gzip/tar | `Archives.cs`, backups, artifact projection | System.IO.Compression already calls native zlib | — | none | **Do not extract** |
| VDF/KeyValues | `ValveKeyValues.cs`, Steam launch/discovery | 0.8 KB library list, 54.6 KB config; memoized per process | — | sub-ms | **Do not extract** |
| SQLite product/journal | `SqliteAppStore`, `KernelWorkspaceInspection` | native SQLite; cost is open + PRAGMAs | — | — | **Do not extract** |
| Process enumeration | `SystemProcessQuery` | one `/proc` name snapshot, 1 s TTL; direct `/proc/<pid>/comm` | — | ~1–5 ms | **Do not extract** |
| DRG pak indexing | `DrgIntegrator`, `DrgAudit` | already native `repak_bind`; status uses marker/cached state | — | — | **Already native** |
| Recipes pack catalog parse | `PackCatalog` | 2.4 MB signed embedded JSON / 333 packs parsed and validated every command | helper could parse JSON, but C# still validates packs against registered vocabulary and decides admission; two copies across IPC make a sidecar slower | — | **Do not extract** |

## Rules for a future helper

- Keep every trust decision in C#: signature verification, revocation, digest comparison, ABI
  admission, path confinement and write proof. A helper returns raw facts, never an admit/refuse.
- Version the request/response schema with the helper binary inside the signed CLI tree. A helper
  is part of the trust boundary, not an optional plugin.
- Measure a realistic aligned install. Modules built against different shared assembly bytes are a
  different profile and distort A/B results.
- Reject extraction when the payload crosses a pipe unless the kernel reads several hundred
  megabytes or walks tens of thousands of files per invocation.
- Keep a managed fallback and a test switch; a missing helper must degrade to the current path, not
  to a disabled feature.

## Existing native code

`rook/daemon` (`rookd`, gRPC edge and GUI spawner) and `rook-modules/net` (`rook-net`, iroh tunnel)
are Rust, but neither owns a file tree, archive or digest kernel that a CLI command could reuse.
