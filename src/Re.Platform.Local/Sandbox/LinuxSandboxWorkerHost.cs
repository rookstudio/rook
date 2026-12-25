using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Host.Sandbox;

namespace Re.Platform.Local.Sandbox;

/// <summary>Host-owned admission of one closed worker-fixture dispatch. The admission carries the
/// validated launch plan, the release-owned launch request and the request-bound digests; it
/// exists only after the real host controls, profile, helper and worker runtime were observed.</summary>
internal sealed record SandboxWorkerAdmission(
    SandboxModuleDispatchRequest Request,
    SandboxLaunchPlan Plan,
    SandboxLaunchRequest LaunchRequest,
    string WorkerOperation,
    string DescriptorDigest,
    string PlanDigest,
    string InputDigest)
{
    internal Func<SandboxHostCall, CancellationToken, Task<SandboxHostCallReply>>? HostCalls
    {
        get;
        init;
    }
}

/// <summary>Fail-closed admission result. An admitted worker always carries a plan and no
/// refusals; every other outcome carries typed refusals and no plan.</summary>
internal sealed record SandboxWorkerAdmissionResult(
    SandboxWorkerAdmission? Admission,
    ImmutableArray<SandboxRefusal> Refusals)
{
    internal bool IsAllowed => Admission is not null && Refusals.IsEmpty;
}

/// <summary>The platform-owned worker host seam. Production implements it with the real Linux
/// x86-64 probe, planner, helper locator, executor and bridge; tests inject a fake host or a fake
/// channel executor. The host never owns broker authority or trust: the host layer must still
/// pass every admitted invocation through its broker session and durable ledger.</summary>
internal interface ISandboxWorkerHost
{
    SandboxWorkerAdmissionResult Admit(SandboxModuleDispatchRequest request);

    Task<SandboxWorkerBridgeResult> InvokeAsync(
        SandboxWorkerAdmission admission,
        string profileId,
        int profileVersion,
        string descriptorDigest,
        string invocationId,
        string sessionId,
        CancellationToken ct = default);
}

/// <summary>Production Linux x86-64 admission and channel invocation over the release-owned
/// helper and closed <c>Re.Sandbox.Worker</c> bootstrap. It refuses whenever the real host probe,
/// profile, helper location, worker runtime paths, environment or closed operation catalog do not
/// all validate; there is no environment-only override or in-process fallback.</summary>
internal sealed class LinuxSandboxWorkerHost : ISandboxWorkerHost
{
    internal const string SandboxRelativeDirectory = "sandbox";
    internal const string WorkerRelativeDirectory = SandboxRelativeDirectory + "/worker";
    internal const string WorkerExecutableName = "Re.Sandbox.Worker";
    internal const string ModuleWorkerRelativeDirectory = SandboxRelativeDirectory + "/module-worker";
    internal const string ModuleWorkerExecutableName = "Re.Sandbox.ModuleWorker";

    private readonly SandboxProfile _profile;
    private readonly SandboxHelperLocator _helperLocator;
    private readonly Func<LinuxSandboxHostSnapshot> _captureSnapshot;
    private readonly SandboxWorkerBridge _bridge;

    internal LinuxSandboxWorkerHost(
        string releaseRoot,
        Func<LinuxSandboxHostSnapshot>? captureSnapshot = null,
        ISandboxChannelExecutor? executor = null,
        SandboxProfile? profile = null)
    {
        _helperLocator = new SandboxHelperLocator(releaseRoot);
        _profile = profile ?? SandboxProfiles.LinuxX64ManagedV1;
        _captureSnapshot = captureSnapshot ?? LinuxSandboxHostProbe.Capture;
        _bridge = new SandboxWorkerBridge(executor ?? new SandboxExecutor(_helperLocator));
    }

    internal string ReleaseRoot => _helperLocator.ReleaseRoot;

    public SandboxWorkerAdmissionResult Admit(SandboxModuleDispatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var limits = SandboxChannelLimits.Default;
        if (!SandboxFieldValidation.IsField(request.ModuleId, limits.MaxFieldBytes))
            return Refused(new SandboxRefusal(
                SandboxRefusalReason.PlanInvalid,
                "module id is invalid"));
        var guest = request.Guest;
        if (guest is not null)
        {
            if (!string.Equals(guest.ModuleId, request.ModuleId, StringComparison.Ordinal))
            {
                return Refused(new SandboxRefusal(
                    SandboxRefusalReason.PlanInvalid,
                    "guest module identity does not match the dispatch module id"));
            }

            if (!IsGuestOperation(request.Operation))
            {
                return Refused(new SandboxRefusal(
                    SandboxRefusalReason.PlanInvalid,
                    "worker operation is not in the closed guest module catalog: "
                    + "guest.register@1, guest.command@1 or guest.status@1"));
            }
        }
        else if (!SandboxWorkerOperations.TryParse(
                     request.Operation,
                     out _,
                     out _,
                     out var failureDetail))
        {
            return Refused(new SandboxRefusal(
                SandboxRefusalReason.PlanInvalid,
                "worker operation is not in the closed Re.Sandbox.Worker fixture catalog: "
                + failureDetail));
        }

        var profile = _profile;
        if (guest is not null && (request.WaitForSession || request.StagedResponseBytes > 0)
            && ReferenceEquals(profile, SandboxProfiles.LinuxX64ManagedV1))
        {
            // Staged frames carry base64 plus JSON framing. The executor still enforces
            // the ordinary worker time budget outside host calls (downloads, game exit).
            profile = profile with
            {
                Limits = profile.Limits with
                {
                    OutputBytes = profile.Limits.OutputBytes + 2L * request.StagedResponseBytes,
                    WallTime = request.WaitForSession
                        ? TimeSpan.FromHours(24) : TimeSpan.FromMinutes(10),
                },
            };
        }
        var profileRefusals = SandboxProfileValidator.Validate(profile);
        if (!profileRefusals.IsEmpty)
            return new SandboxWorkerAdmissionResult(null, profileRefusals);

        var snapshot = _captureSnapshot();
        var probe = LinuxSandboxProbe.Evaluate(snapshot, profile);
        if (!probe.IsAvailable)
        {
            return new SandboxWorkerAdmissionResult(
                null,
                probe.Refusals.IsDefaultOrEmpty
                    ? ImmutableArray.Create(new SandboxRefusal(
                        SandboxRefusalReason.ControlApplyFailed,
                        "host controls are unavailable"))
                    : probe.Refusals);
        }

        var helper = _helperLocator.Locate();
        if (!helper.IsFound || helper.Helper is null)
        {
            return new SandboxWorkerAdmissionResult(
                null,
                helper.Refusals.IsDefaultOrEmpty
                    ? ImmutableArray.Create(new SandboxRefusal(
                        SandboxRefusalReason.HelperMissing,
                        "helper is unavailable"))
                    : helper.Refusals);
        }

        var launchRequest = guest is null
            ? BuildLaunchRequest()
            : BuildGuestLaunchRequest(guest);
        var planned = guest is null
            ? LinuxSandboxPlanner.Plan(_profile, launchRequest, snapshot)
            : SandboxGrantPlanner.Plan(
                profile,
                launchRequest,
                guest.Grants,
                guest.ResolvedRoots,
                snapshot: snapshot,
                resolvedWritableRoots: guest.ResolvedWritableRoots,
                resolvedAdditionalRoots: guest.ResolvedAdditionalRoots);
        if (!planned.IsAllowed || planned.Plan is null)
        {
            return new SandboxWorkerAdmissionResult(
                null,
                planned.Refusals.IsDefaultOrEmpty
                    ? ImmutableArray.Create(new SandboxRefusal(
                        SandboxRefusalReason.PlanUnavailable,
                        "launch plan is unavailable"))
                    : planned.Refusals);
        }

        var hostCalls = request.HostCalls;
        if (request.HostCallHandler is { } hostCallHandler)
        {
            hostCalls = AdaptHostCallHandler(hostCallHandler);
        }

        var effectiveLaunchRequest = planned.Plan.ReadOnlyRoots.IsDefaultOrEmpty
            && planned.Plan.WritableRoots.IsDefaultOrEmpty
            ? launchRequest
            : launchRequest with
            {
                ReadOnlyRoots = planned.Plan.ReadOnlyRoots,
                WritableRoots = planned.Plan.WritableRoots,
            };
        var admission = new SandboxWorkerAdmission(
            request,
            planned.Plan,
            effectiveLaunchRequest,
            request.Operation,
            SandboxWorkerDigests.ComputeDescriptorDigest(request.ModuleId, request.Operation),
            SandboxWorkerDigests.ComputePlanDigest(planned.Plan, request.Operation),
            SandboxWorkerDigests.ComputeInputDigest(request.ModuleId, request.Operation))
        {
            HostCalls = hostCalls,
        };
        return new SandboxWorkerAdmissionResult(admission, ImmutableArray<SandboxRefusal>.Empty);
    }

    public async Task<SandboxWorkerBridgeResult> InvokeAsync(
        SandboxWorkerAdmission admission,
        string profileId,
        int profileVersion,
        string descriptorDigest,
        string invocationId,
        string sessionId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(admission);
        var limits = SandboxChannelLimits.Default;
        if (!SandboxFieldValidation.IsField(profileId, limits.MaxFieldBytes)
            || !SandboxFieldValidation.IsDigest(descriptorDigest)
            || !SandboxFieldValidation.IsField(invocationId, limits.MaxFieldBytes)
            || !SandboxFieldValidation.IsField(sessionId, limits.MaxFieldBytes)
            || !string.Equals(profileId, admission.Plan.Profile.Id, StringComparison.Ordinal)
            || profileVersion != admission.Plan.Profile.Version
            || !string.Equals(
                descriptorDigest,
                admission.DescriptorDigest,
                StringComparison.Ordinal))
        {
            return new SandboxWorkerBridgeResult(
                SandboxWorkerBridge.TransportFailureKind,
                Code: "protocol.handshake",
                Message: "worker dispatch identity does not match the admitted plan");
        }

        return await _bridge.InvokeAsync(
                admission.Plan,
                admission.LaunchRequest,
                profileId,
                profileVersion,
                descriptorDigest,
                invocationId,
                sessionId,
                admission.WorkerOperation,
                ct,
                admission.HostCalls)
            .ConfigureAwait(false);
    }

    private SandboxLaunchRequest BuildLaunchRequest()
    {
        var runtimeRoot = Path.Combine(
            _helperLocator.ReleaseRoot,
            SandboxRelativeDirectory);
        var executable = Path.Combine(
            _helperLocator.ReleaseRoot,
            WorkerRelativeDirectory,
            WorkerExecutableName);
        var roots = ImmutableArray.CreateBuilder<string>();
        roots.Add(runtimeRoot);
        if (OperatingSystem.IsLinux()
            && Directory.Exists("/usr")
            && !string.Equals(runtimeRoot, "/usr", StringComparison.Ordinal)
            && !runtimeRoot.StartsWith("/usr/", StringComparison.Ordinal))
        {
            roots.Add("/usr");
        }

        return new SandboxLaunchRequest(
            executable,
            runtimeRoot,
            roots.ToImmutable(),
            DotnetDiagnosticsEnvironment.CreateMinimal(runtimeRoot));
    }

    private SandboxLaunchRequest BuildGuestLaunchRequest(SandboxGuestModule guest)
    {
        var runtimeRoot = Path.Combine(
            _helperLocator.ReleaseRoot,
            SandboxRelativeDirectory);
        var executable = Path.Combine(
            _helperLocator.ReleaseRoot,
            ModuleWorkerRelativeDirectory,
            ModuleWorkerExecutableName);
        var roots = ImmutableArray.CreateBuilder<string>();
        roots.Add(runtimeRoot);
        if (!string.IsNullOrWhiteSpace(guest.SnapshotDirectory)
            && !string.Equals(runtimeRoot, guest.SnapshotDirectory, StringComparison.Ordinal)
            && !runtimeRoot.StartsWith(
                guest.SnapshotDirectory + Path.DirectorySeparatorChar,
                StringComparison.Ordinal)
            && !guest.SnapshotDirectory.StartsWith(
                runtimeRoot + Path.DirectorySeparatorChar,
                StringComparison.Ordinal))
        {
            roots.Add(guest.SnapshotDirectory);
        }

        if (OperatingSystem.IsLinux()
            && Directory.Exists("/usr")
            && !string.Equals(runtimeRoot, "/usr", StringComparison.Ordinal)
            && !runtimeRoot.StartsWith("/usr/", StringComparison.Ordinal)
            && !string.Equals(guest.SnapshotDirectory, "/usr", StringComparison.Ordinal)
            && !guest.SnapshotDirectory.StartsWith("/usr/", StringComparison.Ordinal))
        {
            roots.Add("/usr");
        }

        return new SandboxLaunchRequest(
            executable,
            runtimeRoot,
            roots.ToImmutable(),
            DotnetDiagnosticsEnvironment.CreateMinimal(runtimeRoot))
        {
            // State and cache roots enter the plan only through approved storage grants; the
            // bootstrap paths by themselves never grant write access.
            WritableRoots = ImmutableArray<string>.Empty,
        };
    }

    private static bool IsGuestOperation(string operation) =>
        operation is SandboxGuestOperations.Register
            or SandboxGuestOperations.Command
            or SandboxGuestOperations.Status;

    private static Func<SandboxHostCall, CancellationToken, Task<SandboxHostCallReply>>
        AdaptHostCallHandler(SandboxHostCallHandler handler) =>
        async (call, ct) =>
        {
            var outcome = await handler(
                    new SandboxHostCallRequest(call.Operation, call.ResourceId, call.Arguments),
                    ct)
                .ConfigureAwait(false);
            return outcome.Succeeded
                ? SandboxHostCallReply.Success(outcome.Value)
                : SandboxHostCallReply.Failure(
                    string.IsNullOrWhiteSpace(outcome.Code)
                        ? "host.call-failed"
                        : outcome.Code,
                    outcome.Message);
        };

    private static SandboxWorkerAdmissionResult Refused(SandboxRefusal refusal) =>
        new(null, ImmutableArray.Create(refusal));
}

/// <summary>Domain-separated SHA-256 digests binding one closed worker-fixture request. They are
/// host-computed request/plan digests for the closed fixture contract, not signed module package
/// descriptor digests; arbitrary guest-module assembly execution remains unimplemented.</summary>
internal static class SandboxWorkerDigests
{
    private const string DescriptorDomain = "rook.sandbox.worker-descriptor.v1";
    private const string PlanDomain = "rook.sandbox.worker-plan.v1";
    private const string InputDomain = "rook.sandbox.worker-input.v1";

    internal static string ComputeDescriptorDigest(string moduleId, string operation) =>
        ComputePairDigest(DescriptorDomain, moduleId, operation);

    internal static string ComputeInputDigest(string moduleId, string operation) =>
        ComputePairDigest(InputDomain, moduleId, operation);

    internal static string ComputePlanDigest(SandboxLaunchPlan plan, string operation)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("domain", PlanDomain);
            writer.WriteStartObject("profile");
            writer.WriteString("id", plan.Profile.Id);
            writer.WriteNumber("version", plan.Profile.Version);
            writer.WriteNumber("minimumLandlockAbi", plan.Profile.MinimumLandlockAbi);
            writer.WriteStartArray("controllers");
            foreach (var controller in plan.Profile.RequiredCgroupControllers
                         .OrderBy(value => value, StringComparer.Ordinal))
            {
                writer.WriteStringValue(controller);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteStartObject("limits");
            writer.WriteNumber("memoryBytes", plan.Limits.MemoryBytes);
            writer.WriteNumber("swapBytes", plan.Limits.SwapBytes);
            writer.WriteNumber("cpuMillicores", plan.Limits.CpuMillicores);
            writer.WriteNumber("pids", plan.Limits.Pids);
            writer.WriteNumber("scratchBytes", plan.Limits.ScratchBytes);
            writer.WriteNumber("fileDescriptors", plan.Limits.FileDescriptors);
            writer.WriteNumber("outputBytes", plan.Limits.OutputBytes);
            writer.WriteNumber("wallTimeTicks", plan.Limits.WallTime.Ticks);
            writer.WriteEndObject();
            writer.WriteString("executable", plan.Executable);
            writer.WriteString("privateRuntimeRoot", plan.PrivateRuntimeRoot);
            writer.WriteStartArray("readOnlyRoots");
            foreach (var root in plan.ReadOnlyRoots.OrderBy(value => value, StringComparer.Ordinal))
                writer.WriteStringValue(root);
            writer.WriteEndArray();
            writer.WriteStartArray("writableRoots");
            foreach (var root in plan.WritableRoots.OrderBy(value => value, StringComparer.Ordinal))
                writer.WriteStringValue(root);
            writer.WriteEndArray();
            writer.WriteStartObject("environment");
            foreach (var pair in plan.Environment.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                writer.WriteString(pair.Key, pair.Value);
            writer.WriteEndObject();
            writer.WriteString("operation", operation);
            writer.WriteEndObject();
        }

        return Convert.ToHexStringLower(SHA256.HashData(stream.ToArray()));
    }

    private static string ComputePairDigest(
        string domain,
        string moduleId,
        string operation)
    {
        var text = domain + "\n" + moduleId + "\n" + operation;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
