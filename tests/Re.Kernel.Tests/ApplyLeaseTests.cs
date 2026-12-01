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
            Directory.Delete(_root, recursive: true);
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
    public void DisposingTwiceIsSafe()
    {
        var lease = ApplyLease.Acquire(_workspace);

        lease.Dispose();
        lease.Dispose();

        using var reacquired = ApplyLease.Acquire(_workspace);
    }
}
