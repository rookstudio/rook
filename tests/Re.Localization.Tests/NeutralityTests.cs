using System.Runtime.CompilerServices;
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

    [Fact]
    public void LocalizationSourcesAreAotSafeAndUseNoReflectionOrDynamicSerialization()
    {
        var sourceRoot = FindLibrarySourceRoot();
        Directory.Exists(sourceRoot).Should().BeTrue($"library source root '{sourceRoot}' must exist");

        var files = Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(sourceRoot, path))
            .ToList();
        files.Should().NotBeEmpty();

        var forbidden = new[]
        {
            "System.Reflection",
            "System.Linq.Expressions",
            "JsonSerializer",
            "JsonSerializerOptions",
            "Activator.",
            ".GetProperties(",
            ".GetMethods(",
            ".GetCustomAttributes",
            ".MakeGenericType(",
            ".MakeGenericMethod(",
            "DynamicMethod",
            "Assembly.Load",
            "Type.GetType(",
        };

        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (var token in forbidden)
            {
                text.Should().NotContain(
                    token,
                    $"AOT-safe localization source '{Path.GetRelativePath(sourceRoot, file)}' must not use reflection/dynamic serialization");
            }
        }

        var project = File.ReadAllText(Path.Combine(sourceRoot, "Re.Localization.csproj"));
        project.Should().Contain("<IsAotCompatible>true</IsAotCompatible>");
    }

    private static string FindLibrarySourceRoot([CallerFilePath] string testSourcePath = "")
    {
        var testDirectory = Path.GetDirectoryName(testSourcePath)!;
        return Path.GetFullPath(Path.Combine(testDirectory, "..", "..", "src", "Re.Localization"));
    }

    private static bool IsBuildOutput(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
        return segments.Contains("bin", StringComparer.Ordinal)
            || segments.Contains("obj", StringComparer.Ordinal);
    }
}
