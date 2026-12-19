using Re.Abi;
using Re.Application.Diagnostics;
using Re.Contracts.Commands;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Runs a game's diagnostic capability and installed diagnostics rule packs. The game
/// owns its compiled rules and declared files; this adapter resolves the one game, validates the
/// bounded request and pack evaluation through <see cref="DiagnosticsWorkflow"/>, and projects
/// stable findings into a table and typed payload.</summary>
[Payload(typeof(DiagnosticReport))]
[Command("re.platform/diagnose", Summary = "Diagnose a game instance",
    Description =
        "Reads only the diagnostic sources the game declares for one instance plus installed "
        + "diagnostics rule packs filtered by game, loader, side, design and source kind. Returns "
        + "stable cause ids with bounded redacted evidence. It never launches the game, writes a "
        + "file or reaches the network.",
    Examples = new[] { "rl diagnose --game eco:example --instance main",
        "rl diagnose --game eco:example --instance main --strict --json" })]
internal sealed class DiagnoseCommand(IDiagnosticOperations service)
    : ProductCommand<IDiagnosticOperations, DiagnoseInput>(service, "diagnose");

internal sealed record DiagnoseInput(
    [property: Option("--game", help: "Game whose diagnostics to run; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance to inspect; optional, resolves the selected or single install.")]
    string? Instance = null,
    [property: Option("--source", help: "Only inspect this declared source id.")]
    string? Source = null,
    [property: Option("--tail", help: "Maximum trailing lines per text source (default 200, max 5000).")]
    int Tail = 200,
    [property: Flag("--strict", help: "Fail the command when any finding has error severity.")]
    bool Strict = false);

internal sealed class DiagnosticsProductPlugin(
    IGameStatusRegistry games,
    DiagnosticPackCatalog? packs = null,
    ILaunchSessionOutputs? launchOutputs = null,
    string? launchOutputRoot = null,
    DiagnosticsWorkflow? workflow = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.diagnostics");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IDiagnosticOperations>(_ =>
            new DiagnosticOperationsAdapter(
                workflow
                ?? new DiagnosticsWorkflow(games, packs, launchOutputs, launchOutputRoot)));
        builder.AddCommand<DiagnoseCommand, DiagnoseInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class DiagnosticOperationsAdapter(DiagnosticsWorkflow workflow) : IDiagnosticOperations
{
    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return operation switch
            {
                "diagnose" => await DiagnoseAsync((DiagnoseInput)input, ct),
                _ => ProductCommandResult.Failure(
                    $"Diagnostic operation '{operation}' is not available in this build."),
            };
        }
        catch (DiagnosticException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> DiagnoseAsync(DiagnoseInput input, CancellationToken ct)
    {
        var report = await workflow.DiagnoseAsync(
            input.Game,
            new DiagnosticRequest(input.Instance ?? string.Empty, input.Source, input.Tail),
            ct);
        if (report.Findings.Count == 0)
        {
            var emptyFields = new List<ResultField>
            {
                new("Result", "no findings"),
                new("Sources", report.Sources.Count.ToString()),
            };
            emptyFields.AddRange(report.Warnings.Select(warning =>
                new ResultField("Warning", warning)));
            return new RichProductResult(
                true, emptyFields,
                ProductPresentation.Panel("Diagnostics", emptyFields),
                report);
        }

        var fields = new List<ResultField>(report.Findings.Count * 2 + 2);
        foreach (var finding in report.Findings)
        {
            fields.Add(new ResultField(
                finding.Code,
                $"{finding.Severity}: {finding.Title} — {finding.Detail}"));
            if (finding.Next is { Length: > 0 } next)
                fields.Add(new ResultField("Next", next));
        }

        foreach (var warning in report.Warnings)
            fields.Add(new ResultField("Warning", warning));

        var view = ProductPresentation.Table(
            "Diagnostics",
            ["Severity", "Code", "Finding", "Next"],
            report.Findings.Select(finding => new[]
            {
                ProductPresentation.Cell(
                    finding.Severity,
                    string.Equals(finding.Severity, DiagnosticSeverities.Error,
                        StringComparison.OrdinalIgnoreCase)
                        ? Emphasis.Negative
                        : string.Equals(finding.Severity, DiagnosticSeverities.Warning,
                            StringComparison.OrdinalIgnoreCase)
                            ? Emphasis.Warning
                            : Emphasis.Muted),
                ProductPresentation.Cell(finding.Code, Emphasis.Muted),
                ProductPresentation.Cell(finding.Title, Emphasis.Accent),
                ProductPresentation.Cell(finding.Next),
            }));
        var result = new RichProductResult(true, fields, view, report);
        if (!input.Strict
            || !report.Findings.Any(finding => string.Equals(
                finding.Severity, DiagnosticSeverities.Error, StringComparison.OrdinalIgnoreCase)))
        {
            return result;
        }

        var blocking = report.Findings.Count(finding => string.Equals(
            finding.Severity, DiagnosticSeverities.Error, StringComparison.OrdinalIgnoreCase));
        return result with
        {
            Succeeded = false,
            Error = new ProductError(
                "diagnostics.findings",
                $"{blocking} blocking diagnostic finding(s); inspect the report and follow the "
                + "suggested next commands.",
                report.Findings.FirstOrDefault(finding => string.Equals(
                    finding.Severity, DiagnosticSeverities.Error,
                    StringComparison.OrdinalIgnoreCase))?.Next),
        };
    }
}
