using FluentAssertions;

namespace Re.Localization.Tests;

public sealed class NeutralityTests
{
    [Fact]
    public void LocalizationLibraryReferencesOnlyBclAssemblies()
    {
        var references = typeof(LocalizationCatalog).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty)
            .ToArray();

        references.Should().NotBeEmpty();
        references.Should().OnlyContain(name =>
            name.StartsWith("System", StringComparison.Ordinal)
            || name == "netstandard"
            || name == "mscorlib");
        references.Should().NotContain(name =>
            name.StartsWith("Re.", StringComparison.Ordinal)
            || name.Contains("Rook", StringComparison.Ordinal));
    }

    [Fact]
    public void LocaleValidationRejectsMalformedTags()
    {
        LocalizationLocale.IsValid("en").Should().BeTrue();
        LocalizationLocale.IsValid("en-US").Should().BeTrue();
        LocalizationLocale.IsValid("zh-Hans-CN").Should().BeTrue();
        LocalizationLocale.IsValid("de-CH-1996").Should().BeTrue();
        LocalizationLocale.IsValid("en_US").Should().BeTrue();

        LocalizationLocale.IsValid("").Should().BeFalse();
        LocalizationLocale.IsValid("e").Should().BeFalse();
        LocalizationLocale.IsValid("en-").Should().BeFalse();
        LocalizationLocale.IsValid("en--US").Should().BeFalse();
        LocalizationLocale.IsValid("en US").Should().BeFalse();
        LocalizationLocale.IsValid("123").Should().BeFalse();
        LocalizationLocale.IsValid("en-US-US").Should().BeFalse();
        LocalizationLocale.IsValid("en-Latn-Latn").Should().BeFalse();

        LocalizationLocale.TryNormalize("en_us", out var normalized).Should().BeTrue();
        normalized.Should().Be("en-US");
        LocalizationLocale.TryNormalize("zh-hans-cn", out var chinese).Should().BeTrue();
        chinese.Should().Be("zh-Hans-CN");
    }
}
