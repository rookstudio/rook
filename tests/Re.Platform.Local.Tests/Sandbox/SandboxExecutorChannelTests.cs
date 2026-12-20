using System.Diagnostics;
using System.Runtime.InteropServices;
using Re.Host.Sandbox;
using Re.Platform.Local.Sandbox;

namespace Re.Platform.Local.Tests.Sandbox;

public sealed class SandboxExecutorChannelTests
{
    private static readonly SandboxProfile Profile = SandboxProfiles.LinuxX64ManagedV1;
    private static readonly SandboxHandshake Handshake = new(
        "linux-x64-managed",
        1,
        new string('a', 64),
        "inv-1",
        "ses-1");

    [Fact]
    public async Task ChannelRoundTripsThroughHelperWritingRequestThenFrames()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var fixture = new SandboxFixture();
        var frames = await WriteFramesAsync(
            fixture,
            SandboxFrames.Ready(Handshake, 1),
            SandboxFrames.Result(Handshake.InvocationId, 1, "ok", 2));
        fixture.WriteHelper(
            "while IFS= read -r line; do\n"
            + "  case \"$line\" in cgroup-parent*) break;; esac\n"
            + "done\n"
            + $"cat '{Escape(frames)}'\n"
            + "cat >/dev/null\n");
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));

        var result = await executor.ExecuteChannelAsync(
            Plan(fixture),
            fixture.Request(),
            Handshake,
            "worker.metadata@1");

        Assert.Equal(SandboxExecutionStatus.Exited, result.Status);
        Assert.True(result.IsSuccess, result.ProtocolError?.Code);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("ok", result.ResultValue);
        Assert.Null(result.ProtocolError);
        Assert.Empty(result.Refusals);
        Assert.False(File.Exists(fixture.TargetMarker));
    }

    [Fact]
    public async Task ChannelReturnsTypedUnavailableForMissingHelperAndHelperRefusal()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var fixture = new SandboxFixture();
        var missing = new SandboxExecutor(
            new SandboxHelperLocator(Path.Combine(fixture.Root, "no-release")));
        var missingResult = await missing.ExecuteChannelAsync(
            Plan(fixture),
            fixture.Request(),
            Handshake,
            "worker.metadata@1");
        Assert.Equal(SandboxExecutionStatus.Refused, missingResult.Status);
        Assert.Contains(missingResult.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.HelperMissing &&
            refusal.Code == SandboxRefusals.Unavailable);

        fixture.WriteHelper(
            "printf 'rook-sandbox-refusal sandbox.unavailable landlock_abi_unsupported observed ABI 3\\n' >&2\n"
            + "exit 125\n");
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));
        var refused = await executor.ExecuteChannelAsync(
            Plan(fixture),
            fixture.Request(),
            Handshake,
            "worker.metadata@1");
        Assert.Equal(SandboxExecutionStatus.Refused, refused.Status);
        Assert.Null(refused.Terminal);
        Assert.Null(refused.ProtocolError);
        var refusal = Assert.Single(refused.Refusals);
        Assert.Equal(SandboxRefusalReason.LandlockAbiUnsupported, refusal.Reason);
        Assert.Equal(SandboxRefusals.Unavailable, refusal.Code);
        Assert.False(refused.IsSuccess);
    }

    [Fact]
    public async Task ChannelRejectsMalformedTrailingAndOversizedFramesWithTypedProtocolRefusals()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var fixture = new SandboxFixture();
        var malformedPath = Path.Combine(fixture.Root, "malformed.bin");
        File.WriteAllBytes(malformedPath, [0, 0, 0, 4, (byte)'n', (byte)'o', (byte)'p', (byte)'e']);
        fixture.WriteHelper($"cat '{Escape(malformedPath)}'\ncat >/dev/null\n");
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));
        var malformed = await executor.ExecuteChannelAsync(
            Plan(fixture),
            fixture.Request(),
            Handshake,
            "worker.metadata@1");
        Assert.Equal(SandboxExecutionStatus.Refused, malformed.Status);
        Assert.NotNull(malformed.ProtocolError);
        Assert.Equal(SandboxRefusalCodes.ProtocolInvalid, malformed.ProtocolError!.Code);
        Assert.Contains(malformed.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.HelperProtocolInvalid &&
            refusal.Code == SandboxRefusals.Unavailable);

        var trailingFrames = await WriteFramesAsync(
            fixture,
            SandboxFrames.Ready(Handshake, 1),
            SandboxFrames.Result(Handshake.InvocationId, 1, "ok", 2),
            SandboxFrames.Result(Handshake.InvocationId, 1, "late", 3));
        fixture.WriteHelper($"cat '{Escape(trailingFrames)}'\ncat >/dev/null\n");
        var trailing = await executor.ExecuteChannelAsync(
            Plan(fixture),
            fixture.Request(),
            Handshake,
            "worker.metadata@1");
        Assert.Equal(SandboxExecutionStatus.Refused, trailing.Status);
        Assert.NotNull(trailing.ProtocolError);
        Assert.Equal(SandboxRefusalCodes.ProtocolTerminal, trailing.ProtocolError!.Code);

        var readyBytes = await EncodeFramesAsync(SandboxFrames.Ready(Handshake, 1));
        var boundedFrames = await WriteFramesAsync(
            fixture,
            SandboxFrames.Ready(Handshake, 1),
            SandboxFrames.Result(Handshake.InvocationId, 1, new string('x', 200), 2));
        fixture.WriteHelper($"cat '{Escape(boundedFrames)}'\ncat >/dev/null\n");
        var boundedProfile = Profile with
        {
            Limits = Profile.Limits with { OutputBytes = readyBytes.Length + 10 },
        };
        var bounded = await executor.ExecuteChannelAsync(
            Plan(fixture, boundedProfile),
            fixture.Request(),
            Handshake,
            "worker.metadata@1");
        Assert.Equal(SandboxExecutionStatus.Refused, bounded.Status);
        Assert.NotNull(bounded.ProtocolError);
        Assert.Equal(SandboxRefusalCodes.ProtocolFrameTooLarge, bounded.ProtocolError!.Code);
    }

    [Fact]
    public async Task ChannelTimeoutAndCancellationKillAndReapTheHelperTree()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var fixture = new SandboxFixture();
        var pidFile = Path.Combine(fixture.Root, "child.pid");
        var profile = Profile with
        {
            Limits = Profile.Limits with { WallTime = TimeSpan.FromSeconds(1) },
        };
        fixture.WriteHelper(
            "while IFS= read -r line; do\n"
            + "  case \"$line\" in cgroup-parent*) break;; esac\n"
            + "done\n"
            + $"sleep 30 & echo $! > '{Escape(pidFile)}'\n"
            + "wait\n");
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));
        var timedOut = await executor.ExecuteChannelAsync(
            Plan(fixture, profile),
            fixture.Request(),
            Handshake,
            "worker.metadata@1");
        Assert.Equal(SandboxExecutionStatus.TimedOut, timedOut.Status);
        Assert.Null(timedOut.Terminal);
        Assert.False(timedOut.IsSuccess);
        Assert.True(File.Exists(pidFile));
        Assert.True(WaitForProcessExit(int.Parse(File.ReadAllText(pidFile).Trim())));

        using var second = new SandboxFixture();
        var startedMarker = Path.Combine(second.Root, "started");
        var cancelPidFile = Path.Combine(second.Root, "cancel.pid");
        second.WriteHelper(
            "while IFS= read -r line; do\n"
            + "  case \"$line\" in cgroup-parent*) break;; esac\n"
            + "done\n"
            + $"printf x > '{Escape(startedMarker)}'\n"
            + $"sleep 30 & echo $! > '{Escape(cancelPidFile)}'\n"
            + "wait\n");
        var executor2 = new SandboxExecutor(new SandboxHelperLocator(second.HelperReleaseRoot));
        using var cts = new CancellationTokenSource();
        var task = executor2.ExecuteChannelAsync(
            Plan(second),
            second.Request(),
            Handshake,
            "worker.metadata@1",
            cts.Token);
        Assert.True(WaitForFile(startedMarker, TimeSpan.FromSeconds(5)));
        cts.Cancel();
        var cancelled = await task;
        Assert.Equal(SandboxExecutionStatus.Cancelled, cancelled.Status);
        Assert.Null(cancelled.Terminal);
        Assert.False(cancelled.IsSuccess);
        Assert.Empty(cancelled.Refusals);
        Assert.True(WaitForProcessExit(int.Parse(File.ReadAllText(cancelPidFile).Trim())));
        Assert.False(File.Exists(second.TargetMarker));
    }

    [Fact]
    public async Task RealHelperFailsClosedWithTypedCgroupUnavailableOutsideDelegation()
    {
        if (!OperatingSystem.IsLinux() ||
            RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return;
        using var fixture = new SandboxFixture();
        var realPlan = LinuxSandboxPlanner.Plan(Profile, fixture.Request());
        if (!realPlan.IsAllowed)
        {
            Assert.Null(realPlan.Plan);
            Assert.NotEmpty(realPlan.Refusals);
            Assert.All(realPlan.Refusals, refusal =>
                Assert.Equal(SandboxRefusals.Unavailable, refusal.Code));
        }

        var realHelper = FindRealHelper();
        if (realHelper is null || IsStaleHelper(realHelper))
            return;
        var helperPath = Path.Combine(fixture.HelperReleaseRoot, "native", "rook-sandbox");
        File.Copy(realHelper, helperPath, overwrite: true);
        File.SetUnixFileMode(
            helperPath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        var baseline = SandboxTestSupport.AvailableSnapshot();
        var snapshot = baseline with
        {
            CgroupV2 = baseline.CgroupV2 with
            {
                CurrentPath = "/user.slice/rook-sandbox-" + Guid.NewGuid().ToString("N"),
            },
        };
        var planned = LinuxSandboxPlanner.Plan(Profile, fixture.Request(), snapshot);
        Assert.True(planned.IsAllowed);
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));

        var result = await executor.ExecuteChannelAsync(
            planned.Plan,
            fixture.Request(),
            Handshake,
            "worker.metadata@1");

        Assert.Equal(SandboxExecutionStatus.Refused, result.Status);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Terminal);
        Assert.NotEmpty(result.Refusals);
        Assert.All(result.Refusals, refusal =>
            Assert.Equal(SandboxRefusals.Unavailable, refusal.Code));
        Assert.False(File.Exists(fixture.TargetMarker));
    }

    [Fact]
    public async Task WorkerBridgeMapsConfinedChannelResultAndTypedTransportFailures()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var fixture = new SandboxFixture();
        var frames = await WriteFramesAsync(
            fixture,
            SandboxFrames.Ready(Handshake, 1),
            SandboxFrames.Result(Handshake.InvocationId, 1, "ok", 2));
        fixture.WriteHelper(
            "while IFS= read -r line; do\n"
            + "  case \"$line\" in cgroup-parent*) break;; esac\n"
            + "done\n"
            + $"cat '{Escape(frames)}'\n"
            + "cat >/dev/null\n");
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));
        var bridge = new SandboxWorkerBridge(executor);

        var result = await bridge.InvokeAsync(
            Plan(fixture),
            fixture.Request(),
            Handshake.ProfileId,
            Handshake.ProfileVersion,
            Handshake.DescriptorDigest,
            Handshake.InvocationId,
            Handshake.SessionId,
            "worker.metadata@1");

        Assert.Equal(SandboxWorkerBridge.ResultKind, result.Kind);
        Assert.Equal("ok", result.Value);
        Assert.Null(result.Code);

        var malformedPath = Path.Combine(fixture.Root, "malformed-bridge.bin");
        File.WriteAllBytes(malformedPath, [0, 0, 0, 4, (byte)'n', (byte)'o', (byte)'p', (byte)'e']);
        fixture.WriteHelper($"cat '{Escape(malformedPath)}'\ncat >/dev/null\n");
        var malformed = await bridge.InvokeAsync(
            Plan(fixture),
            fixture.Request(),
            Handshake.ProfileId,
            Handshake.ProfileVersion,
            Handshake.DescriptorDigest,
            Handshake.InvocationId,
            Handshake.SessionId,
            "worker.metadata@1");
        Assert.Equal(SandboxWorkerBridge.TransportFailureKind, malformed.Kind);
        Assert.Equal(SandboxRefusalCodes.ProtocolInvalid, malformed.Code);

        var missing = new SandboxWorkerBridge(new SandboxExecutor(
            new SandboxHelperLocator(Path.Combine(fixture.Root, "missing-release"))));
        var unavailable = await missing.InvokeAsync(
            Plan(fixture),
            fixture.Request(),
            Handshake.ProfileId,
            Handshake.ProfileVersion,
            Handshake.DescriptorDigest,
            Handshake.InvocationId,
            Handshake.SessionId,
            "worker.metadata@1");
        Assert.Equal(SandboxWorkerBridge.TransportFailureKind, unavailable.Kind);
        Assert.Equal(SandboxRefusals.Unavailable, unavailable.Code);
        Assert.False(File.Exists(fixture.TargetMarker));
    }

    [Fact]
    public async Task ChannelDispatchesGuestHostCallsSequentiallyAndWritesNumberedResponses()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var fixture = new SandboxFixture();
        var frames = await WriteFramesAsync(
            fixture,
            SandboxFrames.Ready(Handshake, 1),
            SandboxFrames.Request(
                Handshake.InvocationId,
                1,
                "host.read",
                "res-1",
                "arg-1",
                2),
            SandboxFrames.Request(
                Handshake.InvocationId,
                2,
                "host.write",
                null,
                "arg-2",
                3),
            SandboxFrames.Result(Handshake.InvocationId, 1, "done", 4));
        var capturePath = Path.Combine(fixture.Root, "host-frames.bin");
        fixture.WriteHelper(
            "while IFS= read -r line; do\n"
            + "  case \"$line\" in cgroup-parent*) break;; esac\n"
            + "done\n"
            + $"cat '{Escape(frames)}'\n"
            + $"cat > '{Escape(capturePath)}'\n");
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));
        var calls = new List<SandboxHostCall>();
        var result = await executor.ExecuteChannelWithCallsAsync(
            Plan(fixture),
            fixture.Request(),
            Handshake,
            "worker.hostcalls@1",
            async (call, ct) =>
            {
                calls.Add(call);
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
                return calls.Count == 1
                    ? SandboxHostCallReply.Success("first")
                    : SandboxHostCallReply.Failure("host.denied", "no");
            });

        Assert.Equal(SandboxExecutionStatus.Exited, result.Status);
        Assert.True(result.IsSuccess, result.ProtocolError?.Code);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("done", result.ResultValue);
        Assert.Equal(
            new[]
            {
                new SandboxHostCall("host.read", "res-1", "arg-1"),
                new SandboxHostCall("host.write", null, "arg-2"),
            },
            calls);

        var captured = await DecodeFramesAsync(File.ReadAllBytes(capturePath));
        Assert.Equal(
            new[]
            {
                SandboxFrameKind.Hello,
                SandboxFrameKind.Invoke,
                SandboxFrameKind.Response,
                SandboxFrameKind.Response,
            },
            captured.Select(frame => frame.Kind).ToArray());
        Assert.Equal(
            new long[] { 1, 2, 3, 4 },
            captured.Select(frame => frame.Sequence).ToArray());
        Assert.Equal(
            new long[] { 1, 2 },
            captured.Skip(2).Select(frame => frame.CallId!.Value).ToArray());
        var firstReply = SandboxHostCallCodec.Decode(
            Assert.IsType<SandboxResponsePayload>(captured[2].Payload).Value);
        Assert.True(firstReply.Succeeded, firstReply.Error?.Detail);
        Assert.Equal(SandboxHostCallReply.Success("first"), firstReply.Reply);
        var secondReply = SandboxHostCallCodec.Decode(
            Assert.IsType<SandboxResponsePayload>(captured[3].Payload).Value);
        Assert.True(secondReply.Succeeded, secondReply.Error?.Detail);
        Assert.Equal(SandboxHostCallReply.Failure("host.denied", "no"), secondReply.Reply);
    }

    [Fact]
    public async Task ChannelRepliesWithBoundedErrorWhenGuestCallsWithoutHostHandler()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var fixture = new SandboxFixture();
        var frames = await WriteFramesAsync(
            fixture,
            SandboxFrames.Ready(Handshake, 1),
            SandboxFrames.Request(
                Handshake.InvocationId,
                7,
                "host.read",
                null,
                "arg",
                2),
            SandboxFrames.Result(Handshake.InvocationId, 1, "done", 3));
        var capturePath = Path.Combine(fixture.Root, "host-frames-no-handler.bin");
        fixture.WriteHelper(
            "while IFS= read -r line; do\n"
            + "  case \"$line\" in cgroup-parent*) break;; esac\n"
            + "done\n"
            + $"cat '{Escape(frames)}'\n"
            + $"cat > '{Escape(capturePath)}'\n");
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));

        var result = await executor.ExecuteChannelAsync(
            Plan(fixture),
            fixture.Request(),
            Handshake,
            "worker.hostcalls@1");

        Assert.Equal(SandboxExecutionStatus.Exited, result.Status);
        Assert.True(result.IsSuccess, result.ProtocolError?.Code);
        Assert.Equal("done", result.ResultValue);
        var captured = await DecodeFramesAsync(File.ReadAllBytes(capturePath));
        Assert.Equal(
            new[]
            {
                SandboxFrameKind.Hello,
                SandboxFrameKind.Invoke,
                SandboxFrameKind.Response,
            },
            captured.Select(frame => frame.Kind).ToArray());
        Assert.Equal(3, captured[2].Sequence);
        Assert.Equal(7, captured[2].CallId);
        var reply = SandboxHostCallCodec.Decode(
            Assert.IsType<SandboxResponsePayload>(captured[2].Payload).Value);
        Assert.True(reply.Succeeded, reply.Error?.Detail);
        Assert.False(reply.Reply!.Succeeded);
        Assert.Equal("host_call.unavailable", reply.Reply.Code);
        Assert.False(string.IsNullOrEmpty(reply.Reply.Message));
    }

    private static async Task<List<SandboxFrame>> DecodeFramesAsync(byte[] data)
    {
        using var stream = new MemoryStream(data);
        var frames = new List<SandboxFrame>();
        while (true)
        {
            var read = await SandboxChannelCodec.ReadFrameAsync(
                stream,
                SandboxChannelLimits.Default,
                CancellationToken.None);
            if (read.IsEndOfStream)
                return frames;
            Assert.True(read.Succeeded, read.Error?.Detail);
            frames.Add(read.Frame!);
        }
    }

    private static SandboxLaunchPlan Plan(
        SandboxFixture fixture,
        SandboxProfile? profile = null)
    {
        var result = LinuxSandboxPlanner.Plan(
            profile ?? Profile,
            fixture.Request(),
            SandboxTestSupport.AvailableSnapshot());
        Assert.True(result.IsAllowed, "fixture plan must validate");
        return Assert.IsType<SandboxLaunchPlan>(result.Plan);
    }

    private static async Task<byte[]> EncodeFramesAsync(params SandboxFrame[] frames)
    {
        using var stream = new MemoryStream();
        foreach (var frame in frames)
        {
            var result = await SandboxChannelCodec.WriteFrameAsync(
                stream,
                frame,
                SandboxChannelLimits.Default,
                CancellationToken.None);
            Assert.True(result.Succeeded, result.Error?.Code);
        }

        return stream.ToArray();
    }

    private static async Task<string> WriteFramesAsync(
        SandboxFixture fixture,
        params SandboxFrame[] frames)
    {
        var path = Path.Combine(fixture.Root, "frames-" + Guid.NewGuid().ToString("N") + ".bin");
        var bytes = await EncodeFramesAsync(frames);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static string Escape(string path) => path.Replace("'", "'\\''");

    private static string? FindRealHelper()
    {
        var repoRoot = FindRepoRoot();
        string?[] candidates =
        [
            Path.Combine(repoRoot, "artifacts", "rl-publish", "native", "rook-sandbox"),
            Path.Combine(repoRoot, "tools", "rook-sandbox", "target", "release", "rook-sandbox"),
            Path.Combine(repoRoot, "artifacts", "sandbox-helper", "linux-x64", "native", "rook-sandbox"),
        ];
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    private static bool IsStaleHelper(string helperPath)
    {
        var repoRoot = FindRepoRoot();
        var sourceDirectory = Path.Combine(repoRoot, "tools", "rook-sandbox", "src");
        if (!Directory.Exists(sourceDirectory))
            return true;
        var helperStamp = File.GetLastWriteTimeUtc(helperPath);
        foreach (var source in Directory.GetFiles(sourceDirectory, "*.rs"))
        {
            if (File.GetLastWriteTimeUtc(source) > helperStamp)
                return true;
        }

        return false;
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "rook.slnx")))
                return current.FullName;
            current = current.Parent;
        }

        throw new InvalidOperationException("repository root was not found");
    }

    private static bool WaitForFile(string path, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (File.Exists(path) && new FileInfo(path).Length > 0)
                return true;
            Thread.Sleep(10);
        }

        return false;
    }

    private static bool WaitForProcessExit(int pid)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(3))
        {
            var statusPath = $"/proc/{pid}/status";
            if (!File.Exists(statusPath))
                return true;
            try
            {
                var status = File.ReadAllText(statusPath);
                var stateLine = status.Split('\n')
                    .FirstOrDefault(line => line.StartsWith("State:", StringComparison.Ordinal));
                if (stateLine is not null && stateLine.Contains('Z'))
                    return true;
            }
            catch (IOException)
            {
                return true;
            }

            Thread.Sleep(10);
        }

        return false;
    }
}
