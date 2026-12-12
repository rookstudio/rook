using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class ContentDownloadQueueTests
{
    [Fact]
    public async Task EnqueueDeduplicatesByDestinationAndDigestAndKeepsAliases()
    {
        using var tree = new TempTree();
        using var http = new HttpClient();
        var source = tree.PathOf("source.bin");
        await File.WriteAllTextAsync(source, "payload");
        var digest = AtomicFile.Sha256File(source);
        var destination = tree.PathOf("dest.bin");
        var queue = new ContentDownloadQueue(tree.PathOf("queue"), http);

        var first = await queue.EnqueueAsync(new ContentDownloadRequest(
            new Uri(source), destination, digest));
        var second = await queue.EnqueueAsync(new ContentDownloadRequest(
            new Uri("https://example.invalid/other"), destination, digest));

        first.Id.Should().Be(second.Id);
        second.Aliases.Should().Contain("https://example.invalid/other");
        (await queue.ListAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task DifferentDigestAtOneDestinationIsRefused()
    {
        using var tree = new TempTree();
        using var http = new HttpClient();
        var queue = new ContentDownloadQueue(tree.PathOf("queue"), http);
        var destination = tree.PathOf("dest.bin");

        await queue.EnqueueAsync(new ContentDownloadRequest(
            new Uri("https://example.invalid/a"), destination, new string('a', 64)));

        var act = () => queue.EnqueueAsync(new ContentDownloadRequest(
            new Uri("https://example.invalid/b"), destination, new string('b', 64)));

        (await act.Should().ThrowAsync<ContentDownloadException>())
            .Which.Code.Should().Be(ContentDownloadErrorCodes.DestinationConflict);
    }

    [Fact]
    public async Task DestinationsThatDifferOnlyByCaseAreDistinctOnCaseSensitiveHosts()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            return;
        using var tree = new TempTree();
        using var http = new HttpClient();
        var queue = new ContentDownloadQueue(tree.PathOf("queue"), http);
        var upper = tree.PathOf("Mods/A.bin");
        var lower = tree.PathOf("mods/a.bin");

        var first = await queue.EnqueueAsync(new ContentDownloadRequest(
            new Uri("https://example.invalid/a"), upper, new string('a', 64)));
        var second = await queue.EnqueueAsync(new ContentDownloadRequest(
            new Uri("https://example.invalid/b"), lower, new string('b', 64)));

        first.Id.Should().NotBe(second.Id);
        (await queue.ListAsync()).Should().HaveCount(2);
    }

    [Fact]
    public async Task PauseResumeAndCancelAreDurableStatuses()
    {
        using var tree = new TempTree();
        using var http = new HttpClient();
        var state = tree.PathOf("queue");
        var queue = new ContentDownloadQueue(state, http);
        var item = await queue.EnqueueAsync(new ContentDownloadRequest(
            new Uri("https://example.invalid/a"), tree.PathOf("dest.bin"), new string('a', 64)));

        (await queue.PauseAsync(item.Id)).Status.Should().Be(ContentDownloadStatuses.Paused);
        (await new ContentDownloadQueue(state, http).ListAsync())
            .Single().Status.Should().Be(ContentDownloadStatuses.Paused);
        (await queue.ResumeAsync(item.Id)).Status.Should().Be(ContentDownloadStatuses.Queued);
        (await queue.CancelAsync(item.Id)).Status.Should().Be(ContentDownloadStatuses.Cancelled);
        (await queue.ResumeAsync(item.Id)).Status.Should().Be(ContentDownloadStatuses.Queued);
    }

    [Fact]
    public async Task RunRefusesAPausedItemUntilItIsResumed()
    {
        using var tree = new TempTree();
        using var http = new HttpClient();
        var queue = new ContentDownloadQueue(tree.PathOf("queue"), http);
        var item = await queue.EnqueueAsync(new ContentDownloadRequest(
            new Uri("https://example.invalid/a"), tree.PathOf("dest.bin"), new string('a', 64)));
        await queue.PauseAsync(item.Id);

        var act = () => queue.RunAsync(item.Id);

        (await act.Should().ThrowAsync<ContentDownloadException>())
            .Which.Code.Should().Be(ContentDownloadErrorCodes.Invalid);
        (await queue.ListAsync()).Single().Status.Should().Be(ContentDownloadStatuses.Paused);
        (await queue.ResumeAsync(item.Id)).Status.Should().Be(ContentDownloadStatuses.Queued);
    }

    [Fact]
    public async Task RunDownloadsVerifiesAndCompletesTheItem()
    {
        using var tree = new TempTree();
        using var http = new HttpClient();
        var source = tree.PathOf("source.bin");
        await File.WriteAllTextAsync(source, "payload");
        var destination = tree.PathOf("dest.bin");
        var digest = AtomicFile.Sha256File(source);
        var queue = new ContentDownloadQueue(tree.PathOf("queue"), http);
        var item = await queue.EnqueueAsync(new ContentDownloadRequest(
            new Uri(source), destination, digest, new FileInfo(source).Length));

        var completed = await queue.RunAsync(item.Id);

        completed.Should().ContainSingle();
        completed[0].Status.Should().Be(ContentDownloadStatuses.Completed);
        completed[0].Downloaded.Should().Be(new FileInfo(source).Length);
        (await File.ReadAllTextAsync(destination)).Should().Be("payload");
        (await queue.ListAsync()).Single().Status.Should().Be(ContentDownloadStatuses.Completed);
    }

    [Fact]
    public async Task InvalidDigestAndStateAreTypedRefusals()
    {
        using var tree = new TempTree();
        using var http = new HttpClient();
        var queue = new ContentDownloadQueue(tree.PathOf("queue"), http);

        var invalid = () => queue.EnqueueAsync(new ContentDownloadRequest(
            new Uri("https://example.invalid/a"), tree.PathOf("dest.bin"), "not-a-digest"));
        (await invalid.Should().ThrowAsync<ContentDownloadException>())
            .Which.Code.Should().Be(ContentDownloadErrorCodes.Invalid);

        Directory.CreateDirectory(tree.PathOf("bad"));
        await File.WriteAllTextAsync(tree.PathOf("bad/downloads.queue.json"), "{broken");
        var bad = new ContentDownloadQueue(tree.PathOf("bad"), http);
        var act = () => bad.ListAsync();
        (await act.Should().ThrowAsync<ContentDownloadException>())
            .Which.Code.Should().Be(ContentDownloadErrorCodes.StateInvalid);
    }
}
