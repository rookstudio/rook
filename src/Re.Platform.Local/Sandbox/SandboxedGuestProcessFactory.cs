using System.Collections.Immutable;
using System.Text;
using Re.Module.Sdk;
using Re.Platform;

namespace Re.Platform.Local.Sandbox;

/// <summary>One prepared confined guest command: the validated launch plan plus the host
/// <see cref="ProcessSessionSpec"/> that starts the release-owned helper with the encoded request
/// on its standard input.</summary>
internal sealed record SandboxedGuestProcess(
    SandboxLaunchPlan Plan,
    ProcessSessionSpec Session);

/// <summary>Fail-closed confined command result. Refusals never accompany a process spec.</summary>
internal sealed record SandboxedGuestProcessResult(
    SandboxedGuestProcess? Process,
    ImmutableArray<SandboxRefusal> Refusals)
{
    internal bool IsAllowed => Process is not null && Refusals.IsEmpty;
}

/// <summary>Builds the host process-session specification for one guest-requested helper command.
/// The command runs through the same release-owned native helper, profile, namespaces, private
/// mount root, Landlock, seccomp, cgroup and rlimit confinement as guest workers, with command
/// mode allowing execution from declared writable state/cache roots inside the sandbox. Host-side
/// path and environment checks are defense in depth; the native helper repeats every rule and
/// refuses (exit 125) without execing anything when a control or path fails.</summary>
internal sealed class SandboxedGuestProcessFactory
{
    /// <summary>Default command-mode ceilings: long-lived helper processes get larger CPU/memory/
    /// pids/scratch/wall-time budgets than one-shot workers while staying bounded.</summary>
    internal static SandboxLimits DefaultLimits { get; } = new(
        MemoryBytes: 4L * 1024 * 1024 * 1024,
        SwapBytes: 0,
        CpuMillicores: 4000,
        Pids: 512,
        ScratchBytes: 1L * 1024 * 1024 * 1024,
        FileDescriptors: 1024,
        OutputBytes: 1024 * 1024,
        WallTime: TimeSpan.FromHours(1));

    private readonly SandboxProfile _profile;
    private readonly SandboxHelperLocator _helperLocator;
    private readonly SandboxGrantCeiling? _grantCeiling;
    private readonly Func<LinuxSandboxHostSnapshot> _captureSnapshot;

    internal SandboxedGuestProcessFactory(
        string releaseRoot,
        SandboxLimits? limits = null,
        SandboxGrantCeiling? grantCeiling = null,
        Func<LinuxSandboxHostSnapshot>? captureSnapshot = null)
        : this(
            new SandboxHelperLocator(releaseRoot),
            limits,
            grantCeiling,
            captureSnapshot)
    {
    }

    private SandboxedGuestProcessFactory(
        SandboxHelperLocator helperLocator,
        SandboxLimits? limits,
        SandboxGrantCeiling? grantCeiling,
        Func<LinuxSandboxHostSnapshot>? captureSnapshot)
    {
        _helperLocator = helperLocator;
        _profile = SandboxProfiles.LinuxX64ManagedV1 with
        {
            Limits = limits ?? DefaultLimits,
        };
        _grantCeiling = grantCeiling;
        _captureSnapshot = captureSnapshot ?? LinuxSandboxHostProbe.Capture;
    }

    /// <summary>Creates the factory for the running launcher release image. The helper is still
    /// resolved only from <c>&lt;release-root&gt;/native/rook-sandbox</c>.</summary>
    internal static SandboxedGuestProcessFactory ForCurrentRelease(
        SandboxLimits? limits = null,
        SandboxGrantCeiling? grantCeiling = null,
        Func<LinuxSandboxHostSnapshot>? captureSnapshot = null) =>
        new(
            SandboxHelperLocator.ForCurrentRelease(),
            limits,
            grantCeiling,
            captureSnapshot);

    internal string ReleaseRoot => _helperLocator.ReleaseRoot;

    /// <summary>Builds the confined process session for one guest module declaration.</summary>
    internal SandboxedGuestProcessResult Build(
        SandboxGuestModule guest,
        ProcessSessionSpec spec)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return Build(
            guest.Grants,
            guest.ResolvedRoots,
            guest.ResolvedWritableRoots,
            guest.HostWritableRoots,
            guest.SnapshotDirectory,
            spec,
            guest.ResolvedAdditionalRoots);
    }

    /// <summary>Builds the confined process session from the host-layer grant declaration and
    /// resolved root maps, without requiring the caller to construct a full guest record.</summary>
    internal SandboxedGuestProcessResult Build(
        ModuleSandboxGrants grants,
        IReadOnlyDictionary<string, string> resolvedRoots,
        IReadOnlyDictionary<string, string> resolvedWritableRoots,
        IReadOnlyList<string>? hostWritableRoots,
        string? snapshotDirectory,
        ProcessSessionSpec spec,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? resolvedAdditionalRoots = null)
    {
        if (resolvedRoots is null || resolvedWritableRoots is null)
            return Refused(new SandboxRefusal(
                SandboxRefusalReason.GrantInvalid,
                "guest resolved roots are missing"));
        var allowedRoots = new List<string>();
        allowedRoots.AddRange(resolvedRoots.Values);
        if (resolvedAdditionalRoots is not null)
        {
            foreach (var roots in resolvedAdditionalRoots.Values)
            {
                if (roots is not null)
                    allowedRoots.AddRange(roots);
            }
        }
        allowedRoots.AddRange(resolvedWritableRoots.Values);
        if (hostWritableRoots is not null)
            allowedRoots.AddRange(hostWritableRoots);
        return BuildInternal(
            spec,
            allowedRoots,
            extraReadOnlyRoots: null,
            hostWritableRoots,
            snapshotDirectory,
            useGrantPlanner: true,
            grants,
            resolvedRoots,
            resolvedWritableRoots,
            resolvedAdditionalRoots);
    }

    /// <summary>Builds the confined process session for callers that already hold validated
    /// guest read and writable root lists.</summary>
    internal SandboxedGuestProcessResult BuildFromRoots(
        IReadOnlyList<string>? allowedReadRoots,
        IReadOnlyList<string>? allowedWritableRoots,
        ProcessSessionSpec spec)
    {
        var allowedRoots = new List<string>();
        if (allowedReadRoots is not null)
            allowedRoots.AddRange(allowedReadRoots);
        if (allowedWritableRoots is not null)
            allowedRoots.AddRange(allowedWritableRoots);
        return BuildInternal(
            spec,
            allowedRoots,
            allowedReadRoots,
            allowedWritableRoots,
            snapshotDirectory: null,
            useGrantPlanner: false,
            grants: null,
            resolvedRoots: null,
            resolvedWritableRoots: null,
            resolvedAdditionalRoots: null);
    }

    private SandboxedGuestProcessResult BuildInternal(
        ProcessSessionSpec? guestSpec,
        IReadOnlyList<string> allowedRoots,
        IReadOnlyList<string>? extraReadOnlyRoots,
        IReadOnlyList<string>? writableRoots,
        string? snapshotDirectory,
        bool useGrantPlanner,
        ModuleSandboxGrants? grants,
        IReadOnlyDictionary<string, string>? resolvedRoots,
        IReadOnlyDictionary<string, string>? resolvedWritableRoots,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? resolvedAdditionalRoots)
    {
        var profileRefusals = SandboxProfileValidator.Validate(_profile);
        if (!profileRefusals.IsEmpty)
            return new SandboxedGuestProcessResult(null, profileRefusals);

        var helper = _helperLocator.Locate();
        if (!helper.IsFound || helper.Helper is null)
            return new SandboxedGuestProcessResult(
                null,
                helper.Refusals.IsDefaultOrEmpty
                    ? ImmutableArray.Create(new SandboxRefusal(
                        SandboxRefusalReason.HelperMissing,
                        "helper is unavailable"))
                    : helper.Refusals);

        if (guestSpec is null)
            return Refused(new SandboxRefusal(
                SandboxRefusalReason.PlanInvalid,
                "process session spec is missing"));

        var runtimeRoot = ResolveRuntimeRoot();
        var specRefusals = ImmutableArray.CreateBuilder<SandboxRefusal>();
        ValidatePaths(
            guestSpec,
            allowedRoots,
            out var executable,
            out var workingDirectory,
            specRefusals);
        var arguments = ValidateArguments(guestSpec.Arguments, specRefusals);
        var environment = SandboxCommandEnvironment.BuildForGuest(
            guestSpec.Environment,
            runtimeRoot,
            out var environmentRefusals);
        specRefusals.AddRange(environmentRefusals);
        if (specRefusals.Count > 0)
            return new SandboxedGuestProcessResult(null, specRefusals.ToImmutable());

        var readOnlyRoots = BuildReadOnlyRoots(runtimeRoot, snapshotDirectory, extraReadOnlyRoots);
        var launchRequest = new SandboxLaunchRequest(
            executable,
            runtimeRoot,
            readOnlyRoots,
            environment)
        {
            WritableRoots = BuildWritableRoots(writableRoots),
            Mode = SandboxLaunchMode.Command,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
        };

        var snapshot = _captureSnapshot();
        var planned = useGrantPlanner
            ? SandboxGrantPlanner.Plan(
                _profile,
                launchRequest,
                grants!,
                resolvedRoots!,
                _grantCeiling,
                snapshot,
                resolvedWritableRoots,
                resolvedAdditionalRoots)
            : LinuxSandboxPlanner.Plan(_profile, launchRequest, snapshot);
        if (!planned.IsAllowed || planned.Plan is null)
        {
            return new SandboxedGuestProcessResult(
                null,
                planned.Refusals.IsDefaultOrEmpty
                    ? ImmutableArray.Create(new SandboxRefusal(
                        SandboxRefusalReason.PlanUnavailable,
                        "command launch plan is unavailable"))
                    : planned.Refusals);
        }

        var plan = planned.Plan;
        var bounds = SandboxHelperProtocol.ValidateBounds(plan);
        if (!bounds.IsEmpty)
            return new SandboxedGuestProcessResult(null, bounds);

        if (!SandboxHelperProtocol.TryResolveCgroupParent(plan, out var cgroupParent))
            return Refused(new SandboxRefusal(
                SandboxRefusalReason.CgroupV2Unavailable,
                "delegated cgroup v2 path is unavailable"));

        var requestBytes = SandboxHelperProtocol.EncodeRequest(plan, cgroupParent);
        if (requestBytes.Length > SandboxHelperProtocol.MaximumRequestBytes)
            return Refused(new SandboxRefusal(
                SandboxRefusalReason.PlanInvalid,
                "encoded command request exceeds the helper bound"));

        var censor = guestSpec.Censor is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(guestSpec.Censor, StringComparer.Ordinal);
        var session = new ProcessSessionSpec(
            helper.Helper.Path,
            Array.Empty<string>(),
            _helperLocator.ReleaseRoot,
            new Dictionary<string, string>(StringComparer.Ordinal))
        {
            Censor = censor,
            ScrubSensitiveEnvironment = true,
            StandardInput = Encoding.UTF8.GetString(requestBytes),
        };
        return new SandboxedGuestProcessResult(
            new SandboxedGuestProcess(plan, session),
            ImmutableArray<SandboxRefusal>.Empty);
    }

    private string ResolveRuntimeRoot()
    {
        var moduleWorker = Path.Combine(
            _helperLocator.ReleaseRoot,
            LinuxSandboxWorkerHost.ModuleWorkerRelativeDirectory);
        if (Directory.Exists(moduleWorker))
            return moduleWorker;
        var worker = Path.Combine(
            _helperLocator.ReleaseRoot,
            LinuxSandboxWorkerHost.WorkerRelativeDirectory);
        if (Directory.Exists(worker))
            return worker;
        return moduleWorker;
    }

    private ImmutableArray<string> BuildReadOnlyRoots(
        string runtimeRoot,
        string? snapshotDirectory,
        IReadOnlyList<string>? extraReadOnlyRoots)
    {
        var roots = new List<string>();
        AddRoot(roots, runtimeRoot);
        if (!string.IsNullOrWhiteSpace(snapshotDirectory) &&
            !PathsOverlap(runtimeRoot, snapshotDirectory))
        {
            AddRoot(roots, snapshotDirectory);
        }

        if (OperatingSystem.IsLinux() &&
            Directory.Exists("/usr") &&
            !PathsOverlap(runtimeRoot, "/usr") &&
            (string.IsNullOrWhiteSpace(snapshotDirectory) ||
             !PathsOverlap(snapshotDirectory, "/usr")))
        {
            AddRoot(roots, "/usr");
        }

        if (extraReadOnlyRoots is not null)
        {
            foreach (var root in extraReadOnlyRoots)
            {
                if (!string.IsNullOrWhiteSpace(root))
                    AddRoot(roots, root);
            }
        }

        return [.. roots];
    }

    private static ImmutableArray<string> BuildWritableRoots(
        IReadOnlyList<string>? writableRoots)
    {
        var roots = new List<string>();
        if (writableRoots is not null)
        {
            foreach (var root in writableRoots)
            {
                if (!string.IsNullOrWhiteSpace(root))
                    AddRoot(roots, root);
            }
        }

        return [.. roots];
    }

    private static void AddRoot(List<string> roots, string root)
    {
        if (!roots.Contains(root, StringComparer.Ordinal))
            roots.Add(root);
    }

    private static bool PathsOverlap(string left, string right)
    {
        if (!LinuxSandboxPlanner.TryNormalizeAbsolute(left, out var normalizedLeft) ||
            !LinuxSandboxPlanner.TryNormalizeAbsolute(right, out var normalizedRight))
            return string.Equals(left, right, StringComparison.Ordinal);
        return LinuxSandboxPlanner.IsSameOrWithin(normalizedLeft, normalizedRight) ||
            LinuxSandboxPlanner.IsSameOrWithin(normalizedRight, normalizedLeft);
    }

    private static void ValidatePaths(
        ProcessSessionSpec spec,
        IReadOnlyList<string> allowedRoots,
        out string executable,
        out string workingDirectory,
        ImmutableArray<SandboxRefusal>.Builder refusals)
    {
        executable = string.Empty;
        workingDirectory = string.Empty;
        var normalizedAllowed = new List<string>();
        foreach (var root in allowedRoots)
        {
            if (LinuxSandboxPlanner.TryNormalizeAbsolute(root, out var normalized) &&
                !normalizedAllowed.Contains(normalized, StringComparer.Ordinal))
            {
                normalizedAllowed.Add(normalized);
            }
        }

        if (!LinuxSandboxPlanner.TryValidateExecutable(
                spec.Executable,
                out executable,
                out var executableDetail))
        {
            refusals.Add(new(
                SandboxRefusalReason.ExecutableInvalid,
                executableDetail));
            return;
        }

        var validatedExecutable = executable;
        if (!normalizedAllowed.Exists(root =>
                LinuxSandboxPlanner.IsSameOrWithin(root, validatedExecutable)))
        {
            refusals.Add(new(
                SandboxRefusalReason.ExecutableInvalid,
                "executable must be inside a granted guest root"));
            return;
        }

        var requestedWorkingDirectory = string.IsNullOrWhiteSpace(spec.WorkingDirectory)
            ? Path.GetDirectoryName(validatedExecutable) ?? string.Empty
            : spec.WorkingDirectory;
        if (!LinuxSandboxPlanner.TryValidateRoot(
                requestedWorkingDirectory,
                out var validatedWorkingDirectory,
                out var workingDirectoryDetail,
                "working directory"))
        {
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                $"working directory {workingDirectoryDetail}"));
            return;
        }

        workingDirectory = validatedWorkingDirectory;
        if (!normalizedAllowed.Exists(root =>
                LinuxSandboxPlanner.IsSameOrWithin(root, validatedWorkingDirectory)))
        {
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                "working directory must be inside a granted guest root"));
        }
    }

    private static ImmutableArray<string> ValidateArguments(
        IReadOnlyList<string>? arguments,
        ImmutableArray<SandboxRefusal>.Builder refusals)
    {
        if (arguments is null)
        {
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                "command arguments are missing"));
            return ImmutableArray<string>.Empty;
        }

        if (arguments.Count > SandboxHelperProtocol.MaximumArgumentCount)
        {
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                "command argument count is out of range"));
            return ImmutableArray<string>.Empty;
        }

        var result = ImmutableArray.CreateBuilder<string>(arguments.Count);
        foreach (var argument in arguments)
        {
            if (argument is null ||
                Encoding.UTF8.GetByteCount(argument) >
                SandboxHelperProtocol.MaximumArgumentLength ||
                argument.Any(character => character < ' ' || character == '\x7f'))
            {
                refusals.Add(new(
                    SandboxRefusalReason.PlanInvalid,
                    "command argument is invalid"));
                continue;
            }

            result.Add(argument);
        }

        return result.ToImmutable();
    }

    private static SandboxedGuestProcessResult Refused(SandboxRefusal refusal) =>
        new(null, ImmutableArray.Create(refusal));
}
