using System.Diagnostics;
using FluentAssertions;

namespace Re.Kernel.Tests;

/// <summary>The exclusive apply lease: one writer per workspace, a refusal instead of a queue, and a
/// release on every exit including a throw.</summary>
public sealed class ApplyLeaseTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"re-apply-lease-{Guid.NewGuid():N}");
    private readonly KernelWorkspace _workspace;

    public ApplyLeaseTests() => _workspace = new KernelWorkspace(_root);

    public void Dispose()
    {
        try
        {
            TestDirectory.Delete(_root);
        }
        catch (IOException)
        {
            // A leaked test directory is not worth failing an assertion over.
        }
    }

    [Fact]
    public void ContentionRefusesImmediatelyWithTheStableMessage()
    {
        using var held = ApplyLease.Acquire(_workspace);
        var clock = Stopwatch.StartNew();

        var refusal = ((Action)(() => ApplyLease.Acquire(_workspace)))
            .Should().Throw<ApplyLeaseBusyException>().Which;

        clock.Stop();
        refusal.Message.Should().Be(ApplyLeaseBusyException.Refusal)
            .And.Be("another apply is already running in this workspace");
        refusal.WorkspaceRoot.Should().Be(_root);
        clock.Elapsed.Should().BeLessThan(
            TimeSpan.FromSeconds(5), "contention is a refusal, not a wait for the holder");
    }

    [Fact]
    public async Task RecoveryRefusesWhileAnApplyLeaseIsHeld()
    {
        using var held = ApplyLease.Acquire(_workspace);
        await using var session = new KernelSession(_workspace, []);

        var recovery = () => session.RecoverAsync(CancellationToken.None);

        await recovery.Should().ThrowAsync<ApplyLeaseBusyException>()
            .WithMessage(ApplyLeaseBusyException.Refusal);
    }

    [Fact]
    public void ReleasingReleasesTheLeaseAndLeavesTheRecordFile()
    {
        var first = ApplyLease.Acquire(_workspace);

        first.Dispose();

        File.Exists(_workspace.ApplyLock).Should().BeTrue(
            "the lock is the open handle, so the file may stay behind without holding it");
        using var second = ApplyLease.Acquire(_workspace);
        second.Path.Should().Be(_workspace.ApplyLock);
    }

    [Fact]
    public void ReleasingHappensOnTheExceptionPathToo()
    {
        Action failing = () =>
        {
            using var lease = ApplyLease.Acquire(_workspace);
            throw new InvalidOperationException("the apply failed after taking the lease");
        };

        failing.Should().Throw<InvalidOperationException>();

        using var reacquired = ApplyLease.Acquire(_workspace);
    }

    /// <summary>The operating system, not this type, drops the lock: POSIX and Windows close every
    /// descriptor a process owns when it exits, so an apply killed mid-flight leaves the file and
    /// nothing else. Closing the handle here stands in for exactly the state exit leaves.</summary>
    [Fact]
    public void ALockFileLeftByAFinishedProcessDoesNotHoldTheLease()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(_workspace.ApplyLock, string.Empty);

        using var acquired = ApplyLease.Acquire(_workspace);

        acquired.Path.Should().Be(_workspace.ApplyLock);
    }

    [Fact]
    public async Task ALeaseHeldByAnotherProcessRefusesThisOneAndDiesWithIt()
    {
        var ready = Path.Combine(_root, "lease-ready");
        var release = Path.Combine(_root, "lease-release");
        using var process = Process.Start(new ProcessStartInfo(HarnessPath())
        {
            ArgumentList =
            {
                "lease-hold",
                _root,
                ready,
                release,
            },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException("the lease harness did not start");

        try
        {
            await WaitForFileAsync(process, ready);
            process.HasExited.Should().BeFalse();

            var refusal = ((Action)(() => ApplyLease.Acquire(_workspace)))
                .Should().Throw<ApplyLeaseBusyException>().Which;
            refusal.Message.Should().Be(ApplyLeaseBusyException.Refusal);

            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            process.HasExited.Should().BeTrue();
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }

        using var reacquired = await AcquireEventuallyAsync(_workspace);
    }

    private static async Task<ApplyLease> AcquireEventuallyAsync(KernelWorkspace workspace)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try
            {
                return ApplyLease.Acquire(workspace);
            }
            catch (ApplyLeaseBusyException) when (DateTime.UtcNow < deadline)
            {
                // Windows closes the killed process's handles asynchronously; the lease is free
                // as soon as the kernel releases the file, not necessarily when WaitForExit returns.
                await Task.Delay(20);
            }
        }
    }

    private static async Task WaitForFileAsync(Process process, string path)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(path))
                return;
            if (process.HasExited)
            {
                throw new InvalidOperationException(
                    $"the lease harness exited before '{Path.GetFileName(path)}' was written: "
                    + await process.StandardError.ReadToEndAsync());
            }
            await Task.Delay(20);
        }
        throw new TimeoutException($"the lease harness did not write '{Path.GetFileName(path)}'");
    }

    private static string HarnessPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && dir.Name != "tests")
            dir = dir.Parent;
        dir.Should().NotBeNull("the test runs from inside the repository's tests tree");
        var here = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var path = Path.Combine(
            dir!.FullName, "Re.Kernel.CrashHarness", "bin", here.Parent!.Name, here.Name,
            "Re.Kernel.CrashHarness" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        File.Exists(path).Should().BeTrue($"crash harness must be built at {path}");
        return path;
    }

    [Fact]
    public void DisposingTwiceIsSafe()
    {
        var lease = ApplyLease.Acquire(_workspace);

        lease.Dispose();
        lease.Dispose();

        using var reacquired = ApplyLease.Acquire(_workspace);
    }
}
