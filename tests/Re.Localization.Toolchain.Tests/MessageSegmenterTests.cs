using FluentAssertions;
using Re.Localization.Toolchain;

namespace Re.Localization.Toolchain.Tests;

public sealed class MessageSegmenterTests
{
    [Fact]
    public void SegmentsPlaceholdersAndQuotedLiterals()
    {
        var result = MessageSegmenter.Segment("It''s '{literal}' for {name}");

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        var layout = result.Value!;
        layout.Parts.Should().HaveCount(2);
        layout.Parts[0].Should().Be(new TextPart("It's {literal} for "));
        layout.Parts[1].Should().Be(new PlaceholderPart("name"));
        layout.Arguments.Should().ContainSingle();
        layout.Arguments[0].Name.Should().Be("name");
        layout.Arguments[0].Kinds.Should().Equal(MessageArgumentKind.Placeholder);
    }

    [Fact]
    public void SegmentsPluralExplicitAndKeywordBranchesDeterministically()
    {
        var result = MessageSegmenter.Segment(
            "{count, plural, other {# items} one {# item} =0 {No items}}");

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        var layout = result.Value!;
        var plural = layout.Parts.Should().ContainSingle().Which.Should().BeOfType<PluralPart>().Subject;
        plural.Name.Should().Be("count");
        plural.IsOrdinal.Should().BeFalse();
        plural.Branches.Select(branch => branch.Selector).Should().Equal("=0", "one", "other");
        plural.Branches[0].ExplicitValue.Should().Be(0);
        plural.Branches[1].ExplicitValue.Should().BeNull();
        plural.Branches[1].Body.Should().Equal(new PluralCountPart(), new TextPart(" item"));
        plural.Branches[2].Body.Should().Equal(new PluralCountPart(), new TextPart(" items"));

        var argument = layout.Arguments.Should().ContainSingle().Subject;
        argument.Name.Should().Be("count");
        argument.Kinds.Should().Equal(MessageArgumentKind.Plural);
        argument.ExplicitPluralBranches.Should().Equal(0L);
        argument.PluralCategories.Should().Equal("one", "other");
    }

    [Fact]
    public void SegmentsSelectWithNestedPluralAndSelectordinal()
    {
        var result = MessageSegmenter.Segment(
            "{role, select, admin {Admin {count, plural, one {# item} other {# items}}} other {{rank, selectordinal, =1 {first} one {#st} other {#th}}}}");

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        var layout = result.Value!;
        var select = layout.Parts.Should().ContainSingle().Which.Should().BeOfType<SelectPart>().Subject;
        select.Name.Should().Be("role");
        select.Branches.Select(branch => branch.Selector).Should().Equal("admin", "other");
        select.Branches[0].Body.Should().ContainSingle(part => part is PluralPart);
        select.Branches[1].Body.Should().ContainSingle(part => part is PluralPart);
        var ordinal = select.Branches[1].Body.OfType<PluralPart>().Single();
        ordinal.IsOrdinal.Should().BeTrue();
        ordinal.Branches.Select(branch => branch.Selector).Should().Equal("=1", "one", "other");

        layout.Arguments.Select(argument => argument.Name).Should().Equal("count", "rank", "role");
        var rank = layout.Arguments[1];
        rank.Kinds.Should().Equal(MessageArgumentKind.SelectOrdinal);
        rank.ExplicitOrdinalBranches.Should().Equal(1L);
        rank.OrdinalCategories.Should().Equal("one", "other");
        var role = layout.Arguments[2];
        role.Kinds.Should().Equal(MessageArgumentKind.Select);
        role.SelectOptions.Should().Equal("admin", "other");
    }

    [Fact]
    public void SegmentsFormattingArgumentsWithDefaultAndExplicitStyles()
    {
        var result = MessageSegmenter.Segment(
            "{a, number} {b, number, integer} {c, date, short} {d, time} {e, list, disjunction}");

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        var layout = result.Value!;
        layout.Parts.OfType<FormatPart>().Should().Equal(
            new FormatPart("a", MessageFormatKind.Number, "decimal"),
            new FormatPart("b", MessageFormatKind.Number, "integer"),
            new FormatPart("c", MessageFormatKind.Date, "short"),
            new FormatPart("d", MessageFormatKind.Time, "medium"),
            new FormatPart("e", MessageFormatKind.List, "disjunction"));
        layout.Arguments.Select(argument => argument.Kinds.Single()).Should().Equal(
            MessageArgumentKind.Number,
            MessageArgumentKind.Number,
            MessageArgumentKind.Date,
            MessageArgumentKind.Time,
            MessageArgumentKind.List);
    }

    [Theory]
    [InlineData("<b>Hello</b>")]
    [InlineData("Hello\u202Eworld")]
    [InlineData("{name")]
    [InlineData("{name, plural, one {x}}")]
    public void InvalidMessagesReturnDiagnosticsAndNoLayout(string message)
    {
        var result = MessageSegmenter.Segment(message);

        result.IsSuccess.Should().BeFalse();
        result.Value.Should().BeNull();
        result.Diagnostics.Should().NotBeEmpty();
        result.Diagnostics.Should().OnlyContain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidMessage
            && diagnostic.SourceCode != null);
    }

    [Fact]
    public void UnpairedSurrogateIsRejected()
    {
        var result = MessageSegmenter.Segment("Hello" + (char)0xD800);

        result.IsSuccess.Should().BeFalse();
        result.Value.Should().BeNull();
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidMessage
            && diagnostic.SourceCode == LocalizationDiagnosticCode.InvalidMessage);
    }
}
