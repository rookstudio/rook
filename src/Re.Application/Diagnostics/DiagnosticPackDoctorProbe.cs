using Re.Application.Doctor;
using Re.Product.Api;

namespace Re.Application.Diagnostics;

/// <summary>Reports the diagnostics rule-pack catalog health as bounded doctor findings. Every
/// skipped pack category maps to a stable <c>diagnostics.pack-*</c> code (invalid, revoked,
/// duplicate, orphan or unavailable) so a dropped pack is never silent; a clean catalog reports
/// one informational finding.</summary>
internal sealed class DiagnosticPackDoctorProbe(DiagnosticPackCatalog catalog) : IDoctorProbe
{
    private readonly DiagnosticPackCatalog _catalog =
        catalog ?? throw new ArgumentNullException(nameof(catalog));

    /// <inheritdoc />
    public string Id => "diagnostics-packs";

    /// <inheritdoc />
    public DoctorArea Area => DoctorArea.Ecosystem;

    /// <inheritdoc />
    public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        DiagnosticPackCatalogSnapshot snapshot;
        try
        {
            snapshot = _catalog.Load(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Task.FromResult<IReadOnlyList<DoctorFinding>>(
            [
                new DoctorFinding(
                    "diagnostics.pack-unavailable",
                    DoctorSeverity.Warning,
                    null,
                    DoctorRepairDisposition.None)
                {
                    Message = "Diagnostics rule packs could not be inspected.",
                },
            ]);
        }

        if (snapshot.Issues.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<DoctorFinding>>(
            [
                new DoctorFinding(
                    "diagnostics.pack-ok",
                    DoctorSeverity.Information,
                    null,
                    DoctorRepairDisposition.None)
                {
                    Message = "Diagnostics rule packs loaded without warnings.",
                },
            ]);
        }

        var findings = new List<DoctorFinding>(snapshot.Issues.Count);
        foreach (var issue in snapshot.Issues)
        {
            var details = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(issue.PackId))
                details["pack"] = issue.PackId!;
            if (!string.IsNullOrWhiteSpace(issue.Version))
                details["version"] = issue.Version!;
            findings.Add(new DoctorFinding(
                "diagnostics.pack-" + issue.Kind,
                DoctorSeverity.Warning,
                null,
                DoctorRepairDisposition.None)
            {
                Message = ApiRedaction.RedactText(issue.Message),
                Details = details.Count == 0 ? null : details,
            });
        }
        return Task.FromResult<IReadOnlyList<DoctorFinding>>(findings);
    }
}
