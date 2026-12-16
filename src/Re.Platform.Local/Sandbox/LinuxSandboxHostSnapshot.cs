using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Re.Platform.Local.Sandbox;

internal enum SeccompMode
{
    Unavailable = 0,
    Disabled = 1,
    Strict = 2,
    Filter = 3,
}

/// <summary>A parsed Linux kernel release (major.minor). Patch and distribution suffix are not
/// part of the control decision; Landlock availability is established by syscall, not by this
/// version string.</summary>
internal readonly record struct LinuxKernelVersion(int Major, int Minor)
    : IComparable<LinuxKernelVersion>
{
    public int CompareTo(LinuxKernelVersion other)
    {
        var major = Major.CompareTo(other.Major);
        return major != 0 ? major : Minor.CompareTo(other.Minor);
    }

    public static bool operator <(LinuxKernelVersion left, LinuxKernelVersion right) =>
        left.CompareTo(right) < 0;

    public static bool operator >(LinuxKernelVersion left, LinuxKernelVersion right) =>
        left.CompareTo(right) > 0;

    public static bool operator <=(LinuxKernelVersion left, LinuxKernelVersion right) =>
        left.CompareTo(right) <= 0;

    public static bool operator >=(LinuxKernelVersion left, LinuxKernelVersion right) =>
        left.CompareTo(right) >= 0;

    internal static bool TryParse(string? value, out LinuxKernelVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var text = value.Trim();
        var index = 0;
        if (!TryReadNumber(text, ref index, out var major))
            return false;
        if (index >= text.Length || text[index] != '.')
            return false;
        index++;
        if (!TryReadNumber(text, ref index, out var minor))
            return false;
        if (index < text.Length && text[index] is not ('.' or '-' or '+'))
            return false;

        version = new LinuxKernelVersion(major, minor);
        return true;
    }

    private static bool TryReadNumber(string text, ref int index, out int number)
    {
        number = 0;
        var start = index;
        long value = 0;
        while (index < text.Length && char.IsAsciiDigit(text[index]))
        {
            value = value * 10 + (text[index] - '0');
            if (value > int.MaxValue)
                return false;
            index++;
        }

        if (index == start)
            return false;
        number = (int)value;
        return true;
    }
}

internal sealed record LandlockSnapshot(int? Abi, int? Errno);

internal sealed record UserNamespaceSnapshot(
    bool MaxUserNamespacesPresent,
    long? MaxUserNamespaces,
    bool UnprivilegedClonePresent,
    bool? UnprivilegedCloneEnabled);

internal sealed record AppArmorSnapshot(
    bool Enabled,
    string? CurrentProfile,
    bool RestrictUnprivilegedUserns,
    bool RestrictionUnreadable);

internal sealed record CgroupV2Snapshot(
    bool UnifiedV2,
    string? CurrentPath,
    ImmutableArray<string> AvailableControllers,
    bool DirectoryWritable,
    bool SubtreeControlWritable,
    string? Error);

/// <summary>The raw, host-observed control state captured at probe time. Kept separate from the
/// evaluation so parsers and refusal rules are testable without the host's privileges.</summary>
internal sealed record LinuxSandboxHostSnapshot(
    bool IsLinux,
    Architecture OsArchitecture,
    Architecture ProcessArchitecture,
    string? KernelRelease,
    LandlockSnapshot Landlock,
    SeccompMode Seccomp,
    UserNamespaceSnapshot UserNamespaces,
    AppArmorSnapshot AppArmor,
    CgroupV2Snapshot CgroupV2);

internal sealed record SandboxProbeResult(
    LinuxSandboxHostSnapshot Snapshot,
    ImmutableArray<SandboxRefusal> Refusals)
{
    internal bool IsAvailable => Refusals.IsEmpty;
}
