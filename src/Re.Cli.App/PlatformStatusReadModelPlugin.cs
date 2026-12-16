using System.Globalization;
using Re.Abi;
using Re.Cli.Commands;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Mounts the passive status surface over one snapshot source. It composes no module,
/// opens no product store and registers no live provider.</summary>
internal sealed class PlatformStatusReadModelPlugin : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.status.read-model");

    private readonly PlatformStatusReadModelSource _source;

    internal PlatformStatusReadModelPlugin(PlatformStatusReadModelSource source) =>
        _source = source ?? throw new ArgumentNullException(nameof(source));

    public void Configure(IPluginBuilder builder)
    {
        builder.Export(_ => _source);
        builder.AddCommand<PassivePlatformStatusCommand, PlatformStatusInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>The passive status command shares the active route and result shape, delegating the
/// snapshot-backed rows to the existing status formatter and prefixing explicit unknown or stale
/// facts when the snapshot is missing or past its expiry.</summary>
[Payload(typeof(LauncherGameList))]
[Command(
    "re.platform/status",
    Summary = "Show what to do next across installed games",
    Description =
        "Inspect every installed game's first-run setup and name the next command for each, so a "
        + "newcomer can start without knowing which game is installed. Passive status renders the "
        + "last host-published snapshot and marks it stale when it has expired. Use --json for "
        + "machine-readable results.",
    Examples = new[] { "rl status" })]
internal sealed class PassivePlatformStatusCommand(PlatformStatusReadModelSource source)
    : ICommand<PlatformStatusInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        PlatformStatusInput input, IExecutionContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        var state = source.State;
        if (state.Kind == PlatformStatusSnapshotKind.Unknown)
            return Unknown(state);
        var rendered = await new PlatformStatusCommand(source.Source)
            .HandleAsync(input, context, ct)
            .ConfigureAwait(false);
        return state.Kind == PlatformStatusSnapshotKind.Fresh
            ? rendered
            : Stale(rendered, state);
    }

    private static ProductCommandResult Unknown(PlatformStatusSnapshotState state)
    {
        var reason = string.IsNullOrWhiteSpace(state.Reason)
            ? "No status snapshot has been published."
            : state.Reason!;
        var fields = new List<ResultField>
        {
            new("Status", "unknown"),
            new("Reason", reason),
        };
        var presented = new List<PresentedField>
        {
            PresentedField.Of("Status", "unknown", Emphasis.Warning),
            PresentedField.Of("Reason", reason, Emphasis.Muted),
        };
        return new RichProductResult(
            true,
            fields,
            new PresentationView([
                new FieldsSection(presented) { Title = "Game library" },
            ]),
            new LauncherGameList([]));
    }

    private static ProductCommandResult Stale(
        ProductCommandResult rendered,
        PlatformStatusSnapshotState state)
    {
        var snapshot = state.Snapshot
            ?? throw new InvalidOperationException("A stale status state needs a snapshot.");
        var age = PlatformStatusReadModelStore.FormatAge(
            PlatformStatusReadModelStore.Age(snapshot, state.Now));
        var observed = snapshot.ObservedAt
            .ToLocalTime()
            .ToString("u", CultureInfo.InvariantCulture);
        var fields = new List<ResultField>(rendered.Fields.Count + 3)
        {
            new("Status", "stale"),
            new("Age", age),
            new("Observed", observed),
        };
        fields.AddRange(rendered.Fields);
        var presented = new List<PresentedField>
        {
            PresentedField.Of("Status", "stale", Emphasis.Warning),
            PresentedField.Of("Age", age, Emphasis.Warning),
            PresentedField.Of("Observed", observed, Emphasis.Muted),
        };

        if (rendered is RichProductResult rich)
        {
            var sections = new List<PresentationSection>(rich.Present().Sections.Count + 1)
            {
                new FieldsSection(presented) { Title = "Status snapshot" },
            };
            sections.AddRange(rich.Present().Sections);
            return new RichProductResult(
                rendered.Succeeded,
                fields,
                new PresentationView(sections),
                rendered.Payload)
            {
                SchemaVersion = rendered.SchemaVersion,
                Error = rendered.Error,
            };
        }

        return rendered with { Fields = fields };
    }
}
