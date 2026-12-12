using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class LogTailTests
{
    [Fact]
    public async Task ReturnsTheLastLinesAndMarksAWindowedRead()
    {
        using var tree = new TempTree();
        var path = tree.PathOf("game.log");
        await File.WriteAllLinesAsync(path, ["one", "two", "three", "four"]);

        var tail = await LogTailReader.ReadAsync(path, new LogTailOptions
        {
            Lines = 2,
            MaxBytes = 6,
        });

        tail.Lines.Should().Equal("four");
        tail.TotalLines.Should().Be(1);
        tail.StartLine.Should().Be(0);
        tail.Windowed.Should().BeTrue();
        tail.Truncated.Should().BeTrue();
    }

    [Fact]
    public async Task FilterAndSkipSelectFromTheBoundedWindow()
    {
        using var tree = new TempTree();
        var path = tree.PathOf("game.log");
        await File.WriteAllLinesAsync(
            path,
            ["match one", "ignore", "match two", "match three", "match four"]);

        var tail = await LogTailReader.ReadAsync(path, new LogTailOptions
        {
            Lines = 2,
            Filter = "match",
            Skip = 1,
        });

        tail.Lines.Should().Equal("match two", "match three");
        tail.TotalLines.Should().Be(4);
        tail.StartLine.Should().Be(1);
        tail.Windowed.Should().BeFalse();
    }

    [Fact]
    public async Task CapsOneEnormousLineAndCountsIt()
    {
        using var tree = new TempTree();
        var path = tree.PathOf("game.log");
        await File.WriteAllTextAsync(path, new string('x', 40) + "\nshort\n");

        var tail = await LogTailReader.ReadAsync(path, new LogTailOptions
        {
            Lines = 10,
            MaxLineCharacters = 20,
        });

        tail.Lines.Should().Equal(new string('x', 17) + "...", "short");
        tail.ShortenedLines.Should().Be(1);
        tail.Truncated.Should().BeTrue();
    }

    [Fact]
    public async Task RefusesALinkInsteadOfFollowingIt()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var target = tree.PathOf("outside.log");
        var link = tree.PathOf("game.log");
        await File.WriteAllTextAsync(target, "secret\n");
        File.CreateSymbolicLink(link, target);

        var act = () => LogTailReader.ReadAsync(link);

        await act.Should().ThrowAsync<LogTailException>()
            .WithMessage("*never followed*");
    }

    [Fact]
    public async Task EmptyFileReturnsAnEmptyTail()
    {
        using var tree = new TempTree();
        var path = tree.PathOf("empty.log");
        await File.WriteAllTextAsync(path, string.Empty);

        var tail = await LogTailReader.ReadAsync(path);

        tail.Lines.Should().BeEmpty();
        tail.TotalLines.Should().Be(0);
        tail.Truncated.Should().BeFalse();
    }
}
