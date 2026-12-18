using System.Globalization;
using FluentAssertions;

namespace Re.Localization.Tests;

public sealed class OrdinalAndCldrTests
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    [Theory]
    [InlineData(1, "first")]
    [InlineData(2, "second")]
    [InlineData(3, "3rd")]
    [InlineData(4, "4th")]
    [InlineData(11, "11th")]
    [InlineData(12, "12th")]
    [InlineData(13, "13th")]
    [InlineData(21, "21st")]
    [InlineData(22, "22nd")]
    [InlineData(23, "23rd")]
    [InlineData(101, "101st")]
    [InlineData(111, "111th")]
    public void SelectsEnglishOrdinalExplicitAndCategoryBranches(int count, string expected)
    {
        const string Template =
            "{n, selectordinal, =1 {first} =2 {second} one {#st} two {#nd} few {#rd} other {#th}}";

        var result = RenderOrdinal(Template, count, English);

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        result.Text.Should().Be(expected);
    }

    [Theory]
    [InlineData("fr-FR", 1, "one")]
    [InlineData("fr-FR", 2, "other")]
    [InlineData("cy-GB", 0, "zero")]
    [InlineData("cy-GB", 1, "one")]
    [InlineData("cy-GB", 2, "two")]
    [InlineData("cy-GB", 3, "few")]
    [InlineData("cy-GB", 4, "few")]
    [InlineData("cy-GB", 5, "many")]
    [InlineData("cy-GB", 7, "zero")]
    [InlineData("cy-GB", 10, "other")]
    [InlineData("hi-IN", 1, "one")]
    [InlineData("hi-IN", 2, "two")]
    [InlineData("hi-IN", 3, "two")]
    [InlineData("hi-IN", 4, "few")]
    [InlineData("hi-IN", 6, "many")]
    [InlineData("hi-IN", 5, "other")]
    [InlineData("uk-UA", 3, "few")]
    [InlineData("uk-UA", 1, "other")]
    [InlineData("it-IT", 8, "many")]
    [InlineData("it-IT", 11, "many")]
    [InlineData("it-IT", 9, "other")]
    [InlineData("ja-JP", 1, "other")]
    [InlineData("ja-JP", 2, "other")]
    public void SelectsCldrOrdinalCategories(string cultureName, int count, string expectedCategory)
    {
        const string Template =
            "{n, selectordinal, zero {zero} one {one} two {two} few {few} many {many} other {other}}";

        var result = RenderOrdinal(Template, count, CultureInfo.GetCultureInfo(cultureName));

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        result.Text.Should().Be(expectedCategory);
    }

    [Fact]
    public void MissingOrdinalCategoryFallsBackToOtherLikePlural()
    {
        const string Template = "{n, selectordinal, one {#st} other {#th}}";

        var result = RenderOrdinal(Template, 2, English);

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        result.Text.Should().Be("2th");
        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void MissingAndMistypedOrdinalArgumentsProduceDiagnosticsAndBestEffortText()
    {
        const string Template =
            "{n, selectordinal, one {#st} other {other}}";

        var missing = MessageFormatter.Render(
            Template,
            new Dictionary<string, object?>(),
            English);
        missing.Text.Should().Be("other");
        missing.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.MissingArgument
            && diagnostic.Argument == "n");

        var mistyped = MessageFormatter.Render(
            Template,
            new Dictionary<string, object?> { ["n"] = "1" },
            English);
        mistyped.Text.Should().Be("other");
        mistyped.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.ArgumentTypeMismatch
            && diagnostic.Argument == "n");

        var notFinite = MessageFormatter.Render(
            Template,
            new Dictionary<string, object?> { ["n"] = double.NaN },
            English);
        notFinite.Text.Should().Be("other");
        notFinite.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.ArgumentTypeMismatch
            && diagnostic.Argument == "n");
    }

    [Fact]
    public void OrdinalExplicitZeroAndFractionalCountsWorkLikePlural()
    {
        const string Template =
            "{n, selectordinal, =0 {zeroth} =1 {first} one {#st} other {#th}}";

        RenderOrdinal(Template, 0, English).Text.Should().Be("zeroth");
        RenderOrdinal(Template, 1.0m, English).Text.Should().Be("first");
        RenderOrdinal(Template, 1.5m, English).Text.Should().Be("1.5th");
    }

    [Theory]
    [InlineData("{n, selectordinal, one {x}}", LocalizationDiagnosticCode.MissingOtherBranch)]
    [InlineData("{n, selectordinal, other {x} other {y}}", LocalizationDiagnosticCode.DuplicateBranch)]
    [InlineData("{n, selectordinal, lot {x} other {y}}", LocalizationDiagnosticCode.InvalidPluralOption)]
    [InlineData("{n, selectordinal, =x {x} other {y}}", LocalizationDiagnosticCode.InvalidPluralOption)]
    [InlineData("{n, selectordinal, one {x}", LocalizationDiagnosticCode.MalformedMessage)]
    [InlineData("{n, selectordinal}", LocalizationDiagnosticCode.MalformedMessage)]
    public void RejectsMalformedSelectordinalTemplatesWithPluralConsistentDiagnostics(
        string template,
        LocalizationDiagnosticCode expectedCode)
    {
        var validation = MessageFormatter.Validate(template);
        validation.IsValid.Should().BeFalse();
        validation.Diagnostics.Should().Contain(diagnostic => diagnostic.Code == expectedCode);

        var rendered = MessageFormatter.Render(template, null, English);
        rendered.Text.Should().BeNull();
        rendered.Diagnostics.Should().Contain(diagnostic => diagnostic.Code == expectedCode);
    }

    [Fact]
    public void EnforcesLimitsForSelectordinalAndFormattingArguments()
    {
        MessageFormatter.Validate(
                "{n, selectordinal, one {a} two {b} other {c}}",
                new LocalizationLimits { MaxBranchesPerArgument = 2 })
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.TooManyBranches);

        MessageFormatter.Validate(
                "{a, selectordinal, other {{b, selectordinal, other {{c, selectordinal, other {x}}}}}}",
                new LocalizationLimits { MaxNestingDepth = 2 })
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.NestingTooDeep);

        MessageFormatter.Validate(
                "{a} {b, number} {c, date}",
                new LocalizationLimits { MaxArgumentsPerMessage = 2 })
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.TooManyArguments);
    }

    [Fact]
    public void UnsupportedOrdinalLocaleFallsBackToOtherWithDiagnostic()
    {
        var source = TestCatalogs.Create(
            "fo",
            "fo",
            ("items", "{n, selectordinal, one {one} other {other}}"));
        var resolver = new LocalizationResolver([source], ["fo"]);

        var result = resolver.Resolve("items", new Dictionary<string, object?> { ["n"] = 1 });

        result.Text.Should().Be("other");
        result.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.UnsupportedLocale
            && diagnostic.Locale == "fo");
    }

    [Fact]
    public void CardinalRulesRemainAvailableForLocaleWithoutOrdinalRules()
    {
        var source = TestCatalogs.Create(
            "bn",
            "bn",
            ("items", "{n, plural, one {one} other {other}}"));
        var resolver = new LocalizationResolver([source], ["bn"]);

        var result = resolver.Resolve("items", new Dictionary<string, object?> { ["n"] = 1 });

        result.Text.Should().Be("one");
        result.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("pt-BR", "one", "many", "other")]
    [InlineData("pt-PT", "other", "many", "other")]
    [InlineData("zh-Hant-TW", "other", "other", "other")]
    [InlineData("kok-Latn", "one", "other", "other")]
    [InlineData("fil-PH", "one", "one", "one")]
    [InlineData("ckb-IQ", "other", "other", "other")]
    [InlineData("br-FR", "other", "many", "two")]
    [InlineData("gd-GB", "other", "other", "two")]
    [InlineData("ars-SA", "zero", "other", "two")]
    public void ResolvesScriptAndRegionSpecificCldrRules(
        string locale,
        string zeroCategory,
        string millionCategory,
        string twoCategory)
    {
        var source = TestCatalogs.Create(
            locale,
            locale,
            ("zero", "{n, plural, zero {zero} one {one} two {two} other {other}}"),
            ("million", "{n, plural, zero {zero} one {one} many {many} other {other}}"),
            ("two", "{n, plural, zero {zero} one {one} two {two} other {other}}"));
        var resolver = new LocalizationResolver([source], [locale]);

        resolver.Resolve("zero", new Dictionary<string, object?> { ["n"] = 0 }).Text.Should().Be(zeroCategory);
        resolver.Resolve("million", new Dictionary<string, object?> { ["n"] = 1_000_000 }).Text.Should().Be(millionCategory);
        resolver.Resolve("two", new Dictionary<string, object?> { ["n"] = 2 }).Text.Should().Be(twoCategory);
    }

    [Theory]
    [InlineData("fil-PH", "1", "one")]
    [InlineData("fil-PH", "4", "other")]
    [InlineData("fil-PH", "10", "one")]
    [InlineData("fil-PH", "1.4", "other")]
    [InlineData("fil-PH", "1.5", "one")]
    [InlineData("ckb-IQ", "1.0", "one")]
    [InlineData("ckb-IQ", "1.1", "other")]
    [InlineData("br-FR", "1", "one")]
    [InlineData("br-FR", "11", "other")]
    [InlineData("br-FR", "3", "few")]
    [InlineData("br-FR", "1000000", "many")]
    [InlineData("gd-GB", "11", "one")]
    [InlineData("gd-GB", "12", "two")]
    [InlineData("gd-GB", "13", "few")]
    [InlineData("gd-GB", "20", "other")]
    [InlineData("ars-SA", "0", "zero")]
    [InlineData("ars-SA", "3", "few")]
    [InlineData("ars-SA", "11", "many")]
    [InlineData("ars-SA", "100", "other")]
    public void UsesCldrDecimalAndComplexRulesFromResolverLocales(
        string locale,
        string countText,
        string expectedCategory)
    {
        var source = TestCatalogs.Create(
            locale,
            locale,
            ("items", "{n, plural, zero {zero} one {one} two {two} few {few} many {many} other {other}}"));
        var resolver = new LocalizationResolver([source], [locale]);
        var count = decimal.Parse(countText, CultureInfo.InvariantCulture);

        var result = resolver.Resolve("items", new Dictionary<string, object?> { ["n"] = count });

        result.Text.Should().Be(expectedCategory);
        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void UnsupportedCardinalLocaleFallsBackToOtherWithDiagnostic()
    {
        var source = TestCatalogs.Create(
            "zz-ZZ",
            "zz-ZZ",
            ("items", "{n, plural, one {one} other {other}}"));
        var resolver = new LocalizationResolver([source], ["zz-ZZ"]);

        var result = resolver.Resolve("items", new Dictionary<string, object?> { ["n"] = 1 });

        result.Text.Should().Be("other");
        result.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.UnsupportedLocale
            && diagnostic.Locale == "zz-ZZ");
    }

    private static MessageFormatResult RenderOrdinal(string template, decimal count, CultureInfo culture) =>
        MessageFormatter.Render(
            template,
            new Dictionary<string, object?> { ["n"] = count },
            culture);

    private static MessageFormatResult RenderOrdinal(string template, int count, CultureInfo culture) =>
        RenderOrdinal(template, (decimal)count, culture);
}
