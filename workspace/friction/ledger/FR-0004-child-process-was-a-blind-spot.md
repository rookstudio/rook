# FR-0004: A long-lived child process was a blind spot

- **Status:** fixed
- **Severity:** p1
- **Area:** sdk/process
- **Found:** 2026-12-05
- **Fixed:** 2026-12-07
- **Guard:** test: rook/tests/Re.Platform.Local.Tests/ProcessSessionsTests.cs
- **Guard:** test: rook/tests/Re.Kernel.Tests/ProcessSupervisorTests.cs
- **Guard:** contract: rook-core/contracts.lock.json
- **Commit:** rook@5dac8e1
- **Commit:** rook-core@99b50cd
- **Source:** `reports/ss14-integration-2026-12-05.md` §1.2, §1.3; `docs/known-gaps.md`

## Symptom

`IProcessStarter.StartAsync` returned only after the child exited, so a client launched for a long
session had no handle for status, logs or stop; SS14 kept a file lock and called `Process.Kill`.
The child also inherited the launcher environment, so a credential-shaped variable could reach a
game that was never given it explicitly.

## Cause

The platform had a process starter, not a process boundary: no session handle, no durable owner and
no environment policy.

## Resolution

`IProcessSession`/`IProcessSessions` own module-started long-lived processes, capture bounded output
and stop them. `IProcessSessions` and the kernel's `IManagedProcessHost` persist one record per
detached process, so another process or a restarted daemon lists, reads and stops it by id. A
supervised launch stays bound to its command; detached launches are the durable path.
`ProcessSpec.ScrubSensitiveEnvironment` defaults to true and removes credential-shaped inherited
names unless the request names them.

## Prevention

`ProcessSessionsTests` covers the inherited-variable leak, explicit environment and censor;
`ProcessSupervisorTests` asserts secret values are censored in child output. The session contract is
in the locked ABI.
