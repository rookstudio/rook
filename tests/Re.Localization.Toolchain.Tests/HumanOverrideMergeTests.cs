using FluentAssertions;
using Re.Localization.Toolchain;

namespace Re.Localization.Toolchain.Tests;

public sealed class HumanOverrideMergeTests
{
    private static LocalizationCatalog Catalog(
        string locale,
        string sourceLocale,
        TranslationProvenance? provenance,
        IReadOnlyDictionary<string, string> messages,
        string? sourceHashOverride = null)
    {
        var effectiveProvenance = provenance;
        if (effectiveProvenance is not null && sourceHashOverride is not null)
        {
            effectiveProvenance = effectiveProvenance with { SourceHash = sourceHashOverride };
        }

        return TestCatalogs.Create(
            locale,
            sourceLocale,
            effectiveProvenance,
            messages.Select(pair => (pair.Key, pair.Value)).ToArray());
    }

    [Fact]
    public void PartialHumanOverridesOverMachineProvisionalBecomeMachineReviewed()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");
        var overrides = TestCatalogs.LoadFixture("overrides.de.json");

        var result = HumanOverrideMerger.Merge(source, german, overrides);

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        var merged = result.Value!;
        merged.Locale.Should().Be("de");
        merged.SourceLocale.Should().Be("en");
        merged.Messages["greeting"].Should().Be("Guten Tag, {name}");
        merged.Messages["files"].Should().Be(german.Messages["files"]);
        merged.Messages.Keys.Should().Equal("files", "greeting", "items", "rank", "role");
        merged.Provenance.Should().Be(new TranslationProvenance(
            TranslationProvenanceKind.MachineReviewed,
            "fixture-provider",
            "fixture-model",
            "1.0.0",
            source.ContentHash));
        ToolchainValidator.ValidateOverlay(source, merged).IsValid.Should().BeTrue();
    }

    [Fact]
    public void FullHumanOverridesProduceHumanProvenanceWithOrWithoutBase()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");
        var allMessages = german.Messages.ToDictionary(
            pair => pair.Key,
            pair => (string?)pair.Value,
            StringComparer.Ordinal);
        allMessages["greeting"] = "Guten Tag, {name}";
        var humanMessages = allMessages.ToDictionary(
            pair => pair.Key,
            pair => pair.Value!,
            StringComparer.Ordinal);
        var humanFull = Catalog(
            "de",
            "en",
            TestCatalogs.HumanProvenance(source.ContentHash),
            humanMessages);

        var standalone = HumanOverrideMerger.Merge(source, null, humanFull);
        standalone.IsSuccess.Should().BeTrue(TestCatalogs.Describe(standalone.Diagnostics));
        standalone.Value!.Provenance.Should().Be(new TranslationProvenance(
            TranslationProvenanceKind.Human,
            SourceHash: source.ContentHash));
        standalone.Value.Messages.Should().Equal(humanMessages);
        ToolchainValidator.ValidateOverlay(source, standalone.Value).IsValid.Should().BeTrue();

        var overMachine = HumanOverrideMerger.Merge(source, german, humanFull);
        overMachine.IsSuccess.Should().BeTrue(TestCatalogs.Describe(overMachine.Diagnostics));
        overMachine.Value!.Provenance!.Kind.Should().Be(TranslationProvenanceKind.Human);
        overMachine.Value.Messages["greeting"].Should().Be("Guten Tag, {name}");
        ToolchainValidator.ValidateOverlay(source, overMachine.Value).IsValid.Should().BeTrue();
    }

    [Fact]
    public void EmptyOverridesPreserveBaseProvenanceAndHumanBaseStaysHuman()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");
        var emptyHuman = TestCatalogs.Create(
            "de",
            "en",
            TestCatalogs.HumanProvenance(source.ContentHash));

        var unchanged = HumanOverrideMerger.Merge(source, german, emptyHuman);
        unchanged.IsSuccess.Should().BeTrue(TestCatalogs.Describe(unchanged.Diagnostics));
        unchanged.Value!.Provenance.Should().Be(new TranslationProvenance(
            TranslationProvenanceKind.MachineProvisional,
            "fixture-provider",
            "fixture-model",
            "1.0.0",
            source.ContentHash));
        unchanged.Value.Messages.Should().Equal(german.Messages);

        var humanBase = Catalog(
            "de",
            "en",
            TestCatalogs.HumanProvenance(source.ContentHash),
            german.Messages);
        var overrides = TestCatalogs.LoadFixture("overrides.de.json");
        var merged = HumanOverrideMerger.Merge(source, humanBase, overrides);
        merged.IsSuccess.Should().BeTrue(TestCatalogs.Describe(merged.Diagnostics));
        merged.Value!.Provenance!.Kind.Should().Be(TranslationProvenanceKind.Human);
        merged.Value.Provenance.SourceHash.Should().Be(source.ContentHash);
        merged.Value.Messages["greeting"].Should().Be("Guten Tag, {name}");
    }

    [Fact]
    public void MachineReviewedBaseRemainsReviewedAfterHumanOverrides()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var polish = TestCatalogs.LoadFixture("overlay.pl.json");
        var overrideMessages = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["greeting"] = "Dzien dobry, {name}",
        };
        var overrides = Catalog(
            "pl",
            "en",
            TestCatalogs.HumanProvenance(source.ContentHash),
            overrideMessages);

        var result = HumanOverrideMerger.Merge(source, polish, overrides);

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        result.Value!.Provenance!.Kind.Should().Be(TranslationProvenanceKind.MachineReviewed);
        result.Value.Provenance.Provider.Should().Be("fixture-provider");
        result.Value.Messages["greeting"].Should().Be("Dzien dobry, {name}");
        result.Value.Messages["files"].Should().Be(polish.Messages["files"]);
        ToolchainValidator.ValidateOverlay(source, result.Value).IsValid.Should().BeTrue();
    }

    [Fact]
    public void StaleNonHumanOrIncompleteOverridesAndBasesFailClosed()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");
        var overrides = TestCatalogs.LoadFixture("overrides.de.json");

        var partialWithoutBase = HumanOverrideMerger.Merge(source, null, overrides);
        partialWithoutBase.IsSuccess.Should().BeFalse();
        partialWithoutBase.Diagnostics.Where(diagnostic => diagnostic.Code == ToolchainDiagnosticCode.MissingKey)
            .Should().HaveCount(4);

        var staleHash = "sha256:" + new string('d', 64);
        var staleOverride = Catalog(
            "de",
            "en",
            TestCatalogs.HumanProvenance(source.ContentHash),
            overrides.Messages,
            sourceHashOverride: staleHash);
        var staleOverrideResult = HumanOverrideMerger.Merge(source, german, staleOverride);
        staleOverrideResult.IsSuccess.Should().BeFalse();
        staleOverrideResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.StaleSourceHash);

        var missingHashOverride = Catalog(
            "de",
            "en",
            TestCatalogs.HumanProvenance(),
            overrides.Messages);
        var missingHashResult = HumanOverrideMerger.Merge(source, german, missingHashOverride);
        missingHashResult.IsSuccess.Should().BeFalse();
        missingHashResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.MissingSourceHash);

        var missingProvenanceOverride = Catalog("de", "en", null, overrides.Messages);
        var missingProvenanceResult = HumanOverrideMerger.Merge(source, german, missingProvenanceOverride);
        missingProvenanceResult.IsSuccess.Should().BeFalse();
        missingProvenanceResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.MissingProvenance);

        var nonHumanOverride = Catalog(
            "de",
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash),
            overrides.Messages);
        var nonHumanResult = HumanOverrideMerger.Merge(source, german, nonHumanOverride);
        nonHumanResult.IsSuccess.Should().BeFalse();
        nonHumanResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidOverride);

        var extraMessages = new Dictionary<string, string>(overrides.Messages, StringComparer.Ordinal)
        {
            ["extra"] = "Zusatz",
        };
        var extraOverride = Catalog(
            "de",
            "en",
            TestCatalogs.HumanProvenance(source.ContentHash),
            extraMessages);
        var extraResult = HumanOverrideMerger.Merge(source, german, extraOverride);
        extraResult.IsSuccess.Should().BeFalse();
        extraResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ExtraKey
            && diagnostic.Key == "extra");

        var mismatchMessages = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["greeting"] = "Hallo {other}",
        };
        var mismatchOverride = Catalog(
            "de",
            "en",
            TestCatalogs.HumanProvenance(source.ContentHash),
            mismatchMessages);
        var mismatchResult = HumanOverrideMerger.Merge(source, german, mismatchOverride);
        mismatchResult.IsSuccess.Should().BeFalse();
        mismatchResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ArgumentMismatch
            && diagnostic.Key == "greeting");

        var staleBase = Catalog(
            "de",
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash),
            german.Messages,
            sourceHashOverride: staleHash);
        var staleBaseResult = HumanOverrideMerger.Merge(source, staleBase, overrides);
        staleBaseResult.IsSuccess.Should().BeFalse();
        staleBaseResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.StaleSourceHash);

        var partialBase = Catalog(
            "de",
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash),
            new Dictionary<string, string>(StringComparer.Ordinal) { ["greeting"] = "Hallo {name}" });
        var partialBaseResult = HumanOverrideMerger.Merge(source, partialBase, overrides);
        partialBaseResult.IsSuccess.Should().BeFalse();
        partialBaseResult.Diagnostics.Where(diagnostic => diagnostic.Code == ToolchainDiagnosticCode.MissingKey)
            .Should().HaveCount(4);
    }
}
