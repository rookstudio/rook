using FluentAssertions;

namespace Re.Localization.Tests;

public sealed class FormattingOverlayTests
{
    [Fact]
    public void OverlayAcceptsMatchingFormattingKindsAndStyles()
    {
        var source = TestCatalogs.Create(
            "en",
            "en",
            ("amount", "{value, number, integer}"),
            ("when", "{date, date, short} / {time, time, short}"),
            ("names", "{items, list, disjunction}"),
            ("rank", "{n, selectordinal, =1 {first} one {#st} other {#th}}"));
        var translation = TestCatalogs.Create(
            "de",
            TestCatalogs.ToDictionary(
                ("amount", "{value, number, integer}"),
                ("when", "{date, date, short} / {time, time, short}"),
                ("names", "{items, list, disjunction}"),
                ("rank", "{n, selectordinal, =1 {erste} one {#te} other {#te}}")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash));

        var result = LocalizationValidator.ValidateOverlay(source, translation);

        result.IsValid.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
    }

    [Fact]
    public void OverlayTreatsOmittedAndExplicitDefaultStylesAsEquivalent()
    {
        var source = TestCatalogs.Create(
            "en",
            "en",
            ("number", "{value, number}"),
            ("date", "{date, date}"),
            ("time", "{time, time}"),
            ("list", "{items, list}"));
        var translation = TestCatalogs.Create(
            "de",
            TestCatalogs.ToDictionary(
                ("number", "{value, number, decimal}"),
                ("date", "{date, date, medium}"),
                ("time", "{time, time, medium}"),
                ("list", "{items, list, conjunction}")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash));

        LocalizationValidator.ValidateOverlay(source, translation).IsValid.Should().BeTrue();
    }

    [Fact]
    public void OverlayRejectsKindChangesBetweenPlaceholderFormattingPluralAndOrdinal()
    {
        var source = TestCatalogs.Create(
            "en",
            "en",
            ("placeholder", "{value}"),
            ("number", "{value, number, integer}"),
            ("plural", "{value, plural, one {one} other {other}}"));
        var translation = TestCatalogs.Create(
            "de",
            TestCatalogs.ToDictionary(
                ("placeholder", "{value, number, integer}"),
                ("number", "{value, date, short}"),
                ("plural", "{value, selectordinal, one {one} other {other}}")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash));

        var result = LocalizationValidator.ValidateOverlay(source, translation);

        result.Diagnostics.Where(diagnostic => diagnostic.Code == LocalizationDiagnosticCode.ArgumentKindMismatch)
            .Should().HaveCount(3);
        result.Diagnostics.Select(diagnostic => diagnostic.Key)
            .Should().BeEquivalentTo(["placeholder", "number", "plural"]);
    }

    [Fact]
    public void OverlayRejectsFormattingStyleChanges()
    {
        var source = TestCatalogs.Create(
            "en",
            "en",
            ("amount", "{value, number, integer}"),
            ("date", "{date, date, short}"),
            ("time", "{time, time, short}"),
            ("items", "{items, list, conjunction}"));
        var translation = TestCatalogs.Create(
            "de",
            TestCatalogs.ToDictionary(
                ("amount", "{value, number, percent}"),
                ("date", "{date, date, long}"),
                ("time", "{time, time, full}"),
                ("items", "{items, list, disjunction}")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash));

        var result = LocalizationValidator.ValidateOverlay(source, translation);

        result.Diagnostics.Where(diagnostic => diagnostic.Code == LocalizationDiagnosticCode.ArgumentStyleMismatch)
            .Should().HaveCount(4);
    }

    [Fact]
    public void OverlayChecksExplicitOrdinalBranchesButAllowsLocaleCategories()
    {
        var source = TestCatalogs.Create(
            "en",
            "en",
            ("rank", "{n, selectordinal, =1 {first} one {#st} other {#th}}"));
        var validDifferentCategories = TestCatalogs.Create(
            "cy",
            TestCatalogs.ToDictionary(
                ("rank", "{n, selectordinal, =1 {un} zero {zero} one {one} two {two} few {few} many {many} other {other}}")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash));
        var missingExplicit = TestCatalogs.Create(
            "de",
            TestCatalogs.ToDictionary(("rank", "{n, selectordinal, one {#te} other {#te}}")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash));
        var extraExplicit = TestCatalogs.Create(
            "de",
            TestCatalogs.ToDictionary(("rank", "{n, selectordinal, =1 {eins} =2 {zwei} other {#te}}")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash));

        LocalizationValidator.ValidateOverlay(source, validDifferentCategories).IsValid.Should().BeTrue();

        LocalizationValidator.ValidateOverlay(source, missingExplicit)
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.PluralOptionMismatch
                && diagnostic.Key == "rank"
                && diagnostic.Argument == "n");

        LocalizationValidator.ValidateOverlay(source, extraExplicit)
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.PluralOptionMismatch
                && diagnostic.Key == "rank"
                && diagnostic.Argument == "n");
    }
}
