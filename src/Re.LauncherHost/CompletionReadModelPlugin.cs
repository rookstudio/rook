using Re.Abi;
using Re.Application.Doctor;
using Re.Contracts.Commands;
using Re.Host;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.LauncherHost;

/// <summary>Surfaces the completion read model to a person: whether the frontend is installed,
/// whether the snapshot is fresh, and a command to rebuild it without waiting for the next live Tab.</summary>
internal sealed class CompletionReadModelPlugin(CompletionReadModel cache) : IPlugin
{
    internal static readonly PluginId Id = new("re.completion.cache");

    public void Configure(IPluginBuilder builder)
    {
        LauncherHostPayloadJson.Register();
        builder.Export<CompletionReadModel>(_ => cache);
        builder.AddCommand<CompletionStatusCommand, CompletionStatusInput, ProductCommandResult>();
        builder.AddCommand<CompletionRefreshCommand, CompletionRefreshInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed record CompletionStatusInput();

internal sealed record CompletionRefreshInput(
    [property: Flag("--force", help: "Rewrite the snapshot even when the current one is fresh.")]
    bool Force = false);

[Payload(typeof(CompletionCacheStatus))]
[Command("re.completion.cache/cache.status", Summary = "Show the shell completion cache state",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Report the installed frontend, snapshot path, age, revision and whether a Tab can be "
        + "answered without composing the CLI. This command never builds a catalog.",
    Examples = new[] { "rl cache status", "rl --json cache status" })]
internal sealed class CompletionStatusCommand(CompletionReadModel cache)
    : ICommand<CompletionStatusInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        CompletionStatusInput input, IExecutionContext context, CancellationToken ct)
    {
        var status = cache.Inspect();
        return Task.FromResult(CompletionDisplay.Result(status, true));
    }
}

[Payload(typeof(CompletionCacheStatus))]
[Command("re.completion.cache/cache.refresh", Summary = "Rebuild the shell completion cache",
    Execution = CommandExecution.Standard,
    Description =
        "Write the completion snapshot from the currently loaded catalog. By default a fresh "
        + "snapshot is left alone; pass --force after a manual repair or when diagnosing a miss.",
    Examples = new[] { "rl cache refresh", "rl cache refresh --force" })]
internal sealed class CompletionRefreshCommand(CompletionReadModel cache)
    : ICommand<CompletionRefreshInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        CompletionRefreshInput input, IExecutionContext context, CancellationToken ct)
    {
        var refreshed = input.Force
            ? await cache.RefreshAsync(ct).ConfigureAwait(false)
            : await cache.RefreshIfStaleAsync(ct).ConfigureAwait(false);
        var status = cache.Inspect();
        return CompletionDisplay.Result(status, refreshed || status.Fresh);
    }
}

internal static class CompletionDisplay
{
    private static string FormatBytes(long value)
    {
        if (value < 1024)
            return $"{value} B";
        double size = value;
        string[] units = ["KiB", "MiB", "GiB", "TiB"];
        var unit = -1;
        do
        {
            size /= 1024;
            unit++;
        }
        while (size >= 1024 && unit < units.Length - 1);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{size:0.0} {units[unit]}");
    }

    internal static ProductCommandResult Result(CompletionCacheStatus status, bool succeeded)
    {
        var frontend = status.FrontendOnPath ? "rl-complete" : "missing from PATH";
        var details = new List<PresentedField>
        {
            PresentedField.Of("State", status.State, status.Fresh ? Emphasis.Positive : Emphasis.Warning),
            PresentedField.Of("Frontend", frontend, status.FrontendOnPath ? Emphasis.Neutral : Emphasis.Warning),
            PresentedField.Of("Snapshot", status.SnapshotPath),
        };
        if (status.Exists)
        {
            details.Add(PresentedField.Of("Size", FormatBytes(status.Bytes)));
            details.Add(PresentedField.Of("Modified", status.ModifiedText));
            details.Add(PresentedField.Of("Revision", status.Revision, Emphasis.Muted));
        }
        if (!status.Fresh)
            details.Add(PresentedField.Of("Next", "rl cache refresh"));
        else if (!status.FrontendOnPath)
            details.Add(PresentedField.Of("Next", "rl completion --help"));
        var result = new RichProductResult(succeeded, [
            new("Frontend", frontend),
            new("Snapshot", status.SnapshotPath),
            new("State", status.State),
            new("Bytes", status.Bytes.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("Modified", status.ModifiedText),
            new("Revision", status.Revision ?? "none"),
        ], PresentationView.Detail("Shell completion", details), status);
        return succeeded
            ? result
            : result with
            {
                Error = new ProductError(
                    "completion.refresh-failed",
                    "The completion snapshot could not be refreshed."),
            };
    }
}

/// <summary>Reports completion cache health without composing a catalog or requiring a frontend
/// to be installed. A missing cache before the first Tab is informational, not a fault.</summary>
internal sealed class CompletionCacheDoctorProbe(CompletionReadModel cache) : IDoctorProbe
{
    public string Id => "completion-cache";

    public DoctorArea Area => DoctorArea.MetadataCache;

    public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        var status = cache.Inspect();
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["snapshot"] = status.SnapshotPath,
            ["bytes"] = status.Bytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (status.Revision is { Length: > 0 } revision)
        {
            details["revision"] = revision;
        }

        if (status.Fresh)
        {
            return Task.FromResult<IReadOnlyList<DoctorFinding>>(
                [new DoctorFinding("completion-cache-fresh", DoctorSeverity.Information)
                {
                    Details = details,
                }]);
        }

        if (!status.Exists)
        {
            return Task.FromResult<IReadOnlyList<DoctorFinding>>(
                [new DoctorFinding("completion-cache-missing", DoctorSeverity.Information)
                {
                    Message = "No completion snapshot yet; the first live Tab writes one.",
                    Details = details,
                }]);
        }

        return Task.FromResult<IReadOnlyList<DoctorFinding>>(
            [new DoctorFinding("completion-cache-stale", DoctorSeverity.Warning)
            {
                Message = "The completion snapshot no longer matches its inputs. Run "
                    + "'rl cache refresh' or press Tab once to rebuild it.",
                Details = details,
            }]);
    }
}
