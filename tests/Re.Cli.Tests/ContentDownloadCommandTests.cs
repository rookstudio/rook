using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Application;
using Re.Cli.App;
using Re.GameKit;
using Re.Product;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

public sealed class ContentDownloadCommandTests
{
    [Fact]
    public async Task EnqueueRunAndListExposeTheDurableQueue()
    {
        var directory = Directory.CreateTempSubdirectory("rl-downloads-");
        try
        {
            using var http = new HttpClient();
            var source = Path.Combine(directory.FullName, "source.bin");
            await File.WriteAllTextAsync(source, "payload");
            var digest = AtomicFile.Sha256File(source);
            var destination = Path.Combine(directory.FullName, "dest.bin");
            var operations = new ContentDownloadOperations(
                new ContentDownloadQueue(Path.Combine(directory.FullName, "queue"), http));

            var enqueued = await operations.ExecuteAsync(
                "content.download.enqueue",
                new ContentDownloadEnqueueInput(new Uri(source).AbsoluteUri, destination, digest),
                new NoContext(),
                CancellationToken.None);
            enqueued.Succeeded.Should().BeTrue(enqueued.Error?.Message);
            var item = enqueued.Payload.Should().BeOfType<ContentDownloadItem>().Subject;

            var run = await operations.ExecuteAsync(
                "content.download.run",
                new ContentDownloadRunInput(item.Id, Yes: true),
                new NoContext(),
                CancellationToken.None);
            run.Succeeded.Should().BeTrue(run.Error?.Message);
            run.Payload.Should().BeOfType<ContentDownloadList>()
                .Which.Items.Single().Status.Should().Be(ContentDownloadStatuses.Completed);
            (await File.ReadAllTextAsync(destination)).Should().Be("payload");

            var list = await operations.ExecuteAsync(
                "content.download.list",
                new ContentDownloadListInput(),
                new NoContext(),
                CancellationToken.None);
            list.Payload.Should().BeOfType<ContentDownloadList>()
                .Which.Items.Should().ContainSingle();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RunWithoutYesIsRefusedBeforeAnyTransfer()
    {
        var directory = Directory.CreateTempSubdirectory("rl-downloads-");
        try
        {
            using var http = new HttpClient();
            var queue = new ContentDownloadQueue(directory.FullName, http);
            var operations = new ContentDownloadOperations(queue);
            var item = await queue.EnqueueAsync(new ContentDownloadRequest(
                new Uri("https://example.invalid/a"), Path.Combine(directory.FullName, "a.bin"),
                new string('a', 64)));

            var result = await operations.ExecuteAsync(
                "content.download.run",
                new ContentDownloadRunInput(item.Id),
                new NoContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Should().Be(ContentDownloadErrorCodes.Invalid);
            (await queue.ListAsync()).Single().Status.Should().Be(ContentDownloadStatuses.Queued);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");

        public ILogger Log => NullLogger.Instance;

        public IJobs Jobs { get; } = new InMemoryJobs();

        public IPrompt Prompt => throw new NotSupportedException();

        public IServiceProvider Services { get; } = new Empty();

        private sealed class Empty : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
