using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class AtomicFileSetTests
{
    [Fact]
    public void WritesEveryFileAndReplacesExistingContent()
    {
        using var tree = new TempTree();
        var first = tree.PathOf("one.txt");
        var second = tree.PathOf("nested", "two.txt");
        File.WriteAllText(first, "old");

        using (var set = new AtomicFileSet())
        {
            set.Write(first, "new"u8);
            set.Write(second, "second"u8);
            set.Commit();
        }

        File.ReadAllText(first).Should().Be("new");
        File.ReadAllText(second).Should().Be("second");
        Directory.GetFiles(tree.Root, "*.tmp", SearchOption.AllDirectories).Should().BeEmpty();
        Directory.GetFiles(tree.Root, "*.bak", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public void CopiesFromAFileWithoutReadingItIntoTheCaller()
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source.pak");
        var destination = tree.PathOf("game", "mods_P.pak");
        var payload = new byte[1024 * 1024];
        Random.Shared.NextBytes(payload);
        File.WriteAllBytes(source, payload);

        using (var set = new AtomicFileSet())
        {
            set.CopyFrom(destination, source);
            set.Commit();
        }

        File.ReadAllBytes(destination).Should().Equal(payload);
    }

    [Fact]
    public void FailedCommitRestoresEarlierWrites()
    {
        using var tree = new TempTree();
        var first = tree.PathOf("first.txt");
        var blocked = tree.PathOf("blocked.txt");
        File.WriteAllText(first, "old");
        Directory.CreateDirectory(blocked);

        using var set = new AtomicFileSet();
        set.Write(first, "new"u8);
        set.Write(blocked, "cannot"u8);

        Action commit = () => set.Commit();
        commit.Should().Throw<IOException>();
        set.Dispose();

        File.ReadAllText(first).Should().Be("old");
        Directory.Exists(blocked).Should().BeTrue();
        Directory.GetFiles(tree.Root, "*.tmp", SearchOption.AllDirectories).Should().BeEmpty();
        Directory.GetFiles(tree.Root, "*.bak", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public void FailedCommitRestoresEarlierDeletes()
    {
        using var tree = new TempTree();
        var first = tree.PathOf("first.txt");
        var blocked = tree.PathOf("blocked.txt");
        File.WriteAllText(first, "old");
        Directory.CreateDirectory(blocked);

        using var set = new AtomicFileSet();
        set.Remove(first);
        set.Write(blocked, "cannot"u8);

        Action commit = () => set.Commit();
        commit.Should().Throw<IOException>();
        set.Dispose();

        File.ReadAllText(first).Should().Be("old");
    }

    [Fact]
    public void RemoveCommitsADeletion()
    {
        using var tree = new TempTree();
        var path = tree.PathOf("remove.txt");
        File.WriteAllText(path, "old");

        using (var set = new AtomicFileSet())
        {
            set.Remove(path);
            set.Commit();
        }

        File.Exists(path).Should().BeFalse();
    }
}
