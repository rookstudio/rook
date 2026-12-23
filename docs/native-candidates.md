# Native candidates

Status: current · Owner: rook · Read next: [performance.md](performance.md), [architecture](architecture.md)

A native helper is justified only when the kernel is large and stable enough to version, and never
moves an admission, signature, path-safety or write decision out of C#. On the current install a
sidecar has no end-to-end win: process spawn is 2–5 ms versus 0.3–0.6 s commands, while the largest
kernels are module load/JIT and parsing/validating the 2.4 MB signed embedded pack catalog that a
sidecar cannot avoid copying.

| Candidate | Evidence | Verdict |
|---|---|---|
| Module PE metadata scan | ~72 DLLs; in-process dedup already removes the double open | Do not extract; re-measure after in-process pass |
| Signed-module tree digest | ~57 MB × two passes if all modules signed | Extract only after in-process dedup |
| Content-tree scan + digest | capped at 200k files / 512 MB / 8 MB per file; scans skip untracked hashes | Defer; in-process pass handles current cost |
| 7z listing/extraction | multi-second only on large 7z installs | Defer unless 7z becomes common |
| SHA-256 / zip / gzip / tar / SQLite / VDF / process list | .NET and native libraries already used; sub-ms to OpenSSL-speed | Do not extract |
| DRG pak indexing | already native `repak_bind`; status uses cached state | Already native |
| Recipes pack catalog parse | 2.4 MB / 333 packs parsed each command; two copies over IPC would be slower | Do not extract |

## Rules for a future helper

- Keep every trust decision in C# (signatures, revocation, digests, ABI, path confinement, write proof); helpers return raw facts, never admit/refuse.
- Version the request/response schema with the helper binary inside the signed CLI tree; the helper is part of the trust boundary.
- Measure a realistic aligned install; reject extraction when the payload crosses a pipe unless the kernel reads hundreds of MB or tens of thousands of files per invocation.
- Keep a managed fallback and test switch; a missing helper degrades to the current path.

## Existing native code

`rook-modules/net` (`rook-net`, iroh tunnel) is Rust but owns no file-tree, archive or digest kernel reusable by a CLI command.
