using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Re.Platform.Local.Sandbox;

/// <summary>Pure parsers and the fail-closed evaluator over a captured Linux control snapshot.
/// Evaluation reports every missing control as a typed refusal; a partial set of controls never
/// yields availability.</summary>
internal static class LinuxSandboxProbe
{
    internal static readonly LinuxKernelVersion MinimumKernelVersion = new(
        SandboxProfiles.MinimumKernelMajor,
        SandboxProfiles.MinimumKernelMinor);

    internal static SandboxProbeResult Inspect(SandboxProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return Evaluate(LinuxSandboxHostProbe.Capture(), profile);
    }

    internal static SandboxProbeResult Evaluate(
        LinuxSandboxHostSnapshot snapshot,
        SandboxProfile profile)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(profile);

        var refusals = ImmutableArray.CreateBuilder<SandboxRefusal>();
        if (!snapshot.IsLinux)
        {
            refusals.Add(new(SandboxRefusalReason.NotLinux, "sandbox host is not Linux"));
            return new(snapshot, refusals.ToImmutable());
        }

        if (snapshot.OsArchitecture != Architecture.X64 ||
            snapshot.ProcessArchitecture != Architecture.X64)
        {
            refusals.Add(new(
                SandboxRefusalReason.UnsupportedArchitecture,
                "Linux x86-64 is required"));
            return new(snapshot, refusals.ToImmutable());
        }

        if (!LinuxKernelVersion.TryParse(snapshot.KernelRelease, out var kernel) ||
            kernel < MinimumKernelVersion)
            refusals.Add(new(
                SandboxRefusalReason.KernelUnsupported,
                $"kernel release must be at least {MinimumKernelVersion.Major}.{MinimumKernelVersion.Minor}"));

        EvaluateLandlock(snapshot.Landlock, profile, refusals);
        EvaluateSeccomp(snapshot.Seccomp, refusals);
        EvaluateUserNamespaces(snapshot.UserNamespaces, refusals);
        EvaluateAppArmor(snapshot.AppArmor, refusals);
        EvaluateCgroups(snapshot.CgroupV2, profile, refusals);
        return new(snapshot, refusals.ToImmutable());
    }

    internal static bool TryParseCgroupV2Path(string? text, out string? path)
    {
        path = null;
        if (string.IsNullOrEmpty(text) || text.Contains('\0'))
            return false;

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r').Trim();
            if (line.Length == 0)
                continue;
            if (!line.StartsWith("0::", StringComparison.Ordinal))
                continue;
            var value = line[3..].Trim();
            if (!IsSafeCgroupPath(value) || path is not null)
                return false;
            path = value;
        }

        return path is not null;
    }

    internal static ImmutableArray<string> ParseControllers(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return ImmutableArray<string>.Empty;

        var tokens = text.Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (var token in tokens)
        {
            if (IsSafeControllerToken(token))
                unique.Add(token);
        }

        return [.. unique.OrderBy(token => token, StringComparer.Ordinal)];
    }

    internal static bool? ParseSysctlBool(string? text)
    {
        if (text is null)
            return null;
        return text.Trim() switch
        {
            "1" or "Y" or "y" => true,
            "0" or "N" or "n" => false,
            _ => null,
        };
    }

    internal static string? NormalizeAppArmorProfile(string? text)
    {
        if (text is null)
            return null;
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
            return null;
        return trimmed.Length <= 256 ? trimmed : trimmed[..256];
    }

    private static bool IsSafeCgroupPath(string value)
    {
        if (value.Length == 0 || value.Length > 1024 || value[0] != '/')
            return false;
        if (value == "/")
            return true;
        if (value.EndsWith('/'))
            return false;
        foreach (var segment in value[1..].Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
                return false;
            foreach (var character in segment)
            {
                if (character == '\0' || char.IsControl(character))
                    return false;
            }
        }

        return true;
    }

    private static bool IsSafeControllerToken(string value) =>
        value is { Length: > 0 and <= 32 }
        && value.All(character =>
            character is >= 'a' and <= 'z'
            or >= '0' and <= '9'
            or '_');

    private static void EvaluateLandlock(
        LandlockSnapshot landlock,
        SandboxProfile profile,
        ImmutableArray<SandboxRefusal>.Builder refusals)
    {
        if (landlock.Abi is not { } abi)
        {
            refusals.Add(new(
                SandboxRefusalReason.LandlockUnavailable,
                landlock.Errno is { } errno
                    ? $"landlock syscall failed (errno {errno})"
                    : "landlock syscall unavailable"));
            return;
        }

        if (abi < profile.MinimumLandlockAbi)
            refusals.Add(new(
                SandboxRefusalReason.LandlockAbiUnsupported,
                $"observed ABI {abi}, requires {profile.MinimumLandlockAbi}"));
    }

    private static void EvaluateSeccomp(
        SeccompMode seccomp,
        ImmutableArray<SandboxRefusal>.Builder refusals)
    {
        if (seccomp == SeccompMode.Unavailable)
            refusals.Add(new(SandboxRefusalReason.SeccompUnavailable, "seccomp is unavailable"));
    }

    private static void EvaluateUserNamespaces(
        UserNamespaceSnapshot userns,
        ImmutableArray<SandboxRefusal>.Builder refusals)
    {
        var maxUserNamespaces = userns.MaxUserNamespaces;
        if (!userns.MaxUserNamespacesPresent)
            refusals.Add(new(
                SandboxRefusalReason.UserNamespacesUnavailable,
                "max_user_namespaces is unavailable"));
        else if (maxUserNamespaces is not { } max)
            refusals.Add(new(
                SandboxRefusalReason.UserNamespacesUnavailable,
                "max_user_namespaces is unreadable"));
        else if (max <= 0)
            refusals.Add(new(
                SandboxRefusalReason.UserNamespacesUnavailable,
                "max_user_namespaces is zero"));

        if (userns.UnprivilegedClonePresent)
        {
            if (userns.UnprivilegedCloneEnabled is not bool unprivilegedCloneEnabled)
            {
                refusals.Add(new(
                    SandboxRefusalReason.UserNamespacesUnavailable,
                    "kernel.unprivileged_userns_clone is unreadable"));
            }
            else if (!unprivilegedCloneEnabled)
            {
                refusals.Add(new(
                    SandboxRefusalReason.UserNamespacesUnavailable,
                    "kernel.unprivileged_userns_clone is zero"));
            }
        }
    }

    private static void EvaluateAppArmor(
        AppArmorSnapshot apparmor,
        ImmutableArray<SandboxRefusal>.Builder refusals)
    {
        if (apparmor.RestrictionUnreadable)
            refusals.Add(new(
                SandboxRefusalReason.AppArmorUserNamespacesRestricted,
                "apparmor_restrict_unprivileged_userns is unreadable"));
        else if (apparmor.RestrictUnprivilegedUserns)
            refusals.Add(new(
                SandboxRefusalReason.AppArmorUserNamespacesRestricted,
                "apparmor restricts unprivileged user namespaces"));
    }

    private static void EvaluateCgroups(
        CgroupV2Snapshot cgroup,
        SandboxProfile profile,
        ImmutableArray<SandboxRefusal>.Builder refusals)
    {
        if (!cgroup.UnifiedV2)
        {
            refusals.Add(new(
                SandboxRefusalReason.CgroupV2Unavailable,
                cgroup.Error ?? "unified cgroup v2 is unavailable"));
            return;
        }

        if (!cgroup.DirectoryWritable || !cgroup.SubtreeControlWritable)
            refusals.Add(new(
                SandboxRefusalReason.CgroupDelegationUnavailable,
                "current cgroup subtree is not delegated writable"));

        if (profile.RequiredCgroupControllers.IsDefaultOrEmpty)
            return;
        var available = cgroup.AvailableControllers.IsDefault
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(cgroup.AvailableControllers, StringComparer.Ordinal);
        var missing = profile.RequiredCgroupControllers
            .Where(controller => !available.Contains(controller))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(controller => controller, StringComparer.Ordinal)
            .ToArray();
        if (missing.Length > 0)
            refusals.Add(new(
                SandboxRefusalReason.CgroupControllersMissing,
                string.Join(", ", missing)));
    }
}
