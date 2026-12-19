using FluentAssertions;
using Re.Localization;
using Re.Localization.Toolchain;

namespace Re.Localization.Toolchain.Tests;

public sealed class FixtureEndToEndTests
{
    [Fact]
    public void FixtureCatalogsValidateCoverAndResolveAcrossLocales()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");
        var polish = TestCatalogs.LoadFixture("overlay.pl.json");

        source.ContentHash.Should().Be(
            "sha256:da945e31b7034db73a94af673590332be3234424c99c11388704bed1b85ae0f0");
        german.Provenance!.SourceHash.Should().Be(source.ContentHash);
        polish.Provenance!.SourceHash.Should().Be(source.ContentHash);

        ToolchainValidator.ValidateOverlay(source, german).IsValid.Should().BeTrue();
        ToolchainValidator.ValidateOverlay(source, polish).IsValid.Should().BeTrue();
        CoverageChecker.Check(source, [german, polish], ["de", "pl"]).IsComplete.Should().BeTrue();
        OverlayDiffer.Diff(source, german).IsApplicable.Should().BeTrue();
        OverlayDiffer.Diff(source, polish).IsApplicable.Should().BeTrue();

        var germanResolver = new LocalizationResolver([source, german], ["de"]);
        var germanOne = germanResolver.Resolve(
            "files",
            new Dictionary<string, object?> { ["count"] = 1 });
        germanOne.IsMissing.Should().BeFalse();
        germanOne.Diagnostics.Should().BeEmpty();
        germanOne.Text.Should().Be("1 Datei");
        germanResolver.Resolve("files", new Dictionary<string, object?> { ["count"] = 2 }).Text
            .Should().Be("2 Dateien");

        var polishResolver = new LocalizationResolver([source, polish], ["pl"]);
        polishResolver.Resolve("files", new Dictionary<string, object?> { ["count"] = 2 }).Text
            .Should().Be("2 pliki");
        polishResolver.Resolve("files", new Dictionary<string, object?> { ["count"] = 5 }).Text
            .Should().Be("5 plikow");
        polishResolver.Resolve("items", new Dictionary<string, object?> { ["count"] = 0 }).Text
            .Should().Be("Brak elementow");
        polishResolver.Resolve("items", new Dictionary<string, object?> { ["count"] = 3 }).Text
            .Should().Be("3 elementy");
    }

    [Fact]
    public void ExtractionPreservesKeysPartsArgumentsAndSourceMetadata()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");

        var extracted = TranslationUnitExtractor.Extract(source);

        extracted.IsSuccess.Should().BeTrue(TestCatalogs.Describe(extracted.Diagnostics));
        var set = extracted.Value!;
        set.SourceLocale.Should().Be("en");
        set.SourceHash.Should().Be(source.ContentHash);
        set.SourceProvenance.Should().BeNull();
        set.Units.Select(unit => unit.Key).Should().Equal("files", "greeting", "items", "rank", "role");
        set.Units.Should().OnlyContain(unit =>
            unit.SourceHash == source.ContentHash
            && unit.SourceLocale == "en"
            && unit.Parts.Count > 0
            && unit.Arguments.Count > 0);

        var greeting = set.Units[1];
        greeting.SourceText.Should().Be("Hello {name}");
        greeting.Parts.Should().Equal(new TextPart("Hello "), new PlaceholderPart("name"));
        greeting.Arguments.Should().ContainSingle(argument =>
            argument.Name == "name"
            && argument.Kinds.SequenceEqual(new[] { MessageArgumentKind.Placeholder }));

        var items = set.Units[2];
        var plural = items.Parts.OfType<PluralPart>().Single();
        plural.Name.Should().Be("count");
        plural.Branches.Select(branch => branch.Selector).Should().Equal("=0", "one", "other");
        var countArgument = items.Arguments.Should().ContainSingle().Subject;
        countArgument.Kinds.Should().Equal(MessageArgumentKind.Plural);
        countArgument.ExplicitPluralBranches.Should().Equal(0L);
        countArgument.PluralCategories.Should().Equal("one", "other");

        var role = set.Units[4];
        var select = role.Parts.OfType<SelectPart>().Single();
        select.Branches.Select(branch => branch.Selector).Should().Equal("admin", "moderator", "other");
        role.Arguments.Should().ContainSingle().Which.SelectOptions
            .Should().Equal("admin", "moderator", "other");
    }

    [Fact]
    public void EndToEndFileResponseCacheOverrideAndWriteDeterministicOverlay()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var overrides = TestCatalogs.LoadFixture("overrides.de.json");
        var responseResult = TranslationResponse.ParseUtf8(TestCatalogs.ReadFixture("response.de.json"));
        responseResult.IsSuccess.Should().BeTrue(TestCatalogs.Describe(responseResult.Diagnostics));
        var response = responseResult.Value!;

        var outcomeResult = OfflineTranslationWorkflow.Translate(
            source,
            "de",
            response,
            humanOverrides: overrides);
        outcomeResult.IsSuccess.Should().BeTrue(TestCatalogs.Describe(outcomeResult.Diagnostics));
        var outcome = outcomeResult.Value!;
        var overlay = outcome.Overlay;
        overlay.Locale.Should().Be("de");
        overlay.SourceLocale.Should().Be("en");
        overlay.Provenance.Should().Be(new TranslationProvenance(
            TranslationProvenanceKind.MachineReviewed,
            "fixture-offline-provider",
            "fixture-model",
            "1.0.0",
            source.ContentHash));
        overlay.Messages["greeting"].Should().Be("Guten Tag, {name}");
        overlay.Messages["files"].Should().Be("{count, plural, one {# Datei} other {# Dateien}}");
        ToolchainValidator.ValidateOverlay(source, overlay).IsValid.Should().BeTrue();
        CoverageChecker.Check(source, [overlay], ["de"]).IsComplete.Should().BeTrue();
        OverlayDiffer.Diff(source, overlay).IsApplicable.Should().BeTrue();

        var cached = outcome.Cache.FindFresh("de", "en", source.ContentHash);
        cached.Should().NotBeNull();
        cached!.Provider.Should().Be("fixture-offline-provider");
        cached.Messages.Should().Equal(response.Translations);
        cached.Messages["greeting"].Should().Be("Hallo {name}");
        var cacheBytes = outcome.Cache.SerializeUtf8();
        outcome.Cache.SerializeUtf8().Should().Equal(cacheBytes);
        var reparsedCache = OfflineTranslationCache.ParseUtf8(cacheBytes);
        reparsedCache.IsSuccess.Should().BeTrue(TestCatalogs.Describe(reparsedCache.Diagnostics));
        reparsedCache.Value!.FindFresh("de", "en", source.ContentHash)!.Messages
            .Should().Equal(cached.Messages);

        var cacheOnly = OfflineTranslationWorkflow.Translate(
            source,
            "de",
            cache: outcome.Cache);
        cacheOnly.IsSuccess.Should().BeTrue(TestCatalogs.Describe(cacheOnly.Diagnostics));
        cacheOnly.Value!.Overlay.Provenance!.Kind.Should().Be(TranslationProvenanceKind.MachineProvisional);
        cacheOnly.Value.Overlay.Messages.Should().Equal(response.Translations);

        var directory = Path.Combine(Path.GetTempPath(), "re-localization-e2e-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            var output = Path.Combine(directory, "overlay.de.json");
            CatalogFormatter.WriteFile(output, overlay, CatalogFormat.Pretty);
            var first = File.ReadAllBytes(output);
            CatalogFormatter.WriteFile(output, overlay, CatalogFormat.Pretty);
            File.ReadAllBytes(output).Should().Equal(first);

            var text = System.Text.Encoding.UTF8.GetString(first);
            text.Should().StartWith("{\n  \"format\": 1,\n  \"locale\": \"de\",\n  \"sourceLocale\": \"en\",\n");
            text.IndexOf("\"files\"", StringComparison.Ordinal)
                .Should().BeLessThan(text.IndexOf("\"role\"", StringComparison.Ordinal));
            text.Should().Contain("\"kind\": \"machine-reviewed\"");
            text.Should().Contain($"\"sourceHash\": \"{source.ContentHash}\"");
            text.Should().EndWith("}\n");

            var reparsed = CatalogFormatter.ParseUtf8(first);
            reparsed.IsSuccess.Should().BeTrue(TestCatalogs.Describe(reparsed.Diagnostics));
            reparsed.Value!.ContentHash.Should().Be(overlay.ContentHash);
            reparsed.Value.Messages.Should().Equal(overlay.Messages);
            reparsed.Value.Provenance.Should().Be(overlay.Provenance);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
