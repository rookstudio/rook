using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Localization.Tool;
using Re.Localization.Toolchain;

namespace Re.Localization.Toolchain.Tests;

public sealed class SafetyRegressionTests
{
    private static string FixturePath(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    [Fact]
    public void SourceCatalogsRequireOwnLocalePluralAndOrdinalCategories()
    {
        var missingPlural = TestCatalogs.Create(
            "en",
            "en",
            null,
            ("items", "{count, plural, other {# items}}"));

        var validated = ToolchainValidator.ValidateSourceCatalog(missingPlural);
        validated.IsValid.Should().BeFalse();
        validated.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.MissingPluralCategory
            && diagnostic.Key == "items"
            && diagnostic.Argument == "count"
            && diagnostic.Locale == "en");

        var extracted = TranslationUnitExtractor.Extract(missingPlural);
        extracted.IsSuccess.Should().BeFalse();
        extracted.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.MissingPluralCategory
            && diagnostic.Key == "items");

        var provider = new StubTranslationProvider(TranslationProviderResult.Success(
            new Dictionary<string, string>(StringComparer.Ordinal)));
        var translated = TranslationPipeline.Translate(missingPlural, "de", provider);
        translated.IsSuccess.Should().BeFalse();
        translated.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.MissingPluralCategory
            && diagnostic.Locale == "en");
        provider.Calls.Should().Be(0);

        var coverage = CoverageChecker.Check(missingPlural, [], ["de"]);
        coverage.IsComplete.Should().BeFalse();
        coverage.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.MissingPluralCategory
            && diagnostic.Key == "items");
        coverage.Locales.Should().BeEmpty();

        var germanOverlay = TestCatalogs.Create(
            "de",
            "en",
            TestCatalogs.MachineProvenance(missingPlural.ContentHash),
            ("items", "{count, plural, one {# Teil} other {# Teile}}"));
        var overlayResult = ToolchainValidator.ValidateOverlay(missingPlural, germanOverlay);
        overlayResult.IsValid.Should().BeFalse();
        overlayResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.MissingPluralCategory
            && diagnostic.Key == "items"
            && diagnostic.Locale == "en");

        var ordinal = TestCatalogs.Create(
            "en",
            "en",
            null,
            ("rank", "{rank, selectordinal, one {#st} other {#th}}"));
        var ordinalResult = ToolchainValidator.ValidateSourceCatalog(ordinal);
        ordinalResult.IsValid.Should().BeFalse();
        var ordinalMissing = ordinalResult.Diagnostics
            .Where(diagnostic => diagnostic.Code == ToolchainDiagnosticCode.MissingPluralCategory)
            .ToArray();
        ordinalMissing.Should().HaveCount(2);
        ordinalMissing.Should().OnlyContain(diagnostic =>
            diagnostic.Key == "rank"
            && diagnostic.Argument == "rank"
            && diagnostic.Locale == "en");

        ToolchainValidator.ValidateSourceCatalog(TestCatalogs.LoadFixture("source.en.json"))
            .IsValid.Should().BeTrue();
    }

    [Fact]
    public void CoverageBoundsCombinedLocalesAndStopsInfiniteRequiredInput()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");
        var polish = TestCatalogs.LoadFixture("overlay.pl.json");

        var conflicting = CoverageChecker.Check(
            source,
            [german],
            ["pl"],
            new ToolchainLimits { MaxLocales = 1 });
        conflicting.IsComplete.Should().BeFalse();
        conflicting.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.LimitExceeded);
        conflicting.RequiredLocales.Should().Equal("pl");
        conflicting.Locales.Select(locale => locale.Locale).Should().Equal("pl");

        var optional = CoverageChecker.Check(
            source,
            [polish],
            ["de"],
            new ToolchainLimits { MaxLocales = 2 });
        optional.Diagnostics.Should().BeEmpty();
        optional.RequiredLocales.Should().Equal("de");
        optional.Locales.Select(locale => locale.Locale).Should().Equal("de", "pl");
        var missingGerman = optional.Locales.Single(locale => locale.Locale == "de");
        missingGerman.Exists.Should().BeFalse();
        missingGerman.IsRequired.Should().BeTrue();
        var optionalPolish = optional.Locales.Single(locale => locale.Locale == "pl");
        optionalPolish.Exists.Should().BeTrue();
        optionalPolish.IsRequired.Should().BeFalse();
        optionalPolish.IsFresh.Should().BeTrue();
        optionalPolish.MissingKeys.Should().BeEmpty();
        optional.IsComplete.Should().BeFalse();

        var boundedRequired = CoverageChecker.Check(
            source,
            [],
            ["de", "pl"],
            new ToolchainLimits { MaxLocales = 1 });
        boundedRequired.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.LimitExceeded);
        boundedRequired.RequiredLocales.Should().Equal("de");
        boundedRequired.Locales.Select(locale => locale.Locale).Should().Equal("de");

        var moves = 0;
        IEnumerable<string> InfiniteRequired()
        {
            while (true)
            {
                moves++;
                yield return "de";
            }
        }

        var infinite = CoverageChecker.Check(
            source,
            [],
            InfiniteRequired(),
            new ToolchainLimits { MaxLocales = 2 });
        infinite.IsComplete.Should().BeFalse();
        infinite.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.LimitExceeded);
        infinite.RequiredLocales.Should().Equal("de");
        moves.Should().BeLessThanOrEqualTo(4);
    }

    [Fact]
    public void DiagnosticFieldsAndProviderKeysAreBounded()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");
        var messages = german.Messages.ToDictionary(
            pair => pair.Key,
            pair => pair.Value,
            StringComparer.Ordinal);
        var hugeKey = new string('k', 100_000);
        messages[hugeKey] = "Zusatz";
        var provider = new StubTranslationProvider(new TranslationProviderResult(messages, []));

        var extraResult = TranslationPipeline.Translate(source, "de", provider);
        extraResult.IsSuccess.Should().BeFalse();
        extraResult.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ExtraKey);
        var extra = extraResult.Diagnostics.Single();
        extra.Key!.Length.Should().BeLessThanOrEqualTo(256);
        extra.Message.Length.Should().BeLessThanOrEqualTo(512);
        extra.Message.Should().NotContain("kkkk");
        extraResult.Diagnostics.Should().OnlyContain(diagnostic =>
            diagnostic.Message.Length <= 512
            && (diagnostic.Key == null || diagnostic.Key.Length <= 256)
            && (diagnostic.Argument == null || diagnostic.Argument.Length <= 256)
            && (diagnostic.Locale == null || diagnostic.Locale.Length <= 256));

        var hugeDiagnostic = new ToolchainDiagnostic(
            ToolchainDiagnosticCode.ProviderFailure,
            new string('m', 100_000),
            new string('k', 100_000),
            new string('a', 100_000),
            new string('l', 100_000));
        var diagnosticProvider = new StubTranslationProvider(new TranslationProviderResult(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [hugeDiagnostic]));
        var diagnosticResult = TranslationPipeline.Translate(source, "de", diagnosticProvider);
        diagnosticResult.IsSuccess.Should().BeFalse();
        diagnosticResult.Diagnostics.Should().ContainSingle();
        var trimmed = diagnosticResult.Diagnostics[0];
        trimmed.Message.Length.Should().BeLessThanOrEqualTo(512);
        trimmed.Key!.Length.Should().BeLessThanOrEqualTo(256);
        trimmed.Argument!.Length.Should().BeLessThanOrEqualTo(256);
        trimmed.Locale!.Length.Should().BeLessThanOrEqualTo(256);
    }

    [Fact]
    public void MalformedProviderResultsFailClosedWithoutThrowing()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");

        var nullDiagnostic = new StubTranslationProvider(new TranslationProviderResult(
            german.Messages,
            new ToolchainDiagnostic[] { null! }));
        var nullDiagnosticResult = TranslationPipeline.Translate(source, "de", nullDiagnostic);
        nullDiagnosticResult.IsSuccess.Should().BeFalse();
        nullDiagnosticResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ProviderFailure
            && diagnostic.Message.Contains("null diagnostic", StringComparison.OrdinalIgnoreCase));

        var nullDiagnostics = new StubTranslationProvider(new TranslationProviderResult(german.Messages, null!));
        TranslationPipeline.Translate(source, "de", nullDiagnostics).Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ProviderFailure);

        var nullTranslations = new StubTranslationProvider(new TranslationProviderResult(null!, []));
        TranslationPipeline.Translate(source, "de", nullTranslations).Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ProviderFailure);

        var throwingLookup = new StubTranslationProvider(new TranslationProviderResult(
            new ThrowingTranslationsDictionary(german.Messages, throwOnKeys: false),
            []));
        var lookupResult = TranslationPipeline.Translate(source, "de", throwingLookup);
        lookupResult.IsSuccess.Should().BeFalse();
        lookupResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ProviderFailure);

        var throwingKeys = new StubTranslationProvider(new TranslationProviderResult(
            new ThrowingTranslationsDictionary(german.Messages, throwOnKeys: true),
            []));
        var keysResult = TranslationPipeline.Translate(source, "de", throwingKeys);
        keysResult.IsSuccess.Should().BeFalse();
        keysResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ProviderFailure);

        var throwingDiagnostics = new StubTranslationProvider(new TranslationProviderResult(
            german.Messages,
            new ThrowingDiagnosticsList()));
        var diagnosticsResult = TranslationPipeline.Translate(source, "de", throwingDiagnostics);
        diagnosticsResult.IsSuccess.Should().BeFalse();
        diagnosticsResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ProviderFailure);

        var throwingMetadata = new ThrowingMetadataProvider();
        var metadataResult = TranslationPipeline.Translate(source, "de", throwingMetadata);
        metadataResult.IsSuccess.Should().BeFalse();
        metadataResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ProviderFailure);

        var infiniteDiagnostics = new InfiniteDiagnosticsList();
        var infiniteProvider = new StubTranslationProvider(new TranslationProviderResult(
            german.Messages,
            infiniteDiagnostics));
        var infiniteResult = TranslationPipeline.Translate(
            source,
            "de",
            infiniteProvider,
            limits: new ToolchainLimits { MaxDiagnostics = 2 });
        infiniteResult.IsSuccess.Should().BeFalse();
        infiniteResult.Diagnostics.Should().HaveCount(2);
        infiniteResult.Diagnostics[^1].Code.Should().Be(ToolchainDiagnosticCode.DiagnosticsTruncated);
        infiniteDiagnostics.Moves.Should().BeLessThanOrEqualTo(4);
    }

    [Fact]
    public void ContextNotesCountAndLengthAreBoundedAndStopEarly()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");
        var provider = new StubTranslationProvider(TranslationProviderResult.Success(german.Messages));

        var defaultTooMany = new TranslationContext(
            Notes: Enumerable.Repeat(string.Empty, 33).ToArray());
        var defaultResult = TranslationPipeline.Translate(source, "de", provider, context: defaultTooMany);
        defaultResult.IsSuccess.Should().BeFalse();
        defaultResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.LimitExceeded);
        provider.Calls.Should().Be(0);

        var configuredTooMany = new TranslationContext(
            Notes: ["one", "two", "three"]);
        var configuredResult = TranslationPipeline.Translate(
            source,
            "de",
            provider,
            context: configuredTooMany,
            limits: new ToolchainLimits { MaxContextNotes = 2 });
        configuredResult.IsSuccess.Should().BeFalse();
        configuredResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.LimitExceeded);

        var tooLongStops = new TranslationContext(Notes: ["123456", "\u0001bad"]);
        var tooLongResult = TranslationPipeline.Translate(
            source,
            "de",
            provider,
            context: tooLongStops,
            limits: new ToolchainLimits { MaxContextLength = 5 });
        tooLongResult.IsSuccess.Should().BeFalse();
        tooLongResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.LimitExceeded);
        tooLongResult.Diagnostics.Should().NotContain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidContext);

        var parseTooMany = OfflineTranslationMetadata.ParseContextUtf8(
            Encoding.UTF8.GetBytes("{\"format\":1,\"notes\":[\"a\",\"b\",\"c\"]}"),
            new ToolchainLimits { MaxContextNotes = 2 });
        parseTooMany.IsSuccess.Should().BeFalse();
        parseTooMany.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.LimitExceeded);
        provider.Calls.Should().Be(0);
    }

    [Fact]
    public void CliRejectsMalformedPathAndOptionArgumentsWithoutEscapingExceptions()
    {
        var sourcePath = FixturePath("source.en.json");

        Program.Main([]).Should().Be(2);
        Program.Main(["validate", ""]).Should().Be(2);
        Program.Main(["format", ""]).Should().Be(2);
        Program.Main(["format", sourcePath, "--output", "--pretty"]).Should().Be(2);
        Program.Main(["format", "--output", "--pretty", sourcePath]).Should().Be(2);
        Program.Main(["format", sourcePath, "--output"]).Should().Be(2);
        Program.Main(["format", sourcePath, "--output", ""]).Should().Be(2);
        Program.Main(["coverage", "--source", sourcePath, "--overlay", "--required", "de"]).Should().Be(2);
        Program.Main(["translate", "--source", sourcePath, "--locale", "de", "--response", "--cache", "cache.json"])
            .Should().Be(2);
        Program.Main(["translate", "--source", sourcePath, "--locale"]).Should().Be(2);
        Program.Main(["validate", "bad\0path"]).Should().Be(1);
        Program.Main(["format", sourcePath, "--output", "bad\0path"]).Should().Be(1);
    }

    [Fact]
    public void PluralCategoryResultsCannotMutateTheGlobalTable()
    {
        PluralCategoryPolicy.TryGetRequiredCategories("ru", ordinal: false, out var categories)
            .Should().BeTrue();
        (categories is string[]).Should().BeFalse();
        var mutableView = categories as IList<string>;
        mutableView.Should().NotBeNull();
        mutableView!.IsReadOnly.Should().BeTrue();
        Action mutate = () => mutableView[0] = "hacked";
        mutate.Should().Throw<NotSupportedException>();

        PluralCategoryPolicy.TryGetRequiredCategories("ru", ordinal: false, out var again)
            .Should().BeTrue();
        again!.Should().Equal("one", "few", "many", "other");
    }

    [Fact]
    public void OfflineJsonParsersRejectMalformedUtf8()
    {
        var hash = "sha256:" + new string('a', 64);

        static byte[] WithInvalidByte(string prefix, string suffix) =>
            Encoding.UTF8.GetBytes(prefix)
                .Concat(new byte[] { 0xFF })
                .Concat(Encoding.UTF8.GetBytes(suffix))
                .ToArray();

        var responseBytes = WithInvalidByte(
            "{\"format\":1,\"locale\":\"de\",\"sourceLocale\":\"en\",\"sourceHash\":\"" + hash
                + "\",\"provider\":\"p\",\"model\":\"m\",\"version\":\"v\",\"translations\":{\"greeting\":\"A",
            "B\"}}");
        var response = TranslationResponse.ParseUtf8(responseBytes);
        response.IsSuccess.Should().BeFalse();
        response.Value.Should().BeNull();
        response.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidResponse
            && diagnostic.Message.Contains("UTF-8", StringComparison.Ordinal));

        var cacheBytes = WithInvalidByte(
            "{\"format\":1,\"entries\":[{\"locale\":\"de\",\"sourceLocale\":\"en\",\"sourceHash\":\"" + hash
                + "\",\"provider\":\"p\",\"model\":\"m\",\"version\":\"v\",\"messages\":{\"greeting\":\"A",
            "B\"}}]}");
        var cache = OfflineTranslationCache.ParseUtf8(cacheBytes);
        cache.IsSuccess.Should().BeFalse();
        cache.Value.Should().BeNull();
        cache.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidCache
            && diagnostic.Message.Contains("UTF-8", StringComparison.Ordinal));

        var glossaryBytes = WithInvalidByte(
            "{\"format\":1,\"terms\":[{\"source\":\"A",
            "B\",\"target\":\"x\"}]}");
        var glossary = OfflineTranslationMetadata.ParseGlossaryUtf8(glossaryBytes);
        glossary.IsSuccess.Should().BeFalse();
        glossary.Value.Should().BeNull();
        glossary.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidGlossary
            && diagnostic.Message.Contains("UTF-8", StringComparison.Ordinal));

        var contextBytes = WithInvalidByte(
            "{\"format\":1,\"description\":\"A",
            "B\"}");
        var context = OfflineTranslationMetadata.ParseContextUtf8(contextBytes);
        context.IsSuccess.Should().BeFalse();
        context.Value.Should().BeNull();
        context.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidContext
            && diagnostic.Message.Contains("UTF-8", StringComparison.Ordinal));
    }

    [Fact]
    public void CliValidateUsesSourceCatalogCompleteness()
    {
        var directory = Path.Combine(Path.GetTempPath(), "re-localization-validate-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            var incompleteSource = TestCatalogs.Create(
                "en",
                "en",
                null,
                ("items", "{count, plural, other {# items}}"));
            var path = Path.Combine(directory, "source.en.json");
            CatalogFormatter.WriteFile(path, incompleteSource, CatalogFormat.Pretty);

            Program.Main(["validate", path]).Should().Be(1);
            Program.Main(["validate", FixturePath("source.en.json")]).Should().Be(0);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void ProviderMetadataWhitespaceIsRejected()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var messages = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var field in new[] { "provider", "model", "version" })
        {
            var provider = field == "provider" ? "   " : "p";
            var model = field == "model" ? "   " : "m";
            var version = field == "version" ? "   " : "v";
            var response = new TranslationResponse(
                "de",
                "en",
                source.ContentHash,
                provider,
                model,
                version,
                messages);

            var parsedResponse = TranslationResponse.ParseUtf8(TranslationResponse.SerializeUtf8(response));
            parsedResponse.IsSuccess.Should().BeFalse($"{field} whitespace must be rejected");
            parsedResponse.Diagnostics.Should().Contain(diagnostic =>
                diagnostic.Code == ToolchainDiagnosticCode.InvalidProvenance);

            var workflowResult = OfflineTranslationWorkflow.Translate(source, "de", response);
            workflowResult.IsSuccess.Should().BeFalse($"{field} whitespace must fail the workflow");
            workflowResult.Diagnostics.Should().Contain(diagnostic =>
                diagnostic.Code == ToolchainDiagnosticCode.InvalidProvenance);

            var cache = OfflineTranslationCache.Empty.WithEntry(new TranslationCacheEntry(
                "de",
                "en",
                source.ContentHash,
                provider,
                model,
                version,
                messages));
            var parsedCache = OfflineTranslationCache.ParseUtf8(cache.SerializeUtf8());
            parsedCache.IsSuccess.Should().BeFalse($"{field} whitespace must be rejected in cache");
            parsedCache.Diagnostics.Should().Contain(diagnostic =>
                diagnostic.Code == ToolchainDiagnosticCode.InvalidProvenance);
        }
    }

    [Fact]
    public void OfflineJsonParsersRejectEscapedUnpairedSurrogatesInValuesAndPropertyNames()
    {
        var hash = "sha256:" + new string('a', 64);
        var escapedSurrogate = "\\uD800";
        const string Prefix = "{\"format\":1,\"locale\":\"de\",\"sourceLocale\":\"en\",\"sourceHash\":\"";

        byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

        var responseValue = Bytes(
            Prefix + hash
            + "\",\"provider\":\"p\",\"model\":\"m\",\"version\":\"v\",\"translations\":{\"greeting\":\"A"
            + escapedSurrogate + "B\"}}");
        var responseProperty = Bytes(
            Prefix + hash
            + "\",\"provider\":\"p\",\"model\":\"m\",\"version\":\"v\",\"translations\":{\"greet"
            + escapedSurrogate + "\":\"Hallo {name}\"}}");
        foreach (var bytes in new[] { responseValue, responseProperty })
        {
            var parsed = TranslationResponse.ParseUtf8(bytes);
            parsed.IsSuccess.Should().BeFalse();
            parsed.Value.Should().BeNull();
            parsed.Diagnostics.Should().Contain(diagnostic =>
                diagnostic.Code == ToolchainDiagnosticCode.InvalidResponse);
        }

        var cacheValue = Bytes(
            "{\"format\":1,\"entries\":[{\"locale\":\"de\",\"sourceLocale\":\"en\",\"sourceHash\":\""
            + hash
            + "\",\"provider\":\"p\",\"model\":\"m\",\"version\":\"v\",\"messages\":{\"greeting\":\"A"
            + escapedSurrogate + "B\"}}]}");
        var cacheProperty = Bytes(
            "{\"format\":1,\"entries\":[{\"locale\":\"de\",\"sourceLocale\":\"en\",\"sourceHash\":\""
            + hash
            + "\",\"provider\":\"p\",\"model\":\"m\",\"version\":\"v\",\"messages\":{\"greet"
            + escapedSurrogate + "\":\"Hallo\"}}]}");
        var cacheRootProperty = Bytes(
            "{\"format\":1,\"entr" + escapedSurrogate + "ies\":[]}");
        foreach (var bytes in new[] { cacheValue, cacheProperty, cacheRootProperty })
        {
            var parsed = OfflineTranslationCache.ParseUtf8(bytes);
            parsed.IsSuccess.Should().BeFalse();
            parsed.Value.Should().BeNull();
            parsed.Diagnostics.Should().Contain(diagnostic =>
                diagnostic.Code == ToolchainDiagnosticCode.InvalidCache);
        }

        var glossaryValue = Bytes(
            "{\"format\":1,\"terms\":[{\"source\":\"A" + escapedSurrogate + "B\",\"target\":\"Hallo\"}]}");
        var glossaryProperty = Bytes(
            "{\"format\":1,\"terms\":[{\"sour" + escapedSurrogate + "\":\"A\",\"target\":\"Hallo\"}]}");
        foreach (var bytes in new[] { glossaryValue, glossaryProperty })
        {
            var parsed = OfflineTranslationMetadata.ParseGlossaryUtf8(bytes);
            parsed.IsSuccess.Should().BeFalse();
            parsed.Value.Should().BeNull();
            parsed.Diagnostics.Should().Contain(diagnostic =>
                diagnostic.Code == ToolchainDiagnosticCode.InvalidGlossary);
        }

        var contextValue = Bytes(
            "{\"format\":1,\"description\":\"A" + escapedSurrogate + "B\"}");
        var contextProperty = Bytes(
            "{\"format\":1,\"descr" + escapedSurrogate + "\":\"A\"}");
        var contextNote = Bytes(
            "{\"format\":1,\"notes\":[\"A" + escapedSurrogate + "B\"]}");
        foreach (var bytes in new[] { contextValue, contextProperty, contextNote })
        {
            var parsed = OfflineTranslationMetadata.ParseContextUtf8(bytes);
            parsed.IsSuccess.Should().BeFalse();
            parsed.Value.Should().BeNull();
            parsed.Diagnostics.Should().Contain(diagnostic =>
                diagnostic.Code == ToolchainDiagnosticCode.InvalidContext);
        }
    }

    [Fact]
    public void CliHandlesEscapedSurrogateOfflineFilesWithoutUnhandledExceptions()
    {
        var directory = Path.Combine(Path.GetTempPath(), "re-localization-surrogate-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            var hash = "sha256:" + new string('a', 64);
            var escapedSurrogate = "\\uD800";
            var sourcePath = FixturePath("source.en.json");
            var badResponsePath = Path.Combine(directory, "bad-response.json");
            var badCachePath = Path.Combine(directory, "bad-cache.json");
            var badGlossaryPath = Path.Combine(directory, "bad-glossary.json");
            var badContextPath = Path.Combine(directory, "bad-context.json");
            var outputPath = Path.Combine(directory, "out.json");

            File.WriteAllText(
                badResponsePath,
                "{\"format\":1,\"locale\":\"de\",\"sourceLocale\":\"en\",\"sourceHash\":\""
                + hash
                + "\",\"provider\":\"p\",\"model\":\"m\",\"version\":\"v\",\"translations\":{\"greeting\":\"A"
                + escapedSurrogate + "B\"}}");
            File.WriteAllText(
                badCachePath,
                "{\"format\":1,\"entries\":[{\"locale\":\"de\",\"sourceLocale\":\"en\",\"sourceHash\":\""
                + hash
                + "\",\"provider\":\"p\",\"model\":\"m\",\"version\":\"v\",\"messages\":{\"greeting\":\"A"
                + escapedSurrogate + "B\"}}]}");
            var badCacheOriginal = File.ReadAllBytes(badCachePath);
            File.WriteAllText(
                badGlossaryPath,
                "{\"format\":1,\"terms\":[{\"source\":\"A" + escapedSurrogate + "B\",\"target\":\"Hallo\"}]}");
            File.WriteAllText(
                badContextPath,
                "{\"format\":1,\"description\":\"A" + escapedSurrogate + "B\"}");

            Program.Main(
            [
                "translate",
                "--source", sourcePath,
                "--locale", "de",
                "--response", badResponsePath,
                "--output", outputPath,
            ]).Should().Be(1);
            File.Exists(outputPath).Should().BeFalse();

            Program.Main(
            [
                "translate",
                "--source", sourcePath,
                "--locale", "de",
                "--cache", badCachePath,
                "--output", outputPath,
            ]).Should().Be(1);
            File.Exists(outputPath).Should().BeFalse();
            File.ReadAllBytes(badCachePath).Should().Equal(badCacheOriginal);

            Program.Main(
            [
                "export",
                "--source", sourcePath,
                "--locale", "de",
                "--glossary", badGlossaryPath,
                "--output", outputPath,
            ]).Should().Be(1);
            File.Exists(outputPath).Should().BeFalse();

            Program.Main(
            [
                "export",
                "--source", sourcePath,
                "--locale", "de",
                "--context", badContextPath,
                "--output", outputPath,
            ]).Should().Be(1);
            File.Exists(outputPath).Should().BeFalse();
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
