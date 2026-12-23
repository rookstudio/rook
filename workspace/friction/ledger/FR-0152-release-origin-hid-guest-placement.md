# FR-0152: The sandbox model excluded guests shipped in a release
- **Status:** fixed · **Severity:** p2 · **Area:** tooling/sandbox · **Found:** 2026-12-15 · **Fixed:** 2026-12-15
- **Guard:** check: rook/workspace/sandbox-model.py
- **Guard:** gate: rook/workspace/verify.sh
- **Source:** `rook/workspace/sandbox-model.py`, `rook/docs/module-sandbox.md`
- **Symptom:** The proposed policy allowed a release to carry ordinary confined guests. Every enumerated placement check passed even though the model could only host or refuse a release package.
- **Cause:** Origin encoded both the payload kind and the execution role. There was no positive case for a shipped guest or a passive release entry.
- **Resolution:** Model origin, payload and inventory role independently. Require an exact release match before selecting any role. Keep a mismatching host entry refused even when the publisher is known.
- **Prevention:** The workspace verifier executes the finite policy checks. They require positive examples of all three release placements and compare every decision to the permitted role combinations. The model covers design decisions only. The runtime still needs qualification.
