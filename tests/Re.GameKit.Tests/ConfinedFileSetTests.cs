using FluentAssertions;

namespace Re.GameKit.Tests;

/// <summary>A confined set writes only below its root, refuses a sealed subtree, and never follows
/// a dangling or swapped parent link.</summary>
public sealed class ConfinedFileSetTests
{
    [Fact]
    public void WritesBelowTheRootAndCreatesParents()
    {
        using var tree = new TempTree();
        using var set = new ConfinedFileSet(tree.Root);
        set.Write("profiles/default/plugins/a.dll", [1, 2, 3]);
        set.Commit();

        File.ReadAllBytes(Path.Combine(tree.Root, "profiles/default/plugins/a.dll"))
            .Should().Equal(1, 2, 3);
    }

    [Fact]
    public void AcceptsADirectoryWhoseNameStartsWithTwoDots()
    {
        using var tree = new TempTree();
        using var set = new ConfinedFileSet(tree.Root);
        set.Write("..cache/file.txt", [1]);
        set.Commit();

        File.ReadAllBytes(Path.Combine(tree.Root, "..cache", "file.txt")).Should().Equal(1);
    }

    [Fact]
    public void AcceptsAConfiguredRootBehindALink()
    {
        using var tree = new TempTree();
        var real = Path.Combine(tree.Root, "real-root");
        Directory.CreateDirectory(real);
        var linked = Path.Combine(tree.Root, "linked-root");
        if (!LinkedDirectory.TryCreate(linked, real))
            return;
        using var set = new ConfinedFileSet(linked);
        set.Write("nested/file.txt", [1]);
        set.Commit();

        File.ReadAllBytes(Path.Combine(real, "nested", "file.txt")).Should().Equal(1);
    }

    [Fact]
    public void RefusesASealedSubtree()
    {
        using var tree = new TempTree();
        var sealedRoot = Path.Combine(tree.Root, "saves");
        Directory.CreateDirectory(sealedRoot);
        using var set = new ConfinedFileSet(tree.Root, [sealedRoot]);

        var act = () => set.Write("saves/world.dat", [1]);
        act.Should().Throw<PathSafetyException>().WithMessage("*sealed*");
    }

    [Fact]
    public void RefusesADanglingParentLink()
    {
        using var tree = new TempTree();
        var outside = Path.Combine(tree.Root, "outside");
        Directory.CreateDirectory(outside);
        var link = Path.Combine(tree.Root, "linked");
        if (!LinkedDirectory.TryCreate(link, Path.Combine(outside, "missing")))
            return;
        using var set = new ConfinedFileSet(tree.Root);
        set.Write("linked/file.txt", [1]);

        var act = () => set.Commit();
        act.Should().Throw<IOException>();
        File.Exists(Path.Combine(outside, "missing", "file.txt")).Should().BeFalse();
    }

    [Fact]
    public void RefusesAParentSwappedToALinkBeforeCommit()
    {
        using var tree = new TempTree();
        var outside = Path.Combine(tree.Root, "outside");
        Directory.CreateDirectory(outside);
        var parent = Path.Combine(tree.Root, "parent");
        Directory.CreateDirectory(parent);
        using var set = new ConfinedFileSet(tree.Root);
        set.Write("parent/file.txt", [1]);

        Directory.Delete(parent);
        if (!LinkedDirectory.TryCreate(parent, outside))
            return;

        var act = () => set.Commit();
        act.Should().Throw<IOException>();
        File.Exists(Path.Combine(outside, "file.txt")).Should().BeFalse();
    }

    [Fact]
    public void CommitsAStreamedWrite()
    {
        using var tree = new TempTree();
        using var set = new ConfinedFileSet(tree.Root);
        using var source = new MemoryStream([4, 5, 6]);
        set.Write("nested/stream.bin", source, (UnixFileMode)0x1A0);

        File.Exists(Path.Combine(tree.Root, "nested", "stream.bin")).Should().BeFalse();
        set.Commit();

        var target = Path.Combine(tree.Root, "nested", "stream.bin");
        File.ReadAllBytes(target).Should().Equal(4, 5, 6);
        if (!OperatingSystem.IsWindows())
            ((int)File.GetUnixFileMode(target) & 0x1FF).Should().Be(0x1A0);
    }

    [Fact]
    public async Task CommitsAnAsyncStreamedWrite()
    {
        using var tree = new TempTree();
        using var set = new ConfinedFileSet(tree.Root);
        using var source = new MemoryStream([8, 9]);
        await set.WriteAsync("async/stream.bin", source);

        File.Exists(Path.Combine(tree.Root, "async", "stream.bin")).Should().BeFalse();
        await set.CommitAsync();

        File.ReadAllBytes(Path.Combine(tree.Root, "async", "stream.bin"))
            .Should().Equal(8, 9);
    }

    [Fact]
    public void RejectsDuplicateTargets()
    {
        using var tree = new TempTree();
        using var set = new ConfinedFileSet(tree.Root);
        set.Write("same.txt", [1]);

        using var second = new MemoryStream([2]);
        var act = () => set.Write("same.txt", second);
        act.Should().Throw<InvalidOperationException>().WithMessage("*already staged*");
    }

    [Fact]
    public void DisposeRemovesStagedTemporaryFiles()
    {
        using var tree = new TempTree();
        var directory = Path.Combine(tree.Root, "nested");
        using (var set = new ConfinedFileSet(tree.Root))
        {
            using var source = new MemoryStream([1, 2]);
            set.Write("nested/file.txt", source);

            var staged = Directory.GetFiles(directory);
            staged.Should().ContainSingle();
            var name = Path.GetFileName(staged[0]);
            name.Should().StartWith(".re-").And.EndWith(".tmp");
            File.Exists(Path.Combine(directory, "file.txt")).Should().BeFalse();
        }

        Directory.GetFiles(directory).Should().BeEmpty();
    }

    [Fact]
    public void RefusesAParentSwappedToALinkAfterStreamStaging()
    {
        using var tree = new TempTree();
        var outside = Path.Combine(tree.Root, "outside");
        Directory.CreateDirectory(outside);
        var parent = Path.Combine(tree.Root, "parent");
        Directory.CreateDirectory(parent);
        using var set = new ConfinedFileSet(tree.Root);
        using var source = new MemoryStream([7]);
        set.Write("parent/file.txt", source);

        TestDirectory.Delete(parent);
        if (!LinkedDirectory.TryCreate(parent, outside))
            return;

        var act = () => set.Commit();
        act.Should().Throw<IOException>();
        File.Exists(Path.Combine(outside, "file.txt")).Should().BeFalse();
        Directory.GetFiles(outside).Should().BeEmpty();
    }

    [Fact]
    public void NoReplaceWriteCreatesAnAbsentTarget()
    {
        using var tree = new TempTree();
        using var set = new ConfinedFileSet(tree.Root);
        set.Write("file.txt", [3], mode: null, replace: false);
        set.Commit();

        File.ReadAllBytes(Path.Combine(tree.Root, "file.txt")).Should().Equal(3);
    }

    [Fact]
    public void NoReplaceWriteRefusesAnExistingTarget()
    {
        using var tree = new TempTree();
        var target = Path.Combine(tree.Root, "file.txt");
        File.WriteAllBytes(target, [9]);
        using var set = new ConfinedFileSet(tree.Root);
        set.Write("file.txt", [1], mode: null, replace: false);

        var act = () => set.Commit();
        act.Should().Throw<IOException>().WithMessage("*already exists*");
        File.ReadAllBytes(target).Should().Equal(9);
        Directory.GetFiles(tree.Root, "*.tmp").Should().BeEmpty();
    }

    [Fact]
    public void ReplaceWriteOverwritesAnExistingTarget()
    {
        using var tree = new TempTree();
        var target = Path.Combine(tree.Root, "file.txt");
        File.WriteAllBytes(target, [9]);
        using var set = new ConfinedFileSet(tree.Root);
        set.Write("file.txt", [1], mode: null, replace: true);
        set.Commit();

        File.ReadAllBytes(target).Should().Equal(1);
    }

    [Fact]
    public void NoReplaceStreamWriteRefusesAnExistingTarget()
    {
        using var tree = new TempTree();
        var target = Path.Combine(tree.Root, "file.txt");
        File.WriteAllBytes(target, [9]);
        using var set = new ConfinedFileSet(tree.Root);
        using var source = new MemoryStream([1, 2]);
        set.Write("file.txt", source, mode: null, replace: false);

        var act = () => set.Commit();
        act.Should().Throw<IOException>().WithMessage("*already exists*");
        File.ReadAllBytes(target).Should().Equal(9);
        Directory.GetFiles(tree.Root).Should().ContainSingle();
    }

    [Fact]
    public async Task NoReplaceAsyncStreamWriteCreatesAnAbsentTarget()
    {
        using var tree = new TempTree();
        using var set = new ConfinedFileSet(tree.Root);
        using var source = new MemoryStream([5]);
        await set.WriteAsync("file.txt", source, mode: null, replace: false);
        await set.CommitAsync();

        File.ReadAllBytes(Path.Combine(tree.Root, "file.txt")).Should().Equal(5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefusesALinkBelowAnUnpublishableStagedLink(bool linkStagedFirst)
    {
        using var tree = new TempTree();
        using var outside = new TempTree();
        Directory.CreateDirectory(Path.Combine(tree.Root, "dir"));
        if (!LinkedDirectory.TryCreate(Path.Combine(tree.Root, "dir", "sub"), outside.Root))
            return;
        using var set = new ConfinedFileSet(tree.Root);
        if (linkStagedFirst)
        {
            set.CreateSymbolicLink("x", "dir/sub/file");
            set.CreateSymbolicLink("dir", "safe");
        }
        else
        {
            set.CreateSymbolicLink("dir", "safe");
            set.CreateSymbolicLink("x", "dir/sub/file");
        }

        var act = () => set.Commit();

        act.Should().Throw<PathSafetyException>();
        new FileInfo(Path.Combine(tree.Root, "x")).LinkTarget.Should().BeNull();
        Directory.EnumerateFileSystemEntries(outside.Root).Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsAStagedLinkChainLongerThanTheDepthLimit(bool reverse)
    {
        using var tree = new TempTree();
        using var set = new ConfinedFileSet(tree.Root);
        StageChain(set, 41, reverse);

        var act = () => set.Commit();

        act.Should().Throw<PathSafetyException>();
        Directory.EnumerateFileSystemEntries(tree.Root).Should().BeEmpty();
    }

    [Fact]
    public void AcceptsAStagedLinkChainAtTheDepthLimit()
    {
        using var tree = new TempTree();
        using var set = new ConfinedFileSet(tree.Root);
        StageChain(set, 40, reverse: false);

        set.Commit();

        new FileInfo(Path.Combine(tree.Root, "l0")).LinkTarget.Should().Be("l1");
        new FileInfo(Path.Combine(tree.Root, "l39")).LinkTarget.Should().Be("base");
    }

    [Fact]
    public void RemoveDeletesAFileAndUnlinksASymbolicLinkOnEveryPlatform()
    {
        using var tree = new TempTree();
        using var outside = new TempTree();
        var referent = Path.Combine(outside.Root, "referent.txt");
        File.WriteAllBytes(referent, [7]);
        var link = Path.Combine(tree.Root, "link.txt");
        var linkCreated = true;
        try
        {
            File.CreateSymbolicLink(link, referent);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException
            or IOException
            or PlatformNotSupportedException)
        {
            linkCreated = false;
        }
        Directory.CreateDirectory(Path.Combine(tree.Root, "nested"));
        var ordinary = Path.Combine(tree.Root, "nested", "ordinary.txt");
        File.WriteAllBytes(ordinary, [5]);
        using var set = new ConfinedFileSet(tree.Root);
        if (linkCreated)
            set.Remove("link.txt");
        set.Remove("nested/ordinary.txt");

        set.Commit();

        if (linkCreated)
            File.Exists(link).Should().BeFalse("the link itself must be removed");
        File.Exists(ordinary).Should().BeFalse();
        File.ReadAllBytes(referent).Should().Equal(7);
    }

    [Fact]
    public void DeleteRefusesASwappedParentOnEveryPlatform()
    {
        using var tree = new TempTree();
        using var outside = new TempTree();
        var sentinel = Path.Combine(outside.Root, "sentinel.txt");
        File.WriteAllBytes(sentinel, [9, 9, 9]);
        var linked = Path.Combine(tree.Root, "linked");
        if (!LinkedDirectory.TryCreate(linked, outside.Root))
            return;
        using var set = new ConfinedFileSet(tree.Root);
        set.Remove("linked/sentinel.txt");

        var act = () => set.Commit();

        act.Should().Throw<IOException>();
        File.ReadAllBytes(sentinel).Should().Equal(9, 9, 9);
    }

    [Fact]
    public void StagedTempCleanupRefusesASwappedParentOnEveryPlatform()
    {
        using var tree = new TempTree();
        using var outside = new TempTree();
        var parent = Path.Combine(tree.Root, "parent");
        Directory.CreateDirectory(parent);
        using var set = new ConfinedFileSet(tree.Root);
        using var source = new MemoryStream([1, 2, 3]);
        set.Write("parent/file.txt", source);
        var staged = Directory.GetFiles(parent).Should().ContainSingle().Subject;
        var parked = Path.Combine(outside.Root, "parked");
        Directory.Move(parent, parked);
        if (!LinkedDirectory.TryCreate(parent, parked))
            return;
        var outsideTemp = Path.Combine(parked, Path.GetFileName(staged));

        set.Dispose();

        File.Exists(outsideTemp).Should().BeTrue(
            "staged cleanup must not follow a swapped parent");
    }

    [Fact]
    public void PortableDeleteRefusesALinkedParent()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        using var outside = new TempTree();
        var sentinel = Path.Combine(outside.Root, "sentinel.txt");
        File.WriteAllBytes(sentinel, [9, 9, 9]);
        Directory.CreateSymbolicLink(Path.Combine(tree.Root, "linked"), outside.Root);
        using var set = new ConfinedFileSet(
            tree.Root, sealedRoots: null, forcePortableDeletes: true);
        set.Remove("linked/sentinel.txt");

        var act = () => set.Commit();

        act.Should().Throw<PathSafetyException>();
        File.ReadAllBytes(sentinel).Should().Equal(9, 9, 9);
    }

    [Fact]
    public void PortableDeleteRefusesADanglingLinkedParent()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        using var outside = new TempTree();
        var missing = Path.Combine(outside.Root, "missing");
        Directory.CreateSymbolicLink(Path.Combine(tree.Root, "linked"), missing);
        using var set = new ConfinedFileSet(
            tree.Root, sealedRoots: null, forcePortableDeletes: true);
        set.Remove("linked/sentinel.txt");

        var act = () => set.Commit();

        act.Should().Throw<PathSafetyException>();
        File.Exists(missing).Should().BeFalse();
    }

    [Fact]
    public void PortableStagedTempCleanupRefusesALinkedParent()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        using var outside = new TempTree();
        var parent = Path.Combine(tree.Root, "parent");
        Directory.CreateDirectory(parent);
        using var set = new ConfinedFileSet(
            tree.Root, sealedRoots: null, forcePortableDeletes: true);
        using var source = new MemoryStream([1, 2, 3]);
        set.Write("parent/file.txt", source);
        var staged = Directory.GetFiles(parent).Should().ContainSingle().Subject;
        var parked = Path.Combine(outside.Root, "parked");
        Directory.Move(parent, parked);
        Directory.CreateSymbolicLink(parent, parked);
        var outsideTemp = Path.Combine(parked, Path.GetFileName(staged));

        set.Dispose();

        File.Exists(outsideTemp).Should().BeTrue(
            "staged cleanup must not follow a swapped parent");
    }

    [Fact]
    public void PortableDeleteRemovesAFileAndUnlinksASymbolicLinkTarget()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        using var outside = new TempTree();
        var referent = Path.Combine(outside.Root, "referent.txt");
        File.WriteAllBytes(referent, [7]);
        var target = Path.Combine(tree.Root, "link.txt");
        File.CreateSymbolicLink(target, referent);
        Directory.CreateDirectory(Path.Combine(tree.Root, "nested"));
        var ordinary = Path.Combine(tree.Root, "nested", "ordinary.txt");
        File.WriteAllBytes(ordinary, [5]);
        using var set = new ConfinedFileSet(
            tree.Root, sealedRoots: null, forcePortableDeletes: true);
        set.Remove("link.txt");
        set.Remove("nested/ordinary.txt");

        set.Commit();

        File.Exists(target).Should().BeFalse();
        File.Exists(ordinary).Should().BeFalse();
        File.ReadAllBytes(referent).Should().Equal(7);
    }

    private static void StageChain(ConfinedFileSet set, int count, bool reverse)
    {
        for (var index = 0; index < count; index++)
        {
            var position = reverse ? count - 1 - index : index;
            var target = position == count - 1 ? "base" : "l" + (position + 1);
            set.CreateSymbolicLink("l" + position, target);
        }
    }

    private sealed class TempTree : IDisposable
    {
        public TempTree()
        {
            Root = Path.Combine(
                Path.GetTempPath(), "re-confined-tests", Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            if (Directory.Exists(Root))
                TestDirectory.Delete(Root);
        }
    }
}
