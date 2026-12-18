using System.Globalization;
using FluentAssertions;

namespace Re.Localization.Tests;

public sealed class MessageFormatterTests
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    [Fact]
    public void RendersNamedPlaceholdersWithCulture()
    {
        var template = "Hello, {name}! Total: {amount}";
        var arguments = new Dictionary<string, object?>
        {
            ["name"] = "Ada",
            ["amount"] = 1234.5m,
        };

        var english = MessageFormatter.Render(template, arguments, English);
        english.IsSuccess.Should().BeTrue(TestCatalogs.Describe(english.Diagnostics));
        english.Text.Should().Be("Hello, Ada! Total: 1234.5");

        var german = MessageFormatter.Render(template, arguments, German);
        german.IsSuccess.Should().BeTrue(TestCatalogs.Describe(german.Diagnostics));
        german.Text.Should().Be("Hello, Ada! Total: 1234,5");
    }

    [Fact]
    public void HandlesEscapedBracesApostrophesAndQuotedLiterals()
    {
        MessageFormatter.Render("Literal '{' and '}' and it''s ok", null, English)
            .Text.Should().Be("Literal { and } and it's ok");
        MessageFormatter.Render("Don't panic", null, English)
            .Text.Should().Be("Don't panic");
        MessageFormatter.Render("'{ignored}'", null, English)
            .Text.Should().Be("{ignored}");
        MessageFormatter.Render("{count, plural, one {'#' is #} other {'#' #}}",
                new Dictionary<string, object?> { ["count"] = 1 },
                English)
            .Text.Should().Be("# is 1");
        MessageFormatter.Render("{count, plural, one {'#' is #} other {'#' #}}",
                new Dictionary<string, object?> { ["count"] = 3 },
                English)
            .Text.Should().Be("# 3");
    }

    [Fact]
    public void RendersEnglishPluralBranchesWithExactZeroMatch()
    {
        const string Template = "{count, plural, =0 {No items} one {# item} other {# items}}";

        RenderPlural(Template, 0, English).Should().Be("No items");
        RenderPlural(Template, 1, English).Should().Be("1 item");
        RenderPlural(Template, 2, English).Should().Be("2 items");
        RenderPlural(Template, 1.0m, English).Should().Be("1.0 items");
        RenderPlural(Template, 1.5m, English).Should().Be("1.5 items");
    }

    [Theory]
    [InlineData("en-US", 1, "one")]
    [InlineData("en-US", 2, "other")]
    [InlineData("ru-RU", 1, "one")]
    [InlineData("ru-RU", 2, "few")]
    [InlineData("ru-RU", 5, "many")]
    [InlineData("ru-RU", 11, "many")]
    [InlineData("ru-RU", 21, "one")]
    [InlineData("ru-RU", 22, "few")]
    [InlineData("ja-JP", 1, "other")]
    [InlineData("fr-FR", 0, "one")]
    [InlineData("fr-FR", 1, "one")]
    [InlineData("fr-FR", 2, "other")]
    [InlineData("pl-PL", 1, "one")]
    [InlineData("pl-PL", 2, "few")]
    [InlineData("pl-PL", 12, "many")]
    [InlineData("ar-SA", 0, "zero")]
    [InlineData("ar-SA", 2, "two")]
    [InlineData("ar-SA", 3, "few")]
    [InlineData("ar-SA", 11, "many")]
    public void SelectsPluralCategoryFromCulture(string cultureName, int count, string expectedCategory)
    {
        const string Template = "{count, plural, zero {zero} one {one} two {two} few {few} many {many} other {other}}";

        RenderPlural(Template, count, CultureInfo.GetCultureInfo(cultureName))
            .Should().Be(expectedCategory);
    }

    [Fact]
    public void FractionalPluralUsesOtherInLanguagesWithWholeNumberRules()
    {
        const string Template = "{count, plural, one {one} few {few} many {many} other {other}}";

        RenderPlural(Template, 1.5m, CultureInfo.GetCultureInfo("ru-RU")).Should().Be("other");
        RenderPlural(Template, 1.5m, CultureInfo.GetCultureInfo("fr-FR")).Should().Be("one");
    }

    [Fact]
    public void MissingPluralCategoryFallsBackToOther()
    {
        var result = MessageFormatter.Render(
            "{count, plural, one {one} other {# other}}",
            new Dictionary<string, object?> { ["count"] = 2 },
            CultureInfo.GetCultureInfo("ru-RU"));

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        result.Text.Should().Be("2 other");
    }

    [Theory]
    [InlineData("fr-FR", "0", "one")]
    [InlineData("fr-FR", "1.5", "one")]
    [InlineData("fr-FR", "1000000", "many")]
    [InlineData("fr-FR", "1000000.0", "other")]
    [InlineData("pt-BR", "0", "one")]
    [InlineData("pt-BR", "1000000", "many")]
    [InlineData("pt-PT", "0", "other")]
    [InlineData("pt-PT", "1", "one")]
    [InlineData("pt-PT", "1000000", "many")]
    [InlineData("cs-CZ", "1.5", "many")]
    [InlineData("cs-CZ", "1.0", "many")]
    [InlineData("sk-SK", "2.5", "many")]
    [InlineData("hi-IN", "0.5", "one")]
    [InlineData("hi-IN", "1.5", "other")]
    [InlineData("bn-IN", "0.5", "one")]
    [InlineData("bn-IN", "1.5", "other")]
    [InlineData("vi-VN", "0.5", "one")]
    [InlineData("vi-VN", "1.5", "other")]
    [InlineData("en-US", "1", "one")]
    [InlineData("en-US", "1.0", "other")]
    [InlineData("ru-RU", "2", "few")]
    [InlineData("ru-RU", "1.0", "other")]
    [InlineData("be-BY", "2.0", "few")]
    [InlineData("pl-PL", "21", "many")]
    [InlineData("sr-RS", "1.2", "few")]
    [InlineData("sr-RS", "2.5", "other")]
    [InlineData("sl-SI", "0.5", "few")]
    [InlineData("sl-SI", "2", "two")]
    public void UsesCldrPluralRulesForSupportedLocales(
        string cultureName,
        string countText,
        string expectedCategory)
    {
        const string Template = "{count, plural, zero {zero} one {one} two {two} few {few} many {many} other {other}}";
        var count = decimal.Parse(countText, CultureInfo.InvariantCulture);

        RenderPlural(Template, count, CultureInfo.GetCultureInfo(cultureName))
            .Should().Be(expectedCategory);
    }

    [Theory]
    [InlineData("gu-IN", 1, "one")]
    [InlineData("zu-ZA", 1, "one")]
    [InlineData("ga-IE", 2, "two")]
    [InlineData("ga-IE", 3, "few")]
    [InlineData("ga-IE", 10, "many")]
    [InlineData("mt-MT", 0, "few")]
    [InlineData("mt-MT", 11, "many")]
    [InlineData("kw-GB", 1, "one")]
    [InlineData("kw-GB", 21, "many")]
    [InlineData("lt-LT", 2, "few")]
    [InlineData("lv-LV", 0, "zero")]
    public void UsesFullCldrRulesForAdditionalLanguages(
        string cultureName,
        int count,
        string expectedCategory)
    {
        const string Template = "{count, plural, zero {zero} one {one} two {two} few {few} many {many} other {other}}";

        RenderPlural(Template, count, CultureInfo.GetCultureInfo(cultureName))
            .Should().Be(expectedCategory);
    }

    [Fact]
    public void InvariantCultureFallsBackToOtherPluralCategoryWithDiagnostic()
    {
        const string Template = "{count, plural, one {one} other {other}}";

        var result = MessageFormatter.Render(
            Template,
            new Dictionary<string, object?> { ["count"] = 1 },
            CultureInfo.InvariantCulture);

        result.Text.Should().Be("other");
        result.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.UnsupportedLocale);
    }

    [Fact]
    public void NestedPluralAndSelectScopesHashToEnclosingPluralCount()
    {
        const string Template =
            "{outer, plural, one {A# {inner, plural, one {B#} other {B#s}} / #} other {{kind, select, formal {C# formal} other {C# other}}}}";

        var nested = MessageFormatter.Render(
            Template,
            new Dictionary<string, object?>
            {
                ["outer"] = 1,
                ["inner"] = 2,
                ["kind"] = "formal",
            },
            English);
        nested.IsSuccess.Should().BeTrue(TestCatalogs.Describe(nested.Diagnostics));
        nested.Text.Should().Be("A1 B2s / 1");

        var formal = MessageFormatter.Render(
            Template,
            new Dictionary<string, object?>
            {
                ["outer"] = 2,
                ["inner"] = 3,
                ["kind"] = "formal",
            },
            English);
        formal.IsSuccess.Should().BeTrue(TestCatalogs.Describe(formal.Diagnostics));
        formal.Text.Should().Be("C2 formal");

        var other = MessageFormatter.Render(
            Template,
            new Dictionary<string, object?>
            {
                ["outer"] = 2,
                ["inner"] = 3,
                ["kind"] = "casual",
            },
            English);
        other.IsSuccess.Should().BeTrue(TestCatalogs.Describe(other.Diagnostics));
        other.Text.Should().Be("C2 other");

        MessageFormatter.Render(
                "{kind, select, a {#} other {x}}",
                new Dictionary<string, object?> { ["kind"] = "a" },
                English)
            .Text.Should().Be("#");
    }

    [Fact]
    public void RejectsUnpairedUtf16SurrogatesAndAcceptsValidPairs()
    {
        var invalidMessages = new[]
        {
            "bad\uD800text",
            "bad\uDC00text",
            "\uD83D",
            "\uDE00",
        };

        foreach (var template in invalidMessages)
        {
            var validation = MessageFormatter.Validate(template);
            validation.IsValid.Should().BeFalse();
            validation.Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidMessage);
        }

        const string Valid = "Hi \uD83D\uDE00";
        var valid = MessageFormatter.Validate(Valid);
        valid.IsValid.Should().BeTrue(TestCatalogs.Describe(valid.Diagnostics));
        MessageFormatter.Render(Valid, null, English).Text.Should().Be(Valid);
    }

    [Fact]
    public void RendersSelectBranchesAndFallsBackToOther()
    {
        const string Template = "{kind, select, formal {Dear {name}} casual {Hi {name}} other {Hello {name}}}";
        var names = new Dictionary<string, object?> { ["name"] = "Ada" };

        MessageFormatter.Render(Template, With(names, "kind", "formal"), English).Text.Should().Be("Dear Ada");
        MessageFormatter.Render(Template, With(names, "kind", "casual"), English).Text.Should().Be("Hi Ada");
        var unknown = MessageFormatter.Render(Template, With(names, "kind", "unexpected"), English);
        unknown.IsSuccess.Should().BeTrue(TestCatalogs.Describe(unknown.Diagnostics));
        unknown.Text.Should().Be("Hello Ada");

        var boolean = MessageFormatter.Render(
            "{flag, select, true {Yes} other {No}}",
            new Dictionary<string, object?> { ["flag"] = true },
            English);
        boolean.Text.Should().Be("Yes");
    }

    [Fact]
    public void MissingArgumentsProduceDiagnosticsAndBestEffortText()
    {
        var repeated = MessageFormatter.Render(
            "Hi {name} {name}",
            new Dictionary<string, object?>(),
            English);
        repeated.Text.Should().Be("Hi  ");
        repeated.IsSuccess.Should().BeFalse();
        repeated.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.MissingArgument
            && diagnostic.Argument == "name");

        var select = MessageFormatter.Render(
            "{kind, select, formal {Dear {name}} other {Hello {name}}}",
            new Dictionary<string, object?>(),
            English);
        select.Text.Should().Be("Hello ");
        select.Diagnostics.Select(diagnostic => diagnostic.Code)
            .Should().OnlyContain(code => code == LocalizationDiagnosticCode.MissingArgument);
        select.Diagnostics.Select(diagnostic => diagnostic.Argument)
            .Should().BeEquivalentTo(["kind", "name"]);

        var plural = MessageFormatter.Render(
            "{count, plural, one {# item} other {# items}}",
            new Dictionary<string, object?>(),
            English);
        plural.Text.Should().Be(" items");
        plural.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.MissingArgument
            && diagnostic.Argument == "count");
    }

    [Fact]
    public void MistypedPluralAndSelectArgumentsReportDiagnosticsWithoutThrowing()
    {
        var plural = MessageFormatter.Render(
            "{count, plural, one {one} other {other}}",
            new Dictionary<string, object?> { ["count"] = "1" },
            English);
        plural.Text.Should().Be("other");
        plural.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.ArgumentTypeMismatch
            && diagnostic.Argument == "count");

        var notFinite = MessageFormatter.Render(
            "{count, plural, one {one} other {other}}",
            new Dictionary<string, object?> { ["count"] = double.NaN },
            English);
        notFinite.Text.Should().Be("other");
        notFinite.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.ArgumentTypeMismatch
            && diagnostic.Argument == "count");

        var select = MessageFormatter.Render(
            "{kind, select, a {A} other {Other}}",
            new Dictionary<string, object?> { ["kind"] = 42 },
            English);
        select.Text.Should().Be("Other");
        select.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.ArgumentTypeMismatch
            && diagnostic.Argument == "kind");
    }

    [Fact]
    public void ArgumentValuesAreNeverReparsedAsTemplates()
    {
        var injected = "{amount, plural, one {INJECTED} other {safe}}";
        var result = MessageFormatter.Render(
            "Hi {name}",
            new Dictionary<string, object?> { ["name"] = injected },
            English);

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        result.Text.Should().Be("Hi " + injected);
        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void RendersNestedPluralAndSelectArguments()
    {
        const string Template =
            "{count, plural, one {{kind, select, a {One A} other {One Other}}} other {# {kind, select, a {Many A} other {Many Other}}}}";

        MessageFormatter.Render(
                Template,
                new Dictionary<string, object?> { ["count"] = 1, ["kind"] = "a" },
                English)
            .Text.Should().Be("One A");
        MessageFormatter.Render(
                Template,
                new Dictionary<string, object?> { ["count"] = 3, ["kind"] = "b" },
                English)
            .Text.Should().Be("3 Many Other");
    }

    [Theory]
    [InlineData("Hello {name", LocalizationDiagnosticCode.MalformedMessage)]
    [InlineData("Hello }", LocalizationDiagnosticCode.MalformedMessage)]
    [InlineData("{}", LocalizationDiagnosticCode.InvalidArgumentName)]
    [InlineData("{1bad}", LocalizationDiagnosticCode.InvalidArgumentName)]
    [InlineData("{name, spellout}", LocalizationDiagnosticCode.UnsupportedArgumentType)]
    [InlineData("{count, plural, one {x}}", LocalizationDiagnosticCode.MissingOtherBranch)]
    [InlineData("{count, plural, other {x} other {y}}", LocalizationDiagnosticCode.DuplicateBranch)]
    [InlineData("{count, plural, lot {x} other {y}}", LocalizationDiagnosticCode.InvalidPluralOption)]
    [InlineData("{count, plural, =x {x} other {y}}", LocalizationDiagnosticCode.InvalidPluralOption)]
    [InlineData("{kind, select, bad.option {x} other {y}}", LocalizationDiagnosticCode.InvalidSelectOption)]
    [InlineData("'{unterminated", LocalizationDiagnosticCode.MalformedMessage)]
    [InlineData("{count, plural, one {x}", LocalizationDiagnosticCode.MalformedMessage)]
    [InlineData("{count, plural,}", LocalizationDiagnosticCode.MissingOtherBranch)]
    [InlineData("{name, plural, other {x}", LocalizationDiagnosticCode.MalformedMessage)]
    public void RejectsMalformedIcuTemplates(string template, LocalizationDiagnosticCode expectedCode)
    {
        var validation = MessageFormatter.Validate(template);
        validation.IsValid.Should().BeFalse();
        validation.Diagnostics.Should().Contain(diagnostic => diagnostic.Code == expectedCode);

        var rendered = MessageFormatter.Render(template, null, English);
        rendered.Text.Should().BeNull();
        rendered.IsSuccess.Should().BeFalse();
        rendered.Diagnostics.Should().Contain(diagnostic => diagnostic.Code == expectedCode);
    }

    [Fact]
    public void EnforcesParserLimits()
    {
        const string Nested =
            "{a, select, x {{b, select, y {{c, select, z {ok} other {no}}} other {no}}} other {no}}";

        MessageFormatter.Validate(Nested, new LocalizationLimits { MaxNestingDepth = 2 })
            .Diagnostics.Should().Contain(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.NestingTooDeep);

        MessageFormatter.Validate(
                "{n, plural, one {a} two {b} other {c}}",
                new LocalizationLimits { MaxBranchesPerArgument = 2 })
            .Diagnostics.Should().Contain(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.TooManyBranches);

        MessageFormatter.Validate(
                "{a} {b} {c}",
                new LocalizationLimits { MaxArgumentsPerMessage = 2 })
            .Diagnostics.Should().Contain(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.TooManyArguments);

        MessageFormatter.Validate(
                "{toolong}",
                new LocalizationLimits { MaxArgumentNameLength = 3 })
            .Diagnostics.Should().Contain(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidArgumentName);
    }

    [Fact]
    public void RejectsControlsMarkupAndOverlongTemplates()
    {
        MessageFormatter.Validate("<b>Hello</b>")
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidMessage);
        MessageFormatter.Validate("before\u0007after")
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidMessage);
        MessageFormatter.Validate("line1\r\nline2")
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidMessage);
        MessageFormatter.Validate("hidden \u202e override")
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidMessage);
        MessageFormatter.Validate("line1\nline2\tok").IsValid.Should().BeTrue();
        MessageFormatter.Validate("123456", new LocalizationLimits { MaxMessageLength = 5 })
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.MessageTooLong);
    }

    private static string? RenderPlural(string template, object count, CultureInfo culture) =>
        MessageFormatter.Render(
                template,
                new Dictionary<string, object?> { ["count"] = count },
                culture)
            .Text;

    private static Dictionary<string, object?> With(
        Dictionary<string, object?> source,
        string key,
        object value)
    {
        var copy = new Dictionary<string, object?>(source, StringComparer.Ordinal) { [key] = value };
        return copy;
    }
}
