using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Localization.Tool;
using Re.Localization.Toolchain;

namespace Re.Localization.Toolchain.Tests;

public sealed class OfflineWorkflowTests
{
    private static string FixturePath(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static TranslationResponse LoadResponse()
    {
        var parsed = TranslationResponse.ParseUtf8(TestCatalogs.ReadFixture("response.de.json"));
        parsed.IsSuccess.Should().BeTrue(TestCatalogs.Describe(parsed.Diagnostics));
        return parsed.Value!;
    }

    [Fact]
    public void FakeProviderIsTestOnlyAndCannotBeReviewedOrPromoted()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var overrides = TestCatalogs.LoadFixture("overrides.de.json");
        var fake = new DeterministicFakeTranslationProvider();

        fake.IsTestOnly.Should().BeTrue();
        fake.Provider.Should().StartWith("test-only:");

        var reviewed = TranslationPipeline.Translate(
            source,
            "de",
            fake,
            provenanceKind: TranslationProvenanceKind.MachineReviewed);
        reviewed.IsSuccess.Should().BeFalse();
        reviewed.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidProvenance);

        var provisional = TranslationPipeline.Translate(source, "de", fake);
        provisional.IsSuccess.Should().BeTrue(TestCatalogs.Describe(provisional.Diagnostics));
        var fakeOverlay = provisional.Value!;
        fakeOverlay.Provenance!.Kind.Should().Be(TranslationProvenanceKind.MachineProvisional);
        fakeOverlay.Provenance.Provider.Should().StartWith("test-only:");
        ToolchainValidator.ValidateCatalog(fakeOverlay).IsValid.Should().BeTrue();
        ToolchainValidator.ValidateOverlay(source, fakeOverlay).Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidProvenance);

        var merged = HumanOverrideMerger.Merge(source, fakeOverlay, overrides);
        merged.IsSuccess.Should().BeFalse();
        merged.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidOverride);

        var stampedReviewed = TestCatalogs.Create(
            "de",
            "en",
            TestCatalogs.MachineProvenance(
                source.ContentHash,
                TranslationProvenanceKind.MachineReviewed,
                "test-only:deterministic-fake",
                "deterministic-fake-v1",
                "1.0.0"),
            fakeOverlay.Messages.Select(pair => (pair.Key, pair.Value)).ToArray());
        ToolchainValidator.ValidateCatalog(stampedReviewed).Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidProvenance);
        ToolchainValidator.ValidateOverlay(source, stampedReviewed).Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidProvenance);
    }

    [Fact]
    public void FileResponseWorkflowValidatesAndUpdatesDeterministicCache()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var response = LoadResponse();

        response.Locale.Should().Be("de");
        response.SourceLocale.Should().Be("en");
        response.SourceHash.Should().Be(source.ContentHash);
        response.Provider.Should().Be("fixture-offline-provider");

        var outcomeResult = OfflineTranslationWorkflow.Translate(source, "de", response);
        outcomeResult.IsSuccess.Should().BeTrue(TestCatalogs.Describe(outcomeResult.Diagnostics));
        var outcome = outcomeResult.Value!;
        outcome.Overlay.Locale.Should().Be("de");
        outcome.Overlay.Provenance.Should().Be(new TranslationProvenance(
            TranslationProvenanceKind.MachineProvisional,
            "fixture-offline-provider",
            "fixture-model",
            "1.0.0",
            source.ContentHash));
        outcome.Overlay.Messages.Should().Equal(response.Translations);
        ToolchainValidator.ValidateOverlay(source, outcome.Overlay).IsValid.Should().BeTrue();

        outcome.Cache.Entries.Should().ContainSingle();
        var entry = outcome.Cache.FindFresh("de", "en", source.ContentHash);
        entry.Should().NotBeNull();
        entry!.Messages.Should().Equal(response.Translations);
        entry.Provider.Should().Be("fixture-offline-provider");
        outcome.Cache.FindFresh("de", "en", "sha256:" + new string('a', 64)).Should().BeNull();
        outcome.Cache.FindFresh("fr", "en", source.ContentHash).Should().BeNull();

        var bytes = outcome.Cache.SerializeUtf8();
        outcome.Cache.SerializeUtf8().Should().Equal(bytes);
        var text = Encoding.UTF8.GetString(bytes);
        text.Should().StartWith("{\"format\":1,\"entries\":[{\"locale\":\"de\",");
        text.Should().Contain("\"sourceHash\":\"");
        var reparsed = OfflineTranslationCache.ParseUtf8(bytes);
        reparsed.IsSuccess.Should().BeTrue(TestCatalogs.Describe(reparsed.Diagnostics));
        reparsed.Value!.FindFresh("de", "en", source.ContentHash)!.Messages
            .Should().Equal(response.Translations);
        reparsed.Value.SerializeUtf8().Should().Equal(bytes);
    }

    [Fact]
    public void WorkflowCombinesFreshCacheWithPartialResponseAndIgnoresStaleOrMismatchedCache()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var response = LoadResponse();
        var freshCache = OfflineTranslationWorkflow.Translate(source, "de", response).Value!.Cache;
        var freshEntry = freshCache.FindFresh("de", "en", source.ContentHash)!;

        var partial = response with
        {
            Translations = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["greeting"] = "Guten Tag, {name}",
            },
        };
        var combined = OfflineTranslationWorkflow.Translate(source, "de", partial, freshCache);
        combined.IsSuccess.Should().BeTrue(TestCatalogs.Describe(combined.Diagnostics));
        combined.Value!.Overlay.Messages["greeting"].Should().Be("Guten Tag, {name}");
        combined.Value.Overlay.Messages["files"].Should().Be(response.Translations["files"]);
        combined.Value.Cache.FindFresh("de", "en", source.ContentHash)!.Messages["greeting"]
            .Should().Be("Guten Tag, {name}");
        ToolchainValidator.ValidateOverlay(source, combined.Value.Overlay).IsValid.Should().BeTrue();

        var staleHash = "sha256:" + new string('f', 64);
        var staleCache = freshCache.WithEntry(freshEntry with { SourceHash = staleHash });
        var staleOnly = OfflineTranslationWorkflow.Translate(source, "de", cache: staleCache);
        staleOnly.IsSuccess.Should().BeFalse();
        staleOnly.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.StaleSourceHash);

        var partialWithStale = OfflineTranslationWorkflow.Translate(source, "de", partial, staleCache);
        partialWithStale.IsSuccess.Should().BeFalse();
        partialWithStale.Diagnostics.Where(diagnostic => diagnostic.Code == ToolchainDiagnosticCode.MissingTranslation)
            .Should().HaveCount(4);

        var mismatchedCache = freshCache.WithEntry(freshEntry with { Model = "other-model" });
        var partialWithMismatch = OfflineTranslationWorkflow.Translate(source, "de", partial, mismatchedCache);
        partialWithMismatch.IsSuccess.Should().BeFalse();
        partialWithMismatch.Diagnostics.Where(diagnostic => diagnostic.Code == ToolchainDiagnosticCode.MissingTranslation)
            .Should().HaveCount(4);
    }

    [Fact]
    public void ResponseFreshnessCoverageAndMalformedFilesFailClosed()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var response = LoadResponse();

        var stale = response with { SourceHash = "sha256:" + new string('e', 64) };
        var staleResult = OfflineTranslationWorkflow.Translate(source, "de", stale);
        staleResult.IsSuccess.Should().BeFalse();
        staleResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.StaleSourceHash);

        var wrongLocale = response with { Locale = "fr" };
        var wrongLocaleResult = OfflineTranslationWorkflow.Translate(source, "de", wrongLocale);
        wrongLocaleResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidLocale);

        var wrongSourceLocale = response with { SourceLocale = "fr" };
        var wrongSourceResult = OfflineTranslationWorkflow.Translate(source, "de", wrongSourceLocale);
        wrongSourceResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.SourceLocaleMismatch);

        var partial = response with
        {
            Translations = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["greeting"] = "Guten Tag, {name}",
            },
        };
        var partialResult = OfflineTranslationWorkflow.Translate(source, "de", partial);
        partialResult.IsSuccess.Should().BeFalse();
        partialResult.Diagnostics.Where(diagnostic => diagnostic.Code == ToolchainDiagnosticCode.MissingTranslation)
            .Should().HaveCount(4);

        var extraMessages = response.Translations.ToDictionary(
            pair => pair.Key,
            pair => pair.Value,
            StringComparer.Ordinal);
        extraMessages["extra"] = "Zusatz";
        var extraResult = OfflineTranslationWorkflow.Translate(
            source,
            "de",
            response with { Translations = extraMessages });
        extraResult.IsSuccess.Should().BeFalse();
        extraResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ExtraKey
            && diagnostic.Key == "extra");

        var testOnlyResponse = response with { Provider = "test-only:fake" };
        var testOnlyResult = OfflineTranslationWorkflow.Translate(source, "de", testOnlyResponse);
        testOnlyResult.IsSuccess.Should().BeFalse();
        testOnlyResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidProvenance);

        var testOnlyCache = OfflineTranslationCache.Empty.WithEntry(new TranslationCacheEntry(
            "de",
            "en",
            source.ContentHash,
            "test-only:fake",
            "fake-model",
            "1.0.0",
            response.Translations));
        var testOnlyCacheResult = OfflineTranslationWorkflow.Translate(source, "de", cache: testOnlyCache);
        testOnlyCacheResult.IsSuccess.Should().BeFalse();
        testOnlyCacheResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidProvenance);

        var provider = new TranslationResponseProvider(response);
        var staleProviderRequest = new TranslationRequest(
            "de",
            "en",
            "sha256:" + new string('b', 64),
            []);
        provider.Translate(staleProviderRequest).IsSuccess.Should().BeFalse();
        provider.Translate(staleProviderRequest).Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.StaleSourceHash);

        var malformedResponses = new[]
        {
            "{not json}",
            "{\"format\":1,\"locale\":\"de\"}",
            "{\"format\":1,\"locale\":\"de\",\"sourceLocale\":\"en\",\"sourceHash\":\"bad\",\"provider\":\"p\",\"model\":\"m\",\"version\":\"v\",\"translations\":{},\"extra\":1}",
            "{\"format\":1,\"locale\":\"de\",\"sourceLocale\":\"en\",\"sourceHash\":\"sha256:" + new string('a', 64) + "\",\"provider\":\"<b>\",\"model\":\"m\",\"version\":\"v\",\"translations\":{}}",
            "{\"format\":1,\"locale\":\"de\",\"sourceLocale\":\"en\",\"sourceHash\":\"sha256:" + new string('a', 64) + "\",\"provider\":\"p\",\"model\":\"m\",\"version\":\"v\",\"translations\":{\"1bad\":\"x\"}}",
        };
        foreach (var text in malformedResponses)
        {
            var parsed = TranslationResponse.ParseUtf8(Encoding.UTF8.GetBytes(text));
            parsed.IsSuccess.Should().BeFalse($"response '{text}' must be rejected");
            parsed.Diagnostics.Should().NotBeEmpty();
        }

        var malformedCaches = new[]
        {
            "{not json}",
            "{\"format\":1,\"entries\":[],\"extra\":1}",
            "{\"format\":1,\"entries\":[{\"locale\":\"de\",\"sourceLocale\":\"en\",\"sourceHash\":\"sha256:" + new string('a', 64) + "\",\"provider\":\"p\",\"model\":\"m\",\"version\":\"v\",\"messages\":{}},{\"locale\":\"de\",\"sourceLocale\":\"en\",\"sourceHash\":\"sha256:" + new string('a', 64) + "\",\"provider\":\"p\",\"model\":\"m\",\"version\":\"v\",\"messages\":{}}]}",
        };
        foreach (var text in malformedCaches)
        {
            var parsed = OfflineTranslationCache.ParseUtf8(Encoding.UTF8.GetBytes(text));
            parsed.IsSuccess.Should().BeFalse($"cache '{text}' must be rejected");
            parsed.Diagnostics.Should().NotBeEmpty();
        }
    }

    [Fact]
    public void ExportRequestIncludesDeterministicUnitsGlossaryAndContext()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var glossaryResult = OfflineTranslationMetadata.ParseGlossaryUtf8(TestCatalogs.ReadFixture("glossary.de.json"));
        glossaryResult.IsSuccess.Should().BeTrue(TestCatalogs.Describe(glossaryResult.Diagnostics));
        var gloss = glossaryResult.Value!;
        gloss.Terms.Should().HaveCount(2);
        gloss.Terms[0].Should().Be(new GlossaryTerm("Hello", "Hallo", "greeting form"));

        var parsedGlossarySerialized = OfflineTranslationMetadata.ParseGlossaryUtf8(
            OfflineTranslationMetadata.SerializeGlossaryUtf8(gloss));
        parsedGlossarySerialized.IsSuccess.Should().BeTrue(TestCatalogs.Describe(parsedGlossarySerialized.Diagnostics));
        parsedGlossarySerialized.Value!.Terms.Should().Equal(gloss.Terms);

        var contextResult = OfflineTranslationMetadata.ParseContextUtf8(TestCatalogs.ReadFixture("context.de.json"));
        contextResult.IsSuccess.Should().BeTrue(TestCatalogs.Describe(contextResult.Diagnostics));
        var ctx = contextResult.Value!;
        ctx.ModuleId.Should().Be("re.module.demo");
        ctx.Surface.Should().Be("settings-dialog");
        ctx.Tone.Should().Be("formal");
        ctx.Description.Should().Be("Settings copy for the demo module.");
        ctx.Notes.Should().Equal("Use short labels.");
        var parsedContextSerialized = OfflineTranslationMetadata.ParseContextUtf8(
            OfflineTranslationMetadata.SerializeContextUtf8(ctx));
        parsedContextSerialized.IsSuccess.Should().BeTrue(TestCatalogs.Describe(parsedContextSerialized.Diagnostics));
        var roundTrippedContext = parsedContextSerialized.Value!;
        roundTrippedContext.ModuleId.Should().Be(ctx.ModuleId);
        roundTrippedContext.Surface.Should().Be(ctx.Surface);
        roundTrippedContext.Tone.Should().Be(ctx.Tone);
        roundTrippedContext.Description.Should().Be(ctx.Description);
        roundTrippedContext.Notes.Should().Equal(ctx.Notes);

        var first = OfflineTranslationWorkflow.ExportRequestJson(source, "de", gloss, ctx);
        var second = OfflineTranslationWorkflow.ExportRequestJson(source, "de", gloss, ctx);
        first.IsSuccess.Should().BeTrue(TestCatalogs.Describe(first.Diagnostics));
        second.IsSuccess.Should().BeTrue(TestCatalogs.Describe(second.Diagnostics));
        first.Value.Should().Equal(second.Value);
        var text = Encoding.UTF8.GetString(first.Value!);
        text.Should().StartWith("{\n  \"format\": 1,\n  \"targetLocale\": \"de\",\n  \"sourceLocale\": \"en\",\n");
        text.Should().Contain("\"glossary\": {");
        text.Should().Contain("\"terms\": [");
        text.Should().Contain("\"context\": {");
        text.Should().Contain("\"moduleId\": \"re.module.demo\"");
        text.Should().EndWith("}\n");

        using var document = JsonDocument.Parse(first.Value!);
        var root = document.RootElement;
        root.GetProperty("sourceHash").GetString().Should().Be(source.ContentHash);
        root.GetProperty("units").GetArrayLength().Should().Be(5);
        root.GetProperty("units")[0].GetProperty("key").GetString().Should().Be("files");
        var rank = root.GetProperty("units")[3];
        rank.GetProperty("key").GetString().Should().Be("rank");
        var rankArgument = rank.GetProperty("arguments")[0];
        rankArgument.GetProperty("kinds")[0].GetString().Should().Be("selectordinal");
        rankArgument.GetProperty("explicitOrdinalBranches")[0].GetInt64().Should().Be(1);

        var invalidTarget = OfflineTranslationWorkflow.ExportRequestJson(source, "en", gloss, ctx);
        invalidTarget.IsSuccess.Should().BeFalse();
        invalidTarget.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidLocale);

        var badGlossary = OfflineTranslationMetadata.ParseGlossaryUtf8(
            Encoding.UTF8.GetBytes("{\"format\":1,\"terms\":[{\"source\":\"a\",\"target\":\"<b>\"}]}"));
        badGlossary.IsSuccess.Should().BeFalse();
        badGlossary.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidGlossary);
    }

    [Fact]
    public void CliUsesOnlyExplicitTestFakeModeAndOfflineFileWorkflow()
    {
        var directory = Path.Combine(Path.GetTempPath(), "re-localization-cli-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            var source = TestCatalogs.LoadFixture("source.en.json");
            var sourcePath = FixturePath("source.en.json");
            var responsePath = FixturePath("response.de.json");
            var overridesPath = FixturePath("overrides.de.json");
            var glossaryPath = FixturePath("glossary.de.json");
            var contextPath = FixturePath("context.de.json");
            var cachePath = Path.Combine(directory, "cache.json");
            var mergedPath = Path.Combine(directory, "merged.json");
            var cacheOnlyPath = Path.Combine(directory, "cache-overlay.json");
            var exportPath = Path.Combine(directory, "request.json");
            var fakePath = Path.Combine(directory, "fake.json");
            var fakeReviewedPath = Path.Combine(directory, "fake-reviewed.json");
            var normalWithoutInput = Path.Combine(directory, "normal.json");
            var mergeFakePath = Path.Combine(directory, "merge-fake.json");

            Program.Main(
            [
                "translate",
                "--source", sourcePath,
                "--locale", "de",
                "--response", responsePath,
                "--cache", cachePath,
                "--overrides", overridesPath,
                "--output", mergedPath,
            ]).Should().Be(0);
            File.Exists(cachePath).Should().BeTrue();
            var merged = CatalogFormatter.ParseUtf8(File.ReadAllBytes(mergedPath));
            merged.IsSuccess.Should().BeTrue(TestCatalogs.Describe(merged.Diagnostics));
            merged.Value!.Provenance!.Kind.Should().Be(TranslationProvenanceKind.MachineReviewed);
            merged.Value.Provenance.Provider.Should().Be("fixture-offline-provider");
            ToolchainValidator.ValidateOverlay(source, merged.Value)
                .IsValid.Should().BeTrue();
            var cache = OfflineTranslationCache.ParseUtf8(File.ReadAllBytes(cachePath));
            cache.IsSuccess.Should().BeTrue(TestCatalogs.Describe(cache.Diagnostics));
            cache.Value!.FindFresh("de", "en", source.ContentHash)!
                .Messages["greeting"].Should().Be("Hallo {name}");

            Program.Main(
            [
                "translate",
                "--source", sourcePath,
                "--locale", "de",
                "--cache", cachePath,
                "--output", cacheOnlyPath,
            ]).Should().Be(0);
            var cacheOnly = CatalogFormatter.ParseUtf8(File.ReadAllBytes(cacheOnlyPath));
            cacheOnly.IsSuccess.Should().BeTrue(TestCatalogs.Describe(cacheOnly.Diagnostics));
            cacheOnly.Value!.Provenance!.Kind.Should().Be(TranslationProvenanceKind.MachineProvisional);
            cacheOnly.Value.Provenance.Provider.Should().Be("fixture-offline-provider");
            ToolchainValidator.ValidateOverlay(source, cacheOnly.Value)
                .IsValid.Should().BeTrue();

            Program.Main(
            [
                "export",
                "--source", sourcePath,
                "--locale", "de",
                "--glossary", glossaryPath,
                "--context", contextPath,
                "--output", exportPath,
            ]).Should().Be(0);
            File.Exists(exportPath).Should().BeTrue();
            using (var exported = JsonDocument.Parse(File.ReadAllBytes(exportPath)))
            {
                exported.RootElement.GetProperty("units").GetArrayLength().Should().Be(5);
                exported.RootElement.GetProperty("glossary").GetProperty("terms").GetArrayLength().Should().Be(2);
                exported.RootElement.GetProperty("context").GetProperty("moduleId").GetString().Should().Be("re.module.demo");
            }

            Program.Main(
            [
                "translate",
                "--source", sourcePath,
                "--locale", "de",
                "--fake-for-tests",
                "--output", fakePath,
            ]).Should().Be(0);
            var fake = CatalogFormatter.ParseUtf8(File.ReadAllBytes(fakePath));
            fake.IsSuccess.Should().BeTrue(TestCatalogs.Describe(fake.Diagnostics));
            fake.Value!.Provenance!.Kind.Should().Be(TranslationProvenanceKind.MachineProvisional);
            fake.Value.Provenance.Provider.Should().StartWith("test-only:");
            ToolchainValidator.ValidateOverlay(source, fake.Value)
                .IsValid.Should().BeFalse();
            Program.Main(["check", sourcePath, fakePath]).Should().Be(1);

            Program.Main(
            [
                "translate",
                "--source", sourcePath,
                "--locale", "de",
                "--fake-for-tests",
                "--reviewed",
                "--output", fakeReviewedPath,
            ]).Should().Be(2);
            File.Exists(fakeReviewedPath).Should().BeFalse();

            Program.Main(
            [
                "translate",
                "--source", sourcePath,
                "--locale", "de",
                "--output", normalWithoutInput,
            ]).Should().Be(1);
            File.Exists(normalWithoutInput).Should().BeFalse();

            Program.Main(
            [
                "translate",
                "--source", sourcePath,
                "--locale", "de",
                "--fake-for-tests",
                "--cache", cachePath,
                "--output", normalWithoutInput,
            ]).Should().Be(2);

            Program.Main(
            [
                "merge",
                "--source", sourcePath,
                "--base", fakePath,
                "--overrides", overridesPath,
                "--output", mergeFakePath,
            ]).Should().Be(1);
            File.Exists(mergeFakePath).Should().BeFalse();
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
