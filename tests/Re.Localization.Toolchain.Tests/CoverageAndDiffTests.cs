using FluentAssertions;
using Re.Localization.Toolchain;

namespace Re.Localization.Toolchain.Tests;

public sealed class CoverageAndDiffTests
{
    private static LocalizationCatalog WithMessages(
        LocalizationCatalog template,
        string locale,
        IEnumerable<KeyValuePair<string, string>> messages,
        TranslationProvenance? provenance = null,
        string sourceLocale = "en")
    {
        var dictionary = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in messages)
        {
            dictionary[pair.Key] = pair.Value;
        }

        return TestCatalogs.Create(
            locale,
            sourceLocale,
            provenance ?? template.Provenance,
            dictionary.Select(pair => (pair.Key, pair.Value)).ToArray());
    }

    [Fact]
    public void CoverageReportsCompleteRequiredLocalesAndMissingOnes()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");
        var polish = TestCatalogs.LoadFixture("overlay.pl.json");

        var complete = CoverageChecker.Check(source, [german, polish], ["de", "pl"]);
        complete.Diagnostics.Should().BeEmpty();
        complete.IsComplete.Should().BeTrue();
        complete.RequiredLocales.Should().Equal("de", "pl");
        complete.Locales.Select(locale => locale.Locale).Should().Equal("de", "pl");
        complete.Locales.Should().OnlyContain(locale =>
            locale.Exists
            && locale.IsFresh
            && locale.IsRequired
            && locale.CoveredKeyCount == 5
            && locale.MissingKeys.Count == 0
            && locale.Diagnostics.Count == 0);

        var withMissing = CoverageChecker.Check(source, [german, polish], ["de", "pl", "fr"]);
        withMissing.IsComplete.Should().BeFalse();
        withMissing.RequiredLocales.Should().Equal("de", "fr", "pl");
        var french = withMissing.Locales.Single(locale => locale.Locale == "fr");
        french.Exists.Should().BeFalse();
        french.IsRequired.Should().BeTrue();
        french.IsFresh.Should().BeFalse();
        french.CoveredKeyCount.Should().Be(0);
        french.MissingKeys.Should().Equal("files", "greeting", "items", "rank", "role");
        french.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.MissingLocale
            && diagnostic.Locale == "fr");

        var defaultRequired = CoverageChecker.Check(source, [german, polish]);
        defaultRequired.RequiredLocales.Should().Equal("de", "pl");
        defaultRequired.IsComplete.Should().BeTrue();
    }

    [Fact]
    public void CoverageReportsPartialStaleExtraAndInvalidOverlaysFailClosed()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");

        var partial = WithMessages(
            german,
            "de",
            german.Messages.Where(pair => pair.Key == "greeting"));
        var partialReport = CoverageChecker.Check(source, [partial], ["de"]);
        partialReport.IsComplete.Should().BeFalse();
        var partialLocale = partialReport.Locales.Single();
        partialLocale.Exists.Should().BeTrue();
        partialLocale.IsFresh.Should().BeTrue();
        partialLocale.CoveredKeyCount.Should().Be(1);
        partialLocale.MissingKeys.Should().Equal("files", "items", "rank", "role");
        partialLocale.Diagnostics.Should().BeEmpty();

        var staleProvenance = TestCatalogs.MachineProvenance("sha256:" + new string('b', 64));
        var stale = WithMessages(german, "de", german.Messages, staleProvenance);
        var staleReport = CoverageChecker.Check(source, [stale], ["de"]);
        staleReport.IsComplete.Should().BeFalse();
        var staleLocale = staleReport.Locales.Single();
        staleLocale.IsFresh.Should().BeFalse();
        staleLocale.CoveredKeyCount.Should().Be(0);
        staleLocale.MissingKeys.Should().Equal("files", "greeting", "items", "rank", "role");
        staleLocale.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.StaleSourceHash);

        var extra = WithMessages(
            german,
            "de",
            german.Messages.Concat([new KeyValuePair<string, string>("extra", "Zusatz")]));
        var extraReport = CoverageChecker.Check(source, [extra], ["de"]);
        extraReport.IsComplete.Should().BeFalse();
        var extraLocale = extraReport.Locales.Single();
        extraLocale.CoveredKeyCount.Should().Be(5);
        extraLocale.MissingKeys.Should().BeEmpty();
        extraLocale.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ExtraKey
            && diagnostic.Key == "extra");

        var invalidMessages = german.Messages.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        invalidMessages["greeting"] = "Hallo {other}";
        var invalid = WithMessages(german, "de", invalidMessages);
        var invalidReport = CoverageChecker.Check(source, [invalid], ["de"]);
        invalidReport.IsComplete.Should().BeFalse();
        var invalidLocale = invalidReport.Locales.Single();
        invalidLocale.IsFresh.Should().BeTrue();
        invalidLocale.CoveredKeyCount.Should().Be(4);
        invalidLocale.MissingKeys.Should().Equal("greeting");
        invalidLocale.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ArgumentMismatch
            && diagnostic.Key == "greeting");
    }

    [Fact]
    public void CoverageRejectsDuplicateLocalesAndBoundsTheLocaleSet()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");
        var polish = TestCatalogs.LoadFixture("overlay.pl.json");

        var duplicates = CoverageChecker.Check(source, [german, german], ["de"]);
        duplicates.IsComplete.Should().BeFalse();
        duplicates.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.DuplicateLocale
            && diagnostic.Locale == "de");
        var duplicateLocale = duplicates.Locales.Single();
        duplicateLocale.CoveredKeyCount.Should().Be(0);
        duplicateLocale.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.DuplicateLocale);

        var bounded = CoverageChecker.Check(
            source,
            [german, polish],
            ["de", "pl"],
            new ToolchainLimits { MaxLocales = 1 });
        bounded.IsComplete.Should().BeFalse();
        bounded.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.LimitExceeded);
        bounded.RequiredLocales.Should().Equal("de");
        bounded.Locales.Select(locale => locale.Locale).Should().Equal("de");
    }

    [Fact]
    public void OverlayDiffReportsApplicabilityGapsAndStaleness()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");

        var valid = OverlayDiffer.Diff(source, german);
        valid.IsFresh.Should().BeTrue();
        valid.MissingKeys.Should().BeEmpty();
        valid.ExtraKeys.Should().BeEmpty();
        valid.UntranslatedKeys.Should().BeEmpty();
        valid.Diagnostics.Should().BeEmpty();
        valid.IsApplicable.Should().BeTrue();
        valid.OverlaySourceHash.Should().Be(source.ContentHash);

        var partial = WithMessages(
            german,
            "de",
            german.Messages.Where(pair => pair.Key == "greeting"));
        var partialDiff = OverlayDiffer.Diff(source, partial);
        partialDiff.IsFresh.Should().BeTrue();
        partialDiff.MissingKeys.Should().Equal("files", "items", "rank", "role");
        partialDiff.Diagnostics.Should().BeEmpty();
        partialDiff.IsApplicable.Should().BeFalse();

        var stale = WithMessages(
            german,
            "de",
            german.Messages,
            TestCatalogs.MachineProvenance("sha256:" + new string('b', 64)));
        var staleDiff = OverlayDiffer.Diff(source, stale);
        staleDiff.IsFresh.Should().BeFalse();
        staleDiff.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.StaleSourceHash);
        staleDiff.IsApplicable.Should().BeFalse();

        var extra = WithMessages(
            german,
            "de",
            german.Messages.Concat([new KeyValuePair<string, string>("extra", "Zusatz")]));
        var extraDiff = OverlayDiffer.Diff(source, extra);
        extraDiff.ExtraKeys.Should().Equal("extra");
        extraDiff.Diagnostics.Should().BeEmpty();
        extraDiff.IsApplicable.Should().BeFalse();
    }

    [Fact]
    public void OverlayRevisionDiffListsAddedRemovedAndChangedKeysDeterministically()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var previous = TestCatalogs.LoadFixture("overlay.de.json");
        var changedMessages = previous.Messages.ToDictionary(
            pair => pair.Key,
            pair => pair.Value,
            StringComparer.Ordinal);
        changedMessages.Remove("files");
        changedMessages["greeting"] = "Guten Tag, {name}";
        changedMessages["znew"] = "Neu";
        var current = WithMessages(previous, "de", changedMessages);

        var diff = OverlayDiffer.DiffOverlays(previous, current);
        diff.Diagnostics.Should().BeEmpty();
        diff.Locale.Should().Be("de");
        diff.SourceHashChanged.Should().BeFalse();
        diff.Added.Should().ContainSingle();
        diff.Added[0].Key.Should().Be("znew");
        diff.Added[0].PreviousMessage.Should().BeNull();
        diff.Added[0].CurrentMessage.Should().Be("Neu");
        diff.Removed.Should().ContainSingle();
        diff.Removed[0].Key.Should().Be("files");
        diff.Removed[0].CurrentMessage.Should().BeNull();
        diff.Changed.Should().ContainSingle();
        diff.Changed[0].Key.Should().Be("greeting");
        diff.Changed[0].PreviousMessage.Should().Be("Hallo {name}");
        diff.Changed[0].CurrentMessage.Should().Be("Guten Tag, {name}");
        diff.UnchangedCount.Should().Be(3);
        diff.HasChanges.Should().BeTrue();

        var sourceHash = "sha256:" + new string('c', 64);
        var rekeyed = WithMessages(
            previous,
            "de",
            previous.Messages,
            TestCatalogs.MachineProvenance(sourceHash));
        var rekeyedDiff = OverlayDiffer.DiffOverlays(previous, rekeyed);
        rekeyedDiff.SourceHashChanged.Should().BeTrue();
        rekeyedDiff.PreviousSourceHash.Should().Be(source.ContentHash);
        rekeyedDiff.CurrentSourceHash.Should().Be(sourceHash);
        rekeyedDiff.UnchangedCount.Should().Be(5);
        rekeyedDiff.HasChanges.Should().BeFalse();

        var french = WithMessages(previous, "fr", previous.Messages);
        var mismatch = OverlayDiffer.DiffOverlays(previous, french);
        mismatch.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidOverlay);
        mismatch.HasChanges.Should().BeFalse();
    }
}
