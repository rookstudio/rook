using FluentAssertions;
using Re.Localization.Toolchain;

namespace Re.Localization.Toolchain.Tests;

public sealed class ValidatorTests
{
    private static LocalizationCatalog FullSource() => TestCatalogs.Source(
        ("greeting", "Hello {name}"),
        ("items", "{count, plural, =0 {none} one {# item} other {# items}}"),
        ("role", "{role, select, admin {Admin} other {Member}}"),
        ("amount", "{value, number, integer}"),
        ("rank", "{rank, selectordinal, =1 {first} one {#st} two {#nd} few {#rd} other {#th}}"));

    private static Dictionary<string, string> ValidMessages() => new(StringComparer.Ordinal)
    {
        ["greeting"] = "Hallo {name}",
        ["items"] = "{count, plural, =0 {keine} one {# Teil} other {# Teile}}",
        ["role"] = "{role, select, admin {Admin} other {Mitglied}}",
        ["amount"] = "{value, number, integer}",
        ["rank"] = "{rank, selectordinal, =1 {erste} one {#te} other {#te}}",
    };

    private static LocalizationCatalog Overlay(
        LocalizationCatalog source,
        Dictionary<string, string>? messages = null,
        string locale = "de",
        TranslationProvenance? provenance = null,
        bool omitProvenance = false,
        string sourceLocale = "en")
    {
        var effectiveMessages = messages ?? ValidMessages();
        return TestCatalogs.Create(
            locale,
            sourceLocale,
            omitProvenance ? null : provenance ?? TestCatalogs.MachineProvenance(source.ContentHash),
            effectiveMessages.Select(pair => (pair.Key, pair.Value)).ToArray());
    }

    [Fact]
    public void FixtureOverlaysPassStrictValidation()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");
        var polish = TestCatalogs.LoadFixture("overlay.pl.json");

        ToolchainValidator.ValidateSourceCatalog(source).IsValid.Should().BeTrue();
        ToolchainValidator.ValidateCatalog(source).IsValid.Should().BeTrue();
        var germanResult = ToolchainValidator.ValidateOverlay(source, german);
        germanResult.IsValid.Should().BeTrue(TestCatalogs.Describe(germanResult.Diagnostics));
        var polishResult = ToolchainValidator.ValidateOverlay(source, polish);
        polishResult.IsValid.Should().BeTrue(TestCatalogs.Describe(polishResult.Diagnostics));
    }

    [Fact]
    public void SourceCatalogValidationRejectsNonSourceCatalogs()
    {
        var source = FullSource();
        var translation = Overlay(source);

        ToolchainValidator.ValidateSourceCatalog(source).IsValid.Should().BeTrue();
        var result = ToolchainValidator.ValidateSourceCatalog(translation);
        result.IsValid.Should().BeFalse();
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.SourceLocaleMismatch);
    }

    [Fact]
    public void StrictOverlayRejectsMissingAndExtraKeys()
    {
        var source = FullSource();
        var missingMessages = ValidMessages();
        missingMessages.Remove("greeting");
        var missing = ToolchainValidator.ValidateOverlay(source, Overlay(source, missingMessages));
        missing.IsValid.Should().BeFalse();
        missing.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.MissingKey
            && diagnostic.Key == "greeting"
            && diagnostic.Locale == "de");

        var extraMessages = ValidMessages();
        extraMessages["extra"] = "Zusatz";
        var extra = ToolchainValidator.ValidateOverlay(source, Overlay(source, extraMessages));
        extra.IsValid.Should().BeFalse();
        extra.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ExtraKey
            && diagnostic.Key == "extra");
    }

    [Fact]
    public void StrictOverlayRejectsArgumentKindAndStyleMismatches()
    {
        var source = FullSource();

        var argumentMessages = ValidMessages();
        argumentMessages["greeting"] = "Hallo {other}";
        var argument = ToolchainValidator.ValidateOverlay(source, Overlay(source, argumentMessages));
        argument.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ArgumentMismatch
            && diagnostic.Key == "greeting"
            && diagnostic.Argument == "name");

        var kindMessages = ValidMessages();
        kindMessages["greeting"] = "Hallo {name, number}";
        var kind = ToolchainValidator.ValidateOverlay(source, Overlay(source, kindMessages));
        kind.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ArgumentKindMismatch
            && diagnostic.Key == "greeting"
            && diagnostic.Argument == "name");

        var styleMessages = ValidMessages();
        styleMessages["amount"] = "{value, number, percent}";
        var style = ToolchainValidator.ValidateOverlay(source, Overlay(source, styleMessages));
        style.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ArgumentStyleMismatch
            && diagnostic.Key == "amount"
            && diagnostic.Argument == "value");
    }

    [Fact]
    public void StrictOverlayRejectsSelectAndExplicitPluralMismatches()
    {
        var source = FullSource();

        var selectMessages = ValidMessages();
        selectMessages["role"] = "{role, select, admin {Admin} guest {Gast} other {Mitglied}}";
        var select = ToolchainValidator.ValidateOverlay(source, Overlay(source, selectMessages));
        select.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.SelectOptionMismatch
            && diagnostic.Key == "role"
            && diagnostic.Argument == "role");

        var pluralMessages = ValidMessages();
        pluralMessages["items"] = "{count, plural, one {# Teil} other {# Teile}}";
        var plural = ToolchainValidator.ValidateOverlay(source, Overlay(source, pluralMessages));
        plural.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ExplicitPluralBranchMismatch
            && diagnostic.Key == "items"
            && diagnostic.Argument == "count");

        var ordinalMessages = ValidMessages();
        ordinalMessages["rank"] = "{rank, selectordinal, one {#te} other {#te}}";
        var ordinal = ToolchainValidator.ValidateOverlay(source, Overlay(source, ordinalMessages));
        ordinal.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ExplicitPluralBranchMismatch
            && diagnostic.Key == "rank"
            && diagnostic.Argument == "rank");
    }

    [Fact]
    public void StrictOverlayRejectsStaleMissingAndMalformedProvenance()
    {
        var source = FullSource();

        var staleHash = "sha256:" + new string('b', 64);
        var stale = ToolchainValidator.ValidateOverlay(
            source,
            Overlay(source, provenance: TestCatalogs.MachineProvenance(staleHash)));
        stale.IsValid.Should().BeFalse();
        stale.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.StaleSourceHash
            && diagnostic.SourceCode == LocalizationDiagnosticCode.SourceHashMismatch);

        var missingProvenance = ToolchainValidator.ValidateOverlay(
            source,
            Overlay(source, omitProvenance: true));
        missingProvenance.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.MissingProvenance
            && diagnostic.SourceCode == LocalizationDiagnosticCode.MissingProvenance);

        var missingHash = ToolchainValidator.ValidateOverlay(
            source,
            Overlay(
                source,
                provenance: new TranslationProvenance(
                    TranslationProvenanceKind.MachineProvisional,
                    "test-provider",
                    "test-model",
                    "1.0.0")));
        missingHash.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.MissingSourceHash
            && diagnostic.SourceCode == LocalizationDiagnosticCode.MissingSourceHash);
    }

    [Fact]
    public void StrictOverlayRequiresTargetCldrPluralCategoriesAndRejectsUnknownLocales()
    {
        var source = TestCatalogs.Source(
            ("items", "{count, plural, one {# item} other {# items}}"));
        var polish = TestCatalogs.Create(
            "pl",
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash),
            ("items", "{count, plural, one {# element} other {# elementu}}"));

        var result = ToolchainValidator.ValidateOverlay(source, polish);
        result.IsValid.Should().BeFalse();
        result.Diagnostics.Where(diagnostic => diagnostic.Code == ToolchainDiagnosticCode.MissingPluralCategory)
            .Should().HaveCount(2)
            .And.OnlyContain(diagnostic =>
                diagnostic.Key == "items"
                && diagnostic.Argument == "count"
                && diagnostic.Locale == "pl"
                && diagnostic.SourceCode == null);
        result.Diagnostics.Select(diagnostic => diagnostic.Message)
            .Should().Contain(message => message.Contains("'few'", StringComparison.Ordinal))
            .And.Contain(message => message.Contains("'many'", StringComparison.Ordinal));

        var unknown = TestCatalogs.Create(
            "zz",
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash),
            ("items", "{count, plural, one {# item} other {# items}}"));
        var unknownResult = ToolchainValidator.ValidateOverlay(source, unknown);
        unknownResult.IsValid.Should().BeFalse();
        unknownResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.UnsupportedLocale
            && diagnostic.Key == "items"
            && diagnostic.Argument == "count"
            && diagnostic.Locale == "zz");
    }

    [Fact]
    public void DiagnosticsAreBoundedAndTruncatedDeterministically()
    {
        var source = TestCatalogs.Source(
            ("k1", "{n, plural, one {one} other {other}}"),
            ("k2", "{n, plural, one {one} other {other}}"),
            ("k3", "{n, plural, one {one} other {other}}"));
        var polish = TestCatalogs.Create(
            "pl",
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash),
            ("k1", "{n, plural, other {other}}"),
            ("k2", "{n, plural, other {other}}"),
            ("k3", "{n, plural, other {other}}"));

        var result = ToolchainValidator.ValidateOverlay(
            source,
            polish,
            new ToolchainLimits { MaxDiagnostics = 2 });

        result.IsValid.Should().BeFalse();
        result.Diagnostics.Should().HaveCount(2);
        result.Diagnostics[^1].Code.Should().Be(ToolchainDiagnosticCode.DiagnosticsTruncated);
    }
}
