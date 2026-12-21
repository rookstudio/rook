using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Re.Platform.Local.Sandbox;

/// <summary>The bounded launch-request boundary between the managed executor and the release-owned
/// native helper. This is deliberately only a process launch configuration: it carries no guest
/// channel frames and no host module or product objects.</summary>
internal static class SandboxHelperProtocol
{
    internal const int RequestVersion = 1;
    internal const int RefusalExitCode = 125;
    internal const string RefusalPrefix = "rook-sandbox-refusal ";
    internal const int MaximumRequestBytes = 512 * 1024;
    internal const int MaximumPathLength = 4096;
    internal const int MaximumRootCount = 64;
    internal const int MaximumEnvironmentCount = 32;
    internal const int MaximumEnvironmentKeyLength = 256;
    internal const int MaximumEnvironmentValueLength = 8192;
    internal const int MaximumControllerCount = 16;
    internal const int MaximumControllerLength = 32;
    internal const int MaximumArgumentCount = 128;
    internal const int MaximumArgumentLength = 4096;
    internal const int MaximumDetailLength = 512;
    internal const string ModeWorker = "worker";
    internal const string ModeCommand = "command";

    internal static byte[] EncodeRequest(
        SandboxLaunchPlan plan,
        string cgroupParent)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var builder = new StringBuilder();
        builder.Append("rook-sandbox-request ")
            .Append(RequestVersion.ToString(CultureInfo.InvariantCulture))
            .Append('\n');

        AppendHex(builder, "profile-id", plan.Profile.Id);
        AppendDecimal(
            builder,
            "profile-version",
            plan.Profile.Version.ToString(CultureInfo.InvariantCulture));
        AppendDecimal(
            builder,
            "minimum-landlock-abi",
            plan.Profile.MinimumLandlockAbi.ToString(CultureInfo.InvariantCulture));
        foreach (var controller in plan.Profile.RequiredCgroupControllers
                     .OrderBy(value => value, StringComparer.Ordinal))
            AppendHex(builder, "controller", controller);

        var limits = plan.Limits;
        AppendDecimal(
            builder,
            "memory-bytes",
            limits.MemoryBytes.ToString(CultureInfo.InvariantCulture));
        AppendDecimal(
            builder,
            "swap-bytes",
            limits.SwapBytes.ToString(CultureInfo.InvariantCulture));
        AppendDecimal(
            builder,
            "cpu-millicores",
            limits.CpuMillicores.ToString(CultureInfo.InvariantCulture));
        AppendDecimal(
            builder,
            "pids",
            limits.Pids.ToString(CultureInfo.InvariantCulture));
        AppendDecimal(
            builder,
            "scratch-bytes",
            limits.ScratchBytes.ToString(CultureInfo.InvariantCulture));
        AppendDecimal(
            builder,
            "file-descriptors",
            limits.FileDescriptors.ToString(CultureInfo.InvariantCulture));
        AppendDecimal(
            builder,
            "output-bytes",
            limits.OutputBytes.ToString(CultureInfo.InvariantCulture));
        var wallMillis = (long)Math.Ceiling(limits.WallTime.TotalMilliseconds);
        AppendDecimal(
            builder,
            "wall-time-millis",
            wallMillis.ToString(CultureInfo.InvariantCulture));

        AppendHex(builder, "executable", plan.Executable);
        AppendHex(builder, "private-runtime-root", plan.PrivateRuntimeRoot);
        foreach (var root in plan.ReadOnlyRoots.OrderBy(
                     value => value,
                     StringComparer.Ordinal))
            AppendHex(builder, "read-only-root", root);
        foreach (var root in plan.WritableRoots.OrderBy(
                     value => value,
                     StringComparer.Ordinal))
            AppendHex(builder, "writable-root", root);
        if (plan.Mode == SandboxLaunchMode.Command)
        {
            AppendHex(builder, "mode", ModeCommand);
            foreach (var argument in plan.Arguments)
                AppendHex(builder, "argument", argument);
            if (!string.IsNullOrEmpty(plan.WorkingDirectory))
                AppendHex(builder, "working-directory", plan.WorkingDirectory);
        }
        foreach (var pair in plan.Environment.OrderBy(
                     pair => pair.Key,
                     StringComparer.Ordinal))
        {
            builder.Append("environment ")
                .Append(Convert.ToHexString(Encoding.UTF8.GetBytes(pair.Key)))
                .Append(' ')
                .Append(Convert.ToHexString(Encoding.UTF8.GetBytes(pair.Value)))
                .Append('\n');
        }

        AppendHex(builder, "cgroup-parent", cgroupParent);
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
            .GetBytes(builder.ToString());
    }

    /// <summary>Checks the encoded launch shape against the bounded request limits the native
    /// helper also enforces. A plan that exceeds a bound is refused before any process starts.</summary>
    internal static ImmutableArray<SandboxRefusal> ValidateBounds(SandboxLaunchPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var refusals = ImmutableArray.CreateBuilder<SandboxRefusal>();
        if (plan.Profile is null)
        {
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                "plan profile is null"));
            return refusals.ToImmutable();
        }

        CheckLength(refusals, plan.Profile.Id, 256, "profile id");
        if (plan.Profile.RequiredCgroupControllers.IsDefaultOrEmpty ||
            plan.Profile.RequiredCgroupControllers.Length > MaximumControllerCount)
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                "cgroup controller count is out of range"));
        else
        {
            foreach (var controller in plan.Profile.RequiredCgroupControllers)
                CheckLength(refusals, controller, MaximumControllerLength, "controller");
        }

        if (plan.ReadOnlyRoots.IsDefaultOrEmpty ||
            plan.ReadOnlyRoots.Length > MaximumRootCount)
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                "read-only root count is out of range"));
        else
        {
            foreach (var root in plan.ReadOnlyRoots)
                CheckLength(refusals, root, MaximumPathLength, "read-only root");
        }

        if (!plan.WritableRoots.IsDefaultOrEmpty)
        {
            if (plan.WritableRoots.Length > MaximumRootCount)
            {
                refusals.Add(new(
                    SandboxRefusalReason.PlanInvalid,
                    "writable root count is out of range"));
            }
            else
            {
                foreach (var root in plan.WritableRoots)
                    CheckLength(refusals, root, MaximumPathLength, "writable root");
            }
        }

        CheckLength(refusals, plan.Executable, MaximumPathLength, "executable");
        CheckLength(
            refusals,
            plan.PrivateRuntimeRoot,
            MaximumPathLength,
            "private runtime root");
        if (plan.Mode is not (SandboxLaunchMode.Worker or SandboxLaunchMode.Command))
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                "launch mode is invalid"));
        if (plan.Mode == SandboxLaunchMode.Command)
        {
            if (plan.Arguments.IsDefaultOrEmpty)
            {
                // Arguments are optional; an empty array is valid.
            }
            else if (plan.Arguments.Length > MaximumArgumentCount)
            {
                refusals.Add(new(
                    SandboxRefusalReason.PlanInvalid,
                    "command argument count is out of range"));
            }
            else
            {
                foreach (var argument in plan.Arguments)
                {
                    if (argument is null ||
                        Encoding.UTF8.GetByteCount(argument) >
                        MaximumArgumentLength)
                    {
                        refusals.Add(new(
                            SandboxRefusalReason.PlanInvalid,
                            "command argument length is out of range"));
                    }
                }
            }

            if (plan.WorkingDirectory is not null)
                CheckLength(
                    refusals,
                    plan.WorkingDirectory,
                    MaximumPathLength,
                    "working directory");
        }
        else if (!plan.Arguments.IsDefaultOrEmpty ||
                 plan.WorkingDirectory is not null)
        {
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                "worker plans cannot carry command fields"));
        }
        if (plan.Environment is null ||
            plan.Environment.Count > MaximumEnvironmentCount)
        {
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                "environment count is out of range"));
        }
        else
        {
            foreach (var (key, value) in plan.Environment)
            {
                CheckLength(
                    refusals,
                    key,
                    MaximumEnvironmentKeyLength,
                    "environment key");
                if (value is null || value.Length > MaximumEnvironmentValueLength)
                    refusals.Add(new(
                        SandboxRefusalReason.PlanInvalid,
                        "environment value length is out of range"));
            }
        }

        if (plan.Limits is null)
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                "plan limits are null"));
        else if ((long)Math.Ceiling(plan.Limits.WallTime.TotalMilliseconds) is < 1 or > 86_400_000)
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                "wall time is out of range"));

        return refusals.ToImmutable();
    }

    internal static bool TryResolveCgroupParent(
        SandboxLaunchPlan plan,
        out string cgroupParent)
    {
        cgroupParent = string.Empty;
        var snapshot = plan.Probe?.Snapshot;
        if (plan.Probe is null || !plan.Probe.IsAvailable || snapshot is null)
            return false;
        if (!snapshot.CgroupV2.UnifiedV2 ||
            snapshot.CgroupV2.CurrentPath is not { } currentPath ||
            !LinuxSandboxProbe.TryParseCgroupV2Path(
                "0::" + currentPath + "\n",
                out var parsed) ||
            !string.Equals(parsed, currentPath, StringComparison.Ordinal))
        {
            return false;
        }

        var candidate = string.Equals(currentPath, "/", StringComparison.Ordinal)
            ? LinuxSandboxHostProbe.CgroupV2MountPath
            : LinuxSandboxHostProbe.CgroupV2MountPath + currentPath;
        if (!IsValidCgroupParent(candidate))
            return false;
        cgroupParent = candidate;
        return true;
    }

    internal static bool IsValidCgroupParent(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaximumPathLength)
            return false;
        if (!value.StartsWith("/sys/fs/cgroup", StringComparison.Ordinal))
            return false;
        if (value.Length != "/sys/fs/cgroup".Length &&
            value["/sys/fs/cgroup".Length] != '/')
            return false;
        foreach (var character in value)
        {
            if (character < ' ' || character == '\x7f' || character == '\0')
                return false;
        }

        if (value == "/sys/fs/cgroup")
            return true;
        foreach (var segment in value["/sys/fs/cgroup/".Length..].Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
                return false;
        }

        return true;
    }

    internal static ImmutableArray<SandboxRefusal> ParseRefusal(string stderr)
    {
        var end = stderr.IndexOf('\n');
        if (end >= 0)
            stderr = stderr[..end];
        if (stderr.EndsWith('\r'))
            stderr = stderr[..^1];
        if (!stderr.StartsWith(RefusalPrefix, StringComparison.Ordinal))
            return ProtocolRefusal("helper refused without a typed refusal line");

        var rest = stderr[RefusalPrefix.Length..];
        var first = rest.IndexOf(' ');
        if (first <= 0)
            return ProtocolRefusal("helper refusal is missing its reason token");
        var code = rest[..first];
        rest = rest[(first + 1)..];
        var second = rest.IndexOf(' ');
        var reasonToken = second < 0 ? rest : rest[..second];
        var detail = second < 0 ? string.Empty : rest[(second + 1)..];
        if (!IsSafeToken(code) || !IsSafeToken(reasonToken))
            return ProtocolRefusal("helper refusal contains an invalid token");
        if (!IsKnownCode(code))
            return ProtocolRefusal("helper refusal used an unknown code");
        if (!TryMapReason(reasonToken, out var reason) ||
            !string.Equals(
                SandboxRefusals.CodeFor(reason),
                code,
                StringComparison.Ordinal))
            return ProtocolRefusal("helper refusal used an unknown or inconsistent reason");
        var boundedDetail = SanitizeDetail(detail);
        return ImmutableArray.Create(new SandboxRefusal(
            reason,
            boundedDetail.Length == 0 ? null : boundedDetail));
    }

    private static void AppendDecimal(StringBuilder builder, string key, string value) =>
        builder.Append(key).Append(' ').Append(value).Append('\n');

    private static void AppendHex(StringBuilder builder, string key, string value) =>
        builder.Append(key)
            .Append(' ')
            .Append(Convert.ToHexString(Encoding.UTF8.GetBytes(value)))
            .Append('\n');

    private static void CheckLength(
        ImmutableArray<SandboxRefusal>.Builder refusals,
        string? value,
        int maximum,
        string name)
    {
        if (string.IsNullOrEmpty(value) || value.Length > maximum)
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                $"{name} length is out of range"));
    }

    private static ImmutableArray<SandboxRefusal> ProtocolRefusal(string detail) =>
        ImmutableArray.Create(new SandboxRefusal(
            SandboxRefusalReason.HelperProtocolInvalid,
            detail));

    private static bool IsSafeToken(string value)
    {
        if (value.Length is < 1 or > 96)
            return false;
        foreach (var character in value)
        {
            if (character is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-'))
                return false;
        }

        return true;
    }

    private static bool IsKnownCode(string code) =>
        code is SandboxRefusals.Unavailable
            or SandboxRefusals.ProfileInvalid
            or SandboxRefusals.PlanExecutable
            or SandboxRefusals.PlanRoot
            or SandboxRefusals.PlanRuntime
            or SandboxRefusals.PlanEnvironment
            or SandboxRefusals.PlanInvalid;

    private static bool TryMapReason(string token, out SandboxRefusalReason reason)
    {
        if (Reasons.TryGetValue(token, out reason))
            return true;
        reason = default;
        return false;
    }

    private static readonly ImmutableDictionary<string, SandboxRefusalReason> Reasons =
        new Dictionary<string, SandboxRefusalReason>(StringComparer.Ordinal)
        {
            ["not_linux"] = SandboxRefusalReason.NotLinux,
            ["unsupported_architecture"] = SandboxRefusalReason.UnsupportedArchitecture,
            ["kernel_unsupported"] = SandboxRefusalReason.KernelUnsupported,
            ["landlock_unavailable"] = SandboxRefusalReason.LandlockUnavailable,
            ["landlock_abi_unsupported"] = SandboxRefusalReason.LandlockAbiUnsupported,
            ["seccomp_unavailable"] = SandboxRefusalReason.SeccompUnavailable,
            ["user_namespaces_unavailable"] = SandboxRefusalReason.UserNamespacesUnavailable,
            ["apparmor_userns_restricted"] = SandboxRefusalReason.AppArmorUserNamespacesRestricted,
            ["cgroup_v2_unavailable"] = SandboxRefusalReason.CgroupV2Unavailable,
            ["cgroup_delegation_unavailable"] = SandboxRefusalReason.CgroupDelegationUnavailable,
            ["cgroup_controllers_missing"] = SandboxRefusalReason.CgroupControllersMissing,
            ["profile_unsupported"] = SandboxRefusalReason.ProfileUnsupported,
            ["profile_limits_invalid"] = SandboxRefusalReason.ProfileLimitsInvalid,
            ["executable_invalid"] = SandboxRefusalReason.ExecutableInvalid,
            ["read_only_root_invalid"] = SandboxRefusalReason.ReadOnlyRootInvalid,
            ["writable_root_invalid"] = SandboxRefusalReason.WritableRootInvalid,
            ["private_runtime_invalid"] = SandboxRefusalReason.PrivateRuntimeInvalid,
            ["environment_not_minimal"] = SandboxRefusalReason.EnvironmentNotMinimal,
            ["environment_unsafe"] = SandboxRefusalReason.EnvironmentUnsafe,
            ["diagnostics_not_disabled"] = SandboxRefusalReason.DiagnosticsNotDisabled,
            ["environment_runtime_mismatch"] = SandboxRefusalReason.EnvironmentRuntimeMismatch,
            ["helper_invalid_request"] = SandboxRefusalReason.PlanInvalid,
            ["control_apply_failed"] = SandboxRefusalReason.ControlApplyFailed,
            ["namespace_unavailable"] = SandboxRefusalReason.NamespaceUnavailable,
            ["mount_setup_failed"] = SandboxRefusalReason.MountSetupFailed,
            ["wx_violation"] = SandboxRefusalReason.WxViolation,
            ["wx_unverified"] = SandboxRefusalReason.WxUnverified,
            ["helper_internal_error"] = SandboxRefusalReason.ControlApplyFailed,
        }.ToImmutableDictionary(StringComparer.Ordinal);

    private static string SanitizeDetail(string detail)
    {
        if (detail.Length == 0)
            return string.Empty;
        var length = Math.Min(detail.Length, MaximumDetailLength);
        var builder = new StringBuilder(length);
        for (var index = 0; index < length; index++)
        {
            var character = detail[index];
            if (character < ' ' || character == '\x7f')
                builder.Append(' ');
            else
                builder.Append(character);
        }

        return builder.ToString().Trim();
    }
}
