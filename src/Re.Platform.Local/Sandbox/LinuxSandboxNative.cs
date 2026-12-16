using System.Runtime.InteropServices;

namespace Re.Platform.Local.Sandbox;

/// <summary>Minimal, read-only Linux probes. Nothing here installs a filter, changes namespaces
/// or mutates the cgroup tree; it only asks the kernel what the current host supports.</summary>
internal static class LinuxSandboxNative
{
    // x86-64 __NR_landlock_create_ruleset. LANDLOCK_CREATE_RULESET_VERSION with a null ruleset
    // asks the kernel for its Landlock ABI without creating anything.
    private const long SyscallLandlockCreateRuleset = 444;
    private const nint LandlockCreateRulesetVersion = 1;
    private const int PrGetSeccomp = 21;
    private const int AccessWriteOk = 2;

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern long Syscall(long number, nint arg1, nint arg2, nint arg3);

    [DllImport("libc", EntryPoint = "prctl", SetLastError = true)]
    private static extern int Prctl(int option, nuint arg2, nuint arg3, nuint arg4, nuint arg5);

    [DllImport("libc", EntryPoint = "access", SetLastError = true)]
    private static extern int Access(string path, int mode);

    internal static LandlockSnapshot LandlockAbi()
    {
        try
        {
            var result = Syscall(SyscallLandlockCreateRuleset, 0, 0, LandlockCreateRulesetVersion);
            if (result < 0)
                return new LandlockSnapshot(null, Marshal.GetLastPInvokeError());
            if (result == 0 || result > int.MaxValue)
                return new LandlockSnapshot(null, null);
            return new LandlockSnapshot((int)result, null);
        }
        catch (Exception exception) when (
            exception is DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
        {
            return new LandlockSnapshot(null, null);
        }
    }

    internal static SeccompMode GetSeccompMode()
    {
        try
        {
            var result = Prctl(PrGetSeccomp, 0, 0, 0, 0);
            return result switch
            {
                0 => SeccompMode.Disabled,
                1 => SeccompMode.Strict,
                2 => SeccompMode.Filter,
                _ => SeccompMode.Unavailable,
            };
        }
        catch (Exception exception) when (
            exception is DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
        {
            return SeccompMode.Unavailable;
        }
    }

    internal static bool IsWritable(string path)
    {
        if (!OperatingSystem.IsLinux())
            return false;
        try
        {
            return Access(path, AccessWriteOk) == 0;
        }
        catch (Exception exception) when (
            exception is DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
