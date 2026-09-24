using Re.Abi;
using Re.Application.Doctor;
using Re.Contracts.Commands;
using Re.Vocab.Core;

namespace Re.Cli.Commands.Product;

/// <summary>Checks durable product state and managed resources without changing them.</summary>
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

/// <summary>Bounded, surface-neutral doctor result rendered by the standard CLI paths.</summary>
public sealed record DoctorResult(
    bool Succeeded,
    bool Healthy,
    bool Truncated,
    IReadOnlyList<DoctorDiagnostic> Diagnostics) : IPresentableResult, IRichlyPresentable, ICommandOutcome
{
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

    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe()
    {
        var fields = new List<ResultField>
        {
            new("Health", Healthy ? "healthy" : "unhealthy"),
            new("Diagnostics", Diagnostics.Count.ToString()),
            new("Truncated", Truncated ? "yes" : "no"),
        };
        fields.AddRange(Diagnostics.Select(item => new ResultField(Label(item), Detail(item))));
        return fields;
    }

    /// <summary>A drawing surface reads the health check as a verdict panel over a diagnostics
    /// table: one status word coloured by health, then a row per check whose leading glyph and
    /// severity cell are coloured by severity -- a green tick for an informational all-clear, an
    /// amber bang for a warning, a red cross for an error -- so the eye lands on what needs action
    /// rather than reading a flat "information: x-ok" line per probe.</summary>
    public PresentationView Present()
    {
        var verdict = new List<PresentedField>
        {
            new("Health", new PresentedValue(
                Healthy ? "healthy" : "unhealthy",
                Healthy ? Emphasis.Positive : Emphasis.Negative)),
            new("Checks", new PresentedValue(Diagnostics.Count.ToString(), Emphasis.Muted)),
        };
        if (Truncated)
            verdict.Add(new PresentedField(
                "Truncated", new PresentedValue("yes", Emphasis.Warning)));
        var summary = new FieldsSection(verdict) { Title = "Health check" };
        if (Diagnostics.Count == 0)
            return new PresentationView([summary]);

        var rows = Diagnostics
            .OrderByDescending(item => item.Severity)
            .ThenBy(item => Area(item.Area), StringComparer.Ordinal)
            .Select(item => (IReadOnlyList<PresentedValue>)
            [
                new PresentedValue(SeverityGlyph(item.Severity), SeverityEmphasis(item.Severity)),
                new PresentedValue(Label(item)),
                new PresentedValue(Severity(item.Severity), SeverityEmphasis(item.Severity)),
                new PresentedValue(DetailText(item)),
            ])
            .ToList();
        var table = new TableSection(
            [" ", "Check", "Severity", "Detail"], rows) { Title = "Diagnostics" };
        return new PresentationView([summary, table]);
    }

    // The finding without its severity (that is now its own coloured column): the stable code, then
    // any remediation and repair disposition, so the detail cell reads as advice rather than a
    // restatement of the level.
    private static string DetailText(DoctorDiagnostic diagnostic) =>
        diagnostic.Code
        + (diagnostic.Remediation is null
            ? string.Empty
            : $"; {diagnostic.Remediation}")
        + (diagnostic.RepairDisposition == DoctorRepairDisposition.None
            ? string.Empty
            : $"; repair {Token(diagnostic.RepairDisposition.ToString())}");

    // A checklist glyph coloured by severity: a green tick for an informational all-clear, an amber
    // bang for a warning, a red cross for an error. A person without the glyph still reads the
    // coloured Severity column.
    private static string SeverityGlyph(DoctorSeverity value) => value switch
    {
        DoctorSeverity.Warning => "!",
        DoctorSeverity.Error => "\u2716",
        _ => "\u2713",
    };

    private static Emphasis SeverityEmphasis(DoctorSeverity value) => value switch
    {
        DoctorSeverity.Warning => Emphasis.Warning,
        DoctorSeverity.Error => Emphasis.Negative,
        _ => Emphasis.Positive,
    };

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

/// <summary>Registers the complete discoverable product command surface.</summary>
public static class ProductCommandRegistration
{
    /// <summary>Registers account, instance, version, Java, mod, pack and doctor commands.</summary>
    public static void AddProductCommands(this IPluginBuilder builder)
    {
        builder.AddAccountCommands();
        builder.AddInstanceCommands();
        builder.AddVersionCommands();
        builder.AddJavaCommands();
        builder.AddModCommands();
        builder.AddPackCommands();
        builder.AddDoctorCommand();
    }
}
