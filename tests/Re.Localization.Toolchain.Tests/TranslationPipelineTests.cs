using FluentAssertions;
using Re.Localization.Toolchain;

namespace Re.Localization.Toolchain.Tests;

public sealed class TranslationPipelineTests
{
    private sealed class ScriptedProvider(
        TranslationProviderResult? result,
        Exception? exception = null,
        string provider = "scripted",
        string model = "scripted-v1",
        string version = "2.0.0") : ITranslationProvider
    {
        public string Provider { get; } = provider;

        public string Model { get; } = model;

        public string Version { get; } = version;

        public int Calls { get; private set; }

        public TranslationRequest? LastRequest { get; private set; }

        public TranslationProviderResult Translate(
            TranslationRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastRequest = request;
            if (exception is not null)
            {
                throw exception;
            }

            return result!;
        }
    }

    private sealed class RecordingProvider(ITranslationProvider inner) : ITranslationProvider
    {
        public string Provider => inner.Provider;

        public string Model => inner.Model;

        public string Version => inner.Version;

        public int Calls { get; private set; }

        public TranslationRequest? LastRequest { get; private set; }

        public TranslationProviderResult Translate(
            TranslationRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastRequest = request;
            return inner.Translate(request, cancellationToken);
        }
    }

    [Fact]
    public void FakeProviderProducesValidatedDeterministicOverlay()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var provider = new DeterministicFakeTranslationProvider();

        var first = TranslationPipeline.Translate(source, "de", provider);
        var second = TranslationPipeline.Translate(source, "de", provider);

        first.IsSuccess.Should().BeTrue(TestCatalogs.Describe(first.Diagnostics));
        second.IsSuccess.Should().BeTrue(TestCatalogs.Describe(second.Diagnostics));
        var overlay = first.Value!;
        overlay.Locale.Should().Be("de");
        overlay.SourceLocale.Should().Be("en");
        overlay.IsSourceCatalog.Should().BeFalse();
        overlay.Provenance.Should().Be(new TranslationProvenance(
            TranslationProvenanceKind.MachineProvisional,
            "test-only:deterministic-fake",
            "deterministic-fake-v1",
            "1.0.0",
            source.ContentHash));
        overlay.Messages.Keys.Should().Equal("files", "greeting", "items", "rank", "role");
        overlay.Messages["greeting"].Should().Be("[de] Hello {name}");
        overlay.Messages["items"].Should().Be(
            "[de] {count, plural, =0 {No items} one {# item} other {# items}}");
        overlay.ContentHash.Should().Be(second.Value!.ContentHash);

        ToolchainValidator.ValidateCatalog(overlay).IsValid.Should().BeTrue();
        var publishCheck = ToolchainValidator.ValidateOverlay(source, overlay);
        publishCheck.IsValid.Should().BeFalse();
        publishCheck.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidProvenance);
        CoverageChecker.Check(source, [overlay], ["de"]).IsComplete.Should().BeFalse();
        var pretty = CatalogFormatter.Format(overlay, CatalogFormat.Pretty);
        pretty.Should().Be(CatalogFormatter.Format(second.Value, CatalogFormat.Pretty));
        pretty.Should().StartWith("{\n  \"format\": 1,\n  \"locale\": \"de\",\n  \"sourceLocale\": \"en\",\n");
        pretty.Should().Contain("\"kind\": \"machine-provisional\"");
        pretty.Should().Contain($"\"sourceHash\": \"{source.ContentHash}\"");
        CatalogFormatter.Parse(pretty).Value!.ContentHash.Should().Be(overlay.ContentHash);
    }

    [Fact]
    public void PipelinePassesValidatedGlossaryContextAndStructuredUnitsToProvider()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");
        var scripted = new ScriptedProvider(TranslationProviderResult.Success(german.Messages));
        var glossary = new TranslationGlossary(
        [
            new GlossaryTerm("Hello", "Hallo", "greeting form"),
            new GlossaryTerm("item", "Eintrag"),
        ]);
        var context = new TranslationContext(
            ModuleId: "re.module.demo",
            Surface: "settings-dialog",
            Tone: "formal",
            Description: "Settings copy for the demo module.",
            Notes: ["Use short labels."]);

        var result = TranslationPipeline.Translate(
            source,
            "de-DE",
            scripted,
            glossary,
            context,
            TranslationProvenanceKind.MachineReviewed);

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        scripted.Calls.Should().Be(1);
        var request = scripted.LastRequest!;
        request.TargetLocale.Should().Be("de-DE");
        request.SourceLocale.Should().Be("en");
        request.SourceHash.Should().Be(source.ContentHash);
        request.Units.Select(unit => unit.Key).Should().Equal("files", "greeting", "items", "rank", "role");
        request.Units.Should().OnlyContain(unit =>
            unit.SourceHash == source.ContentHash
            && unit.SourceLocale == "en"
            && unit.Parts.Count > 0
            && unit.Arguments.Count > 0);
        request.Glossary.Should().BeSameAs(glossary);
        request.Context.Should().BeSameAs(context);
        result.Value!.Provenance!.Kind.Should().Be(TranslationProvenanceKind.MachineReviewed);
        result.Value.Provenance.SourceHash.Should().Be(source.ContentHash);
        result.Value.Provenance.Provider.Should().Be("scripted");
        result.Value.Provenance.Model.Should().Be("scripted-v1");
        result.Value.Provenance.Version.Should().Be("2.0.0");
        ToolchainValidator.ValidateOverlay(source, result.Value).IsValid.Should().BeTrue();
    }

    [Fact]
    public void InvalidGlossaryAndContextFailBeforeCallingProvider()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var recording = new RecordingProvider(new DeterministicFakeTranslationProvider());

        var emptyGlossary = TranslationPipeline.Translate(
            source,
            "de",
            recording,
            new TranslationGlossary([new GlossaryTerm("", "Hallo")]));
        emptyGlossary.IsSuccess.Should().BeFalse();
        emptyGlossary.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidGlossary);

        var markupGlossary = TranslationPipeline.Translate(
            source,
            "de",
            recording,
            new TranslationGlossary([new GlossaryTerm("Hello", "<b>Hallo</b>")]));
        markupGlossary.IsSuccess.Should().BeFalse();
        markupGlossary.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidGlossary);

        var bidiGlossary = TranslationPipeline.Translate(
            source,
            "de",
            recording,
            new TranslationGlossary([new GlossaryTerm("Hello", "Hallo\u202E")]));
        bidiGlossary.IsSuccess.Should().BeFalse();
        bidiGlossary.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidGlossary);

        var boundedGlossary = TranslationPipeline.Translate(
            source,
            "de",
            recording,
            new TranslationGlossary([new GlossaryTerm("a", "b"), new GlossaryTerm("c", "d")]),
            limits: new ToolchainLimits { MaxGlossaryTerms = 1 });
        boundedGlossary.IsSuccess.Should().BeFalse();
        boundedGlossary.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.LimitExceeded);

        var markupContext = TranslationPipeline.Translate(
            source,
            "de",
            recording,
            context: new TranslationContext(Tone: "<i>formal</i>"));
        markupContext.IsSuccess.Should().BeFalse();
        markupContext.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidContext);

        var bidiContext = TranslationPipeline.Translate(
            source,
            "de",
            recording,
            context: new TranslationContext(Description: "Hallo\u200F"));
        bidiContext.IsSuccess.Should().BeFalse();
        bidiContext.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidContext);

        var boundedContext = TranslationPipeline.Translate(
            source,
            "de",
            recording,
            context: new TranslationContext(Description: "long context text"),
            limits: new ToolchainLimits { MaxContextLength = 4 });
        boundedContext.IsSuccess.Should().BeFalse();
        boundedContext.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.LimitExceeded);

        recording.Calls.Should().Be(0);
    }

    [Fact]
    public void ProviderKeyCoverageAndDiagnosticsFailClosed()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");
        var germanMessages = german.Messages.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

        var missingMessages = new Dictionary<string, string>(germanMessages, StringComparer.Ordinal);
        missingMessages.Remove("greeting");
        var missing = TranslationPipeline.Translate(
            source,
            "de",
            new ScriptedProvider(TranslationProviderResult.Success(missingMessages)));
        missing.IsSuccess.Should().BeFalse();
        missing.Value.Should().BeNull();
        missing.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.MissingTranslation
            && diagnostic.Key == "greeting");

        var extraMessages = new Dictionary<string, string>(germanMessages, StringComparer.Ordinal)
        {
            ["extra"] = "Zusatz",
        };
        var extra = TranslationPipeline.Translate(
            source,
            "de",
            new ScriptedProvider(TranslationProviderResult.Success(extraMessages)));
        extra.IsSuccess.Should().BeFalse();
        extra.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ExtraKey
            && diagnostic.Key == "extra");

        var providerFailure = TranslationPipeline.Translate(
            source,
            "de",
            new ScriptedProvider(TranslationProviderResult.Failure(
            [
                new ToolchainDiagnostic(ToolchainDiagnosticCode.ProviderFailure, "offline provider unavailable"),
            ])));
        providerFailure.IsSuccess.Should().BeFalse();
        providerFailure.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ProviderFailure
            && diagnostic.Message == "offline provider unavailable");

        var threw = TranslationPipeline.Translate(
            source,
            "de",
            new ScriptedProvider(null, new InvalidOperationException("boom")));
        threw.IsSuccess.Should().BeFalse();
        threw.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ProviderFailure
            && diagnostic.Message.Contains("InvalidOperationException", StringComparison.Ordinal));

        var nullResult = TranslationPipeline.Translate(
            source,
            "de",
            new ScriptedProvider(null));
        nullResult.IsSuccess.Should().BeFalse();
        nullResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.ProviderFailure);

        var bounded = TranslationPipeline.Translate(
            source,
            "de",
            new ScriptedProvider(TranslationProviderResult.Success(
                new Dictionary<string, string>(StringComparer.Ordinal))),
            limits: new ToolchainLimits { MaxDiagnostics = 2 });
        bounded.IsSuccess.Should().BeFalse();
        bounded.Diagnostics.Should().HaveCount(2);
        bounded.Diagnostics[^1].Code.Should().Be(ToolchainDiagnosticCode.DiagnosticsTruncated);
    }

    [Fact]
    public void MalformedMarkupAndBidiTranslationsAreRejectedWithDiagnostics()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");

        var markup = TranslationPipeline.Translate(
            source,
            "de",
            new DeterministicFakeTranslationProvider(new Dictionary<string, string>
            {
                ["greeting"] = "<b>Hallo</b> {name}",
            }));
        markup.IsSuccess.Should().BeFalse();
        markup.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.MalformedTranslation
            && diagnostic.Key == "greeting"
            && diagnostic.SourceCode == LocalizationDiagnosticCode.InvalidMessage);

        var bidi = TranslationPipeline.Translate(
            source,
            "de",
            new DeterministicFakeTranslationProvider(new Dictionary<string, string>
            {
                ["greeting"] = "Hallo {name}\u202E",
            }));
        bidi.IsSuccess.Should().BeFalse();
        bidi.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.MalformedTranslation
            && diagnostic.Key == "greeting"
            && diagnostic.SourceCode == LocalizationDiagnosticCode.InvalidMessage);

        var malformed = TranslationPipeline.Translate(
            source,
            "de",
            new DeterministicFakeTranslationProvider(new Dictionary<string, string>
            {
                ["greeting"] = "Hallo {name",
            }));
        malformed.IsSuccess.Should().BeFalse();
        malformed.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.MalformedTranslation
            && diagnostic.Key == "greeting"
            && diagnostic.SourceCode == LocalizationDiagnosticCode.MalformedMessage);
    }

    [Fact]
    public void MissingTargetCldrPluralCategoriesRejectTranslationFailClosed()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var german = TestCatalogs.LoadFixture("overlay.de.json");
        var germanMessages = german.Messages.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

        var result = TranslationPipeline.Translate(
            source,
            "pl",
            new ScriptedProvider(TranslationProviderResult.Success(germanMessages)));

        result.IsSuccess.Should().BeFalse();
        result.Value.Should().BeNull();
        var missing = result.Diagnostics
            .Where(diagnostic => diagnostic.Code == ToolchainDiagnosticCode.MissingPluralCategory)
            .ToArray();
        missing.Should().HaveCount(4);
        missing.Select(diagnostic => diagnostic.Key).Distinct().Should().Equal("files", "items");
        missing.Should().OnlyContain(diagnostic => diagnostic.Argument == "count" && diagnostic.Locale == "pl");
    }

    [Fact]
    public void InvalidTargetsProvenanceAndProviderMetadataFailClosed()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        var recording = new RecordingProvider(new DeterministicFakeTranslationProvider());

        var invalidLocale = TranslationPipeline.Translate(source, "e", recording);
        invalidLocale.IsSuccess.Should().BeFalse();
        invalidLocale.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidLocale);

        var sourceLocale = TranslationPipeline.Translate(source, "en", recording);
        sourceLocale.IsSuccess.Should().BeFalse();
        sourceLocale.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidLocale);

        var humanProvenance = TranslationPipeline.Translate(
            source,
            "de",
            recording,
            provenanceKind: TranslationProvenanceKind.Human);
        humanProvenance.IsSuccess.Should().BeFalse();
        humanProvenance.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidProvenance);

        recording.Calls.Should().Be(0);

        var german = TestCatalogs.LoadFixture("overlay.de.json");
        var emptyProvider = TranslationPipeline.Translate(
            source,
            "de",
            new ScriptedProvider(
                TranslationProviderResult.Success(german.Messages),
                provider: string.Empty));
        emptyProvider.IsSuccess.Should().BeFalse();
        emptyProvider.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidProvenance
            && diagnostic.SourceCode == LocalizationDiagnosticCode.InvalidProvenance);
    }

    [Fact]
    public void ProviderCancellationPropagates()
    {
        var source = TestCatalogs.LoadFixture("source.en.json");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Action action = () => TranslationPipeline.Translate(
            source,
            "de",
            new DeterministicFakeTranslationProvider(),
            cancellationToken: cancellation.Token);

        action.Should().Throw<OperationCanceledException>();
    }
}
