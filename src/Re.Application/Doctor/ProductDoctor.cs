namespace Re.Application.Doctor;

/// <summary>Typed, GUI-neutral request for a complete read-only product inspection.</summary>
public sealed record DoctorRequest();

/// <summary>Application port implemented by product health inspection services.</summary>
public interface IProductDoctor
{
    /// <summary>Inspects product state without performing repair.</summary>
    Task<DoctorReport> InspectAsync(DoctorRequest request, CancellationToken ct = default);
}

/// <summary>Aggregates independent product health probes into a bounded typed report.</summary>
public sealed class ProductDoctor : IProductDoctor
{
    private readonly IReadOnlyList<IDoctorProbe> _probes;
    private readonly int _diagnosticLimit;

    /// <summary>Creates a doctor over all required product subsystem probes.</summary>
    public ProductDoctor(IEnumerable<IDoctorProbe> probes, int diagnosticLimit = 256)
    {
        ArgumentNullException.ThrowIfNull(probes);
        ArgumentOutOfRangeException.ThrowIfLessThan(diagnosticLimit, 1);
        // A duplicate id is a module composition fault, not a reason to take the launcher down:
        // keep the first declaration and let the loader report the collision. Empty ids are still
        // rejected because they cannot be attributed at all.
        var copy = probes
            .Where(item => !string.IsNullOrWhiteSpace(item.Id))
            .DistinctBy(item => item.Id, StringComparer.Ordinal)
            .ToArray();

        _probes = Array.AsReadOnly(copy
            .OrderBy(item => item.Area)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .ToArray());
        _diagnosticLimit = diagnosticLimit;
    }

    /// <inheritdoc />
    public Task<DoctorReport> InspectAsync(
        DoctorRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return InspectAsync(ct);
    }

    /// <summary>Inspects every subsystem without performing repair or retaining exception text.</summary>
    public async Task<DoctorReport> InspectAsync(CancellationToken ct = default)
    {
        var diagnostics = new List<DoctorDiagnostic>();
        var truncated = false;

        foreach (var probe in _probes)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<DoctorFinding> findings;
            try
            {
                findings = await probe.InspectAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                findings =
                [
                    new DoctorFinding(
                        DoctorCodes.ProbeFailed,
                        DoctorSeverity.Error,
                        DoctorRemediations.RetryOrInspectSubsystem,
                        DoctorRepairDisposition.None),
                ];
            }

            foreach (var finding in findings.OrderBy(item => item.Code, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                Validate(finding);
                if (diagnostics.Count == _diagnosticLimit)
                {
                    truncated = true;
                    break;
                }

                diagnostics.Add(new DoctorDiagnostic(
                    probe.Area,
                    probe.Id,
                    finding.Code,
                    finding.Severity,
                    finding.Remediation,
                    finding.RepairDisposition));
            }

            if (truncated)
                break;
        }

        return new DoctorReport(Array.AsReadOnly(diagnostics.ToArray()), truncated);
    }

    private static void Validate(DoctorFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentException.ThrowIfNullOrWhiteSpace(finding.Code);
        if (finding.Remediation is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(finding.Remediation);
    }
}
