using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Re.Platform.Local.Sandbox;

/// <summary>Launches one fresh confined worker through the release-owned native helper. The
/// executor owns only the process boundary: it validates the plan and request shape, enforces the
/// wall-time deadline and cancellation, kills and reaps the helper/worker tree, and caps output.
/// It never starts the target directly, never composes product store or host module state, and
/// returns a typed <c>sandbox.unavailable</c> refusal when evidence or controls are missing.</summary>
internal sealed class SandboxExecutor
{
    private readonly SandboxHelperLocator _helperLocator;

    internal SandboxExecutor(SandboxHelperLocator helperLocator)
    {
        ArgumentNullException.ThrowIfNull(helperLocator);
        _helperLocator = helperLocator;
    }

    internal SandboxHelperLocator HelperLocator => _helperLocator;

    /// <summary>Propagates a planner refusal unchanged instead of looking for a helper or starting
    /// anything when the plan was not allowed.</summary>
    internal Task<SandboxExecutionResult> ExecuteAsync(
        SandboxPlanResult planResult,
        SandboxLaunchRequest? request,
        CancellationToken ct = default)
    {
        if (planResult is null)
            return Task.FromResult(Refused(
                new SandboxRefusal(
                    SandboxRefusalReason.PlanInvalid,
                    "plan result is null"),
                TimeSpan.Zero));
        if (!planResult.IsAllowed || planResult.Plan is null)
        {
            var refusals = planResult.Refusals.IsDefaultOrEmpty
                ? ImmutableArray.Create(new SandboxRefusal(
                    SandboxRefusalReason.PlanUnavailable,
                    "plan was not allowed"))
                : planResult.Refusals;
            return Task.FromResult(Refused(refusals, TimeSpan.Zero));
        }

        return ExecuteAsync(planResult.Plan, request, ct);
    }

    internal async Task<SandboxExecutionResult> ExecuteAsync(
        SandboxLaunchPlan? plan,
        SandboxLaunchRequest? request,
        CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        if (plan is null)
            return Refused(
                new SandboxRefusal(
                    SandboxRefusalReason.PlanUnavailable,
                    "launch plan is null"),
                stopwatch.Elapsed);
        if (request is null)
            return Refused(
                new SandboxRefusal(
                    SandboxRefusalReason.PlanInvalid,
                    "launch request is null"),
                stopwatch.Elapsed);

        var validation = ValidatePlan(plan, request, out var cgroupParent);
        if (!validation.IsEmpty)
            return Refused(validation, stopwatch.Elapsed);

        var location = _helperLocator.Locate();
        if (!location.IsFound || location.Helper is null)
            return Refused(
                location.Refusals.IsDefaultOrEmpty
                    ? ImmutableArray.Create(new SandboxRefusal(
                        SandboxRefusalReason.HelperMissing,
                        "helper is unavailable"))
                    : location.Refusals,
                stopwatch.Elapsed);
        if (ct.IsCancellationRequested)
            return new SandboxExecutionResult(
                SandboxExecutionStatus.Cancelled,
                null,
                string.Empty,
                string.Empty,
                false,
                false,
                stopwatch.Elapsed,
                ImmutableArray<SandboxRefusal>.Empty);

        var canonicalPlan = plan;
        var requestBytes = SandboxHelperProtocol.EncodeRequest(canonicalPlan, cgroupParent);
        if (requestBytes.Length > SandboxHelperProtocol.MaximumRequestBytes)
        {
            return Refused(
                new SandboxRefusal(
                    SandboxRefusalReason.PlanInvalid,
                    "encoded launch request exceeds the helper bound"),
                stopwatch.Elapsed);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = location.Helper.Path,
            WorkingDirectory = _helperLocator.ReleaseRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // The helper receives no inherited environment. It builds the worker environment from the
        // validated plan alone.
        startInfo.Environment.Clear();

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return Refused(
                    new SandboxRefusal(
                        SandboxRefusalReason.HelperInvalid,
                        "operating system declined to start the helper"),
                    stopwatch.Elapsed);
            }
        }
        catch (Exception exception) when (
            exception is InvalidOperationException
                or Win32Exception
                or IOException
                or UnauthorizedAccessException)
        {
            return Refused(
                new SandboxRefusal(
                    SandboxRefusalReason.HelperInvalid,
                    "helper could not be started"),
                stopwatch.Elapsed);
        }

        var outputLimit = checked((int)canonicalPlan.Limits.OutputBytes);
        var stdoutTask = ReadBoundedAsync(process.StandardOutput.BaseStream, outputLimit);
        var stderrTask = ReadBoundedAsync(process.StandardError.BaseStream, outputLimit);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(canonicalPlan.Limits.WallTime);
        var cancelled = false;
        var timedOut = false;
        try
        {
            try
            {
                await process.StandardInput.BaseStream
                    .WriteAsync(requestBytes.AsMemory(), linked.Token)
                    .ConfigureAwait(false);
                await process.StandardInput.BaseStream
                    .FlushAsync(linked.Token)
                    .ConfigureAwait(false);
            }
            catch (IOException)
            {
                // The helper may refuse and exit before consuming the full request; the exit code
                // and typed refusal line remain authoritative.
                if (linked.IsCancellationRequested)
                    throw new OperationCanceledException(linked.Token);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                try
                {
                    process.StandardInput.Close();
                }
                catch (Exception exception) when (
                    exception is IOException or ObjectDisposedException or InvalidOperationException)
                {
                }
            }

            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (ct.IsCancellationRequested)
                cancelled = true;
            else
                timedOut = true;
            TryKillTree(process);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        var exitCode = process.ExitCode;

        if (cancelled)
        {
            return new SandboxExecutionResult(
                SandboxExecutionStatus.Cancelled,
                null,
                stdout.Value,
                stderr.Value,
                stdout.Truncated,
                stderr.Truncated,
                stopwatch.Elapsed,
                ImmutableArray<SandboxRefusal>.Empty);
        }

        if (timedOut)
        {
            return new SandboxExecutionResult(
                SandboxExecutionStatus.TimedOut,
                null,
                stdout.Value,
                stderr.Value,
                stdout.Truncated,
                stderr.Truncated,
                stopwatch.Elapsed,
                ImmutableArray<SandboxRefusal>.Empty);
        }

        if (exitCode == SandboxHelperProtocol.RefusalExitCode)
        {
            var refusals = SandboxHelperProtocol.ParseRefusal(stderr.Value);
            return new SandboxExecutionResult(
                SandboxExecutionStatus.Refused,
                null,
                stdout.Value,
                stderr.Value,
                stdout.Truncated,
                stderr.Truncated,
                stopwatch.Elapsed,
                refusals);
        }

        return new SandboxExecutionResult(
            SandboxExecutionStatus.Exited,
            exitCode,
            stdout.Value,
            stderr.Value,
            stdout.Truncated,
            stderr.Truncated,
            stopwatch.Elapsed,
            ImmutableArray<SandboxRefusal>.Empty);
    }

    private ImmutableArray<SandboxRefusal> ValidatePlan(
        SandboxLaunchPlan plan,
        SandboxLaunchRequest request,
        out string cgroupParent)
    {
        cgroupParent = string.Empty;
        var refusals = ImmutableArray.CreateBuilder<SandboxRefusal>();
        if (plan.Probe is null)
        {
            refusals.Add(new(
                SandboxRefusalReason.PlanUnavailable,
                "plan has no probe evidence"));
            return refusals.ToImmutable();
        }

        if (!plan.Probe.IsAvailable)
        {
            if (plan.Probe.Refusals.IsDefaultOrEmpty)
                refusals.Add(new(
                    SandboxRefusalReason.PlanUnavailable,
                    "plan probe is unavailable"));
            else
                refusals.AddRange(plan.Probe.Refusals);
            return refusals.ToImmutable();
        }

        if (plan.Probe.Snapshot is null)
        {
            refusals.Add(new(
                SandboxRefusalReason.PlanUnavailable,
                "plan probe snapshot is null"));
            return refusals.ToImmutable();
        }

        // Re-run the pure planner against the probe snapshot captured in the plan. This checks the
        // supplied launch request, path/environment rules and control evidence without recapturing
        // real host state or starting anything.
        var revalidated = LinuxSandboxPlanner.Plan(
            plan.Profile,
            request,
            plan.Probe.Snapshot);
        if (!revalidated.IsAllowed || revalidated.Plan is null)
        {
            if (revalidated.Refusals.IsDefaultOrEmpty)
                refusals.Add(new(
                    SandboxRefusalReason.PlanInvalid,
                    "launch request did not validate against the plan"));
            else
                refusals.AddRange(revalidated.Refusals);
            return refusals.ToImmutable();
        }

        var canonical = revalidated.Plan;
        if (!MatchesPlan(plan, canonical))
        {
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                "plan does not match the validated launch request"));
            return refusals.ToImmutable();
        }

        var bounds = SandboxHelperProtocol.ValidateBounds(canonical);
        if (!bounds.IsEmpty)
        {
            refusals.AddRange(bounds);
            return refusals.ToImmutable();
        }

        var snapshot = canonical.Probe.Snapshot;
        if (!snapshot.CgroupV2.UnifiedV2 ||
            snapshot.CgroupV2.CurrentPath is not { } currentPath ||
            !LinuxSandboxProbe.TryParseCgroupV2Path(
                "0::" + currentPath + "\n",
                out var parsed) ||
            !string.Equals(parsed, currentPath, StringComparison.Ordinal))
        {
            refusals.Add(new(
                SandboxRefusalReason.CgroupV2Unavailable,
                "delegated cgroup v2 path is unavailable"));
            return refusals.ToImmutable();
        }

        cgroupParent = string.Equals(currentPath, "/", StringComparison.Ordinal)
            ? LinuxSandboxHostProbe.CgroupV2MountPath
            : LinuxSandboxHostProbe.CgroupV2MountPath + currentPath;
        if (!SandboxHelperProtocol.IsValidCgroupParent(cgroupParent))
        {
            refusals.Add(new(
                SandboxRefusalReason.CgroupV2Unavailable,
                "delegated cgroup v2 path is not safe"));
            return refusals.ToImmutable();
        }

        return refusals.ToImmutable();
    }

    private static bool MatchesPlan(SandboxLaunchPlan supplied, SandboxLaunchPlan canonical)
    {
        if (supplied.Profile is null || canonical.Profile is null ||
            supplied.Limits is null || canonical.Limits is null)
            return false;
        if (!string.Equals(supplied.Profile.Id, canonical.Profile.Id, StringComparison.Ordinal) ||
            supplied.Profile.Version != canonical.Profile.Version ||
            supplied.Profile.MinimumLandlockAbi != canonical.Profile.MinimumLandlockAbi ||
            !SequenceEqual(
                supplied.Profile.RequiredCgroupControllers,
                canonical.Profile.RequiredCgroupControllers) ||
            !Equals(supplied.Limits, canonical.Limits) ||
            !string.Equals(supplied.Executable, canonical.Executable, StringComparison.Ordinal) ||
            !string.Equals(
                supplied.PrivateRuntimeRoot,
                canonical.PrivateRuntimeRoot,
                StringComparison.Ordinal) ||
            !SequenceEqual(supplied.ReadOnlyRoots, canonical.ReadOnlyRoots) ||
            !EnvironmentEqual(supplied.Environment, canonical.Environment))
            return false;
        return supplied.Probe.IsAvailable && canonical.Probe.IsAvailable;
    }

    private static bool SequenceEqual(
        ImmutableArray<string> left,
        ImmutableArray<string> right)
    {
        if (left.IsDefault || right.IsDefault)
            return left.IsDefault && right.IsDefault;
        if (left.Length != right.Length)
            return false;
        for (var index = 0; index < left.Length; index++)
        {
            if (!string.Equals(left[index], right[index], StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static bool EnvironmentEqual(
        ImmutableDictionary<string, string>? left,
        ImmutableDictionary<string, string>? right)
    {
        if (left is null || right is null)
            return left is null && right is null;
        if (left.Count != right.Count)
            return false;
        foreach (var (key, value) in left)
        {
            if (!right.TryGetValue(key, out var other) ||
                !string.Equals(value, other, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static async Task<BoundedOutput> ReadBoundedAsync(Stream stream, int limit)
    {
        var buffer = new byte[4096];
        using var retained = new MemoryStream(Math.Min(limit, 4096));
        var truncated = false;
        while (true)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
            }
            catch (IOException)
            {
                break;
            }

            if (read == 0)
                break;
            var space = limit - checked((int)retained.Length);
            if (space > 0)
                retained.Write(buffer, 0, Math.Min(space, read));
            if (read > space)
                truncated = true;
        }

        return new BoundedOutput(
            Encoding.UTF8.GetString(retained.ToArray()),
            truncated);
    }

    private static void TryKillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill();
            }
            catch (Exception exception) when (
                exception is InvalidOperationException or Win32Exception or NotSupportedException)
            {
            }
        }
        catch (NotSupportedException)
        {
        }
    }

    private static SandboxExecutionResult Refused(
        SandboxRefusal refusal,
        TimeSpan duration) =>
        Refused(ImmutableArray.Create(refusal), duration);

    private static SandboxExecutionResult Refused(
        ImmutableArray<SandboxRefusal> refusals,
        TimeSpan duration) =>
        new(
            SandboxExecutionStatus.Refused,
            null,
            string.Empty,
            string.Empty,
            false,
            false,
            duration,
            refusals);

    private sealed record BoundedOutput(string Value, bool Truncated);
}
