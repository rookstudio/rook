using FluentAssertions;
using Re.Localization.Toolchain;

namespace Re.Localization.Toolchain.Tests;

public sealed class NeutralityTests
{
    [Fact]
    public void ToolchainReferencesOnlyBclAndReLocalization()
    {
        var references = typeof(CatalogFormatter).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty)
            .ToArray();

        references.Should().NotBeEmpty();
        references.Should().Contain("Re.Localization");
        references.Should().OnlyContain(name =>
            name.StartsWith("System", StringComparison.Ordinal)
            || name == "netstandard"
            || name == "mscorlib"
            || name == "Re.Localization");
    }

    [Fact]
    public void RequiredPluralCategoriesCoverSupportedLocalesAndParentFallback()
    {
        PluralCategoryPolicy.CldrVersion.Should().Be("49.0.0");

        PluralCategoryPolicy.TryGetRequiredCategories("de-DE", ordinal: false, out var german).Should().BeTrue();
        german!.Should().Equal("one", "other");

        PluralCategoryPolicy.TryGetRequiredCategories("ru", ordinal: false, out var russian).Should().BeTrue();
        russian!.Should().Equal("one", "few", "many", "other");

        PluralCategoryPolicy.TryGetRequiredCategories("ru", ordinal: true, out var russianOrdinal).Should().BeTrue();
        russianOrdinal!.Should().Equal("other");

        PluralCategoryPolicy.TryGetRequiredCategories("en", ordinal: true, out var englishOrdinal).Should().BeTrue();
        englishOrdinal!.Should().Equal("one", "two", "few", "other");

        PluralCategoryPolicy.TryGetRequiredCategories("ja-JP", ordinal: false, out var japanese).Should().BeTrue();
        japanese!.Should().Equal("other");

        PluralCategoryPolicy.TryGetRequiredCategories("pt-PT", ordinal: false, out var portuguese).Should().BeTrue();
        portuguese!.Should().Equal("one", "many", "other");

        PluralCategoryPolicy.TryGetRequiredCategories("zz", ordinal: false, out var unknown).Should().BeFalse();
        unknown.Should().BeNull();
        PluralCategoryPolicy.TryGetRequiredCategories("ak", ordinal: false, out var akanCardinal).Should().BeTrue();
        akanCardinal!.Should().Equal("one", "other");
        PluralCategoryPolicy.TryGetRequiredCategories("ak", ordinal: true, out var akanOrdinal).Should().BeFalse();
        akanOrdinal.Should().BeNull();
    }
}
