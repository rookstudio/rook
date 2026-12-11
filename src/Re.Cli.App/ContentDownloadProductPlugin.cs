using Re.Abi;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>The durable download queue surface. It is explicit: enqueue records intent, run
/// transfers and verifies, pause/resume/cancel change only the durable item state. A running
/// transfer is not preempted from another process; the verified .part is resumed on the next run.</summary>
internal sealed class ContentDownloadProductPlugin(ContentDownloadQueue queue) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.downloads");

    public void Configure(IPluginBuilder builder)
    {
        var operations = new ContentDownloadOperations(queue);
        builder.Export<IContentDownloadOperations>(_ => operations);
        builder.AddCommand<ContentDownloadListCommand, ContentDownloadListInput, ProductCommandResult>();
        builder.AddCommand<ContentDownloadEnqueueCommand, ContentDownloadEnqueueInput,
            ProductCommandResult>();
        builder.AddCommand<ContentDownloadPauseCommand, ContentDownloadIdInput, ProductCommandResult>();
        builder.AddCommand<ContentDownloadResumeCommand, ContentDownloadIdInput, ProductCommandResult>();
        builder.AddCommand<ContentDownloadCancelCommand, ContentDownloadIdInput, ProductCommandResult>();
        builder.AddCommand<ContentDownloadRunCommand, ContentDownloadRunInput, ProductCommandResult>();
        builder.AddCommand<ContentDownloadRunAllCommand, ContentDownloadRunAllInput,
            ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal interface IContentDownloadOperations : IProductOperations;

[Command("re.platform/content.download.list", Summary = "List durable content downloads",
    PayloadType = "ContentDownloadList",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Lists queued, running, paused, completed, failed and cancelled transfers with their "
        + "destination, digest, byte counts and last error. It never starts a transfer.",
    Examples = new[] { "rl content download list --json" })]
internal sealed class ContentDownloadListCommand(IContentDownloadOperations service)
    : ProductCommand<IContentDownloadOperations, ContentDownloadListInput>(
        service, "content.download.list");

internal sealed record ContentDownloadListInput;

[Command("re.platform/content.download.enqueue", Summary = "Queue a verified content download",
    PayloadType = "ContentDownloadItem",
    Description =
        "Records an absolute destination and its required SHA-256. The same destination and "
        + "digest dedupe; another URL for the same bytes is kept as an alias. It writes no file.",
    Examples = new[]
    {
        "rl content download enqueue https://example.invalid/mod.jar --destination /tmp/mod.jar --sha256 <hex>",
    })]
internal sealed class ContentDownloadEnqueueCommand(IContentDownloadOperations service)
    : ProductCommand<IContentDownloadOperations, ContentDownloadEnqueueInput>(
        service, "content.download.enqueue");

internal sealed record ContentDownloadEnqueueInput(
    [property: Argument("url", help: "Absolute http(s) or file URL.")]
    string Url,
    [property: Option("--destination", help: "Absolute destination path.")]
    string Destination,
    [property: Option("--sha256", help: "Required lowercase 64-hex SHA-256.")]
    string Sha256,
    [property: Option("--size", help: "Expected byte size; 0 means unknown.")]
    int Size = 0);

[Command("re.platform/content.download.pause", Summary = "Pause a queued content download",
    PayloadType = "ContentDownloadItem",
    Description = "Marks a queued or running item paused. It does not kill another process; the "
        + "verified part is resumed by the next run.",
    Examples = new[] { "rl content download pause dl-0123456789abcdef" })]
internal sealed class ContentDownloadPauseCommand(IContentDownloadOperations service)
    : ProductCommand<IContentDownloadOperations, ContentDownloadIdInput>(
        service, "content.download.pause");

[Command("re.platform/content.download.resume", Summary = "Resume a paused or failed download",
    PayloadType = "ContentDownloadItem",
    Description = "Makes a paused, failed or cancelled item eligible for the next run.",
    Examples = new[] { "rl content download resume dl-0123456789abcdef" })]
internal sealed class ContentDownloadResumeCommand(IContentDownloadOperations service)
    : ProductCommand<IContentDownloadOperations, ContentDownloadIdInput>(
        service, "content.download.resume");

[Command("re.platform/content.download.cancel", Summary = "Cancel a content download",
    PayloadType = "ContentDownloadItem",
    Description = "Marks a non-completed item cancelled; its verified part is left for an explicit resume.",
    Examples = new[] { "rl content download cancel dl-0123456789abcdef" })]
internal sealed class ContentDownloadCancelCommand(IContentDownloadOperations service)
    : ProductCommand<IContentDownloadOperations, ContentDownloadIdInput>(
        service, "content.download.cancel");

internal sealed record ContentDownloadIdInput(
    [property: Argument("id", help: "Queue item id.")]
    string Id);

[Command("re.platform/content.download.run", Summary = "Run one queued content download",
    PayloadType = "ContentDownloadList",
    Execution = CommandExecution.LongRunning,
    Description =
        "Downloads and verifies one item, preserving its verified .part on cancellation. "
        + "Refuses without --yes.",
    Examples = new[] { "rl content download run dl-0123456789abcdef --yes" })]
internal sealed class ContentDownloadRunCommand(IContentDownloadOperations service)
    : ProductCommand<IContentDownloadOperations, ContentDownloadRunInput>(
        service, "content.download.run");

internal sealed record ContentDownloadRunInput(
    [property: Argument("id", help: "Queue item id.")]
    string Id,
    [property: Flag("--yes", help: "Confirm the write.", Effect = ParamEffect.Write)]
    bool Yes = false);

[Command("re.platform/content.download.run-all", Summary = "Run every queued content download",
    PayloadType = "ContentDownloadList",
    Execution = CommandExecution.LongRunning,
    Description = "Runs queued items in creation order; a failure does not stop later items. Refuses without --yes.",
    Examples = new[] { "rl content download run-all --yes" })]
internal sealed class ContentDownloadRunAllCommand(IContentDownloadOperations service)
    : ProductCommand<IContentDownloadOperations, ContentDownloadRunAllInput>(
        service, "content.download.run-all");

internal sealed record ContentDownloadRunAllInput(
    [property: Flag("--yes", help: "Confirm the writes.", Effect = ParamEffect.Write)]
    bool Yes = false);

internal sealed class ContentDownloadOperations(ContentDownloadQueue queue) : IContentDownloadOperations
{
    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return (operation, input) switch
            {
                ("content.download.list", ContentDownloadListInput) => await ListAsync(ct)
                    .ConfigureAwait(false),
                ("content.download.enqueue", ContentDownloadEnqueueInput value) =>
                    await EnqueueAsync(value, ct).ConfigureAwait(false),
                ("content.download.pause", ContentDownloadIdInput value) =>
                    Item(await queue.PauseAsync(value.Id, ct).ConfigureAwait(false)),
                ("content.download.resume", ContentDownloadIdInput value) =>
                    Item(await queue.ResumeAsync(value.Id, ct).ConfigureAwait(false)),
                ("content.download.cancel", ContentDownloadIdInput value) =>
                    Item(await queue.CancelAsync(value.Id, ct).ConfigureAwait(false)),
                ("content.download.run", ContentDownloadRunInput value) =>
                    await RunAsync(value.Yes, value.Id, ct).ConfigureAwait(false),
                ("content.download.run-all", ContentDownloadRunAllInput value) =>
                    await RunAsync(value.Yes, null, ct).ConfigureAwait(false),
                _ => ProductCommandResult.Failure(
                    $"Download operation '{operation}' is not available in this build."),
            };
        }
        catch (ContentDownloadException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> ListAsync(CancellationToken ct)
    {
        var items = await queue.ListAsync(ct).ConfigureAwait(false);
        return View(new ContentDownloadList(items));
    }

    private async Task<ProductCommandResult> EnqueueAsync(
        ContentDownloadEnqueueInput input,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(input.Url, UriKind.Absolute, out var url))
            throw new ContentDownloadException(
                ContentDownloadErrorCodes.Invalid, "The URL must be absolute.");
        var item = await queue.EnqueueAsync(
                new ContentDownloadRequest(
                    url,
                    input.Destination,
                    input.Sha256,
                    input.Size > 0 ? input.Size : null),
                ct)
            .ConfigureAwait(false);
        return Item(item);
    }

    private async Task<ProductCommandResult> RunAsync(
        bool confirmed,
        string? id,
        CancellationToken ct)
    {
        if (!confirmed)
            throw new ContentDownloadException(
                ContentDownloadErrorCodes.Invalid,
                "Downloading writes files. Re-run with --yes.");
        var items = await queue.RunAsync(
                id,
                progress: null,
                ct)
            .ConfigureAwait(false);
        return View(new ContentDownloadList(items));
    }

    private static ProductCommandResult Item(ContentDownloadItem item)
    {
        var fields = Fields(item);
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Content download", fields),
            item);
    }

    private static ProductCommandResult View(ContentDownloadList list)
    {
        if (list.Items.Count == 0)
        {
            return new RichProductResult(
                true,
                [new ResultField("Downloads", "none")],
                ProductPresentation.Panel("Content downloads", [new ResultField("Downloads", "none")]),
                list);
        }

        var fields = list.Items.Select(item => new ResultField(
            item.Id,
            $"{item.Status}; {item.Downloaded}/{item.Total?.ToString() ?? "?"} bytes"
            + (item.Error is null ? string.Empty : $" — {item.Error}"))).ToArray();
        var table = ProductPresentation.Table(
            "Content downloads",
            ["Id", "Status", "Destination", "Digest", "Bytes", "Error"],
            list.Items.Select(item => new[]
            {
                ProductPresentation.Cell(item.Id, Emphasis.Accent),
                ProductPresentation.Cell(item.Status),
                ProductPresentation.Cell(item.Destination, Emphasis.Muted),
                ProductPresentation.Cell(item.Sha256[..12], Emphasis.Muted),
                ProductPresentation.Cell($"{item.Downloaded}/{item.Total?.ToString() ?? "?"}"),
                ProductPresentation.Cell(item.Error),
            }));
        return new RichProductResult(true, fields, table, list);
    }

    private static IReadOnlyList<ResultField> Fields(ContentDownloadItem item) =>
    [
        new("Id", item.Id),
        new("Status", item.Status),
        new("Destination", item.Destination),
        new("Digest", item.Sha256),
        new("Bytes", $"{item.Downloaded}/{item.Total?.ToString() ?? "?"}"),
        new("Aliases", item.Aliases.Count.ToString()),
        new("Error", item.Error ?? "none"),
    ];
}
