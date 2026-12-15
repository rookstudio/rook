using FluentAssertions;

namespace Re.GameKit.Tests;

/// <summary>Real filesystem edge conditions around the confinement primitive: the staged bytes are
/// private before commit, a concurrent parent swap cannot move a write outside the root, and a
/// directory at the final component is refused without destroying it.</summary>
public sealed class ConfinedFileSetHardwareTests
{
    [Fact]
    public void AStagedStreamIsOwnerOnlyBeforeCommit()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var directory = Path.Combine(tree.Root, "nested");
        Directory.CreateDirectory(directory);
        using var set = new ConfinedFileSet(tree.Root);
        using var source = new MemoryStream([1, 2, 3]);

        set.Write("nested/file.bin", source, (UnixFileMode)0x180);

        var staged = Directory.GetFiles(directory).Should().ContainSingle().Subject;
        File.GetUnixFileMode(staged).Should().Be(
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            "a secret must not be world-readable while it waits beside its destination");
        File.Exists(Path.Combine(directory, "file.bin")).Should().BeFalse();

        set.Commit();

        File.GetUnixFileMode(Path.Combine(directory, "file.bin")).Should().Be(
            UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    [Fact]
    public void AConcurrentParentSwapCannotMoveAWriteOutsideTheRoot()
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsFreeBSD())
            return;

        var iterations = OperatingSystem.IsWindows() ? 8 : 40;
        var linksCreated = 0;
        for (var iteration = 0; iteration < iterations; iteration++)
        {
            using var tree = new TempTree();
            var outside = tree.PathOf("outside");
            var parent = tree.PathOf("parent");
            var parked = tree.PathOf("parked");
            Directory.CreateDirectory(outside);
            Directory.CreateDirectory(parent);
            using var set = new ConfinedFileSet(tree.Root);
            set.Write("parent/file.txt", [1, 2, 3]);
            using var stop = new CancellationTokenSource();
            var swapper = Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        if (Directory.Exists(parent) && !LinkedDirectory.IsLink(parent)
                            && !Directory.Exists(parked))
                        {
                            Directory.Move(parent, parked);
                            if (LinkedDirectory.TryCreate(parent, outside))
                                Interlocked.Increment(ref linksCreated);
                        }
                        else if (LinkedDirectory.IsLink(parent))
                        {
                            Directory.Delete(parent);
                        }

                        if (Directory.Exists(parked) && !Directory.Exists(parent))
                            Directory.Move(parked, parent);
                    }
                    catch (Exception exception) when (exception is IOException
                        or UnauthorizedAccessException)
                    {
                        // Losing the race to the committer is expected; the assertion below is
                        // about where the write landed, not which side won.
                    }
                }
            });

            try
            {
                set.Commit();
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or PathSafetyException)
            {
                // A refusal is the other correct outcome.
            }
            finally
            {
                stop.Cancel();
                swapper.Wait();
            }

            Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty(
                $"iteration {iteration} wrote through a parent link");
        }
        if (linksCreated == 0)
            return;
    }

    [Fact]
    public void AFileWriteDoesNotReplaceADirectoryTarget()
    {
        using var tree = new TempTree();
        var target = Path.Combine(tree.Root, "target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "keep"), "untouched");
        using var set = new ConfinedFileSet(tree.Root);
        set.Write("target", [9]);

        var act = () => set.Commit();

        act.Should().Throw<IOException>();
        File.ReadAllText(Path.Combine(target, "keep")).Should().Be("untouched");
        Directory.GetFiles(tree.Root, ".re-*.tmp").Should().BeEmpty();
    }
}
