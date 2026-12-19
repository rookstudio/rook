using FluentAssertions;
using Re.Application.Diagnostics;
using Re.Application.Doctor;
using Re.Application.Tests.Diagnostics;

namespace Re.Application.Tests.Doctor;

public sealed class DiagnosticPackDoctorProbeTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "diag-doctor-" + Guid.NewGuid().ToString("n"));
    private readonly string _assetRoot;

    public DiagnosticPackDoctorProbeTests()
    {
        Directory.CreateDirectory(_root);
        _assetRoot = Path.Combine(_root, "assets");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task Clean_catalog_reports_one_informational_ok_finding()
    {
        InstallValidPack("library.clean", "log.boom", "BOOM");
        var probe = new DiagnosticPackDoctorProbe(
            new DiagnosticPackCatalog(_assetRoot, DiagnosticPackRevocation.None));

        var findings = await probe.InspectAsync();

        probe.Id.Should().Be("diagnostics-packs");
        probe.Area.Should().Be(DoctorArea.Ecosystem);
        findings.Should().ContainSingle();
        findings[0].Code.Should().Be("diagnostics.pack-ok");
        findings[0].Severity.Should().Be(DoctorSeverity.Information);
        findings[0].Remediation.Should().BeNull();
    }

    [Fact]
    public async Task Orphan_invalid_revoked_and_duplicate_packs_map_to_stable_pack_codes()
    {
        DiagnosticTestData.InstallPack(
            _assetRoot,
            "library.orphan",
            "1.0.0",
            DiagnosticTestData.PackJson(
                "library.orphan",
                "library",
                [DiagnosticTestData.GameId],
                [DiagnosticTestData.RuleJson("log.orphan", "error", "Orphan", "Detail", "1", "ORPHAN")]),
            writeReceipt: false);
        DiagnosticTestData.InstallPack(
            _assetRoot,
            "library.invalid",
            "1.0.0",
            "{ not a valid pack",
            entry: "rules.json");
        InstallValidPack("library.revoked", "log.revoked", "REVOKED");
        InstallValidPack("library.dup-one", "shared.rule", "DUP");
        InstallValidPack("library.dup-two", "shared.rule", "DUP");
        var revocation = new DiagnosticPackRevocation(
            (id, version, sha) => id == "library.revoked" ? "withdrawn by publisher" : null,
            verified: true);
        var catalog = new DiagnosticPackCatalog(_assetRoot, revocation);
        var snapshot = catalog.Load();
        var issueKinds = snapshot.Issues.Select(issue => issue.Kind).ToArray();
        issueKinds.Should().Contain(DiagnosticPackIssueKinds.Invalid);
        issueKinds.Should().Contain(DiagnosticPackIssueKinds.Revoked);
        issueKinds.Should().Contain(DiagnosticPackIssueKinds.Duplicate);
        issueKinds.Should().Contain(DiagnosticPackIssueKinds.Orphan);
        var probe = new DiagnosticPackDoctorProbe(catalog);

        var findings = await probe.InspectAsync();

        findings.Should().NotContain(finding => finding.Code == "diagnostics.pack-ok");
        findings.Should().OnlyContain(finding => finding.Severity == DoctorSeverity.Warning);
        findings.Select(finding => finding.Code).Should().Contain(
            "diagnostics.pack-orphan",
            "diagnostics.pack-invalid",
            "diagnostics.pack-revoked",
            "diagnostics.pack-duplicate");
        var orphan = findings.Single(finding => finding.Code == "diagnostics.pack-orphan");
        orphan.Details!["pack"].Should().Be("library.orphan");
        var revoked = findings.Single(finding => finding.Code == "diagnostics.pack-revoked");
        revoked.Details!["pack"].Should().Be("library.revoked");
        revoked.Message.Should().Contain("revoked");
        var invalid = findings.Single(finding => finding.Code == "diagnostics.pack-invalid");
        invalid.Details!["pack"].Should().Be("library.invalid");
        findings.Where(finding => finding.Code == "diagnostics.pack-duplicate")
            .Should().Contain(finding => finding.Message!.Contains("shared.rule", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Missing_manifest_warns_as_invalid_while_non_diagnostics_assets_stay_clean()
    {
        var missing = Path.Combine(_assetRoot, "library.missing", "1.0.0");
        Directory.CreateDirectory(missing);
        var theme = Path.Combine(_assetRoot, "library.theme", "1.0.0");
        Directory.CreateDirectory(theme);
        File.WriteAllText(
            Path.Combine(theme, "assets.json"),
            """
            {"schemaVersion":1,"id":"library.theme","version":"1.0.0","kind":"theme",
             "displayName":"Theme","entry":"theme.json"}
            """);

        var catalog = new DiagnosticPackCatalog(_assetRoot, DiagnosticPackRevocation.None);
        var snapshot = catalog.Load();
        snapshot.Issues.Should().Contain(issue =>
            issue.Kind == DiagnosticPackIssueKinds.Invalid
            && issue.PackId == "library.missing"
            && issue.Version == "1.0.0");
        snapshot.Warnings.Should().Contain(warning =>
            warning.Contains("no assets.json manifest", StringComparison.OrdinalIgnoreCase));
        snapshot.Warnings.Should().NotContain(warning =>
            warning.Contains("library.theme", StringComparison.OrdinalIgnoreCase));

        var findings = await new DiagnosticPackDoctorProbe(catalog).InspectAsync();
        findings.Should().Contain(finding =>
            finding.Code == "diagnostics.pack-invalid"
            && finding.Details!["pack"] == "library.missing");
        findings.Should().NotContain(finding => finding.Code == "diagnostics.pack-ok");
    }

    [Fact]
    public async Task Doctor_report_aggregates_the_probe_under_ecosystem()
    {
        DiagnosticTestData.InstallPack(
            _assetRoot,
            "library.orphan",
            "1.0.0",
            DiagnosticTestData.PackJson(
                "library.orphan",
                "library",
                [DiagnosticTestData.GameId],
                [DiagnosticTestData.RuleJson("log.orphan", "error", "Orphan", "Detail", "1", "ORPHAN")]),
            writeReceipt: false);
        var doctor = new ProductDoctor(
        [
            new DiagnosticPackDoctorProbe(
                new DiagnosticPackCatalog(_assetRoot, DiagnosticPackRevocation.None)),
        ]);

        var report = await doctor.InspectAsync();

        report.Truncated.Should().BeFalse();
        report.Diagnostics.Should().ContainSingle()
            .Which.Area.Should().Be(DoctorArea.Ecosystem);
        report.Diagnostics[0].Code.Should().Be("diagnostics.pack-orphan");
        report.Diagnostics[0].Probe.Should().Be("diagnostics-packs");
    }

    private void InstallValidPack(string id, string ruleId, string literal)
    {
        DiagnosticTestData.InstallPack(
            _assetRoot,
            id,
            "1.0.0",
            DiagnosticTestData.PackJson(
                id,
                "library",
                [DiagnosticTestData.GameId],
                [DiagnosticTestData.RuleJson(ruleId, "error", "Rule", "Detail", "1", literal)]));
    }
}
