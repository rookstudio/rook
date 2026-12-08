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
    public void AcceptsAConfiguredRootBehindALink()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var real = Path.Combine(tree.Root, "real-root");
        Directory.CreateDirectory(real);
        var linked = Path.Combine(tree.Root, "linked-root");
        Directory.CreateSymbolicLink(linked, real);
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
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var outside = Path.Combine(tree.Root, "outside");
        Directory.CreateDirectory(outside);
        var link = Path.Combine(tree.Root, "linked");
        Directory.CreateSymbolicLink(link, Path.Combine(outside, "missing"));
        using var set = new ConfinedFileSet(tree.Root);
        set.Write("linked/file.txt", [1]);

        var act = () => set.Commit();
        act.Should().Throw<IOException>();
        File.Exists(Path.Combine(outside, "missing", "file.txt")).Should().BeFalse();
    }

    [Fact]
    public void RefusesAParentSwappedToALinkBeforeCommit()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var outside = Path.Combine(tree.Root, "outside");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(Path.Combine(tree.Root, "parent"));
        using var set = new ConfinedFileSet(tree.Root);
        set.Write("parent/file.txt", [1]);

        Directory.Delete(Path.Combine(tree.Root, "parent"));
        Directory.CreateSymbolicLink(Path.Combine(tree.Root, "parent"), outside);

        var act = () => set.Commit();
        act.Should().Throw<IOException>();
        File.Exists(Path.Combine(outside, "file.txt")).Should().BeFalse();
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
                Directory.Delete(Root, recursive: true);
        }
    }
}
