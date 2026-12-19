using FluentAssertions;

namespace Re.Localization.Tests;

public sealed class ValidatorTests
{
    [Theory]
    [InlineData("welcome")]
    [InlineData("welcome.title")]
    [InlineData("a.b_c-d2")]
    [InlineData("a1.b-2")]
    public void AcceptsDottedKeys(string key)
    {
        LocalizationValidator.ValidateKey(key).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData(".a")]
    [InlineData("a.")]
    [InlineData("a..b")]
    [InlineData("1a")]
    [InlineData("a b")]
    [InlineData("a/b")]
    [InlineData("a.b!")]
    public void RejectsInvalidKeys(string key)
    {
        var result = LocalizationValidator.ValidateKey(key);
        result.IsValid.Should().BeFalse();
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.InvalidKey);
    }

    [Fact]
    public void AppliesKeyLimits()
    {
        LocalizationValidator.ValidateKey("a.b.c", new LocalizationLimits { MaxKeySegments = 2 })
            .IsValid.Should().BeFalse();
        LocalizationValidator.ValidateKey("abc", new LocalizationLimits { MaxSegmentLength = 2 })
            .IsValid.Should().BeFalse();
        LocalizationValidator.ValidateKey("abcd", new LocalizationLimits { MaxKeyLength = 3 })
            .IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidatesMessagesUsingFormatterAndTextPolicy()
    {
        LocalizationValidator.ValidateMessage("{count, plural, one {# item} other {# items}}")
            .IsValid.Should().BeTrue();
        LocalizationValidator.ValidateMessage("<script>")
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidMessage);
        LocalizationValidator.ValidateMessage("{count, plural, one {x}}")
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.MissingOtherBranch);
        LocalizationValidator.ValidateMessage("bad\uD800")
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidMessage);
        LocalizationValidator.ValidateMessage("Hi \uD83D\uDE00").IsValid.Should().BeTrue();
    }

    [Fact]
    public void StrictOverlayAcceptsCompleteValidTranslation()
    {
        var source = LocalizationCatalog.Create(
            "en",
            TestCatalogs.ToDictionary(
                ("greeting", "Hello {name}"),
                ("items", "{count, plural, one {# item} other {# items}}")),
            "en").Catalog!;
        var translation = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(
                ("greeting", "Hallo {name}"),
                ("items", "{count, plural, one {# Ding} other {# Dinge}}")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash)).Catalog!;

        var result = LocalizationValidator.ValidateOverlay(source, translation);

        result.IsValid.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
    }

    [Fact]
    public void StrictOverlayRejectsMissingAndExtraKeys()
    {
        var source = TestCatalogs.Create("en", "en", ("a", "A"), ("b", "B"));
        var missing = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(("a", "A")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash)).Catalog!;
        var extra = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(("a", "A"), ("b", "B"), ("c", "C")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash)).Catalog!;

        var missingResult = LocalizationValidator.ValidateOverlay(source, missing);
        missingResult.IsValid.Should().BeFalse();
        missingResult.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.KeySetMismatch
            && diagnostic.Key == "b"
            && diagnostic.Locale == "de");

        var extraResult = LocalizationValidator.ValidateOverlay(source, extra);
        extraResult.IsValid.Should().BeFalse();
        extraResult.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.KeySetMismatch
            && diagnostic.Key == "c");
    }

    [Fact]
    public void SubsetOverlayAllowsOmittedKeysButStillRejectsUnknownKeys()
    {
        var source = TestCatalogs.Create("en", "en", ("a", "A"), ("b", "B"));
        var subset = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(("a", "A")),
            "en",
            TestCatalogs.HumanProvenance(source.ContentHash)).Catalog!;
        var extra = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(("a", "A"), ("b", "B"), ("c", "C")),
            "en",
            TestCatalogs.HumanProvenance(source.ContentHash)).Catalog!;
        var options = new LocalizationOverlayOptions { AllowSubset = true };

        LocalizationValidator.ValidateOverlay(source, subset, options)
            .IsValid.Should().BeTrue();

        var extraResult = LocalizationValidator.ValidateOverlay(source, extra, options);
        extraResult.IsValid.Should().BeFalse();
        extraResult.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.KeySetMismatch
            && diagnostic.Key == "c");
    }

    [Fact]
    public void OverlayRejectsStaleSourceHash()
    {
        var sourceV1 = TestCatalogs.Create("en", "en", ("a", "Alpha"));
        var translation = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(("a", "Alpha")),
            "en",
            TestCatalogs.MachineProvenance(sourceV1.ContentHash)).Catalog!;
        var sourceV2 = TestCatalogs.Create("en", "en", ("a", "Alpha changed"));

        var result = LocalizationValidator.ValidateOverlay(sourceV2, translation);

        result.IsValid.Should().BeFalse();
        result.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.SourceHashMismatch
            && diagnostic.Locale == "de");
    }

    [Fact]
    public void OverlayRequiresProvenanceAndSourceHashForNonSourceLocale()
    {
        var source = TestCatalogs.Create("en", "en", ("a", "Alpha"));
        var noProvenance = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(("a", "Alpha")),
            "en").Catalog!;
        var noHash = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(("a", "Alpha")),
            "en",
            TestCatalogs.HumanProvenance()).Catalog!;

        var missingProvenance = LocalizationValidator.ValidateOverlay(source, noProvenance);
        missingProvenance.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.MissingProvenance
            && diagnostic.Locale == "de");

        var missingHash = LocalizationValidator.ValidateOverlay(source, noHash);
        missingHash.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.MissingSourceHash
            && diagnostic.Locale == "de");
    }

    [Fact]
    public void OverlayRejectsMalformedMachineProvenance()
    {
        var source = TestCatalogs.Create("en", "en", ("a", "Alpha"));
        var result = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(("a", "Alpha")),
            "en",
            new TranslationProvenance(
                TranslationProvenanceKind.MachineReviewed,
                "offline-provider",
                Model: null,
                "1.0.0",
                source.ContentHash));

        result.IsSuccess.Should().BeFalse();
        result.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.InvalidProvenance);
    }

    [Fact]
    public void OverlayChecksSourceAndTranslationLocaleRelations()
    {
        var source = TestCatalogs.Create("en", "en", ("a", "Alpha"));
        var translationAsSource = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(("a", "Alpha")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash)).Catalog!;
        var wrongSourceLocale = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(("a", "Alpha")),
            "fr",
            TestCatalogs.MachineProvenance(source.ContentHash)).Catalog!;

        var notSource = LocalizationValidator.ValidateOverlay(translationAsSource, translationAsSource);
        notSource.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.SourceLocaleMismatch);

        var mismatched = LocalizationValidator.ValidateOverlay(source, wrongSourceLocale);
        mismatched.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.SourceLocaleMismatch
            && diagnostic.Locale == "de");
    }

    [Fact]
    public void OverlayChecksArgumentNamesAndKinds()
    {
        var source = TestCatalogs.Create(
            "en",
            "en",
            ("greeting", "Hello {name}"),
            ("plural", "{count, plural, one {one} other {other}}"));
        var matchingHash = source.ContentHash;

        var missingArgument = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(("greeting", "Hallo"), ("plural", "{count, plural, one {eins} other {andere}}")),
            "en",
            TestCatalogs.MachineProvenance(matchingHash)).Catalog!;
        var missingResult = LocalizationValidator.ValidateOverlay(source, missingArgument);
        missingResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.ArgumentMismatch
            && diagnostic.Key == "greeting"
            && diagnostic.Argument == "name");

        var extraArgument = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(
                ("greeting", "Hallo {name} {extra}"),
                ("plural", "{count, plural, one {eins} other {andere}}")),
            "en",
            TestCatalogs.MachineProvenance(matchingHash)).Catalog!;
        var extraResult = LocalizationValidator.ValidateOverlay(source, extraArgument);
        extraResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.ArgumentMismatch
            && diagnostic.Key == "greeting"
            && diagnostic.Argument == "extra");

        var changedKind = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(
                ("greeting", "Hallo {name}"),
                ("plural", "Count: {count}")),
            "en",
            TestCatalogs.MachineProvenance(matchingHash)).Catalog!;
        var kindResult = LocalizationValidator.ValidateOverlay(source, changedKind);
        kindResult.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.ArgumentKindMismatch
            && diagnostic.Key == "plural"
            && diagnostic.Argument == "count");
    }

    [Fact]
    public void OverlayChecksSelectOptionsExactly()
    {
        var source = TestCatalogs.Create(
            "en",
            "en",
            ("letter", "{kind, select, formal {Dear} casual {Hi} other {Hello}}"));
        var valid = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(("letter", "{kind, select, formal {Sehr geehrt} casual {Hallo} other {Guten Tag}}")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash)).Catalog!;
        var missing = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(("letter", "{kind, select, formal {Sehr geehrt} other {Guten Tag}}")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash)).Catalog!;

        LocalizationValidator.ValidateOverlay(source, valid).IsValid.Should().BeTrue();

        var missingResult = LocalizationValidator.ValidateOverlay(source, missing);
        missingResult.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.SelectOptionMismatch
            && diagnostic.Key == "letter"
            && diagnostic.Argument == "kind");
    }

    [Fact]
    public void OverlayChecksExplicitPluralBranchesButAllowsLocaleCategories()
    {
        var source = TestCatalogs.Create(
            "en",
            "en",
            ("items", "{count, plural, =0 {none} one {# item} other {# items}}"));
        var validWithDifferentCategories = LocalizationCatalog.Create(
            "ru",
            TestCatalogs.ToDictionary(
                ("items", "{count, plural, =0 {\u043D\u0435\u0442} one {# \u0448\u0442\u0443\u043A\u0430} few {# \u0448\u0442\u0443\u043A\u0438} many {# \u0448\u0442\u0443\u043A} other {# \u0448\u0442\u0443\u043A\u0438}}")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash)).Catalog!;
        var missingExplicit = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(
                ("items", "{count, plural, one {# Ding} other {# Dinge}}")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash)).Catalog!;
        var extraExplicit = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(
                ("items", "{count, plural, =0 {keine} =1 {ein} other {# Dinge}}")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash)).Catalog!;

        LocalizationValidator.ValidateOverlay(source, validWithDifferentCategories)
            .IsValid.Should().BeTrue();

        LocalizationValidator.ValidateOverlay(source, missingExplicit)
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.PluralOptionMismatch
                && diagnostic.Key == "items"
                && diagnostic.Argument == "count");

        LocalizationValidator.ValidateOverlay(source, extraExplicit)
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.PluralOptionMismatch
                && diagnostic.Key == "items"
                && diagnostic.Argument == "count");
    }

    [Fact]
    public void OverlayWalksNestedArguments()
    {
        var source = TestCatalogs.Create(
            "en",
            "en",
            ("nested", "{count, plural, one {{kind, select, a {A} other {O}}} other {X}}"));
        var translation = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(
                ("nested", "{count, plural, one {{kind, select, other {O}}} other {X}}")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash)).Catalog!;

        var result = LocalizationValidator.ValidateOverlay(source, translation);

        result.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.SelectOptionMismatch
            && diagnostic.Key == "nested"
            && diagnostic.Argument == "kind");
    }

    [Fact]
    public void SameLocaleCatalogMustMatchSourceHashWhenDeclared()
    {
        var source = TestCatalogs.Create("en", "en", ("a", "Alpha"));
        var plainCopy = LocalizationCatalog.Create(
            "en",
            TestCatalogs.ToDictionary(("a", "Alpha")),
            "en").Catalog!;
        var revised = TestCatalogs.Create("en", "en", ("a", "Alpha revised"));
        var staleOverride = LocalizationCatalog.Create(
            "en",
            TestCatalogs.ToDictionary(("a", "Alpha revised")),
            "en",
            TestCatalogs.HumanProvenance(revised.ContentHash)).Catalog!;

        LocalizationValidator.ValidateOverlay(source, plainCopy).IsValid.Should().BeTrue();

        var stale = LocalizationValidator.ValidateOverlay(source, staleOverride);
        stale.IsValid.Should().BeFalse();
        stale.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.SourceHashMismatch
            && diagnostic.Locale == "en");
    }

    [Fact]
    public void ValidateCatalogRevalidatesAgainstTighterLimits()
    {
        var catalog = TestCatalogs.Create("en", "en", ("a", "Alpha"), ("b", "Beta"));

        LocalizationValidator.ValidateCatalog(catalog).IsValid.Should().BeTrue();

        var result = LocalizationValidator.ValidateCatalog(
            catalog,
            new LocalizationLimits { MaxMessages = 1 });
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.TooManyMessages);
    }
}
