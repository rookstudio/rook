using System.Runtime.CompilerServices;

// The CLI composition root builds the module-load probe from this assembly's doctor primitives.
[assembly: InternalsVisibleTo("rl")]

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

    internal IReadOnlyList<IDoctorProbe> Probes => _probes;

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
            catch (Exception exception)
            {
                findings =
                [
                    new DoctorFinding(
                        DoctorCodes.ProbeFailed,
                        DoctorSeverity.Error,
                        DoctorRemediations.RetryOrInspectSubsystem,
                        DoctorRepairDisposition.None)
                    {
                        Message = $"probe threw {exception.GetType().Name}.",
                        Details = new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["exception"] = exception.GetType().Name,
                        },
                    },
                ];
            }

            if (findings is null)
            {
                findings = [ProbeFailure("probe returned no finding list.")];
            }

            foreach (var rawFinding in findings
                         .Where(item => item is not null)
                         .OrderBy(item => item.Code, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                DoctorFinding finding;
                try
                {
                    finding = ModuleLoadFindings.Sanitize(rawFinding);
                    Validate(finding);
                }
                catch (Exception exception)
                    when (exception is not OperationCanceledException and not OutOfMemoryException)
                {
                    // One malformed module finding is a probe failure, not a reason to lose every
                    // other subsystem's report. The exception text is deliberately not copied.
                    finding = ProbeFailure(
                        $"probe returned an invalid finding ({exception.GetType().Name}).");
                }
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
                    finding.RepairDisposition)
                {
                    Message = finding.Message,
                    Details = finding.Details,
                });
            }

            if (truncated)
                break;
        }

        return new DoctorReport(Array.AsReadOnly(diagnostics.ToArray()), truncated);
    }

    private static DoctorFinding ProbeFailure(string message) => new(
        DoctorCodes.ProbeFailed,
        DoctorSeverity.Error,
        DoctorRemediations.RetryOrInspectSubsystem,
        DoctorRepairDisposition.None)
    {
        Message = message,
    };

    private static void Validate(DoctorFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentException.ThrowIfNullOrWhiteSpace(finding.Code);
        if (finding.Remediation is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(finding.Remediation);
    }
}

/// <summary>Projects startup module-load failures onto bounded, non-secret doctor findings. Loader
/// errors routinely embed absolute assembly paths and exception text, so nothing from the raw
/// error is copied: only a validated module identifier survives, and everything else collapses to
/// the stable finding code and remediation.</summary>
internal static class ModuleLoadFindings
{
    /// <summary>Longest module identifier echoed into report evidence.</summary>
    internal const int MaxModuleIdLength = 64;

    /// <summary>Evidence used when no safe module identifier can be recovered.</summary>
    internal const string GenericMessage = "A startup module failed to load.";

    /// <summary>Creates one finding per load error, preserving error count without error text.</summary>
    internal static IReadOnlyList<DoctorFinding> FromErrors(IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count == 0)
            return [];

        var findings = new DoctorFinding[errors.Count];
        for (var index = 0; index < errors.Count; index++)
            findings[index] = CreateValidated(TryReadModuleId(errors[index]));
        return findings;
    }

    /// <summary>Rebuilds a module-load finding so a probe can never leak its raw evidence through
    /// the report. Findings with any other code pass through untouched.</summary>
    internal static DoctorFinding Sanitize(DoctorFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        if (!string.Equals(finding.Code, DoctorCodes.ModuleLoadFailed, StringComparison.Ordinal))
            return finding;

        var moduleId = TryReadDetailModuleId(finding) ?? TryReadModuleId(finding.Message);
        return CreateValidated(moduleId, finding.Severity, finding.RepairDisposition);
    }

    /// <summary>Builds the fixed module-load finding around an already-validated identifier.</summary>
    internal static DoctorFinding Create(
        string? moduleId,
        DoctorSeverity severity = DoctorSeverity.Warning,
        DoctorRepairDisposition disposition = DoctorRepairDisposition.None) =>
        CreateValidated(NormalizeModuleId(moduleId), severity, disposition);

    private static DoctorFinding CreateValidated(
        string? safeId,
        DoctorSeverity severity = DoctorSeverity.Warning,
        DoctorRepairDisposition disposition = DoctorRepairDisposition.None)
    {
        return new DoctorFinding(
            DoctorCodes.ModuleLoadFailed,
            severity,
            DoctorRemediations.RetryOrInspectSubsystem,
            disposition)
        {
            Message = safeId is null ? GenericMessage : $"Module '{safeId}' failed to load.",
            Details = safeId is null
                ? null
                : new Dictionary<string, string>(StringComparer.Ordinal) { ["module"] = safeId },
        };
    }

    /// <summary>Extracts the module id from a loader error that begins with a module subject. Other
    /// loader messages (manifest paths, trust configuration, registry reads) yield nothing.</summary>
    internal static string? TryReadModuleId(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
            return null;

        var text = error.AsSpan().TrimStart();
        var prefixLength = text.StartsWith("Module '", StringComparison.Ordinal)
            ? "Module '".Length
            : text.StartsWith("Game module '", StringComparison.Ordinal)
                ? "Game module '".Length
                : -1;
        if (prefixLength < 0)
            return null;

        var quoted = text[prefixLength..];
        var close = quoted.IndexOf('\'');
        return close <= 0 ? null : NormalizeModuleId(quoted[..close]);
    }

    /// <summary>Returns the identifier only when it is a short token, never a path or exception
    /// fragment. Anything else is discarded.</summary>
    internal static string? NormalizeModuleId(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : NormalizeModuleId(value.AsSpan());

    private static string? NormalizeModuleId(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty || value.Length > MaxModuleIdLength)
            return null;

        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_'))
                return null;
        }

        return value.ToString();
    }

    private static string? TryReadDetailModuleId(DoctorFinding finding) =>
        finding.Details is { } details
        && details.TryGetValue("module", out var moduleId)
            ? NormalizeModuleId(moduleId)
            : null;
}
