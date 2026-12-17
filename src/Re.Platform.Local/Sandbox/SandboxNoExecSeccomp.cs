using System.Runtime.InteropServices;

namespace Re.Platform.Local.Sandbox;

/// <summary>Outcome of installing the worker bootstrap's nested no-exec seccomp filter.</summary>
internal sealed record SandboxNoExecFilterResult(bool Installed, string? Detail)
{
    internal static SandboxNoExecFilterResult Success { get; } = new(true, null);

    internal static SandboxNoExecFilterResult Failed(string detail) => new(false, detail);

    internal bool Succeeded => Installed;
}

/// <summary>One classic BPF instruction for the worker no-exec filter.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SandboxSeccompFilterInstruction
{
    internal ushort Code;
    internal byte JumpTrue;
    internal byte JumpFalse;
    internal uint K;
}

/// <summary>Worker-side nested seccomp filter. The helper's filter must allow the initial exec
/// that starts the release-owned worker; this bootstrap installs a second, strictly tighter
/// filter before dispatching any guest operation so further execve/execveat always fail with
/// EPERM. Any missing platform, arch or prctl/seccomp control is a typed failure, never a
/// silent continue.</summary>
internal static class SandboxNoExecSeccomp
{
    internal const uint AuditArchX8664 = 0xC000_003E;
    internal const uint RetKillProcess = 0x8000_0000;
    internal const uint RetErrnoEperm = 0x0005_0001;
    internal const uint RetAllow = 0x7FFF_0000;

    internal const uint NrExecve = 59;
    internal const uint NrExecveat = 322;

    internal const int PrSetDumpable = 4;
    internal const int PrGetSeccomp = 21;
    internal const int PrSetSeccomp = 22;
    internal const int PrSetNoNewPrivs = 38;
    internal const nuint SeccompModeFilter = 2;

    private const uint SeccompDataNrOffset = 0;
    private const uint SeccompDataArchOffset = 4;
    private const ushort BpfLdWabs = 0x20;
    private const ushort BpfJmpJeqK = 0x15;
    private const ushort BpfRetK = 0x06;

    [StructLayout(LayoutKind.Sequential)]
    private struct SockFprog
    {
        internal ushort Len;
        internal IntPtr Filter;
    }

    [DllImport("libc", EntryPoint = "prctl", SetLastError = true)]
    private static extern int Prctl(
        int option,
        nuint arg2,
        nuint arg3,
        nuint arg4,
        nuint arg5);

    internal static SandboxSeccompFilterInstruction[] BuildProgram() =>
    [
        new() { Code = BpfLdWabs, K = SeccompDataArchOffset },
        new()
        {
            Code = BpfJmpJeqK,
            JumpTrue = 0,
            JumpFalse = 5,
            K = AuditArchX8664,
        },
        new() { Code = BpfLdWabs, K = SeccompDataNrOffset },
        new()
        {
            Code = BpfJmpJeqK,
            JumpTrue = 1,
            JumpFalse = 0,
            K = NrExecve,
        },
        new()
        {
            Code = BpfJmpJeqK,
            JumpTrue = 0,
            JumpFalse = 1,
            K = NrExecveat,
        },
        new() { Code = BpfRetK, K = RetErrnoEperm },
        new() { Code = BpfRetK, K = RetAllow },
        new() { Code = BpfRetK, K = RetKillProcess },
    ];

    internal static SandboxNoExecFilterResult Install()
    {
        if (!OperatingSystem.IsLinux() ||
            RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            return SandboxNoExecFilterResult.Failed(
                "seccomp no-exec filter requires Linux x86-64");
        }

        if (Prctl(PrGetSeccomp, 0, 0, 0, 0) < 0)
        {
            return SandboxNoExecFilterResult.Failed(
                $"seccomp is unavailable (errno {Marshal.GetLastPInvokeError()})");
        }

        if (Prctl(PrSetNoNewPrivs, 1, 0, 0, 0) != 0)
        {
            return SandboxNoExecFilterResult.Failed(
                $"cannot set no_new_privileges (errno {Marshal.GetLastPInvokeError()})");
        }

        // The helper sets dumpable=0 before exec, but Linux resets mm->dumpable on exec of an
        // ordinary binary. Reapply it in the release-owned worker before dispatching guest work.
        if (Prctl(PrSetDumpable, 0, 0, 0, 0) != 0)
        {
            return SandboxNoExecFilterResult.Failed(
                $"cannot make worker non-dumpable (errno {Marshal.GetLastPInvokeError()})");
        }

        var program = BuildProgram();
        if (program.Length is 0 or > ushort.MaxValue)
            return SandboxNoExecFilterResult.Failed("seccomp filter length is invalid");

        var pinned = GCHandle.Alloc(program, GCHandleType.Pinned);
        var fprogPointer = IntPtr.Zero;
        try
        {
            fprogPointer = Marshal.AllocHGlobal(Marshal.SizeOf<SockFprog>());
            var fprog = new SockFprog
            {
                Len = (ushort)program.Length,
                Filter = pinned.AddrOfPinnedObject(),
            };
            Marshal.StructureToPtr(fprog, fprogPointer, false);
            var result = Prctl(
                PrSetSeccomp,
                SeccompModeFilter,
                (nuint)(nint)fprogPointer,
                0,
                0);
            if (result != 0)
            {
                return SandboxNoExecFilterResult.Failed(
                    $"seccomp filter installation failed (errno {Marshal.GetLastPInvokeError()})");
            }

            return SandboxNoExecFilterResult.Success;
        }
        finally
        {
            if (fprogPointer != IntPtr.Zero)
                Marshal.FreeHGlobal(fprogPointer);
            pinned.Free();
        }
    }

    /// <summary>Pure interpreter used by unit tests to verify the closed allow/deny decisions
    /// without installing a process-wide filter in the test runner.</summary>
    internal static uint Evaluate(
        SandboxSeccompFilterInstruction[] program,
        uint arch,
        uint syscallNumber)
    {
        ArgumentNullException.ThrowIfNull(program);
        uint accumulator = 0;
        var pc = 0;
        for (var steps = 0; steps <= program.Length + 2; steps++)
        {
            if (pc < 0 || pc >= program.Length)
                throw new InvalidOperationException("seccomp filter jumped out of bounds");
            var instruction = program[pc];
            switch (instruction.Code)
            {
                case BpfLdWabs:
                    accumulator = instruction.K switch
                    {
                        SeccompDataArchOffset => arch,
                        SeccompDataNrOffset => syscallNumber,
                        _ => throw new InvalidOperationException("unexpected seccomp load offset"),
                    };
                    pc++;
                    break;
                case BpfJmpJeqK:
                    var equal = accumulator == instruction.K;
                    pc += 1 + (equal ? instruction.JumpTrue : instruction.JumpFalse);
                    break;
                case BpfRetK:
                    return instruction.K;
                default:
                    throw new InvalidOperationException("unexpected seccomp instruction");
            }
        }

        throw new InvalidOperationException("seccomp filter did not return");
    }
}
