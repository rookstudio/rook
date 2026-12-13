using Re.Abi;
using Re.Application.Doctor;
using Re.Contracts.Commands;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.Commands.Product;

/// <summary>Checks durable product state and managed resources without changing them.</summary>
[Payload(typeof(LauncherDoctorView))]
[Command("re.product/doctor", Summary = "Check launcher health")]
public sealed class DoctorCommand(IProductDoctor service)
    : ICommand<DoctorInput, DoctorResult>
{
    /// <inheritdoc />
    public async Task<DoctorResult> HandleAsync(
        DoctorInput input,
        IExecutionContext context,
        CancellationToken ct) =>
        DoctorResult.FromReport(await service.InspectAsync(new DoctorRequest(), ct));
}

/// <summary>Input for a complete product health inspection.</summary>
public sealed record DoctorInput();

/// <summary>Bounded, surface-neutral doctor result rendered by the standard CLI paths. The typed
/// payload is additive: the legacy <c>healthy</c>, <c>truncated</c> and <c>diagnostics</c> root
/// properties stay in the machine object for clients written before the payload existed.</summary>
public sealed record DoctorResult : ProductCommandResult, IRichlyPresentable
{
    /// <summary>Creates a result from a complete report.</summary>
    public DoctorResult(
        bool succeeded,
        bool healthy,
        bool truncated,
        IReadOnlyList<DoctorDiagnostic> diagnostics)
        : base(succeeded, DescribeFields(healthy, truncated, diagnostics),
            DescribePayload(healthy, truncated, diagnostics))
    {
        Healthy = healthy;
        Truncated = truncated;
        Diagnostics = diagnostics;
    }

    /// <summary>Whether no error-severity finding was reported.</summary>
    public bool Healthy { get; }

    /// <summary>Whether the probe list exceeded its fixed bound.</summary>
    public bool Truncated { get; }

    /// <summary>Every finding the probe set returned, in the doctor's stable order.</summary>
    public IReadOnlyList<DoctorDiagnostic> Diagnostics { get; }

    /// <summary>Creates a stable command result from an application report.</summary>
    public static DoctorResult FromReport(DoctorReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new DoctorResult(
            report.IsHealthy,
            report.IsHealthy,
            report.Truncated,
            report.Diagnostics);
    }

    private static IReadOnlyList<ResultField> DescribeFields(
        bool healthy,
        bool truncated,
        IReadOnlyList<DoctorDiagnostic> diagnostics)
    {
        var fields = new List<ResultField>
        {
            new("Health", healthy ? "healthy" : "unhealthy"),
            new("Diagnostics", diagnostics.Count.ToString()),
            new("Truncated", truncated ? "yes" : "no"),
        };
        fields.AddRange(diagnostics.Select(item => new ResultField(Label(item), Detail(item))));
        return fields;
    }

    private static LauncherDoctorView DescribePayload(
        bool healthy,
        bool truncated,
        IReadOnlyList<DoctorDiagnostic> diagnostics) =>
        new(
            healthy,
            truncated,
            diagnostics.Select(item => new LauncherDoctorDiagnosticView(
                Area(item.Area),
                item.Probe,
                item.Code,
                Severity(item.Severity),
                item.Remediation,
                Token(item.RepairDisposition.ToString()))
            {
                Message = item.Message,
                Details = item.Details,
            }).ToArray());

    /// <summary>Show actionable findings first. Keep stable codes visible alongside the
    /// human explanation and reserve a compact table for informational checks.</summary>
    public PresentationView Present()
    {
        var verdict = new List<PresentedField>
        {
            PresentedField.Of("Health", Healthy ? "healthy" : "unhealthy",
                Healthy ? Emphasis.Positive : Emphasis.Negative),
            PresentedField.Of("Checks", Diagnostics.Count.ToString()),
        };
        if (Truncated)
            verdict.Add(PresentedField.Of("Truncated", "yes", Emphasis.Warning));
        var sections = new List<PresentationSection> { new FieldsSection(verdict) { Title = "Health check" } };
        foreach (var group in Diagnostics.OrderByDescending(item => item.Severity)
                     .ThenBy(item => Area(item.Area), StringComparer.Ordinal).GroupBy(item => item.Severity))
        {
            if (group.Key == DoctorSeverity.Information)
            {
                var rows = group.Select(item => (IReadOnlyList<PresentedValue>)
                    [new(Label(item), Emphasis.Positive), new(DetailText(item))]).ToArray();
                sections.Add(new TableSection(["Check", "Detail"], rows) { Title = $"Information ({rows.Length})" });
                continue;
            }

            var cards = group.Select(Finding).ToArray();
            var title = group.Key switch
            {
                DoctorSeverity.Error => "Errors",
                DoctorSeverity.Warning => "Warnings",
                _ => "Other diagnostics",
            };
            sections.Add(new CardsSection(cards) { Title = $"{title} ({cards.Length})" });
        }
        return new PresentationView(sections);
    }

    private static PresentedCard Finding(DoctorDiagnostic item)
    {
        var fields = new List<PresentedField> { PresentedField.Of("Code", item.Code, Emphasis.Muted) };
        if (!string.IsNullOrWhiteSpace(item.Message))
            fields.Add(PresentedField.Of("", item.Message));
        if (item.RepairDisposition != DoctorRepairDisposition.None)
            fields.Add(PresentedField.Of("Repair", Token(item.RepairDisposition.ToString())));
        if (!string.IsNullOrWhiteSpace(item.Remediation))
            fields.Add(PresentedField.Of(item.Remediation.StartsWith("rl ", StringComparison.Ordinal)
                ? "Next" : "Remedy", item.Remediation, Emphasis.Info));
        return new PresentedCard(Label(item), null, fields)
        {
            TitleEmphasis = item.Severity == DoctorSeverity.Error ? Emphasis.Negative : Emphasis.Warning,
        };
    }

    private static string DetailText(DoctorDiagnostic diagnostic) =>
        diagnostic.Code
        + (string.IsNullOrWhiteSpace(diagnostic.Message)
            ? string.Empty
            : $"\n{diagnostic.Message}")
        + (diagnostic.Remediation is null
            ? string.Empty
            : $"\nRemedy: {diagnostic.Remediation}")
        + (diagnostic.RepairDisposition == DoctorRepairDisposition.None
            ? string.Empty
            : $"\nRepair: {Token(diagnostic.RepairDisposition.ToString())}");

    // area / probe, collapsed to one when the probe is the area's only one and names it — the common
    // case. The pair is kept where a probe id refines its area, so the label stays informative there.
    private static string Label(DoctorDiagnostic diagnostic)
    {
        var area = Area(diagnostic.Area);
        return string.Equals(area, diagnostic.Probe, StringComparison.Ordinal)
            ? area
            : $"{area} / {diagnostic.Probe}";
    }

    private static string Detail(DoctorDiagnostic diagnostic) =>
        $"{Severity(diagnostic.Severity)}: {diagnostic.Code}"
        + (string.IsNullOrWhiteSpace(diagnostic.Message)
            ? string.Empty
            : $"; {diagnostic.Message}")
        + (diagnostic.Remediation is null
            ? string.Empty
            : $"; remediation: {diagnostic.Remediation}")
        + (diagnostic.RepairDisposition == DoctorRepairDisposition.None
            ? string.Empty
            : $"; repair: {Token(diagnostic.RepairDisposition.ToString())}");

    private static string Area(DoctorArea value) => Token(value.ToString());

    private static string Severity(DoctorSeverity value) => value switch
    {
        DoctorSeverity.Information => "information",
        DoctorSeverity.Warning => "warning",
        DoctorSeverity.Error => "error",
        _ => "unknown",
    };

    private static string Token(string value) => string.Concat(value.Select((character, index) =>
        index > 0 && char.IsUpper(character)
            ? $"-{char.ToLowerInvariant(character)}"
            : char.ToLowerInvariant(character).ToString()));
}

/// <summary>Adds the product doctor command to a plugin.</summary>
public static class DoctorCommandRegistration
{
    /// <summary>Registers product diagnostics.</summary>
    public static void AddDoctorCommand(this IPluginBuilder builder) =>
        builder.AddCommand<DoctorCommand, DoctorInput, DoctorResult>();
}
