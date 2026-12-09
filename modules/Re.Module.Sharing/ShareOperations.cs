using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Re.Abi;
using Re.GameKit;
using Re.Product.Sharing;
using Re.Sharing;
using Re.Vocab.Core;

namespace Re.Module.Sharing;

/// <summary>Registers the sharing use cases and command declarations. The manager owns every rule;
/// this plugin only maps inputs to calls and results to the shared product shape. In the long-lived
/// daemon it also owns the tracked-feed timer, so a followed profile stays current without a person
/// running a command.</summary>
internal sealed class ShareProductPlugin(
    ShareManager manager,
    bool isDaemon,
    bool machineReadable,
    IShareConsole console) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.sharing");
    private CancellationTokenSource? _timer;
    private Task? _loop;

    public void Configure(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Component<ShareRecord>();
        builder.Export<IShareOperations>(_ => new ShareOperations(manager, machineReadable, console));
        builder.AddShareCommands();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        if (!isDaemon)
            return Task.CompletedTask;
        _timer = CancellationTokenSource.CreateLinkedTokenSource(context.Lifetime);
        _loop = RunSyncLoopAsync(context, _timer.Token);
        return Task.CompletedTask;
    }

    public async Task DeactivateAsync(CancellationToken ct)
    {
        if (_timer is null)
            return;
        await _timer.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            try
            {
                await _loop.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        _timer.Dispose();
        _timer = null;
        _loop = null;
    }

    /// <summary>The daemon checks tracked feeds on a fixed cadence, but never competes with the
    /// first minute of startup. Each profile carries the consent granted at follow time; a failure
    /// is logged and leaves that profile's last applied generation active.</summary>
    private async Task RunSyncLoopAsync(IActivationContext context, CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
            do
            {
                try
                {
                    var result = await manager.SyncAsync(
                            reference: null, checkOnly: false, force: false, ct)
                        .ConfigureAwait(false);
                    var changed = result.Items.Count(item => item.Status == ShareStatuses.Updated);
                    if (changed > 0)
                    {
                        context.Log.LogInformation(
                            "Shared-profile timer applied {Count} revision(s).", changed);
                    }
                    foreach (var item in result.Items.Where(item =>
                                 item.Status == ShareStatuses.Failed))
                    {
                        context.Log.LogWarning(
                            "Shared-profile timer failed for '{Profile}': {Detail}",
                            item.Name, item.Detail);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    context.Log.LogWarning(
                        exception, "Shared-profile timer failed.");
                }
            }
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }
}

/// <summary>Turns shared-profile facts into the flat fields and typed payloads every surface reads.</summary>
internal sealed class ShareOperations(
    ShareManager manager,
    bool machineReadable,
    IShareConsole console) : IShareOperations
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
                ("share.list", ShareListInput) => await ListAsync(ct),
                ("share.targets", ShareTargetsInput) => await TargetsAsync(ct),
                ("share.show", ShareShowInput value) => await ShowAsync(value, ct),
                ("share.create", ShareCreateInput value) => await CreateAsync(value, ct),
                ("share.code", ShareCodeInput value) => await CodeAsync(value, ct),
                ("share.preview", SharePreviewInput value) => await PreviewAsync(value, ct),
                ("share.import", ShareImportInput value) => await ImportAsync(value, ct),
                ("share.update", ShareUpdateInput value) => await UpdateAsync(value, ct),
                ("share.sync", ShareSyncInput value) => await SyncAsync(value, ct),
                ("share.publish", SharePublishInput value) => await PublishAsync(value, ct),
                ("share.refresh", ShareRefreshInput value) => await RefreshAsync(value, ct),
                ("share.remove", ShareRemoveInput value) => await RemoveAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Share operation '{operation}' is not available in this build."),
            };
        }
        catch (ShareException exception)
        {
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", exception.Code),
                new ResultField("Error", exception.Message),
            ]);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> ListAsync(CancellationToken ct)
    {
        var records = await manager.ListAsync(ct).ConfigureAwait(false);
        var views = records.Select(View).ToArray();
        var fields = new List<ResultField>();
        foreach (var record in records)
        {
            fields.Add(new ResultField(
                record.Name,
                $"{record.Document.GameName} · r{record.Document.Revision} · "
                + $"{Policy(record)} · {(record.Role == ShareRole.Owned ? "owned" : "followed")}"));
        }
        if (fields.Count == 0)
            fields.Add(new ResultField("Shared profiles", "none"));
        fields.Add(new ResultField(
            "Next",
            records.Count == 0
                ? "rl share targets"
                : "rl share show <profile>"));
        return new RichProductResult(
            true,
            fields,
            records.Count == 0
                ? ProductPresentation.Panel("Shared profiles", fields)
                : ProductPresentation.Table(
                    "Shared profiles",
                    ["Name", "Game", "Revision", "Policy", "Local target", "Feed"],
                    records.Select(record => new[]
                    {
                        ProductPresentation.Cell(record.Name, Emphasis.Accent),
                        ProductPresentation.Cell(record.Document.GameName),
                        ProductPresentation.Cell($"r{record.Document.Revision}"),
                        ProductPresentation.Cell(Policy(record)),
                        ProductPresentation.Cell(record.LocalTarget ?? "—", Emphasis.Muted),
                        ProductPresentation.Cell(
                            record.Feed is null ? "—" : "feed",
                            record.Feed is null ? Emphasis.Muted : Emphasis.Positive),
                    })),
            new LauncherShareProfileList(views));
    }

    private async Task<ProductCommandResult> TargetsAsync(CancellationToken ct)
    {
        var listing = await manager.ListTargetsAsync(ct).ConfigureAwait(false);
        var fields = new List<ResultField>();
        foreach (var target in listing.Targets)
        {
            fields.Add(new ResultField(
                $"{target.GameName}: {target.Name}",
                $"{target.Id}"
                + (string.IsNullOrWhiteSpace(target.Version) ? string.Empty : $" · {target.Version}")
                + $" · {target.ContentCount} content"));
        }
        if (listing.Targets.Count == 0)
            fields.Add(new ResultField("Targets", "no installed game exposes a share adapter"));
        foreach (var error in listing.Errors)
            fields.Add(new ResultField("Adapter error", error));
        fields.Add(new ResultField("Next", "rl share create <target> --name <profile>"));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                "Exportable local targets",
                ["Game", "Target", "Id", "Version", "Detail"],
                listing.Targets.Select(target => new[]
                {
                    ProductPresentation.Cell(target.GameName),
                    ProductPresentation.Cell(target.Name, Emphasis.Accent),
                    ProductPresentation.Cell(target.Id, Emphasis.Muted),
                    ProductPresentation.Cell(target.Version ?? "—"),
                    ProductPresentation.Cell(target.Detail, Emphasis.Muted),
                })),
            new LauncherShareTargetList(
                listing.Targets.Select(target => new LauncherShareTargetView(
                    target.GameId,
                    target.GameName,
                    target.Id,
                    target.Name,
                    target.Version,
                    target.Detail,
                    target.ContentCount)).ToArray(),
                listing.Errors));
    }

    private async Task<ProductCommandResult> ShowAsync(ShareShowInput input, CancellationToken ct)
    {
        var record = await manager.RequireAsync(input.Profile, ct).ConfigureAwait(false);
        var fields = Fields(record);
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel(record.Name, fields),
            View(record));
    }

    private async Task<ProductCommandResult> CreateAsync(
        ShareCreateInput input, CancellationToken ct)
    {
        var record = await manager.CreateAsync(
            input.Game,
            input.Target,
            input.Name,
            input.Description,
            input.Author,
            input.IncludeUserFiles,
            ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Profile", record.Name),
            new("Game", record.Document.GameName),
            new("Revision", record.Document.Revision.ToString(CultureInfo.InvariantCulture)),
            new("Local target", record.LocalTarget ?? "—"),
            new("Attachments", record.Document.Attachments.Count.ToString(CultureInfo.InvariantCulture)),
            new("Warning", record.CaptureWarning ?? "none"),
            new("Code", "rl share code " + record.Name),
            new("Next", "rl share code " + record.Name),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Shared profile created", fields),
            View(record));
    }

    private async Task<ProductCommandResult> CodeAsync(ShareCodeInput input, CancellationToken ct)
    {
        var result = await manager.CodeAsync(input.Profile, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Profile", result.Record.Name),
            new("Game", result.Record.Document.GameName),
            new("Revision", result.Record.Document.Revision.ToString(CultureInfo.InvariantCulture)),
            new("Code length", result.Code.Length.ToString(CultureInfo.InvariantCulture)),
        };
        var toStdout = string.Equals(input.Out, "-", StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(input.Out) && !toStdout)
        {
            var path = Path.GetFullPath(input.Out);
            var directory = Path.GetDirectoryName(path)!;
            RefuseSymbolicDirectory(directory);
            using var set = new ConfinedFileSet(directory);
            set.Write(
                Path.GetFileName(path),
                Encoding.UTF8.GetBytes(result.Code + Environment.NewLine));
            await set.CommitAsync(ct).ConfigureAwait(false);
            fields.Add(new("File", path));
            fields.Add(new("Next", "send the file, or import it with --follow"));
        }
        else
        {
            fields.Add(new("Code", result.Code));
            fields.Add(new("Next", "send the code; 'rl share code --out FILE' writes a file"));
        }

        // A pipeline wants the code alone, so redirecting stdout switches this command to a
        // bare line and moves the panel facts to stderr. --out - asks for that on a terminal
        // too. The machine-readable envelope owns stdout, so --json always keeps the result.
        var bare = !machineReadable
            && (toStdout || (input.Out is null && console.IsStdoutRedirected));
        if (bare)
        {
            foreach (var field in fields.Where(field => field.Label != "Code"))
                console.WriteStderr($"{field.Label}: {field.Value}{Environment.NewLine}");
            console.WriteStdout(result.Code + Environment.NewLine);
            // Null is the one result the CLI surface does not render, so the bare code above is
            // the entire stdout. Success is implied because nothing failed on the way here.
            return null!;
        }

        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Share code", fields),
            new LauncherShareCodeView(View(result.Record), result.Code));
    }

    /// <summary>The user named the output directory; it is the trusted root, but a link in its
    /// place would redirect the write outside that root, so it is refused before staging.</summary>
    private static void RefuseSymbolicDirectory(string directory)
    {
        if (new DirectoryInfo(directory).LinkTarget is not null
            || (Directory.Exists(directory)
                && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
        {
            throw new PathSafetyException($"'{directory}' is a symbolic link.");
        }
    }

    private async Task<ProductCommandResult> PreviewAsync(
        SharePreviewInput input, CancellationToken ct)
    {
        var result = await manager.PreviewAsync(input.Code, ct).ConfigureAwait(false);
        var document = result.Document;
        var preview = result.Preview;
        var fields = new List<ResultField>
        {
            new("Profile", document.Name),
            new("Game", document.GameName),
            new("Revision", $"{document.Revision} ({Short(document.RevisionId)})"),
            new("Source", result.SourceKind),
            new("Code length", result.CodeLength.ToString(CultureInfo.InvariantCulture)),
            new("Can apply", preview.CanApply ? "yes" : "no"),
            new("Summary", preview.Summary),
            new("Downloads", Bytes(preview.DownloadBytes)),
        };
        fields.AddRange(preview.Steps.Select(step => new ResultField("Step", step)));
        fields.AddRange(preview.Sources.Select(source =>
            new ResultField("Source", $"{source.Prefix} — {source.Purpose}")));
        fields.AddRange(preview.Conflicts.Select(conflict =>
            new ResultField("Conflict", conflict)));
        fields.AddRange(preview.Files.Take(200).Select(file =>
            new ResultField(
                "File",
                $"{file.Change}: {file.Name} ({file.Id})"
                + (file.Reason is null ? string.Empty : " — " + file.Reason))));
        fields.AddRange(preview.Warnings.Select(warning =>
            new ResultField("Warning", warning)));
        fields.Add(new ResultField(
            "Next",
            preview.CanApply
                ? "rl share import <code> --yes" + (preview.Sources.Count > 0
                    ? " --allow-sources all"
                    : string.Empty)
                : "resolve the conflicts, then preview again"));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel($"Preview: {document.Name}", fields),
            new LauncherSharePreviewView(
                document.Name,
                document.Name,
                document.GameId,
                document.GameName,
                document.Revision,
                document.RevisionId,
                result.CodeLength,
                result.SourceKind,
                result.Feed,
                preview.CanApply,
                preview.Summary,
                preview.Steps,
                preview.Sources.Select(source => new LauncherShareSourceView(
                    source.Kind, source.Prefix, source.Purpose)).ToArray(),
                preview.DownloadBytes,
                preview.Conflicts,
                preview.Warnings)
            {
                Files = preview.Files.Select(file => new LauncherShareFileView(
                    file.Id,
                    file.Change,
                    file.Name,
                    file.Version,
                    file.Size,
                    file.Required,
                    file.Trusted,
                    file.Reason)).ToArray(),
            });
    }

    private async Task<ProductCommandResult> ImportAsync(
        ShareImportInput input, CancellationToken ct)
    {
        var allowSources = ParseSources(input.AllowSources, out var sourceError);
        if (sourceError is not null)
            return ProductCommandResult.Failure(sourceError);
        var include = ParseEntries(input.Only);
        var exclude = ParseEntries(input.Skip);
        if (include.Count != 0 && exclude.Count != 0)
            return ProductCommandResult.Failure("Use --only or --skip, not both.");
        var result = await manager.ImportAsync(
            input.Code,
            new ShareImportOptions(
                input.Name,
                input.Follow,
                allowSources,
                input.Yes,
                input.AllowUserData,
                input.Replace,
                input.Force,
                include,
                exclude),
            ct).ConfigureAwait(false);
        var record = result.Record;
        var fields = new List<ResultField>
        {
            new("Profile", record.Name),
            new("Game", record.Document.GameName),
            new("Revision", record.Document.Revision.ToString(CultureInfo.InvariantCulture)),
            new("Local target", record.LocalTarget ?? "—"),
            new("Policy", Policy(record)),
            new("Feed", record.Feed ?? "one-shot code"),
            new("Updated", result.Updated ? "yes" : "no"),
        };
        fields.AddRange(result.Applied.Select(item => new ResultField("Applied", item)));
        fields.AddRange(result.Warnings.Select(item => new ResultField("Warning", item)));
        fields.Add(new ResultField(
            "Next",
            record.Policy == PolicyNames.Track
                ? "rl share update " + record.Name
                : "play through the game's own command"));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel($"Imported {record.Name}", fields),
            new LauncherShareImportView(
                View(record), result.Updated, result.Applied, result.Warnings));
    }

    private async Task<ProductCommandResult> UpdateAsync(
        ShareUpdateInput input, CancellationToken ct)
    {
        if (input.Check)
        {
            var check = await manager.CheckAsync(input.Profile, ct).ConfigureAwait(false);
            var checkFields = new List<ResultField>
            {
                new("Profile", check.Record.Name),
                new("Status", check.Status),
                new("Applied revision", check.Record.Document.Revision.ToString(CultureInfo.InvariantCulture)),
                new("Remote revision", check.Remote?.Revision.ToString(CultureInfo.InvariantCulture) ?? "—"),
                new("Detail", check.Detail ?? "—"),
            };
            return new RichProductResult(
                CheckCompleted(check.Status),
                checkFields,
                ProductPresentation.Panel(check.Record.Name, checkFields),
                new LauncherShareCheckView(
                    View(check.Record),
                    check.Status,
                    check.Remote?.Revision ?? check.Record.Document.Revision,
                    check.Detail));
        }

        var sync = await manager.SyncAsync(input.Profile, checkOnly: false, input.Force, ct)
            .ConfigureAwait(false);
        var item = sync.Items.Single();
        if (item.Status == ShareStatuses.Failed)
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", ShareCodes.ApplyFailed),
                new ResultField("Error", item.Detail ?? "The update failed."),
                new ResultField("Profile", item.Name),
            ]);
        var updated = await manager.RequireAsync(item.ProfileId, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Profile", updated.Name),
            new("Status", item.Status),
            new("Revision", updated.Document.Revision.ToString(CultureInfo.InvariantCulture)),
            new("Local target", updated.LocalTarget ?? "—"),
            new("Detail", item.Detail ?? "—"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel(updated.Name, fields),
            new LauncherShareCheckView(
                View(updated),
                item.Status,
                updated.Document.Revision,
                item.Detail));
    }

    private async Task<ProductCommandResult> SyncAsync(
        ShareSyncInput input, CancellationToken ct)
    {
        var result = await manager.SyncAsync(input.Profile, input.Check, input.Force, ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>();
        foreach (var item in result.Items)
        {
            fields.Add(new ResultField(
                item.Name,
                $"{item.Status} · r{item.Revision}"
                + (string.IsNullOrWhiteSpace(item.Detail) ? string.Empty : $" · {item.Detail}")));
        }
        if (fields.Count == 0)
            fields.Add(new ResultField("Tracked profiles", "none"));
        // A check that read every feed completed, whatever the relative state says; only a feed
        // that could not be read (or parsed) is a failure. The apply path keeps its own rule.
        var succeeded = input.Check
            ? CheckCompleted(result.Items.Select(item => item.Status).ToArray())
            : result.Succeeded;
        fields.Add(new ResultField(
            "Result",
            input.Check
                ? succeeded ? "checked" : "check failed"
                : result.Succeeded ? "current" : "attention needed"));
        return new RichProductResult(
            succeeded,
            fields,
            ProductPresentation.Table(
                "Shared profiles",
                ["Profile", "Status", "Revision", "Detail"],
                result.Items.Select(item => new[]
                {
                    ProductPresentation.Cell(item.Name, Emphasis.Accent),
                    ProductPresentation.Cell(
                        item.Status,
                        item.Status == ShareStatuses.Updated
                            ? Emphasis.Positive
                            : item.Status == ShareStatuses.Failed
                                ? Emphasis.Negative
                                : Emphasis.Neutral),
                    ProductPresentation.Cell($"r{item.Revision}"),
                    ProductPresentation.Cell(item.Detail ?? "—", Emphasis.Muted),
                })),
            new LauncherShareSyncView(result.Items.Select(item =>
                new LauncherShareSyncItemView(
                    item.ProfileId,
                    item.Name,
                    item.Status,
                    item.Revision,
                    item.Detail)).ToArray()));
    }

    private async Task<ProductCommandResult> PublishAsync(
        SharePublishInput input, CancellationToken ct)
    {
        var result = await manager.PublishAsync(input.Profile, input.To, ct).ConfigureAwait(false);
        var record = result.Record;
        var fields = new List<ResultField>
        {
            new("Profile", record.Name),
            new("Revision", record.Document.Revision.ToString(CultureInfo.InvariantCulture)),
            new("File", result.Path),
            new("Feed", record.Feed ?? result.Path),
            new("Next", "send the folder/URL; followers run: rl share import <path> --follow --yes"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Published shared profile", fields),
            new LauncherSharePublishView(View(record), result.Path));
    }

    private async Task<ProductCommandResult> RefreshAsync(
        ShareRefreshInput input, CancellationToken ct)
    {
        var record = await manager.RefreshAsync(input.Profile, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Profile", record.Name),
            new("Revision", record.Document.Revision.ToString(CultureInfo.InvariantCulture)),
            new("Revision id", Short(record.Document.RevisionId)),
            new("Local target", record.LocalTarget ?? "—"),
            new("Next", record.Feed is null
                ? "rl share code " + record.Name
                : "rl share publish " + record.Name + " --to " + record.Feed),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel($"Refreshed {record.Name}", fields),
            View(record));
    }

    private async Task<ProductCommandResult> RemoveAsync(
        ShareRemoveInput input, CancellationToken ct)
    {
        if (!input.Yes)
        {
            return ProductCommandResult.Failure(
                "Removing a shared profile forgets its record. Re-run with --yes: "
                + $"rl share remove {input.Profile} --yes");
        }
        var record = await manager.RemoveAsync(input.Profile, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Removed", record.Name),
            new("Local target", record.LocalTarget ?? "not materialized"),
            new("Detail", "The local instance/profile was left untouched."),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Shared profile removed", fields),
            View(record));
    }

    private static List<ResultField> Fields(ShareRecord record)
    {
        var fields = new List<ResultField>
        {
            new("Profile", record.Name),
            new("Published name", record.Document.Name),
            new("Game", record.Document.GameName),
            new("Role", record.Role == ShareRole.Owned ? "owned" : "followed"),
            new("Policy", Policy(record)),
            new("Revision", record.Document.Revision.ToString(CultureInfo.InvariantCulture)),
            new("Revision id", Short(record.Document.RevisionId)),
            new("Local target", record.LocalTarget ?? "—"),
            new("Feed", record.Feed ?? "none"),
            new("Attachments", record.Document.Attachments.Count.ToString(CultureInfo.InvariantCulture)),
            new("Approx bytes", record.Document.ApproximateBytes.ToString(CultureInfo.InvariantCulture)),
            new("Created", record.CreatedAt.ToString("u", CultureInfo.InvariantCulture)),
            new("Updated", record.UpdatedAt.ToString("u", CultureInfo.InvariantCulture)),
            new("Last checked", record.LastCheckedAt?.ToString("u", CultureInfo.InvariantCulture) ?? "never"),
            new("Last error", record.LastError ?? "none"),
            new("Published file", record.PublishedPath ?? "—"),
        };
        if (!string.IsNullOrWhiteSpace(record.Document.Description))
            fields.Add(new ResultField("Description", record.Document.Description));
        if (!string.IsNullOrWhiteSpace(record.Document.Author))
            fields.Add(new ResultField("Author", record.Document.Author));
        if (!string.IsNullOrWhiteSpace(record.CaptureWarning))
            fields.Add(new ResultField("Capture warning", record.CaptureWarning));
        return fields;
    }

    private static IReadOnlyList<string> ParseEntries(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries)
                .Select(entry => entry.Trim())
                .Where(entry => entry.Length != 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

    private static LauncherShareProfileView View(ShareRecord record) =>
        new(
            record.Id,
            record.Name,
            record.Document.Name,
            record.Document.GameId,
            record.Document.GameName,
            record.Document.Revision,
            record.Document.RevisionId,
            record.Role == ShareRole.Owned ? "owned" : "followed",
            Policy(record),
            record.LocalTarget,
            record.Feed,
            record.SourceKind,
            record.Document.Attachments.Count,
            record.Document.ApproximateBytes,
            record.Document.Description,
            record.Document.Author,
            record.CreatedAt,
            record.UpdatedAt,
            record.LastCheckedAt,
            record.LastError,
            record.PublishedPath,
            record.PublishedRevisionId);

    private static string Policy(ShareRecord record) =>
        record.Policy == PolicyNames.Track ? "track" : "pinned";

    /// <summary>The one rule both check paths use: a check succeeds once every feed was read and
    /// parsed, regardless of the relative revision state it reported. A profile that failed to read
    /// its feed is the only non-completion.</summary>
    private static bool CheckCompleted(params string[] statuses) =>
        statuses.All(status => status != ShareStatuses.Failed);

    private static string Short(string revisionId) =>
        revisionId.Length <= 19 ? revisionId : revisionId[..19] + "…";

    private static string Bytes(long bytes) =>
        bytes < 1024
            ? $"{bytes} B"
            : bytes < 1024 * 1024
                ? $"{bytes / 1024.0:0.0} KiB"
                : $"{bytes / (1024.0 * 1024.0):0.0} MiB";

    private static bool ParseSources(string? value, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        if (string.Equals(value.Trim(), "all", StringComparison.OrdinalIgnoreCase))
            return true;
        error = "Shared profiles use one coarse source consent: --allow-sources all. "
            + "Run 'rl share preview' to see every prefix before granting it.";
        return false;
    }
}
