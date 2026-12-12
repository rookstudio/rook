using System.IO.Compression;
using FluentAssertions;
using Re.GameKit;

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

        tail.Records.Select(record => record.Text).Should().Equal("four");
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

        tail.Records.Select(record => record.Text).Should().Equal("match two", "match three");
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

        tail.Records.Select(record => record.Text).Should().Equal(
            new string('x', 17) + "...", "short");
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
    public async Task ParsesLevelsAndFiltersByMinimumSeverity()
    {
        using var tree = new TempTree();
        var path = tree.PathOf("game.log");
        await File.WriteAllLinesAsync(
            path,
            [
                "[12:00:00] [main/INFO] started",
                "[12:00:01] [main/WARN] slow",
                "[12:00:02] [main/ERROR] failed",
                "ERROR bare",
                "message mentions INFO but has no prefix",
            ]);

        var tail = await LogTailReader.ReadAsync(path, new LogTailOptions
        {
            Lines = 10,
            MinimumLevel = LogLevel.Warn,
        });

        tail.Records.Select(record => record.Text).Should().Equal(
            "[12:00:01] [main/WARN] slow",
            "[12:00:02] [main/ERROR] failed",
            "ERROR bare");
        tail.Records.Select(record => record.Level).Should().Equal(
            LogLevel.Warn, LogLevel.Error, LogLevel.Error);
        tail.TotalLines.Should().Be(3);
        tail.LevelCounts[LogLevel.Warn].Should().Be(1);
        tail.LevelCounts[LogLevel.Error].Should().Be(2);
    }

    [Theory]
    [InlineData("[INFO] bracketed", LogLevel.Info)]
    [InlineData("[12:00:00] [main/WARNING] slash", LogLevel.Warn)]
    [InlineData("SEVERE failure", LogLevel.Error)]
    [InlineData("FINE detail", LogLevel.Debug)]
    [InlineData("no level here", LogLevel.Unknown)]
    [InlineData("message mentions INFO but has no prefix", LogLevel.Unknown)]
    [InlineData("path [dir/ERROR] in the message", LogLevel.Unknown)]
    [InlineData("[INFO] [dir/ERROR] in the message", LogLevel.Info)]
    public void DetectsOnlyPrefixLevels(string line, LogLevel expected)
    {
        LogLevelParser.Detect(line).Should().Be(expected);
    }

    [Fact]
    public async Task CursorReadsOnlyCompleteNewLinesAndAdvances()
    {
        using var tree = new TempTree();
        var path = tree.PathOf("game.log");
        await File.WriteAllTextAsync(path, "one\npart");

        var first = await LogTailReader.ReadSinceAsync(path, new LogCursor(0));

        first.Records.Select(record => record.Text).Should().Equal("one");
        first.NextOffset.Should().Be(4);
        first.AtEnd.Should().BeFalse();
        first.Reset.Should().BeFalse();

        await File.AppendAllTextAsync(path, "ial\ntwo\n");
        var second = await LogTailReader.ReadSinceAsync(path, new LogCursor(first.NextOffset));

        second.Records.Select(record => record.Text).Should().Equal("partial", "two");
        second.NextOffset.Should().Be(new FileInfo(path).Length);
        second.AtEnd.Should().BeTrue();
    }

    [Fact]
    public async Task CursorResetsWhenTheFileShrinks()
    {
        using var tree = new TempTree();
        var path = tree.PathOf("game.log");
        await File.WriteAllTextAsync(path, "old one\nold two\n");
        var oldLength = new FileInfo(path).Length;

        await File.WriteAllTextAsync(path, "new\n");
        var tail = await LogTailReader.ReadSinceAsync(path, new LogCursor(oldLength));

        tail.Reset.Should().BeTrue();
        tail.Records.Select(record => record.Text).Should().Equal("new");
        tail.NextOffset.Should().Be(new FileInfo(path).Length);
    }

    [Fact]
    public async Task GzipReadKeepsTheRequestedTailAndCountsLines()
    {
        using var tree = new TempTree();
        var path = tree.PathOf("old.log.gz");
        await using (var output = File.Create(path))
        await using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
        await using (var writer = new StreamWriter(gzip))
            await writer.WriteAsync("[INFO] one\n[WARN] two\n[ERROR] three\n");

        var tail = await LogTailReader.ReadAsync(path, new LogTailOptions { Lines = 2 });

        tail.Records.Select(record => record.Text).Should().Equal(
            "[WARN] two", "[ERROR] three");
        tail.Records.Select(record => record.Level).Should().Equal(LogLevel.Warn, LogLevel.Error);
        tail.TotalLines.Should().Be(3);
        tail.StartLine.Should().Be(1);
        tail.NextOffset.Should().Be(new FileInfo(path).Length);
    }

    [Fact]
    public async Task FollowYieldsNewBatchesAndStopsOnCancellation()
    {
        using var tree = new TempTree();
        var path = tree.PathOf("game.log");
        await File.WriteAllTextAsync(path, "start\n");
        using var cancel = new CancellationTokenSource();
        await using var batches = LogTailReader.FollowAsync(
                path,
                new LogCursor(0),
                new LogTailOptions { Lines = 10 },
                TimeSpan.FromMilliseconds(10),
                cancel.Token)
            .GetAsyncEnumerator();

        (await batches.MoveNextAsync()).Should().BeTrue();
        batches.Current.Records.Select(record => record.Text).Should().Equal("start");

        await File.AppendAllTextAsync(path, "next\n");
        (await batches.MoveNextAsync()).Should().BeTrue();
        batches.Current.Records.Select(record => record.Text).Should().Equal("next");

        cancel.Cancel();
        var stopped = async () =>
        {
            await batches.MoveNextAsync();
        };
        await stopped.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("identity-token=SECRET123", "identity-token=[redacted]")]
    [InlineData("--session-token CLI456", "--session-token [redacted]")]
    [InlineData("Authorization: Bearer abcdefghij", "Authorization=[redacted]")]
    [InlineData("accessToken=0abc", "accessToken=[redacted]")]
    [InlineData("--accessToken 0abc", "--accessToken [redacted]")]
    [InlineData("plain line", "plain line")]
    public void RedactsCredentialShapes(string line, string expected)
    {
        LogRedactor.Redact(line).Should().Be(expected);
    }

    [Fact]
    public async Task EmptyFileReturnsAnEmptyTail()
    {
        using var tree = new TempTree();
        var path = tree.PathOf("empty.log");
        await File.WriteAllTextAsync(path, string.Empty);

        var tail = await LogTailReader.ReadAsync(path);

        tail.Records.Should().BeEmpty();
        tail.TotalLines.Should().Be(0);
        tail.Truncated.Should().BeFalse();
    }

    [Fact]
    public void LogStreamFramesRoundTripAndRejectOtherLines()
    {
        var record = new LogRecord("[main/WARN]: disk is slow", LogLevel.Warn);

        var frame = LogStream.Format(record);

        frame.Should().Contain("\"type\":\"log\"").And.Contain("\"level\":\"warn\"");
        LogStream.TryParse(frame, out var level, out var message).Should().BeTrue();
        level.Should().Be(LogLevel.Warn);
        message.Should().Be(record.Text);

        LogStream.TryParse("plain stderr", out _, out _).Should().BeFalse();
        LogStream.TryParse("{\"type\":\"progress\"}", out _, out _).Should().BeFalse();
        LogStream.TryParse(
            "{\"type\":\"log\",\"level\":\"custom\",\"message\":\"kept\"}",
            out var unknown,
            out var kept).Should().BeTrue();
        unknown.Should().Be(LogLevel.Unknown);
        kept.Should().Be("kept");
    }

    [Fact]
    public void LogStreamWritesHumanAndMachineForms()
    {
        using var machine = new StringWriter();
        using var human = new StringWriter();

        LogStream.Write(machine, new LogRecord("started", LogLevel.Info), machineReadable: true);
        LogStream.Write(human, new LogRecord("started", LogLevel.Info), machineReadable: false);
        LogStream.Write(human, new LogRecord("plain", LogLevel.Unknown), machineReadable: false);

        machine.ToString().Trim().Should().Be(
            "{\"type\":\"log\",\"level\":\"info\",\"message\":\"started\"}");
        human.ToString().Should().Be("[info] started\nplain\n");
    }
}
