using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Re.Abi;
using Re.Application.Captures;
using Re.Contracts.Commands;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>The platform-wide capture surface. It discovers <see cref="ICaptureSource"/> on the game
/// contributions the host already registered, so a game needs no second registration and the
/// platform never names one. The game declares roots; the shared workflow owns the bounded index,
/// and this plugin only opens or copies a resolved local file.</summary>
[Payload(typeof(LauncherCaptureList))]
[Command("re.platform/captures.list", Summary = "List game captures",
    Description =
        "Lists indexed screenshots and clips newest first. The game declares its capture roots and "
        + "extensions; the platform reads file metadata only and never decodes the media.",
    Examples = new[] {
        "rl captures list",
        "rl captures list --game eco:example --instance main --limit 20",
    })]
internal sealed class CaptureListCommand(ICaptureOperations service)
    : ProductCommand<ICaptureOperations, CaptureListInput>(service, "captures.list");

internal sealed record CaptureListInput(
    [property: Option("--game", help: "Only list captures from this game.")]
    string? Game = null,
    [property: Option("--instance", help: "Only list this instance's captures; 'global' lists user-wide roots.")]
    string? Instance = null,
    [property: Option("--source", help: "Only list this declared capture root id.")]
    string? Source = null,
    [property: Option("--limit", help: "Maximum captures to return (default 100, max 1000).")]
    int Limit = CaptureWorkflow.DefaultLimit);

[Payload(typeof(LauncherCaptureView))]
[Command("re.platform/captures.open", Summary = "Open a capture or print its path",
    Description =
        "Resolves one capture id and hands the local file to the operating system. With --path it "
        + "prints the resolved path instead, which is useful from a headless session.",
    Examples = new[] {
        "rl captures open 0123456789abcdef",
        "rl captures open 0123456789abcdef --path",
    })]
internal sealed class CaptureOpenCommand(ICaptureOperations service)
    : ProductCommand<ICaptureOperations, CaptureOpenInput>(service, "captures.open");

internal sealed record CaptureOpenInput(
    [property: Argument("capture", help: "The capture id as a listing shows it.")]
    string Capture,
    [property: Option("--game", help: "Game that owns the capture.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance that owns the capture; 'global' for a user-wide capture.")]
    string? Instance = null,
    [property: Option("--source", help: "Declared capture root that holds the capture.")]
    string? Source = null,
    [property: Flag("--path", help: "Print the resolved local path instead of opening it.")]
    bool PathOnly = false);

[Payload(typeof(LauncherCaptureShareView))]
[Command("re.platform/captures.share", Summary = "Copy a capture to a directory",
    Description =
        "Copies one capture into a person-chosen directory for dragging into a chat or a cloud "
        + "folder. The original stays in place and an existing file is never overwritten.",
    Examples = new[] {
        "rl captures share 0123456789abcdef --to ~/Pictures",
        "rl captures share 0123456789abcdef --to /media/usb --game eco:example",
    })]
internal sealed class CaptureShareCommand(ICaptureOperations service)
    : ProductCommand<ICaptureOperations, CaptureShareInput>(service, "captures.share");

internal sealed record CaptureShareInput(
    [property: Argument("capture", help: "The capture id as a listing shows it.")]
    string Capture,
    [property: Option("--to", help: "Destination directory for the copy.")]
    string? To = null,
    [property: Option("--game", help: "Game that owns the capture.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance that owns the capture; 'global' for a user-wide capture.")]
    string? Instance = null,
    [property: Option("--source", help: "Declared capture root that holds the capture.")]
    string? Source = null);

internal sealed class CaptureProductPlugin(IGameStatusRegistry games) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.captures");

    public void Configure(IPluginBuilder builder)
    {
        var workflow = new CaptureWorkflow(games);
        builder.Export<ICaptureOperations>(_ => new CaptureOperationsAdapter(workflow));
        builder.AddCommand<CaptureListCommand, CaptureListInput, ProductCommandResult>();
        builder.AddCommand<CaptureOpenCommand, CaptureOpenInput, ProductCommandResult>();
        builder.AddCommand<CaptureShareCommand, CaptureShareInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class CaptureOperationsAdapter(CaptureWorkflow workflow) : ICaptureOperations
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
                ("captures.list", CaptureListInput value) => await ListAsync(value, ct),
                ("captures.open", CaptureOpenInput value) => await OpenAsync(value, ct),
                ("captures.share", CaptureShareInput value) => await ShareAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Capture operation '{operation}' is not available in this build."),
            };
        }
        catch (CaptureException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> ListAsync(
        CaptureListInput input,
        CancellationToken ct)
    {
        var listing = await workflow.ListAsync(
                input.Game, input.Instance, input.Source, input.Limit, ct)
            .ConfigureAwait(false);
        var rows = listing.Captures.Select(View).ToArray();
        var payload = new LauncherCaptureList(rows, listing.Truncated, listing.Warnings);
        var fields = new List<ResultField>
        {
            new("Captures", rows.Length.ToString(CultureInfo.InvariantCulture)),
        };
        if (listing.Truncated)
            fields.Add(new ResultField("Truncated", "yes"));
        fields.AddRange(listing.Warnings.Select(warning => new ResultField("Warning", warning)));

        var notes = listing.Warnings.Select(message => PresentedField.Of("Warning", message)).ToList();
        if (listing.Truncated)
            notes.Add(PresentedField.Of("Advice", "Partial list. Narrow the filters or adjust --limit."));
        if (rows.Length == 0)
        {
            notes.Insert(0, PresentedField.Of("", "No captures match this selection."));
            notes.Add(PresentedField.Of("Next", "rl captures list --help"));
            return new RichProductResult(true, fields, PresentationView.Detail("Captures", notes), payload);
        }

        // A single source needs one caption. Mixed results keep their chronological order.
        var first = rows[0];
        var sameSource = rows.All(row => row.GameId == first.GameId
            && InstanceLabel(row) == InstanceLabel(first)
            && row.SourceId == first.SourceId);
        var title = $"Captures ({rows.Length})";
        if (sameSource)
            title += $" · {first.GameId} / {InstanceLabel(first)} / {first.SourceId}";
        var columns = new List<string> { "File", "Capture ID", "Modified", "Size" };
        if (!sameSource)
            columns.AddRange(["Game", "Instance", "Source"]);
        var table = ProductPresentation.Table(title, columns, listing.Captures.Select(capture =>
        {
            var cells = new List<PresentedValue>
            {
                new(capture.FileName), new(capture.CaptureId, Emphasis.Accent),
                new(DisplayModified(capture.ModifiedUtc), Emphasis.Muted), new(FormatSize(capture.Size)),
            };
            if (!sameSource)
                cells.AddRange([new(capture.GameId), new(InstanceLabel(capture)), new(capture.SourceId)]);
            return cells;
        }));
        notes.Add(PresentedField.Of("Next", $"rl captures open {first.CaptureId} --path"));
        var view = new PresentationView([.. table.Sections, new FieldsSection(notes)]);
        return new RichProductResult(true, fields, view, payload);
    }

    private async Task<ProductCommandResult> OpenAsync(
        CaptureOpenInput input,
        CancellationToken ct)
    {
        var capture = await workflow.ResolveAsync(
                input.Capture, input.Game, input.Instance, input.Source, ct)
            .ConfigureAwait(false);
        if (!input.PathOnly)
            Open(capture.Path);

        var fields = new[]
        {
            new ResultField("Capture", capture.CaptureId),
            new ResultField("File", capture.FileName),
            new ResultField("Path", capture.Path),
            new ResultField("Game", $"{capture.GameId}/{InstanceLabel(capture)}"),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Capture resolved", fields), View(capture));
    }

    private async Task<ProductCommandResult> ShareAsync(
        CaptureShareInput input,
        CancellationToken ct)
    {
        var share = await workflow.ShareAsync(
                input.Capture, input.To ?? string.Empty, input.Game, input.Instance, input.Source,
                ct)
            .ConfigureAwait(false);
        var fields = new[]
        {
            new ResultField("Capture", share.Capture.CaptureId),
            new ResultField("Source", share.Capture.Path),
            new ResultField("Destination", share.Destination),
            new ResultField("Bytes", share.Bytes.ToString(CultureInfo.InvariantCulture)),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Capture copied", fields),
            new LauncherCaptureShareView(
                share.Capture.CaptureId,
                share.Capture.Path,
                share.Destination,
                share.Bytes));
    }

    private static LauncherCaptureView View(CaptureEntry capture) => new(
        capture.CaptureId,
        capture.GameId,
        InstanceLabel(capture),
        capture.SourceId,
        capture.FileName,
        capture.Path,
        capture.MediaKind,
        capture.Size,
        capture.ModifiedUtc);

    private static string InstanceLabel(CaptureEntry capture) =>
        capture.InstanceId ?? CaptureInstanceIds.Global;

    private static string InstanceLabel(LauncherCaptureView capture) => capture.InstanceId;

    private static void Open(string path)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true,
            });
            if (process is null)
                throw new CaptureException(
                    CaptureErrorCodes.OpenFailed,
                    $"The operating system did not accept '{path}'.");
        }
        catch (Exception exception) when (
            exception is Win32Exception or InvalidOperationException or PlatformNotSupportedException
                or FileNotFoundException)
        {
            throw new CaptureException(
                CaptureErrorCodes.OpenFailed,
                $"Could not open '{path}': {exception.Message}");
        }
    }

    private static string DisplayModified(string value) =>
        DateTimeOffset.TryParse(
            value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var modified)
            ? modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : value;

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KiB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MiB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.#} GiB",
    };
}
