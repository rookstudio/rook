using Re.Abi;
using Re.Application.Doctor;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Surfaces the completion cache to a person: whether the frontend is installed, whether
/// the snapshot is fresh, and a command to rebuild it without waiting for the next live Tab.</summary>
internal sealed class CompletionCachePlugin(CompletionCache cache) : IPlugin
{
    internal static readonly PluginId Id = new("re.completion.cache");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<CompletionCache>(_ => cache);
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

[Command("re.completion.cache/cache.status", Summary = "Show the shell completion cache state",
    Execution = CommandExecution.ReadOnly,
    PayloadType = "CompletionCacheStatus",
    Description =
        "Report the installed frontend, snapshot path, age, revision and whether a Tab can be "
        + "answered without composing the CLI. This command never builds a catalog.",
    Examples = new[] { "rl cache status", "rl --json cache status" })]
internal sealed class CompletionStatusCommand(CompletionCache cache)
    : ICommand<CompletionStatusInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        CompletionStatusInput input, IExecutionContext context, CancellationToken ct)
    {
        var status = cache.Inspect();
        return Task.FromResult(new ProductCommandResult(
            true,
            [
                new ResultField("Frontend", status.FrontendOnPath ? "rl-complete" : "missing from PATH"),
                new ResultField("Snapshot", status.SnapshotPath),
                new ResultField("State", status.State),
                new ResultField("Bytes", status.Bytes.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new ResultField("Modified", status.ModifiedText),
                new ResultField("Revision", status.Revision ?? "none"),
            ],
            status));
    }
}

[Command("re.completion.cache/cache.refresh", Summary = "Rebuild the shell completion cache",
    Execution = CommandExecution.Standard,
    PayloadType = "CompletionCacheStatus",
    Description =
        "Write the completion snapshot from the currently loaded catalog. By default a fresh "
        + "snapshot is left alone; pass --force after a manual repair or when diagnosing a miss.",
    Examples = new[] { "rl cache refresh", "rl cache refresh --force" })]
internal sealed class CompletionRefreshCommand(CompletionCache cache)
    : ICommand<CompletionRefreshInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        CompletionRefreshInput input, IExecutionContext context, CancellationToken ct)
    {
        var refreshed = input.Force
            ? await cache.RefreshAsync(ct).ConfigureAwait(false)
            : await cache.RefreshIfStaleAsync(ct).ConfigureAwait(false);
        var status = cache.Inspect();
        return new ProductCommandResult(
            refreshed || status.Fresh,
            [
                new ResultField("Frontend", status.FrontendOnPath ? "rl-complete" : "missing from PATH"),
                new ResultField("Snapshot", status.SnapshotPath),
                new ResultField("State", status.State),
                new ResultField("Bytes", status.Bytes.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new ResultField("Modified", status.ModifiedText),
                new ResultField("Revision", status.Revision ?? "none"),
            ],
            status);
    }
}

/// <summary>Reports completion cache health without composing a catalog or requiring a frontend
/// to be installed. A missing cache before the first Tab is informational, not a fault.</summary>
internal sealed class CompletionCacheDoctorProbe(CompletionCache cache) : IDoctorProbe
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
