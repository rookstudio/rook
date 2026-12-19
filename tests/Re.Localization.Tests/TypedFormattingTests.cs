using System.Globalization;
using System.Numerics;
using FluentAssertions;

namespace Re.Localization.Tests;

public sealed class TypedFormattingTests
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    [Fact]
    public void NumberStylesUseCultureAwareBclFormatting()
    {
        var integer = RenderFormat("{n, number, integer}", 1234.6m, English);
        integer.IsSuccess.Should().BeTrue(TestCatalogs.Describe(integer.Diagnostics));
        integer.Text.Should().Be(1234.6m.ToString("N0", English));
        integer.Text.Should().Be("1,235");

        var decimalValue = RenderFormat("{n, number, decimal}", 1234.5m, English);
        decimalValue.Text.Should().Be(1234.5m.ToString("N", English));

        var percent = RenderFormat("{n, number, percent}", 0.125m, English);
        percent.Text.Should().Be(0.125m.ToString("P", English));

        var defaultStyle = RenderFormat("{n, number}", 1234.5m, English);
        defaultStyle.Text.Should().Be(decimalValue.Text);

        RenderFormat("{n, number, integer}", 1234.6m, German)
            .Text.Should().Be(1234.6m.ToString("N0", German));
        RenderFormat("{n, number, decimal}", 1234.5m, German)
            .Text.Should().Be(1234.5m.ToString("N", German));
        RenderFormat("{n, number, percent}", 0.125m, German)
            .Text.Should().Be(0.125m.ToString("P", German));
    }

    [Fact]
    public void NumberFormatsIntegralFloatingAndNegativeValues()
    {
        RenderFormat("{n, number, integer}", 42, English).Text.Should().Be("42");
        RenderFormat("{n, number, integer}", long.MaxValue, English)
            .Text.Should().Be(long.MaxValue.ToString("N0", English));
        RenderFormat("{n, number, decimal}", 12.5d, English)
            .Text.Should().Be(12.5d.ToString("N", English));
        RenderFormat("{n, number, decimal}", 12.5f, English)
            .Text.Should().Be(12.5f.ToString("N", English));
        RenderFormat("{n, number, percent}", -0.25m, English)
            .Text.Should().Be((-0.25m).ToString("P", English));

        var arabic = CultureInfo.GetCultureInfo("ar-SA");
        var bigInteger = BigInteger.Parse("-123456789012345678901234567890", CultureInfo.InvariantCulture);
        var typedBigInteger = RenderFormat("{n, number, integer}", bigInteger, arabic);
        typedBigInteger.IsSuccess.Should().BeTrue(TestCatalogs.Describe(typedBigInteger.Diagnostics));
        typedBigInteger.Text.Should().Be(((IFormattable)bigInteger).ToString("N0", arabic));
        typedBigInteger.Text.Should().NotContain("\uFFFD");

        RenderFormat("{n, number, integer}", (IntPtr)12345, English)
            .Text.Should().Be(((IFormattable)(IntPtr)12345).ToString("N0", English));
        RenderFormat("{n, number, integer}", (UIntPtr)12345, English)
            .Text.Should().Be(((IFormattable)(UIntPtr)12345).ToString("N0", English));
    }

    [Fact]
    public void NumberMissingAndMistypedArgumentsProduceDiagnosticsAndBestEffortText()
    {
        var missing = MessageFormatter.Render(
            "{n, number, integer}",
            new Dictionary<string, object?>(),
            English);
        missing.Text.Should().BeEmpty();
        missing.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.MissingArgument
            && diagnostic.Argument == "n");

        var wrongString = MessageFormatter.Render(
            "{n, number, integer}",
            new Dictionary<string, object?> { ["n"] = "not-a-number" },
            English);
        wrongString.Text.Should().Be("not-a-number");
        wrongString.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.ArgumentTypeMismatch
            && diagnostic.Argument == "n");

        foreach (var invalid in new object[] { double.NaN, double.PositiveInfinity, float.NaN, true })
        {
            var result = MessageFormatter.Render(
                "{n, number, decimal}",
                new Dictionary<string, object?> { ["n"] = invalid },
                English);
            result.Text.Should().NotBeNull();
            result.Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.ArgumentTypeMismatch
                && diagnostic.Argument == "n");
        }
    }

    [Fact]
    public void DateAndTimeStylesUseCulturePatterns()
    {
        var value = new DateTime(2024, 12, 31, 13, 5, 9, 123, DateTimeKind.Unspecified);

        RenderFormat("{d, date, short}", value, English).Text.Should().Be("12/31/2024");
        RenderFormat("{d, date, medium}", value, English).Text.Should().Be("Dec 31, 2024");
        RenderFormat("{d, date, long}", value, English).Text.Should().Be("December 31, 2024");
        RenderFormat("{d, date, full}", value, English).Text.Should().Be("Tuesday, December 31, 2024");
        RenderFormat("{d, date}", value, English).Text.Should().Be("Dec 31, 2024");

        var shortTime = value.ToString("t", English);
        var longTime = value.ToString("T", English);
        RenderFormat("{d, time, short}", value, English).Text.Should().Be(shortTime);
        RenderFormat("{d, time, medium}", value, English).Text.Should().Be(longTime);
        RenderFormat("{d, time, long}", value, English)
            .Text.Should().Be(longTime.Replace(":09", ":09.123", StringComparison.Ordinal));
        RenderFormat("{d, time, full}", value, English)
            .Text.Should().Be(longTime.Replace(":09", ":09.1230000", StringComparison.Ordinal));
        RenderFormat("{d, time}", value, English).Text.Should().Be(longTime);

        RenderFormat("{d, date, short}", value, German)
            .Text.Should().Be(value.ToString("d", German));
        RenderFormat("{d, time, short}", value, German)
            .Text.Should().Be(value.ToString("t", German));
        var germanFull = RenderFormat("{d, date, full}", value, German);
        germanFull.Text.Should().Be(value.ToString("D", German));
        var germanLong = RenderFormat("{d, date, long}", value, German);
        germanLong.Text.Should().Contain("2024").And.NotBe(germanFull.Text);
        RenderFormat("{d, time, long}", value, German)
            .Text.Should().Be("13:05:09,123");
    }

    [Theory]
    [InlineData("ja-JP", "2024年12月31日")]
    [InlineData("zh-CN", "2024年12月31日")]
    [InlineData("zh-Hans", "2024年12月31日")]
    [InlineData("zh-TW", "2024年12月31日")]
    [InlineData("zh-Hant", "2024年12月31日")]
    [InlineData("yue", "2024年12月31日")]
    [InlineData("yue-Hant-HK", "2024年12月31日")]
    [InlineData("ko-KR", "2024년 12월 31일")]
    public void CjkMediumDatesDoNotDuplicateMonthSuffix(string locale, string expected)
    {
        var date = new DateTime(2024, 12, 31);
        var culture = CultureInfo.GetCultureInfo(locale);

        var medium = RenderFormat("{d, date, medium}", date, culture);
        medium.IsSuccess.Should().BeTrue(TestCatalogs.Describe(medium.Diagnostics));
        medium.Text.Should().Be(expected);
        medium.Text.Should().NotContain("月月");
        medium.Text.Should().NotContain("월월");

        var longDate = RenderFormat("{d, date, long}", date, culture);
        longDate.IsSuccess.Should().BeTrue(TestCatalogs.Describe(longDate.Diagnostics));
        longDate.Text.Should().Be(expected);
        longDate.Text.Should().NotContain("月月");
        longDate.Text.Should().NotContain("월월");
    }

    [Theory]
    [InlineData("ar-SA", "31 ديسمبر 2024", "31 ديسمبر 2024")]
    [InlineData("ur-PK", "31 دسمبر، 2024", "31 دسمبر، 2024")]
    [InlineData("kk-Arab-KZ", "2024، 31- جەلتوقسان", "2024، 31- جەلتوقسان")]
    [InlineData("ug-CN", "2024 31-دېكابىر", "2024 31-دېكابىر")]
    [InlineData(
        "mn-MN",
        "2024\u202F\u043E\u043D\u044B 12-\u0440 \u0441\u0430\u0440\u044B\u043D 31",
        "2024\u202F\u043E\u043D\u044B \u0430\u0440\u0432\u0430\u043D \u0445\u043E\u0451\u0440\u0434\u0443\u0433\u0430\u0430\u0440 \u0441\u0430\u0440\u044B\u043D 31")]
    public void MediumAndLongDatesRemoveWeekdaySeparatorsAndSuffixes(
        string locale,
        string expectedMedium,
        string expectedLong)
    {
        var date = new DateTime(2024, 12, 31);
        var culture = CultureInfo.GetCultureInfo(locale);

        var medium = RenderFormat("{d, date, medium}", date, culture);
        medium.IsSuccess.Should().BeTrue(TestCatalogs.Describe(medium.Diagnostics));
        medium.Text.Should().Be(expectedMedium);

        var longDate = RenderFormat("{d, date, long}", date, culture);
        longDate.IsSuccess.Should().BeTrue(TestCatalogs.Describe(longDate.Diagnostics));
        longDate.Text.Should().Be(expectedLong);

        foreach (var text in new[] { medium.Text!, longDate.Text! })
        {
            text.Should().NotStartWith("،");
            text.Should().NotEndWith("،");
            text.Should().NotEndWith(",");
            text.Should().NotEndWith(" ");
            text.Should().NotContain("\u0433\u0430\u0440\u0430\u0433");
        }
    }

    [Theory]
    [InlineData(
        "dz",
        "སྤྱི་ལོ་2024 12 ཚེས་ 31",
        "སྤྱི་ལོ་2024 ཟླ་བཅུ་གཉིས་པ་ ཚེས་ 31")]
    [InlineData(
        "nnh",
        "lyɛ̌ʼ 31 na saŋ lùm, 2024",
        "lyɛ̌ʼ 31 na saŋ lùm, 2024")]
    [InlineData(
        "ps-PK",
        "د 2024 د دسمبر 31",
        "د 2024 د دسمبر 31")]
    [InlineData(
        "eu-ES",
        "2024(e)ko abe.ren 31(a)",
        "2024(e)ko abenduaren 31(a)")]
    public void MediumAndLongDatesPreserveLiteralsAndClosingPunctuation(
        string locale,
        string expectedMedium,
        string expectedLong)
    {
        var date = new DateTime(2024, 12, 31);
        var culture = CultureInfo.GetCultureInfo(locale);

        var medium = RenderFormat("{d, date, medium}", date, culture);
        medium.IsSuccess.Should().BeTrue(TestCatalogs.Describe(medium.Diagnostics));
        medium.Text.Should().Be(expectedMedium);

        var longDate = RenderFormat("{d, date, long}", date, culture);
        longDate.IsSuccess.Should().BeTrue(TestCatalogs.Describe(longDate.Diagnostics));
        longDate.Text.Should().Be(expectedLong);
    }

    [Fact]
    public void DateAndTimeAcceptDateOnlyTimeOnlyAndDateTimeOffset()
    {
        var date = new DateOnly(2024, 12, 31);
        RenderFormat("{d, date, short}", date, English).Text.Should().Be("12/31/2024");
        RenderFormat("{d, date, medium}", date, English).Text.Should().Be("Dec 31, 2024");
        RenderFormat("{d, date, long}", date, English).Text.Should().Be("December 31, 2024");
        RenderFormat("{d, date, full}", date, English).Text.Should().Be("Tuesday, December 31, 2024");

        var time = new TimeOnly(13, 5, 9, 123);
        var timeReference = new DateTime(2024, 1, 1, 13, 5, 9, 123);
        RenderFormat("{d, time, short}", time, English).Text.Should().Be(timeReference.ToString("t", English));
        RenderFormat("{d, time, medium}", time, English).Text.Should().Be(timeReference.ToString("T", English));
        RenderFormat("{d, time, long}", time, English)
            .Text.Should().Be(timeReference.ToString("T", English).Replace(":09", ":09.123", StringComparison.Ordinal));

        var offset = new DateTimeOffset(2024, 12, 31, 13, 5, 9, 123, TimeSpan.FromHours(2));
        RenderFormat("{d, date, short}", offset, English).Text.Should().Be("12/31/2024");
        RenderFormat("{d, time, medium}", offset, English)
            .Text.Should().Be(new DateTime(2024, 12, 31, 13, 5, 9).ToString("T", English));
    }

    [Fact]
    public void DateAndTimeMissingAndMistypedArgumentsProduceDiagnosticsAndBestEffortText()
    {
        var missing = MessageFormatter.Render(
            "{d, date, short}",
            new Dictionary<string, object?>(),
            English);
        missing.Text.Should().BeEmpty();
        missing.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.MissingArgument
            && diagnostic.Argument == "d");

        var wrongDate = MessageFormatter.Render(
            "{d, date, short}",
            new Dictionary<string, object?> { ["d"] = "tomorrow" },
            English);
        wrongDate.Text.Should().Be("tomorrow");
        wrongDate.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.ArgumentTypeMismatch
            && diagnostic.Argument == "d");

        var timeAsDate = MessageFormatter.Render(
            "{d, date, short}",
            new Dictionary<string, object?> { ["d"] = new TimeOnly(13, 5) },
            English);
        timeAsDate.Text.Should().NotBeNull();
        timeAsDate.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.ArgumentTypeMismatch);

        var dateAsTime = MessageFormatter.Render(
            "{d, time, short}",
            new Dictionary<string, object?> { ["d"] = new DateOnly(2024, 12, 31) },
            English);
        dateAsTime.Text.Should().NotBeNull();
        dateAsTime.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.ArgumentTypeMismatch);
    }

    [Fact]
    public void ListStylesUseCldrPatterns()
    {
        var conjunction = "{items, list, conjunction}";
        var disjunction = "{items, list, disjunction}";

        RenderList(conjunction, ["a"], English).Text.Should().Be("a");
        RenderList(conjunction, ["a", "b"], English).Text.Should().Be("a and b");
        RenderList(conjunction, ["a", "b", "c"], English).Text.Should().Be("a, b, and c");
        RenderList(conjunction, ["a", "b", "c", "d"], English).Text.Should().Be("a, b, c, and d");
        RenderList("{items, list}", ["a", "b", "c"], English).Text.Should().Be("a, b, and c");

        RenderList(disjunction, ["a"], English).Text.Should().Be("a");
        RenderList(disjunction, ["a", "b"], English).Text.Should().Be("a or b");
        RenderList(disjunction, ["a", "b", "c"], English).Text.Should().Be("a, b, or c");
        RenderList(disjunction, ["a", "b", "c", "d"], English).Text.Should().Be("a, b, c, or d");

        RenderList(conjunction, ["a", "b", "c"], CultureInfo.GetCultureInfo("fr-FR"))
            .Text.Should().Be("a, b et c");
        RenderList(disjunction, ["a", "b"], CultureInfo.GetCultureInfo("de-DE"))
            .Text.Should().Be("a oder b");
        RenderList(conjunction, ["a", "b", "c"], CultureInfo.GetCultureInfo("ja-JP"))
            .Text.Should().Be("a、b、c");
        RenderList(disjunction, ["a", "b"], CultureInfo.GetCultureInfo("ja-JP"))
            .Text.Should().Be("aまたはb");
        RenderList(conjunction, ["أ", "ب", "ج"], CultureInfo.GetCultureInfo("ar-SA"))
            .Text.Should().Be("أ وب وج");
    }

    [Fact]
    public void ListHandlesEmptyNullAndMistypedValues()
    {
        RenderList("{items, list, conjunction}", [], English).Text.Should().BeEmpty();

        string?[] withNull = ["a", null, "c"];
        var nullItem = MessageFormatter.Render(
            "{items, list, conjunction}",
            new Dictionary<string, object?> { ["items"] = withNull },
            English);
        nullItem.Text.Should().Be("a, , and c");
        nullItem.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.ArgumentTypeMismatch
            && diagnostic.Argument == "items");

        var notEnumerable = MessageFormatter.Render(
            "{items, list}",
            new Dictionary<string, object?> { ["items"] = "not a list" },
            English);
        notEnumerable.Text.Should().Be("not a list");
        notEnumerable.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.ArgumentTypeMismatch
            && diagnostic.Argument == "items");

        var wrongElementType = MessageFormatter.Render(
            "{items, list}",
            new Dictionary<string, object?> { ["items"] = new List<int> { 1, 2 } },
            English);
        wrongElementType.Text.Should().NotBeNull();
        wrongElementType.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.ArgumentTypeMismatch
            && diagnostic.Argument == "items");
    }

    [Fact]
    public void ListRespectsItemLimitAndReportsTruncation()
    {
        var result = MessageFormatter.Render(
            "{items, list, conjunction}",
            new Dictionary<string, object?> { ["items"] = new[] { "a", "b", "c", "d" } },
            English,
            new LocalizationLimits { MaxListItems = 2 });

        result.Text.Should().Be("a and b");
        result.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.TooManyListItems
            && diagnostic.Argument == "items");
    }

    [Fact]
    public void ListUnsupportedLocaleFallsBackToSeparatorWithDiagnostic()
    {
        var result = MessageFormatter.Render(
            "{items, list, conjunction}",
            new Dictionary<string, object?> { ["items"] = new[] { "a", "b", "c" } },
            CultureInfo.InvariantCulture);

        result.Text.Should().Be("a,b,c");
        result.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.UnsupportedLocale);
    }

    [Theory]
    [InlineData("{n, number, 0.00}", LocalizationDiagnosticCode.UnsupportedArgumentStyle)]
    [InlineData("{n, number, ::currency/USD}", LocalizationDiagnosticCode.UnsupportedArgumentStyle)]
    [InlineData("{n, number, custom}", LocalizationDiagnosticCode.UnsupportedArgumentStyle)]
    [InlineData("{n, number, integer percent}", LocalizationDiagnosticCode.MalformedMessage)]
    [InlineData("{n, number, integer, decimal}", LocalizationDiagnosticCode.MalformedMessage)]
    [InlineData("{n, number,}", LocalizationDiagnosticCode.MalformedMessage)]
    [InlineData("{n, number, integer{fake}}", LocalizationDiagnosticCode.MalformedMessage)]
    [InlineData("{n, date, integer}", LocalizationDiagnosticCode.UnsupportedArgumentStyle)]
    [InlineData("{n, time, conjunction}", LocalizationDiagnosticCode.UnsupportedArgumentStyle)]
    [InlineData("{n, list, short}", LocalizationDiagnosticCode.UnsupportedArgumentStyle)]
    [InlineData("{n, number", LocalizationDiagnosticCode.MalformedMessage)]
    public void RejectsUnsafeOrMalformedStyleSyntax(string template, LocalizationDiagnosticCode expectedCode)
    {
        var validation = MessageFormatter.Validate(template);
        validation.IsValid.Should().BeFalse();
        validation.Diagnostics.Should().Contain(diagnostic => diagnostic.Code == expectedCode);

        var render = MessageFormatter.Render(template, null, English);
        render.Text.Should().BeNull();
        render.Diagnostics.Should().Contain(diagnostic => diagnostic.Code == expectedCode);
    }

    [Fact]
    public void FormattingRejectsMarkupThroughCatalogTextPolicy()
    {
        MessageFormatter.Validate("{n, number, <b>integer</b>}")
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidMessage);
    }

    [Fact]
    public void ResolverUsesCatalogLocaleForFormattingUnlessCultureOverrides()
    {
        var source = TestCatalogs.Create(
            "de-DE",
            "de-DE",
            ("amount", "{value, number, decimal}"),
            ("items", "{items, list, conjunction}"));
        var resolver = new LocalizationResolver([source], ["de-DE"]);

        resolver.Resolve("amount", new Dictionary<string, object?> { ["value"] = 1234.5m })
            .Text.Should().Be(1234.5m.ToString("N", German));
        resolver.Resolve(
                "amount",
                new Dictionary<string, object?> { ["value"] = 1234.5m },
                English)
            .Text.Should().Be(1234.5m.ToString("N", English));
        resolver.Resolve("items", new Dictionary<string, object?> { ["items"] = new[] { "a", "b", "c" } })
            .Text.Should().Be("a, b und c");
        resolver.Resolve(
                "items",
                new Dictionary<string, object?> { ["items"] = new[] { "a", "b", "c" } },
                CultureInfo.GetCultureInfo("fr-FR"))
            .Text.Should().Be("a, b et c");
    }

    private static MessageFormatResult RenderFormat(string template, object value, CultureInfo culture) =>
        MessageFormatter.Render(
            template,
            new Dictionary<string, object?> { ["n"] = value, ["d"] = value },
            culture);

    private static MessageFormatResult RenderList(
        string template,
        IReadOnlyList<string> items,
        CultureInfo culture) =>
        MessageFormatter.Render(
            template,
            new Dictionary<string, object?> { ["items"] = items },
            culture);

    [Fact]
    public void FormattingAndPluralSelectionAreDeterministic()
    {
        const string Template =
            "{n, plural, one {one} few {few} many {many} other {other}} / " +
            "{n, selectordinal, one {#st} two {#nd} few {#rd} other {#th}} / " +
            "{value, number, percent} / {d, date, long} / {items, list, disjunction}";
        var arguments = new Dictionary<string, object?>
        {
            ["n"] = 2,
            ["value"] = 0.125m,
            ["d"] = new DateTime(2024, 12, 31, 13, 5, 9, 123, DateTimeKind.Unspecified),
            ["items"] = new[] { "a", "b", "c" },
        };
        var culture = CultureInfo.GetCultureInfo("ru-RU");

        var first = MessageFormatter.Render(Template, arguments, culture);
        first.IsSuccess.Should().BeTrue(TestCatalogs.Describe(first.Diagnostics));

        for (var iteration = 0; iteration < 4; iteration++)
        {
            var next = MessageFormatter.Render(Template, arguments, culture);
            next.Text.Should().Be(first.Text);
            next.Diagnostics.Should().Equal(first.Diagnostics);
        }
    }
}
