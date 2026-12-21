using System.Collections.Immutable;
using System.Text;

namespace Re.Platform.Local.Sandbox;

/// <summary>Launch shape for one helper request: the default closed worker protocol or the
/// confined command mode that executes a bounded argument vector under the same namespaces,
/// mount root, Landlock, seccomp and cgroup limits.</summary>
internal enum SandboxLaunchMode
{
    Worker = 0,
    Command = 1,
}

/// <summary>Closed host-owned launch request for one worker. The guest never supplies this
/// object: executable, runtime root, read-only roots and environment are release/host choices.</summary>
internal sealed record SandboxLaunchRequest(
    string Executable,
    string PrivateRuntimeRoot,
    ImmutableArray<string> ReadOnlyRoots,
    ImmutableDictionary<string, string> Environment)
{
    /// <summary>Host-owned writable roots (module state/cache directories) mounted read-write
    /// with no execute permission and confined by Landlock write/create/remove/read rules.</summary>
    public ImmutableArray<string> WritableRoots { get; init; } = ImmutableArray<string>.Empty;

    /// <summary>Worker by default; command mode additionally carries a bounded argument vector
    /// and working directory and permits execution from declared writable roots.</summary>
    public SandboxLaunchMode Mode { get; init; } = SandboxLaunchMode.Worker;

    /// <summary>Bounded argument vector for command mode (argv[1..]). Must stay empty for workers.</summary>
    public ImmutableArray<string> Arguments { get; init; } = ImmutableArray<string>.Empty;

    /// <summary>Canonical absolute working directory for command mode, inside a declared root.</summary>
    public string? WorkingDirectory { get; init; }
}

/// <summary>A validated host-side launch plan. It records the inputs and control evidence bound
/// at plan time; it does not start a process or claim that a process is confined.</summary>
internal sealed record SandboxLaunchPlan(
    SandboxProfile Profile,
    SandboxLimits Limits,
    string Executable,
    string PrivateRuntimeRoot,
    ImmutableArray<string> ReadOnlyRoots,
    ImmutableDictionary<string, string> Environment,
    SandboxProbeResult Probe)
{
    /// <summary>Validated host-owned writable roots carried into the helper request.</summary>
    public ImmutableArray<string> WritableRoots { get; init; } = ImmutableArray<string>.Empty;

    /// <summary>Validated launch mode carried into the helper request.</summary>
    public SandboxLaunchMode Mode { get; init; } = SandboxLaunchMode.Worker;

    /// <summary>Validated command argument vector (empty for workers).</summary>
    public ImmutableArray<string> Arguments { get; init; } = ImmutableArray<string>.Empty;

    /// <summary>Validated command working directory (null for workers).</summary>
    public string? WorkingDirectory { get; init; }
}

/// <summary>Fail-closed plan result. Refusals are never accompanied by a plan.</summary>
internal sealed record SandboxPlanResult(
    SandboxLaunchPlan? Plan,
    ImmutableArray<SandboxRefusal> Refusals)
{
    internal bool IsAllowed => Plan is not null && Refusals.IsEmpty;
}

internal static class LinuxSandboxPlanner
{
    private static readonly ImmutableHashSet<string> ForbiddenHostRoots = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "/",
        "/proc",
        "/sys",
        "/dev",
        "/run",
        "/var/run",
        "/tmp");

    private static readonly string[] ForbiddenHostSubtrees =
        ["/proc", "/sys", "/dev", "/run", "/var/run"];

    private static bool IsForbiddenHostRoot(string normalized) =>
        ForbiddenHostRoots.Contains(normalized)
        || ForbiddenHostSubtrees.Any(root =>
            normalized.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal));

    /// <summary>Captures the real host controls and plans one launch. Missing controls or invalid
    /// inputs refuse with typed reasons; there is no unconfined fallback.</summary>
    internal static SandboxPlanResult Plan(SandboxProfile profile, SandboxLaunchRequest request) =>
        Plan(profile, request, LinuxSandboxHostProbe.Capture());

    /// <summary>Plans against a supplied host snapshot so refusal and shape rules are testable
    /// without privileged host controls.</summary>
    internal static SandboxPlanResult Plan(
        SandboxProfile profile,
        SandboxLaunchRequest request,
        LinuxSandboxHostSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var profileRefusals = SandboxProfileValidator.Validate(profile);
        if (!profileRefusals.IsEmpty)
            return Refused(profileRefusals);
        ArgumentNullException.ThrowIfNull(request);

        var refusals = ImmutableArray.CreateBuilder<SandboxRefusal>();
        var commandMode = request.Mode == SandboxLaunchMode.Command;
        if (request.Mode is not (SandboxLaunchMode.Worker or SandboxLaunchMode.Command))
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                "launch mode is invalid"));
        if (!commandMode &&
            (!request.Arguments.IsDefaultOrEmpty || request.WorkingDirectory is not null))
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                "worker plans cannot carry command fields"));
        var arguments = ImmutableArray<string>.Empty;
        if (commandMode && !request.Arguments.IsDefaultOrEmpty)
        {
            if (request.Arguments.Length > SandboxHelperProtocol.MaximumArgumentCount)
            {
                refusals.Add(new(
                    SandboxRefusalReason.PlanInvalid,
                    "command argument count is out of range"));
            }
            else
            {
                foreach (var argument in request.Arguments)
                {
                    if (argument is null ||
                        Encoding.UTF8.GetByteCount(argument) >
                        SandboxHelperProtocol.MaximumArgumentLength ||
                        argument.Any(character => character < ' ' || character == '\x7f'))
                    {
                        refusals.Add(new(
                            SandboxRefusalReason.PlanInvalid,
                            "command argument is invalid"));
                    }
                }

                arguments = [.. request.Arguments];
            }
        }

        var workingDirectory = string.Empty;
        if (commandMode)
        {
            if (request.WorkingDirectory is null ||
                request.WorkingDirectory.Length >
                SandboxHelperProtocol.MaximumPathLength)
            {
                refusals.Add(new(
                    SandboxRefusalReason.PlanInvalid,
                    "command working directory is missing or too long"));
            }
            else if (TryValidateRoot(
                         request.WorkingDirectory,
                         out var normalizedWorkingDirectory,
                         out var workingDirectoryDetail,
                         "working directory"))
            {
                workingDirectory = normalizedWorkingDirectory;
            }
            else
            {
                refusals.Add(new(
                    SandboxRefusalReason.PlanInvalid,
                    $"working directory {workingDirectoryDetail}"));
            }
        }

        var runtimeValid = false;
        var runtimeNormalized = string.Empty;
        if (TryValidateRoot(request.PrivateRuntimeRoot, out var normalizedRuntime, out var runtimeDetail))
        {
            runtimeValid = true;
            runtimeNormalized = normalizedRuntime;
        }
        else
        {
            refusals.Add(new(SandboxRefusalReason.PrivateRuntimeInvalid, runtimeDetail));
        }

        var executableNormalized = string.Empty;
        var executableValid = false;
        if (TryValidateExecutable(request.Executable, out var normalizedExecutable, out var executableDetail))
        {
            executableValid = true;
            executableNormalized = normalizedExecutable;
        }
        else
        {
            refusals.Add(new(SandboxRefusalReason.ExecutableInvalid, executableDetail));
        }

        if (!commandMode && executableValid && runtimeValid &&
            !IsSameOrWithin(runtimeNormalized, executableNormalized))
            refusals.Add(new(
                SandboxRefusalReason.ExecutableInvalid,
                "executable must be inside the private runtime root"));

        var normalizedRoots = new List<string>();
        if (request.ReadOnlyRoots.IsDefaultOrEmpty)
        {
            refusals.Add(new(
                SandboxRefusalReason.ReadOnlyRootInvalid,
                "at least one read-only root is required"));
        }
        else
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var root in request.ReadOnlyRoots)
            {
                if (!TryValidateRoot(root, out var normalizedRoot, out var rootDetail))
                {
                    refusals.Add(new(SandboxRefusalReason.ReadOnlyRootInvalid, rootDetail));
                    continue;
                }

                if (!seen.Add(normalizedRoot))
                {
                    refusals.Add(new(
                        SandboxRefusalReason.ReadOnlyRootInvalid,
                        "duplicate read-only root"));
                    continue;
                }

                normalizedRoots.Add(normalizedRoot);
            }

            if (runtimeValid &&
                !normalizedRoots.Exists(root => IsSameOrWithin(root, runtimeNormalized)))
                refusals.Add(new(
                    SandboxRefusalReason.PrivateRuntimeInvalid,
                    "private runtime root must be inside a read-only root"));
        }

        var normalizedWritableRoots = new List<string>();
        if (!request.WritableRoots.IsDefaultOrEmpty)
        {
            if (request.WritableRoots.Length > SandboxHelperProtocol.MaximumRootCount)
                refusals.Add(new(
                    SandboxRefusalReason.WritableRootInvalid,
                    "too many writable roots"));

            var seenWritable = new HashSet<string>(StringComparer.Ordinal);
            foreach (var root in request.WritableRoots)
            {
                if (!TryValidateRoot(
                        root,
                        out var normalizedWritable,
                        out var writableDetail,
                        "writable root"))
                {
                    refusals.Add(new(
                        SandboxRefusalReason.WritableRootInvalid,
                        writableDetail));
                    continue;
                }

                if (normalizedWritable.Length > SandboxHelperProtocol.MaximumPathLength)
                {
                    refusals.Add(new(
                        SandboxRefusalReason.WritableRootInvalid,
                        "writable root path is too long"));
                    continue;
                }

                if (!seenWritable.Add(normalizedWritable))
                {
                    refusals.Add(new(
                        SandboxRefusalReason.WritableRootInvalid,
                        "duplicate writable root"));
                    continue;
                }

                if (runtimeValid &&
                    IsSameOrWithin(runtimeNormalized, normalizedWritable))
                {
                    refusals.Add(new(
                        SandboxRefusalReason.WritableRootInvalid,
                        "writable root must not be inside the private runtime root"));
                    continue;
                }

                if (normalizedRoots.Exists(readOnly =>
                        IsSameOrWithin(readOnly, normalizedWritable) ||
                        IsSameOrWithin(normalizedWritable, readOnly)))
                {
                    refusals.Add(new(
                        SandboxRefusalReason.WritableRootInvalid,
                        "writable root overlaps a read-only root"));
                    continue;
                }

                normalizedWritableRoots.Add(normalizedWritable);
            }
        }

        if (commandMode)
        {
            if (executableValid &&
                !normalizedRoots.Exists(root => IsSameOrWithin(root, executableNormalized)) &&
                !normalizedWritableRoots.Exists(root =>
                    IsSameOrWithin(root, executableNormalized)))
            {
                refusals.Add(new(
                    SandboxRefusalReason.ExecutableInvalid,
                    "executable must be inside a declared read-only or writable root"));
            }

            if (workingDirectory.Length > 0 &&
                !normalizedRoots.Exists(root =>
                    IsSameOrWithin(root, workingDirectory)) &&
                !normalizedWritableRoots.Exists(root =>
                    IsSameOrWithin(root, workingDirectory)))
            {
                refusals.Add(new(
                    SandboxRefusalReason.PlanInvalid,
                    "working directory must be inside a declared read-only or writable root"));
            }

            refusals.AddRange(SandboxCommandEnvironment.Validate(
                request.Environment,
                runtimeValid ? runtimeNormalized : null));
        }
        else
        {
            refusals.AddRange(DotnetDiagnosticsEnvironment.Validate(
                request.Environment,
                runtimeValid ? runtimeNormalized : null));
        }

        var probe = LinuxSandboxProbe.Evaluate(snapshot, profile);
        refusals.AddRange(probe.Refusals);
        if (refusals.Count > 0)
            return Refused(refusals.ToImmutable());

        normalizedRoots.Sort(StringComparer.Ordinal);
        normalizedWritableRoots.Sort(StringComparer.Ordinal);
        var plan = new SandboxLaunchPlan(
            profile,
            profile.Limits,
            executableNormalized,
            runtimeNormalized,
            [.. normalizedRoots],
            DotnetDiagnosticsEnvironment.Copy(request.Environment),
            probe)
        {
            WritableRoots = [.. normalizedWritableRoots],
            Mode = request.Mode,
            Arguments = arguments,
            WorkingDirectory = commandMode ? workingDirectory : null,
        };
        return new SandboxPlanResult(plan, ImmutableArray<SandboxRefusal>.Empty);
    }

    private static SandboxPlanResult Refused(ImmutableArray<SandboxRefusal> refusals) =>
        new(null, refusals);

    internal static bool TryValidateRoot(
        string? path,
        out string normalized,
        out string detail,
        string role = "read-only root")
    {
        normalized = string.Empty;
        if (!TryNormalizeAbsolute(path, out normalized))
        {
            detail = "path must be a canonical absolute path";
            return false;
        }

        if (IsForbiddenHostRoot(normalized))
        {
            detail = $"host system root is not an allowed {role}";
            return false;
        }

        try
        {
            if (!Directory.Exists(normalized))
            {
                detail = "directory does not exist";
                return false;
            }

            if (new DirectoryInfo(normalized).LinkTarget is not null)
            {
                detail = "directory must not be a symlink";
                return false;
            }

            if (HasSymlinkComponent(normalized))
            {
                detail = "path must not contain a symlink component";
                return false;
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            detail = "directory cannot be inspected";
            return false;
        }

        detail = string.Empty;
        return true;
    }

    internal static bool TryValidateExecutable(
        string? path,
        out string normalized,
        out string detail)
    {
        normalized = string.Empty;
        if (!TryNormalizeAbsolute(path, out normalized))
        {
            detail = "path must be a canonical absolute path";
            return false;
        }

        try
        {
            if (Directory.Exists(normalized))
            {
                detail = "executable is a directory";
                return false;
            }

            var info = new FileInfo(normalized);
            if (!info.Exists)
            {
                detail = "executable does not exist";
                return false;
            }

            if (info.LinkTarget is not null)
            {
                detail = "executable must not be a symlink";
                return false;
            }

            if (HasSymlinkComponent(normalized))
            {
                detail = "executable must not contain a symlink component";
                return false;
            }

            if (!OperatingSystem.IsWindows())
            {
                var mode = File.GetUnixFileMode(normalized);
                const UnixFileMode executeBits =
                    UnixFileMode.UserExecute |
                    UnixFileMode.GroupExecute |
                    UnixFileMode.OtherExecute;
                if ((mode & executeBits) == 0)
                {
                    detail = "executable is not executable";
                    return false;
                }
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            detail = "executable cannot be inspected";
            return false;
        }

        detail = string.Empty;
        return true;
    }

    internal static bool TryNormalizeAbsolute(string? path, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(path) ||
            path.Length > SandboxHelperProtocol.MaximumPathLength ||
            path.Contains('\0') ||
            !Path.IsPathFullyQualified(path))
            return false;

        try
        {
            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            normalized = string.Empty;
            return false;
        }

        return normalized.Length > 0 && !normalized.Contains('\0');
    }

    /// <summary>Walks every component below the filesystem root and refuses link
    /// indirection. The native helper enforces the same rule before mounting or applying
    /// Landlock rules, so a parent-directory swap cannot redirect a later open.</summary>
    internal static bool HasSymlinkComponent(string normalized)
    {
        var root = Path.GetPathRoot(normalized);
        if (string.IsNullOrEmpty(root))
            return true;
        var remainder = normalized[root.Length..];
        if (remainder.Length == 0)
            return false;
        var current = root;
        foreach (var segment in remainder.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            try
            {
                if (new FileInfo(current).LinkTarget is not null)
                    return true;
            }
            catch (Exception exception) when (
                exception is IOException
                    or UnauthorizedAccessException
                    or ArgumentException
                    or NotSupportedException)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsSameOrWithin(string parent, string child)
    {
        var relative = Path.GetRelativePath(parent, child);
        return relative == "." ||
            (relative != ".." &&
             !Path.IsPathFullyQualified(relative) &&
             !relative.StartsWith(
                 ".." + Path.DirectorySeparatorChar,
                 StringComparison.Ordinal));
    }
}
