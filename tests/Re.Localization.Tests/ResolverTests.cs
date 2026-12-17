using System.Globalization;
using FluentAssertions;

namespace Re.Localization.Tests;

public sealed class ResolverTests
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    [Fact]
    public void ExactLocaleMatchIsNotMarkedAsFallback()
    {
        var source = TestCatalogs.Create("en", "en", ("greeting", "Hello"));
        var regional = TestCatalogs.Create("fr-CA", "en", ("greeting", "Bonjour"));
        var resolver = new LocalizationResolver([source, regional], ["fr-CA"]);

        var result = resolver.Resolve("greeting");

        result.Text.Should().Be("Bonjour");
        result.Locale.Should().Be("fr-CA");
        result.IsFallback.Should().BeFalse();
        result.Diagnostics.Should().BeEmpty();
        result.IsMissing.Should().BeFalse();
    }

    [Fact]
    public void RegionFallsBackToLanguageAndReportsFallback()
    {
        var source = TestCatalogs.Create("en", "en", ("greeting", "Hello"));
        var french = TestCatalogs.Create("fr", "en", ("greeting", "Bonjour"));
        var resolver = new LocalizationResolver([source, french], ["fr-CA"]);

        var result = resolver.Resolve("greeting");

        result.Text.Should().Be("Bonjour");
        result.Locale.Should().Be("fr");
        result.IsFallback.Should().BeTrue();
        result.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.FallbackUsed
            && diagnostic.Key == "greeting"
            && diagnostic.Locale == "fr");
    }

    [Fact]
    public void LanguageFallsBackToSourceLocale()
    {
        var source = TestCatalogs.Create("en", "en", ("greeting", "Hello"));
        var resolver = new LocalizationResolver([source], ["fr"]);

        var result = resolver.Resolve("greeting");

        result.Text.Should().Be("Hello");
        result.Locale.Should().Be("en");
        result.IsFallback.Should().BeTrue();
        result.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.FallbackUsed
            && diagnostic.Locale == "en");
    }

    [Fact]
    public void PartialTranslationFallsBackPerKey()
    {
        var source = TestCatalogs.Create("en", "en", ("a", "Alpha"), ("b", "Beta"));
        var german = TestCatalogs.Create("de", "en", ("a", "Alpha DE"));
        var resolver = new LocalizationResolver([source, german], ["de"]);

        var translated = resolver.Resolve("a");
        translated.Text.Should().Be("Alpha DE");
        translated.Locale.Should().Be("de");
        translated.IsFallback.Should().BeFalse();
        translated.Diagnostics.Should().BeEmpty();

        var fallback = resolver.Resolve("b");
        fallback.Text.Should().Be("Beta");
        fallback.Locale.Should().Be("en");
        fallback.IsFallback.Should().BeTrue();
        fallback.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.FallbackUsed
            && diagnostic.Key == "b");
    }

    [Fact]
    public void NormalizesPreferredLocalesAndDeduplicates()
    {
        var source = TestCatalogs.Create("en", "en", ("a", "English"));
        var german = TestCatalogs.Create("de-DE", "en", ("a", "Deutsch"));
        var french = TestCatalogs.Create("fr", "en", ("a", "Francais"));

        var first = new LocalizationResolver([source, german, french], ["FR", "de-de", "fr"]);
        first.PreferredLocales.Should().Equal("fr", "de-DE");
        first.Resolve("a").Text.Should().Be("Francais");
        first.Resolve("a").Locale.Should().Be("fr");

        var second = new LocalizationResolver([source, german, french], ["de-de"]);
        second.PreferredLocales.Should().Equal("de-DE");
        second.Resolve("a").Text.Should().Be("Deutsch");
        second.Resolve("a").IsFallback.Should().BeFalse();
    }

    [Fact]
    public void MissingKeyReturnsStructuredDiagnosticWithoutThrowing()
    {
        var source = TestCatalogs.Create("en", "en", ("greeting", "Hello"));
        var resolver = new LocalizationResolver([source], ["fr-FR"]);

        var result = resolver.Resolve("missing.key");

        result.IsMissing.Should().BeTrue();
        result.Text.Should().BeNull();
        result.Key.Should().Be("missing.key");
        result.Locale.Should().Be("fr-FR");
        result.IsFallback.Should().BeFalse();
        result.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.MissingKey
            && diagnostic.Key == "missing.key"
            && diagnostic.Locale == "fr-FR");

        var emptyKey = resolver.Resolve(string.Empty);
        emptyKey.IsMissing.Should().BeTrue();
        emptyKey.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.MissingKey);
    }

    [Fact]
    public void ResolvesPlainTextAndFormatsArgumentsWithSuppliedCulture()
    {
        var source = TestCatalogs.Create(
            "en",
            "en",
            ("plain", "Hello"),
            ("brace", "Literal '{' brace"),
            ("greet", "Hello, {name}! You have {count, plural, one {# item} other {# items}}."),
            ("amount", "{amount}"));
        var resolver = new LocalizationResolver([source], ["en"]);

        var plain = resolver.Resolve("plain");
        plain.Text.Should().Be("Hello");
        plain.Diagnostics.Should().BeEmpty();

        var escaped = resolver.Resolve("brace");
        escaped.Text.Should().Be("Literal { brace");
        escaped.Diagnostics.Should().BeEmpty();

        var missing = resolver.Resolve("greet");
        missing.Text.Should().Be("Hello, ! You have  items.");
        missing.Diagnostics.Select(diagnostic => diagnostic.Argument)
            .Should().BeEquivalentTo(["name", "count"]);

        var formatted = resolver.Resolve(
            "greet",
            new Dictionary<string, object?> { ["name"] = "Ada", ["count"] = 2 },
            English);
        formatted.Text.Should().Be("Hello, Ada! You have 2 items.");
        formatted.IsFallback.Should().BeFalse();
        formatted.Diagnostics.Should().BeEmpty();

        var localizedNumber = resolver.Resolve(
            "amount",
            new Dictionary<string, object?> { ["amount"] = 1234.5m },
            German);
        localizedNumber.Text.Should().Be("1234,5");
    }

    [Fact]
    public void CombinesFallbackAndFormattingDiagnostics()
    {
        var source = TestCatalogs.Create("en", "en", ("greet", "Hello, {name}!"));
        var resolver = new LocalizationResolver([source], ["fr"]);

        var result = resolver.Resolve("greet", new Dictionary<string, object?>(), English);

        result.Text.Should().Be("Hello, !");
        result.Locale.Should().Be("en");
        result.IsFallback.Should().BeTrue();
        result.IsMissing.Should().BeFalse();
        result.Diagnostics.Select(diagnostic => diagnostic.Code)
            .Should().BeEquivalentTo(
                [LocalizationDiagnosticCode.FallbackUsed, LocalizationDiagnosticCode.MissingArgument]);
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.MissingArgument
            && diagnostic.Key == "greet"
            && diagnostic.Argument == "name");
    }

    [Fact]
    public void ExposesCatalogsPreferredLocalesAndSourceHashes()
    {
        var source = TestCatalogs.Create("en", "en", ("a", "Alpha"));
        var translation = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(("a", "Alpha DE")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash)).Catalog!;
        var resolver = new LocalizationResolver([translation, source], ["DE"]);
        ILocalizationProvider provider = resolver;

        resolver.SourceLocale.Should().Be("en");
        resolver.PreferredLocales.Should().Equal("de");
        resolver.Catalogs.Should().Equal([translation, source]);
        resolver.Catalogs[0].SourceHash.Should().Be(source.ContentHash);
        resolver.Catalogs[1].SourceHash.Should().Be(source.ContentHash);
        provider.Resolve("a").Text.Should().Be("Alpha DE");
    }

    [Fact]
    public void RejectsInvalidConfiguration()
    {
        var source = TestCatalogs.Create("en", "en", ("a", "Alpha"));
        var otherSourceLocale = TestCatalogs.Create("de", "fr", ("a", "Alpha"));

        Action empty = () => _ = new LocalizationResolver([]);
        empty.Should().Throw<ArgumentException>();

        Action duplicate = () => _ = new LocalizationResolver([source, source]);
        duplicate.Should().Throw<ArgumentException>();

        Action mixedSource = () => _ = new LocalizationResolver([source, otherSourceLocale]);
        mixedSource.Should().Throw<ArgumentException>();

        Action invalidPreferred = () => _ = new LocalizationResolver([source], ["not a locale"]);
        invalidPreferred.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void UsesSelectedCatalogLocaleInsteadOfAmbientUiCulture()
    {
        var source = TestCatalogs.Create(
            "en",
            "en",
            ("items", "{count, plural, one {# item} other {# items}}"),
            ("amount", "{amount}"));
        var resolver = new LocalizationResolver([source], ["fr"]);
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");

            var fallbackZero = resolver.Resolve(
                "items",
                new Dictionary<string, object?> { ["count"] = 0 });
            fallbackZero.Locale.Should().Be("en");
            fallbackZero.IsFallback.Should().BeTrue();
            fallbackZero.Text.Should().Be("0 items");
            fallbackZero.Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.FallbackUsed);

            var fallbackOne = resolver.Resolve(
                "items",
                new Dictionary<string, object?> { ["count"] = 1 });
            fallbackOne.Text.Should().Be("1 item");

            var amount = resolver.Resolve(
                "amount",
                new Dictionary<string, object?> { ["amount"] = 1234.5m });
            amount.Text.Should().Be("1234.5");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [Fact]
    public void UsesSelectedCatalogPluralRulesUnderDifferentAmbientUiCulture()
    {
        var russian = TestCatalogs.Create(
            "ru",
            "ru",
            ("items", "{count, plural, one {one} few {few} many {many} other {other}}"));
        var russianResolver = new LocalizationResolver([russian], ["ru"]);
        var source = TestCatalogs.Create(
            "en",
            "en",
            ("items", "{count, plural, one {one} few {few} many {many} other {other}}"));
        var french = TestCatalogs.Create(
            "fr",
            "en",
            ("items", "{count, plural, one {one} few {few} many {many} other {other}}"));
        var frenchResolver = new LocalizationResolver([source, french], ["fr"]);
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");

            russianResolver.Resolve("items", new Dictionary<string, object?> { ["count"] = 2 })
                .Text.Should().Be("few");
            russianResolver.Resolve("items", new Dictionary<string, object?> { ["count"] = 5 })
                .Text.Should().Be("many");
            russianResolver.Resolve("items", new Dictionary<string, object?> { ["count"] = 1 })
                .Text.Should().Be("one");

            frenchResolver.Resolve("items", new Dictionary<string, object?> { ["count"] = 1_000_000 })
                .Text.Should().Be("many");
            frenchResolver.Resolve("items", new Dictionary<string, object?> { ["count"] = 1.5m })
                .Text.Should().Be("one");
            frenchResolver.Resolve("items", new Dictionary<string, object?> { ["count"] = 2 })
                .Text.Should().Be("other");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [Fact]
    public void FormatsArgumentsWithSelectedCatalogLocaleWhenCultureIsNull()
    {
        var source = TestCatalogs.Create("de-DE", "de-DE", ("amount", "{amount}"));
        var resolver = new LocalizationResolver([source], ["de-DE"]);
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");

            resolver.Resolve("amount", new Dictionary<string, object?> { ["amount"] = 1234.5m })
                .Text.Should().Be("1234,5");
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [Fact]
    public void PluralCategoryRemainsTiedToCatalogLocaleWhenCultureIsSupplied()
    {
        var source = TestCatalogs.Create(
            "ru",
            "ru",
            ("items", "{count, plural, one {one} few {few} many {many} other {other}}"));
        var resolver = new LocalizationResolver([source], ["ru"]);

        var result = resolver.Resolve(
            "items",
            new Dictionary<string, object?> { ["count"] = 2 },
            English);

        result.Text.Should().Be("few");
        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void ResolvesCatalogLocalesUnknownToCultureInfoWithoutThrowing()
    {
        var frenchUnknownRegion = TestCatalogs.Create(
            "fr-ZZ",
            "fr-ZZ",
            ("items", "{count, plural, one {one} many {many} other {other}}"),
            ("amount", "{amount}"));
        var resolver = new LocalizationResolver([frenchUnknownRegion], ["fr-ZZ"]);

        resolver.Resolve("items", new Dictionary<string, object?> { ["count"] = 1 })
            .Text.Should().Be("one");
        resolver.Resolve("items", new Dictionary<string, object?> { ["count"] = 1_000_000 })
            .Text.Should().Be("many");
        resolver.Resolve("items", new Dictionary<string, object?> { ["count"] = 2 })
            .Text.Should().Be("other");
        resolver.Resolve("amount", new Dictionary<string, object?> { ["amount"] = 1234.5m })
            .Text.Should().Be("1234,5");

        var unknownLanguage = TestCatalogs.Create(
            "zz-ZZ",
            "zz-ZZ",
            ("items", "{count, plural, one {one} other {other}}"),
            ("amount", "{amount}"));
        var unknownResolver = new LocalizationResolver([unknownLanguage], ["zz-ZZ"]);

        var plural = unknownResolver.Resolve(
            "items",
            new Dictionary<string, object?> { ["count"] = 1 });
        plural.Text.Should().Be("other");
        plural.IsMissing.Should().BeFalse();

        unknownResolver.Resolve("amount", new Dictionary<string, object?> { ["amount"] = 1234.5m })
            .Text.Should().Be("1234.5");
    }
}
