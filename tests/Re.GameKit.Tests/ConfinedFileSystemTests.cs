using FluentAssertions;

namespace Re.GameKit.Tests;

/// <summary>The one-shot confined operations open every parent below the root without following
/// a link, refuse a swapped parent on every platform, and keep deletes scoped to the link entry
/// instead of its target.</summary>
public sealed class ConfinedFileSystemTests
{
    [Fact]
    public void CreateDirectoryRefusesASymlinkedParent()
    {
        using var tree = new TempTree();
        using var outside = new TempTree();
        var linked = tree.PathOf("linked");
        if (!LinkedDirectory.TryCreate(linked, outside.Root))
            return;

        var act = () => ConfinedFileSystem.CreateDirectory(tree.Root, "linked/inner");

        act.Should().Throw<IOException>();
        Directory.EnumerateFileSystemEntries(outside.Root).Should().BeEmpty();
    }

    [Fact]
    public void CreateDirectoryLinkRefusesASymlinkedParent()
    {
        using var tree = new TempTree();
        using var outside = new TempTree();
        var target = tree.PathOf("target");
        Directory.CreateDirectory(target);
        var linked = tree.PathOf("linked");
        if (!LinkedDirectory.TryCreate(linked, outside.Root))
            return;

        var act = () => ConfinedFileSystem.CreateDirectoryLink(
            tree.Root, "linked/plugins", target);

        act.Should().Throw<IOException>();
        Directory.EnumerateFileSystemEntries(outside.Root).Should().BeEmpty();
    }

    [Fact]
    public void DeleteDirectoryRemovesALinkEntryWithoutFollowingIt()
    {
        using var tree = new TempTree();
        using var outside = new TempTree();
        var referent = Path.Combine(outside.Root, "keep.txt");
        File.WriteAllText(referent, "outside");
        var link = tree.PathOf("linked");
        if (!LinkedDirectory.TryCreate(link, outside.Root))
            return;

        var deleted = ConfinedFileSystem.DeleteDirectory(tree.Root, "linked");

        deleted.Should().BeTrue();
        Directory.Exists(link).Should().BeFalse();
        File.ReadAllText(referent).Should().Be("outside");
    }

    [Fact]
    public void DeleteDirectoryRefusesASymlinkedParent()
    {
        using var tree = new TempTree();
        using var outside = new TempTree();
        var victim = Path.Combine(outside.Root, "victim");
        Directory.CreateDirectory(victim);
        File.WriteAllText(Path.Combine(victim, "keep.txt"), "keep");
        var linked = tree.PathOf("linked");
        if (!LinkedDirectory.TryCreate(linked, outside.Root))
            return;

        var act = () => ConfinedFileSystem.DeleteDirectory(
            tree.Root, "linked/victim", recursive: true);

        act.Should().Throw<IOException>();
        File.ReadAllText(Path.Combine(victim, "keep.txt")).Should().Be("keep");
    }

    [Fact]
    public void RecursiveDeleteRemovesNestedDirectoriesWithoutFollowingLinks()
    {
        using var tree = new TempTree();
        using var outside = new TempTree();
        var referent = Path.Combine(outside.Root, "referent.txt");
        File.WriteAllText(referent, "outside");
        var outer = tree.PathOf("outer");
        var inner = Path.Combine(outer, "inner");
        Directory.CreateDirectory(inner);
        File.WriteAllText(Path.Combine(inner, "file.txt"), "bytes");
        if (!LinkedDirectory.TryCreate(Path.Combine(outer, "link"), outside.Root))
            return;

        var deleted = ConfinedFileSystem.DeleteDirectory(tree.Root, "outer", recursive: true);

        deleted.Should().BeTrue();
        Directory.Exists(outer).Should().BeFalse();
        File.ReadAllText(referent).Should().Be("outside");
    }

    [Fact]
    public void MoveFileRefusesASymlinkedSourceParent()
    {
        using var tree = new TempTree();
        using var outside = new TempTree();
        var sourceFile = Path.Combine(outside.Root, "source.txt");
        File.WriteAllText(sourceFile, "source");
        var linked = tree.PathOf("linked");
        if (!LinkedDirectory.TryCreate(linked, outside.Root))
            return;

        var act = () => ConfinedFileSystem.MoveFile(
            tree.Root, "linked/source.txt", tree.Root, "moved.txt");

        act.Should().Throw<IOException>();
        File.ReadAllText(sourceFile).Should().Be("source");
        File.Exists(tree.PathOf("moved.txt")).Should().BeFalse();
    }

    [Fact]
    public void MoveFileRefusesASymlinkedDestinationParent()
    {
        using var tree = new TempTree();
        using var outside = new TempTree();
        var source = tree.PathOf("source.txt");
        File.WriteAllText(source, "source");
        var linked = tree.PathOf("linked");
        if (!LinkedDirectory.TryCreate(linked, outside.Root))
            return;

        var act = () => ConfinedFileSystem.MoveFile(
            tree.Root, "source.txt", tree.Root, "linked/moved.txt");

        act.Should().Throw<IOException>();
        File.ReadAllText(source).Should().Be("source");
        Directory.EnumerateFileSystemEntries(outside.Root).Should().BeEmpty();
    }

    [Fact]
    public void MoveDirectoryRefusesASymlinkedDestinationParent()
    {
        using var tree = new TempTree();
        using var outside = new TempTree();
        var staged = tree.PathOf("staged");
        Directory.CreateDirectory(staged);
        File.WriteAllText(Path.Combine(staged, "profile.json"), "{}");
        var linked = tree.PathOf("linked");
        if (!LinkedDirectory.TryCreate(linked, outside.Root))
            return;

        var act = () => ConfinedFileSystem.MoveDirectory(
            tree.Root, "staged", tree.Root, "linked/profile");

        act.Should().Throw<IOException>();
        Directory.EnumerateFileSystemEntries(outside.Root).Should().BeEmpty();
        File.Exists(Path.Combine(staged, "profile.json")).Should().BeTrue();
    }

    [Fact]
    public void MoveDirectoryRefusesAnExistingDestinationWithoutReplace()
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source");
        var destination = tree.PathOf("destination");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(source, "new.txt"), "new");
        File.WriteAllText(Path.Combine(destination, "old.txt"), "old");

        var act = () => ConfinedFileSystem.MoveDirectory(
            tree.Root, "source", tree.Root, "destination");

        act.Should().Throw<IOException>().WithMessage("*already exists*");
        File.ReadAllText(Path.Combine(destination, "old.txt")).Should().Be("old");
        File.ReadAllText(Path.Combine(source, "new.txt")).Should().Be("new");
    }

    [Fact]
    public void DeleteFileOrLinkRemovesOnlyTheLinkEntry()
    {
        using var tree = new TempTree();
        using var outside = new TempTree();
        var referent = Path.Combine(outside.Root, "referent.txt");
        File.WriteAllText(referent, "outside");
        var link = tree.PathOf("link.txt");
        try
        {
            File.CreateSymbolicLink(link, referent);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException
            or IOException
            or PlatformNotSupportedException)
        {
            return;
        }

        var deleted = ConfinedFileSystem.DeleteFileOrLink(tree.Root, "link.txt");

        deleted.Should().BeTrue();
        File.Exists(link).Should().BeFalse();
        File.ReadAllText(referent).Should().Be("outside");
    }

    [Fact]
    public void AConcurrentParentSwapCannotRedirectLinkCreation()
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsFreeBSD())
            return;

        var iterations = OperatingSystem.IsWindows() ? 8 : 24;
        var linksCreated = 0;
        for (var iteration = 0; iteration < iterations; iteration++)
        {
            using var tree = new TempTree();
            using var outside = new TempTree();
            var target = tree.PathOf("target");
            Directory.CreateDirectory(target);
            var parent = tree.PathOf("parent");
            var parked = tree.PathOf("parked");
            Directory.CreateDirectory(parent);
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
                            if (LinkedDirectory.TryCreate(parent, outside.Root))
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
                    }
                }
            });
            try
            {
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        ConfinedFileSystem.CreateDirectoryLink(
                            tree.Root, "parent/created", target);
                    }
                    catch (Exception exception) when (exception is IOException
                        or UnauthorizedAccessException
                        or PathSafetyException)
                    {
                    }
                }
            }
            finally
            {
                stop.Cancel();
                swapper.Wait();
            }

            Directory.EnumerateFileSystemEntries(outside.Root).Should().BeEmpty(
                $"iteration {iteration} created a link through a swapped parent");
        }
        if (linksCreated == 0)
            return;
    }
}
