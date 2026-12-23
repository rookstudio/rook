# FR-0047: a scoped secret needed stored ownership evidence
- **Status:** fixed · **Severity:** p1 · **Area:** sdk/secrets · **Found:** 2026-12-11 · **Fixed:** 2026-12-11
- **Guard:** test: rook/tests/Re.Host.Tests/ScopedSecretVaultTests.cs
- **Source:** `src/Re.Host/ScopedSecretVault.cs`
- **Symptom:** The scoped vault could not establish which plugin had originally stored a reference.
- **Cause:** The wrapper verified the caller-facing prefix, then handed the underlying vault the remainder without checking the owner of the stored record.
- **Resolution:** Both host implementations verify a versioned owner tag inside the stored record. Existing untagged references are refused and must be reissued; this does not delete their stored values.
- **Prevention:** The shared host and fixture scenarios assert that ownership survives reopening a view, that a foreign view cannot read or delete the record, and that legacy references fail closed.
