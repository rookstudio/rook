using System.Collections.Immutable;

namespace Re.Platform.Local.Sandbox;

/// <summary>Immutable resource ceilings for one fresh confined worker. Limits are enforced after
/// confinement and cover the worker and its descendants; they are never inherited from a caller
/// request.</summary>
internal sealed record SandboxLimits(
    long MemoryBytes,
    long SwapBytes,
    int CpuMillicores,
    int Pids,
    long ScratchBytes,
    int FileDescriptors,
    long OutputBytes,
    TimeSpan WallTime);

/// <summary>Immutable candidate profile definition. Naming a profile does not qualify the host:
/// a launch plan still requires a successful probe of every control and an executor that actually
/// enforces them.</summary>
internal sealed record SandboxProfile(
    string Id,
    int Version,
    SandboxLimits Limits,
    int MinimumLandlockAbi,
    ImmutableArray<string> RequiredCgroupControllers);

internal static class SandboxProfiles
{
    internal const string LinuxX64ManagedId = "linux-x64-managed";
    internal const int CurrentVersion = 1;
    internal const int LinuxX64MinimumLandlockAbi = 4;
    internal const int MinimumKernelMajor = 5;
    internal const int MinimumKernelMinor = 13;

    /// <summary>The single Linux x86-64 managed candidate profile this foundation knows how to
    /// plan. Its limits follow the protocol's initial test budgets.</summary>
    internal static SandboxProfile LinuxX64ManagedV1 { get; } = new(
        LinuxX64ManagedId,
        CurrentVersion,
        new SandboxLimits(
            MemoryBytes: 256L * 1024 * 1024,
            SwapBytes: 0,
            CpuMillicores: 1000,
            Pids: 64,
            ScratchBytes: 32L * 1024 * 1024,
            FileDescriptors: 512,
            OutputBytes: 1024 * 1024,
            WallTime: TimeSpan.FromSeconds(30)),
        MinimumLandlockAbi: LinuxX64MinimumLandlockAbi,
        RequiredCgroupControllers: ImmutableArray.Create("cpu", "memory", "pids"));
}

internal static class SandboxProfileValidator
{
    private const long KiB = 1024;
    private const long MiB = 1024 * KiB;
    private const long GiB = 1024 * MiB;
    private const long MaximumMemoryBytes = 16 * GiB;
    private const long MaximumSwapBytes = 16 * GiB;
    private const long MaximumScratchBytes = 64 * GiB;
    private const int MaximumCpuMillicores = 64_000;
    private const int MaximumPids = 65_536;
    private const int MaximumFileDescriptors = 1_048_576;
    private const long MaximumOutputBytes = 64 * MiB;
    private const int MaximumLandlockAbi = 64;

    internal static ImmutableArray<SandboxRefusal> Validate(SandboxProfile? profile)
    {
        var refusals = ImmutableArray.CreateBuilder<SandboxRefusal>();
        if (profile is null)
        {
            refusals.Add(new(
                SandboxRefusalReason.ProfileUnsupported,
                "profile is null"));
            return refusals.ToImmutable();
        }

        if (!string.Equals(profile.Id, SandboxProfiles.LinuxX64ManagedId, StringComparison.Ordinal))
            refusals.Add(new(
                SandboxRefusalReason.ProfileUnsupported,
                "unsupported profile id"));
        if (profile.Version != SandboxProfiles.CurrentVersion)
            refusals.Add(new(
                SandboxRefusalReason.ProfileUnsupported,
                "unsupported profile version"));
        if (profile.MinimumLandlockAbi is < 1 or > MaximumLandlockAbi)
            refusals.Add(new(
                SandboxRefusalReason.ProfileUnsupported,
                "minimum landlock ABI is out of range"));

        ValidateControllers(profile.RequiredCgroupControllers, refusals);
        ValidateLimits(profile.Limits, refusals);
        return refusals.ToImmutable();
    }

    private static void ValidateControllers(
        ImmutableArray<string> controllers,
        ImmutableArray<SandboxRefusal>.Builder refusals)
    {
        if (controllers.IsDefaultOrEmpty)
        {
            refusals.Add(new(
                SandboxRefusalReason.ProfileUnsupported,
                "required cgroup controllers are missing"));
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var controller in controllers)
        {
            if (!IsSafeControllerToken(controller))
            {
                refusals.Add(new(
                    SandboxRefusalReason.ProfileUnsupported,
                    "invalid cgroup controller name"));
                continue;
            }

            if (!seen.Add(controller))
                refusals.Add(new(
                    SandboxRefusalReason.ProfileUnsupported,
                    "duplicate cgroup controller name"));
        }
    }

    private static bool IsSafeControllerToken(string? value) =>
        value is { Length: > 0 and <= 32 }
        && value.All(character =>
            character is >= 'a' and <= 'z'
            or >= '0' and <= '9'
            or '_');

    private static void ValidateLimits(
        SandboxLimits? limits,
        ImmutableArray<SandboxRefusal>.Builder refusals)
    {
        if (limits is null)
        {
            refusals.Add(new(
                SandboxRefusalReason.ProfileLimitsInvalid,
                "limits are null"));
            return;
        }

        if (limits.MemoryBytes is <= 0 or > MaximumMemoryBytes)
            refusals.Add(new(
                SandboxRefusalReason.ProfileLimitsInvalid,
                "memory limit is out of range"));
        if (limits.SwapBytes is < 0 or > MaximumSwapBytes)
            refusals.Add(new(
                SandboxRefusalReason.ProfileLimitsInvalid,
                "swap limit is out of range"));
        if (limits.CpuMillicores is <= 0 or > MaximumCpuMillicores)
            refusals.Add(new(
                SandboxRefusalReason.ProfileLimitsInvalid,
                "CPU limit is out of range"));
        if (limits.Pids is <= 0 or > MaximumPids)
            refusals.Add(new(
                SandboxRefusalReason.ProfileLimitsInvalid,
                "pids limit is out of range"));
        if (limits.ScratchBytes is <= 0 or > MaximumScratchBytes)
            refusals.Add(new(
                SandboxRefusalReason.ProfileLimitsInvalid,
                "scratch limit is out of range"));
        if (limits.FileDescriptors is <= 0 or > MaximumFileDescriptors)
            refusals.Add(new(
                SandboxRefusalReason.ProfileLimitsInvalid,
                "file descriptor limit is out of range"));
        if (limits.OutputBytes is <= 0 or > MaximumOutputBytes)
            refusals.Add(new(
                SandboxRefusalReason.ProfileLimitsInvalid,
                "output limit is out of range"));
        if (limits.WallTime <= TimeSpan.Zero || limits.WallTime > TimeSpan.FromHours(24))
            refusals.Add(new(
                SandboxRefusalReason.ProfileLimitsInvalid,
                "wall time limit is out of range"));
    }
}
