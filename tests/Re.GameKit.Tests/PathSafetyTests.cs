using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class PathSafetyTests
{
    [Theory]
    [InlineData("mods/example.jar", "mods/example.jar")]
    [InlineData("mods\\example.jar", "mods/example.jar")]
    [InlineData("a/./b", "a/b")]
    [InlineData("a//b", "a/b")]
    [InlineData("space name/file.txt", "space name/file.txt")]
    [InlineData("textures/~icons.png", "textures/~icons.png")]
    [InlineData("a/~/b", "a/~/b")]
    public void NormalizesSafeRelativePaths(string input, string expected)
    {
        PathSafety.TryRelative(input, out var normalized).Should().BeTrue();
        normalized.Should().Be(expected);
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("/absolute")]
    [InlineData("C:/windows")]
    [InlineData("~/home")]
    [InlineData("~icons.png")]
    [InlineData("./~home")]
    [InlineData("textures/~icons/../../escape")]
    [InlineData("a/../b")]
    [InlineData("a:b")]
    [InlineData("a\0b")]
    [InlineData("a/.. /b")]
    [InlineData("a/.../b")]
    [InlineData("a/CON/b")]
    [InlineData("a/COM1/b")]
    [InlineData("")]
    public void RejectsEscapesAndAmbiguousPaths(string input)
    {
        PathSafety.TryRelative(input, out _).Should().BeFalse();
    }

    [Fact]
    public void CombinesWithinRootAndRejectsEscape()
    {
        using var tree = new TempTree();
        var path = PathSafety.CombineWithin(tree.Root, "a/b.txt");
        path.Should().Be(Path.Combine(tree.Root, "a", "b.txt"));

        var act = () => PathSafety.CombineWithin(tree.Root, "../outside");
        act.Should().Throw<PathSafetyException>();
    }

    [Theory]
    [InlineData("mod", true)]
    [InlineData("mod.version", true)]
    [InlineData("..", false)]
    [InlineData("a/b", false)]
    [InlineData("a:b", false)]
    [InlineData("name ", false)]
    [InlineData("name.", false)]
    [InlineData("CON", false)]
    [InlineData("NUL.txt", false)]
    [InlineData("mod.", false)]
    public void ValidatesFileStems(string name, bool expected)
    {
        PathSafety.TryFileStem(name, 64, out _).Should().Be(expected);
    }
}
