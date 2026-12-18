using System.Globalization;
using System.Numerics;
using FluentAssertions;

namespace Re.Localization.Tests;

public sealed class BidiSafetyTests
{
    private const char Lri = '\u2066';
    private const char Rli = '\u2067';
    private const char Fsi = '\u2068';
    private const char Pdi = '\u2069';
    private const char Rlm = '\u200F';
    private const char Alm = '\u061C';
    private const char Lrm = '\u200E';
    private const char Rlo = '\u202E';

    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo Arabic = CultureInfo.GetCultureInfo("ar-SA");

    [Fact]
    public void CatalogLiteralsRejectEveryBidiControlButAllowRtlText()
    {
        var controls = new[]
        {
            '\u061C', '\u200E', '\u200F', '\u202A', '\u202B', '\u202C',
            '\u202D', '\u202E', '\u2066', '\u2067', '\u2068', '\u2069',
        };

        foreach (var control in controls)
        {
            var validation = MessageFormatter.Validate("before" + control + "after");
            validation.IsValid.Should().BeFalse();
            validation.Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidMessage);

            var created = LocalizationCatalog.Create(
                "en",
                TestCatalogs.ToDictionary(("message", "before" + control + "after")));
            created.IsSuccess.Should().BeFalse();
            created.Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidMessage);
        }

        MessageFormatter.Validate("مرحبا {name}").IsValid.Should().BeTrue();
        var rtlCatalog = LocalizationCatalog.Create(
            "ar",
            TestCatalogs.ToDictionary(("greeting", "مرحبا {name}")));
        rtlCatalog.IsSuccess.Should().BeTrue(TestCatalogs.Describe(rtlCatalog.Diagnostics));
    }

    [Fact]
    public void LtrMessageIsolatesRtlArgumentText()
    {
        var result = MessageFormatter.Render(
            "Hello, {name}!",
            new Dictionary<string, object?> { ["name"] = "ليلى" },
            English);

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        result.Text.Should().Be("Hello, " + Fsi + "ليلى" + Pdi + "!");
        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void LtrMessageLeavesPlainSameDirectionArgumentsUnchanged()
    {
        var result = MessageFormatter.Render(
            "Hello, {name}!",
            new Dictionary<string, object?> { ["name"] = "Ada" },
            English);

        result.Text.Should().Be("Hello, Ada!");
        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void EmbeddedBidiControlsAreNeutralizedAndIsolatedWithoutRejectingData()
    {
        var malicious = "a" + Rlo + "evil" + '\u202C' + "b";
        var result = MessageFormatter.Render(
            "Hello, {name}!",
            new Dictionary<string, object?> { ["name"] = malicious },
            English);

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        result.Diagnostics.Should().BeEmpty();
        result.Text.Should().Be("Hello, " + Fsi + "a\uFFFD" + "evil\uFFFD" + "b" + Pdi + "!");
        result.Text.Should().NotContain(Rlo.ToString());
        result.Text.Should().NotContain("\u202C");

        var prematureClose = MessageFormatter.Render(
            "Hello, {name}!",
            new Dictionary<string, object?> { ["name"] = "x" + Pdi + "y" + Lri + "z" + Rli },
            English);
        prematureClose.IsSuccess.Should().BeTrue();
        prematureClose.Text.Should().Be("Hello, " + Fsi + "x\uFFFDy\uFFFDz\uFFFD" + Pdi + "!");
        prematureClose.Text!.Count(character => character == Pdi).Should().Be(1);

        var marks = MessageFormatter.Render(
            "Hello, {name}!",
            new Dictionary<string, object?> { ["name"] = Lrm + "a" + Rlm + Alm },
            English);
        marks.IsSuccess.Should().BeTrue();
        marks.Text.Should().Be("Hello, " + Fsi + "\uFFFDa\uFFFD\uFFFD" + Pdi + "!");
    }

    [Fact]
    public void RtlLocaleMessageIsolatesLtrArgumentsAndKeepsRtlArgumentsInline()
    {
        var ltr = MessageFormatter.Render(
            "مرحبا {name}",
            new Dictionary<string, object?> { ["name"] = "Ada" },
            Arabic);
        ltr.Text.Should().Be("مرحبا " + Fsi + "Ada" + Pdi);
        ltr.Diagnostics.Should().BeEmpty();

        var rtl = MessageFormatter.Render(
            "مرحبا {name}",
            new Dictionary<string, object?> { ["name"] = "ليلى" },
            Arabic);
        rtl.Text.Should().Be("مرحبا ليلى");
        rtl.Diagnostics.Should().BeEmpty();

        var digits = MessageFormatter.Render(
            "مرحبا {name}",
            new Dictionary<string, object?> { ["name"] = 123 },
            Arabic);
        digits.Text.Should().Be("مرحبا 123");
        digits.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void ResolverUsesCatalogLocaleDirectionEvenWhenCultureIsOverridden()
    {
        var source = TestCatalogs.Create(
            "ar",
            "ar",
            ("greeting", "مرحبا {name}"));
        var resolver = new LocalizationResolver([source], ["ar"]);

        var result = resolver.Resolve(
            "greeting",
            new Dictionary<string, object?> { ["name"] = "Ada" },
            English);

        result.Text.Should().Be("مرحبا " + Fsi + "Ada" + Pdi);
        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void ListItemsAreIndividuallyIsolatedAndSanitized()
    {
        var result = MessageFormatter.Render(
            "{items, list, conjunction}",
            new Dictionary<string, object?> { ["items"] = new[] { "a", "ليلى", "c" } },
            English);

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        result.Text.Should().Be("a, " + Fsi + "ليلى" + Pdi + ", and c");
        result.Diagnostics.Should().BeEmpty();

        var malicious = MessageFormatter.Render(
            "{items, list, conjunction}",
            new Dictionary<string, object?> { ["items"] = new[] { Rlo + "evil", "ok" } },
            English);
        malicious.IsSuccess.Should().BeTrue();
        malicious.Text.Should().Be(Fsi + "\uFFFDevil" + Pdi + " and ok");
        malicious.Text.Should().NotContain(Rlo.ToString());

        var rtlList = MessageFormatter.Render(
            "{items, list, conjunction}",
            new Dictionary<string, object?> { ["items"] = new[] { "أ", "ب", "ج" } },
            Arabic);
        rtlList.Text.Should().Be("أ وب وج");
        rtlList.Diagnostics.Should().BeEmpty();

        var mixedRtlList = MessageFormatter.Render(
            "{items, list, conjunction}",
            new Dictionary<string, object?> { ["items"] = new[] { "أ", "b", "ج" } },
            Arabic);
        mixedRtlList.Text.Should().Be("أ و" + Fsi + "b" + Pdi + " وج");
    }

    [Fact]
    public void TrustedCultureFormattingPreservesLegitimateBidiMarks()
    {
        var date = new DateTime(2024, 12, 31);
        var arabicShortDate = date.ToString("d", Arabic);
        var rtlResult = MessageFormatter.Render(
            "{d, date, short}",
            new Dictionary<string, object?> { ["d"] = date },
            Arabic);

        rtlResult.IsSuccess.Should().BeTrue(TestCatalogs.Describe(rtlResult.Diagnostics));
        rtlResult.Text.Should().Be(arabicShortDate);
        rtlResult.Text.Should().NotContain("\uFFFD");

        var source = TestCatalogs.Create("en", "en", ("when", "{d, date, short}"));
        var resolver = new LocalizationResolver([source], ["en"]);
        var isolated = resolver.Resolve(
            "when",
            new Dictionary<string, object?> { ["d"] = date },
            Arabic);
        isolated.Text.Should().Be(Fsi + arabicShortDate + Pdi);
        isolated.Text.Should().NotContain("\uFFFD");
    }

    [Fact]
    public void FaListPatternKeepsCldrBidiMarksAndIsolatesLtrItems()
    {
        var persian = CultureInfo.GetCultureInfo("fa-IR");
        var result = MessageFormatter.Render(
            "{items, list, conjunction}",
            new Dictionary<string, object?> { ["items"] = new[] { "a", "b", "c" } },
            persian);

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        result.Text.Should().Contain(Rlm.ToString());
        result.Text.Should().NotContain("\uFFFD");
        result.Text.Should().Be(
            Fsi + "a" + Pdi + "،\u200F " + Fsi + "b" + Pdi + "، و " + Fsi + "c" + Pdi);
    }

    [Fact]
    public void OppositeDirectionListFormattingIsWrappedAsADirectionalBlock()
    {
        var source = TestCatalogs.Create(
            "ar",
            "ar",
            ("items", "قائمة: {items, list, conjunction}"));
        var resolver = new LocalizationResolver([source], ["ar"]);

        var result = resolver.Resolve(
            "items",
            new Dictionary<string, object?> { ["items"] = new[] { "a", "b" } },
            English);

        result.Text.Should().Be("قائمة: " + Lri + "a and b" + Pdi);
        result.Diagnostics.Should().BeEmpty();

        var sourceEnglish = TestCatalogs.Create("en", "en", ("items", "List: {items, list, conjunction}"));
        var resolverEnglish = new LocalizationResolver([sourceEnglish], ["en"]);
        var rtlList = resolverEnglish.Resolve(
            "items",
            new Dictionary<string, object?> { ["items"] = new[] { "a", "b" } },
            Arabic);
        rtlList.Text.Should().Be("List: " + Rli + Fsi + "a" + Pdi + " و" + Fsi + "b" + Pdi + Pdi);
        rtlList.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void SimplePlaceholderPreservesPlatformBidiMarksForTrustedBclValues()
    {
        var values = new object[]
        {
            new DateTime(2024, 12, 31, 13, 5, 9),
            new DateTimeOffset(2024, 12, 31, 13, 5, 9, TimeSpan.FromHours(3)),
            new DateOnly(2024, 12, 31),
            new TimeOnly(13, 5, 9),
        };

        foreach (var value in values)
        {
            var expected = ((IFormattable)value).ToString(null, Arabic);
            var result = MessageFormatter.Render(
                "التاريخ: {d}",
                new Dictionary<string, object?> { ["d"] = value },
                Arabic);

            result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
            result.Text.Should().Be("التاريخ: " + expected);
            result.Text.Should().NotContain("\uFFFD");
        }

        var dateOnly = new DateOnly(2024, 12, 31);
        var expectedDateOnly = ((IFormattable)dateOnly).ToString(null, Arabic);
        expectedDateOnly.Should().Contain(Rlm.ToString());

        var source = TestCatalogs.Create("en", "en", ("when", "Date: {d}"));
        var resolver = new LocalizationResolver([source], ["en"]);
        var isolated = resolver.Resolve(
            "when",
            new Dictionary<string, object?> { ["d"] = dateOnly },
            Arabic);
        isolated.Text.Should().Be("Date: " + Fsi + expectedDateOnly + Pdi);
        isolated.Text.Should().NotContain("\uFFFD");
    }

    [Fact]
    public void SimplePlaceholderPreservesBidiMarksForNegativeBigInteger()
    {
        var value = BigInteger.Parse("-123456789012345678901234567890", CultureInfo.InvariantCulture);
        var expected = ((IFormattable)value).ToString(null, Arabic);
        expected.Should().Contain(Alm.ToString());

        var result = MessageFormatter.Render(
            "القيمة: {value}",
            new Dictionary<string, object?> { ["value"] = value },
            Arabic);

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        result.Text.Should().Be("القيمة: " + expected);
        result.Text.Should().NotContain("\uFFFD");
        result.Text.Should().Contain(Alm.ToString());
    }

    [Theory]
    [InlineData("ar-SA", '\u061C')]
    [InlineData("fa-IR", '\u200E')]
    [InlineData("he-IL", '\u200E')]
    public void SimplePlaceholderPreservesBidiMarksForNonFiniteNumericSymbols(
        string cultureName,
        char expectedMark)
    {
        var culture = CultureInfo.GetCultureInfo(cultureName);
        var values = new object[]
        {
            double.NegativeInfinity,
            float.NegativeInfinity,
            Half.NegativeInfinity,
        };

        foreach (var value in values)
        {
            var expected = ((IFormattable)value).ToString(null, culture);
            expected.Should().Contain(expectedMark.ToString());

            var result = MessageFormatter.Render(
                "القيمة: {value}",
                new Dictionary<string, object?> { ["value"] = value },
                culture);

            result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
            result.Text.Should().Be("القيمة: " + expected);
            result.Text.Should().NotContain("\uFFFD");
            result.Text.Should().Contain(expectedMark.ToString());
        }
    }

    [Fact]
    public void TypedNumberStillRejectsNonFiniteValues()
    {
        var values = new object[]
        {
            double.NegativeInfinity,
            float.NegativeInfinity,
            Half.NegativeInfinity,
        };

        foreach (var value in values)
        {
            var result = MessageFormatter.Render(
                "{value, number, integer}",
                new Dictionary<string, object?> { ["value"] = value },
                Arabic);

            result.Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.ArgumentTypeMismatch
                && diagnostic.Argument == "value");
            result.Text.Should().Be(((IFormattable)value).ToString(null, Arabic));
        }
    }

    [Fact]
    public void SimplePlaceholderStillSanitizesUntrustedFormattableOutput()
    {
        var result = MessageFormatter.Render(
            "Hello {value}!",
            new Dictionary<string, object?> { ["value"] = new BidiInjectingFormattable() },
            English);

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        result.Text.Should().Be("Hello " + Fsi + "x\uFFFDy" + Pdi + "!");
        result.Text.Should().NotContain(Rlo.ToString());
    }

    [Fact]
    public void UnpairedSurrogatesAndArbitraryDataAreNotRejected()
    {
        var result = MessageFormatter.Render(
            "Hello, {name}!",
            new Dictionary<string, object?> { ["name"] = "bad\uD800data" },
            English);

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        result.Text.Should().Be("Hello, bad\uD800data!");
    }

    [Fact]
    public void BidiProtectionIsDeterministic()
    {
        var arguments = new Dictionary<string, object?>
        {
            ["name"] = "ليلى" + Rlo + "x",
            ["items"] = new[] { "a", "ب" },
        };

        var first = MessageFormatter.Render("{name}: {items, list, conjunction}", arguments, English);
        var second = MessageFormatter.Render("{name}: {items, list, conjunction}", arguments, English);
        var third = MessageFormatter.Render("{name}: {items, list, conjunction}", arguments, English);

        first.Text.Should().Be(second.Text);
        second.Text.Should().Be(third.Text);
        first.IsSuccess.Should().BeTrue(TestCatalogs.Describe(first.Diagnostics));
    }

    private sealed class BidiInjectingFormattable : IFormattable
    {
        public string ToString(string? format, IFormatProvider? formatProvider) => "x" + Rlo + "y";

        public override string ToString() => "x" + Rlo + "y";
    }
}
