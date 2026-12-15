# FR-0153: The sandbox lab accepted incomplete replies and miscounted chunks

- **Status:** fixed
- **Severity:** p2
- **Area:** tooling/sandbox
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** check: rook/tools/Re.SandboxLab/lab.py
- **Guard:** gate: rook/gate.sh
- **Source:** `rook/tools/Re.SandboxLab/lab.py`

## Symptom

A ready frame advertising four bytes passed with only three bytes of valid JSON.
Boolean and floating-point values also passed as integer cursors. A 10,000-item
assignment requesting 99 chunks produced 100.

## Cause

The receiver parsed short reads and relied on Python numeric equality. The sender
rounded the chunk width down and emitted the remainder in an extra frame.
The timing variants only used exact divisors.

## Resolution

Check the header and body lengths, require a single integer acknowledgement and
partition the input at cumulative boundaries.

## Prevention

The gate runs the lab controls with truncated frames, wrong cursor types, every
supported chunk count for both sizes and an uneven transfer to a real worker.
