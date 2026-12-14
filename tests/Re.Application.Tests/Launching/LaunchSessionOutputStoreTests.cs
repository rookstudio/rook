using FluentAssertions;
using Re.Application.Launching;
using Re.Product;

namespace Re.Application.Tests.Launching;

public sealed class LaunchSessionOutputStoreTests
{
    [Fact]
    public async Task RecordAndLatestRoundTripTheWrittenLogAndMetadata()
    {
        var root = NewRoot();
        try
        {
            var store = new LaunchSessionOutputStore(Path.Combine(root, "outputs"));
            var started = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
            var ended = started.AddSeconds(12);
            var saved = await store.RecordAsync(
                new LaunchSessionOutput(
                    "eco:test", "main", "session-1", "/ignored/path", 9, started, ended, "boom"),
                "standard output",
                "standard error");

            saved.Path.Should().NotBe("/ignored/path");
            File.Exists(saved.Path).Should().BeTrue();
            var log = await File.ReadAllTextAsync(saved.Path);
            log.Should().Contain("standard output")
                .And.Contain("standard error")
                .And.Contain("--- stderr ---");

            var latest = await store.LatestAsync("eco:test", "main");
            latest.Should().Be(new LaunchSessionOutput(
                "eco:test", "main", "session-1", saved.Path, 9, started, ended, "boom"));

            (await store.LatestAsync("eco:test")).Should().Be(latest);
            (await store.LatestAsync("eco:test", "other")).Should().BeNull();
            (await store.LatestAsync("eco:other")).Should().BeNull();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task LatestChoosesNewestForTheGameAndOptionalInstance()
    {
        var root = NewRoot();
        try
        {
            var store = new LaunchSessionOutputStore(Path.Combine(root, "outputs"));
            var start = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);
            await store.RecordAsync(
                new LaunchSessionOutput("eco:test", "main", "old", "", 0, start),
                "old",
                null);
            await store.RecordAsync(
                new LaunchSessionOutput("eco:test", "alt", "new", "", 0, start.AddMinutes(5)),
                "new",
                null);
            await store.RecordAsync(
                new LaunchSessionOutput("eco:test", "main", "middle", "", 0, start.AddMinutes(2)),
                "middle",
                null);
            await store.RecordAsync(
                new LaunchSessionOutput("eco:other", "main", "other", "", 0, start.AddMinutes(10)),
                "other",
                null);

            (await store.LatestAsync("eco:test"))!.SessionId.Should().Be("new");
            (await store.LatestAsync("eco:test", "main"))!.SessionId.Should().Be("middle");
            (await store.LatestAsync("eco:test", "alt"))!.SessionId.Should().Be("new");
            (await store.LatestAsync("eco:other"))!.SessionId.Should().Be("other");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task TraversalShapedIdentifiersStillWriteInsideTheStoreDirectory()
    {
        var root = NewRoot();
        try
        {
            var directory = Path.Combine(root, "outputs");
            var store = new LaunchSessionOutputStore(directory);
            var malicious = await store.RecordAsync(
                new LaunchSessionOutput(
                    "../../escape", "..\\..\\instance", "../../../etc/passwd", "", 0,
                    DateTimeOffset.UtcNow),
                "stdout",
                "stderr");

            var fullDirectory = Path.GetFullPath(directory);
            Path.GetDirectoryName(Path.GetFullPath(malicious.Path)).Should().Be(fullDirectory);
            File.Exists(malicious.Path).Should().BeTrue();
            Directory.EnumerateFileSystemEntries(fullDirectory).Should()
                .OnlyContain(path => string.Equals(
                    Path.GetDirectoryName(Path.GetFullPath(path)),
                    fullDirectory,
                    StringComparison.Ordinal));

            var latest = await store.LatestAsync("../../escape", "..\\..\\instance");
            latest.Should().NotBeNull();
            latest!.SessionId.Should().Be("../../../etc/passwd");
            latest.Path.Should().Be(malicious.Path);
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task MissingAndCorruptRecordsReturnNullInsteadOfThrowing()
    {
        var root = NewRoot();
        try
        {
            var missing = new LaunchSessionOutputStore(Path.Combine(root, "missing"));
            (await missing.LatestAsync("eco:test")).Should().BeNull();

            var directory = Path.Combine(root, "outputs");
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, "broken.json"), "{ not json");
            await File.WriteAllTextAsync(
                Path.Combine(directory, "tampered.json"),
                """
                {"gameId":"eco:test","sessionId":"x","logFile":"../outside.log","startedAt":"2026-01-01T00:00:00Z"}
                """);
            var store = new LaunchSessionOutputStore(directory);

            (await store.LatestAsync("eco:test")).Should().BeNull();

            var saved = await store.RecordAsync(
                new LaunchSessionOutput(
                    "eco:test", null, "good", "", 0, new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero)),
                "ok",
                null);
            var latest = await store.LatestAsync("eco:test");
            latest.Should().NotBeNull();
            latest!.Path.Should().Be(saved.Path);
            latest.SessionId.Should().Be("good");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"re-launch-output-store-{Guid.NewGuid():N}");
}
