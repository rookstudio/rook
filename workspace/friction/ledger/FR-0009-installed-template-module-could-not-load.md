# FR-0009: The generated module installed and could not load
- **Status:** fixed · **Severity:** p0 · **Area:** module/packaging · **Found:** 2026-12-08 · **Fixed:** 2026-12-08
- **Guard:** gate: rook/scripts/check-module-template.sh
- **Commit:** rook@a7b5f13
- **Source:** module-template gate failure in the 2026-12-08 pass; no public issue
- **Symptom:** The module template passed `verify`, but installing the generated package into the published host and invoking its command failed: the host did not ship `Re.Module.Sdk`, so a module built against the SDK could not load its dependency.
- **Cause:** The template gate stopped at signature and manifest validation. It proved the package was trusted, not that the host could load and run it.
- **Resolution:** The published host references `Re.Module.Sdk`, and the gate now installs the generated module into an isolated root and invokes `templateprobe hello world`.
- **Prevention:** `check-module-template.sh` fails unless the install and the invocation succeed, so a missing shared SDK is a gate failure rather than a user's first install.
