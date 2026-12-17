using FluentAssertions;

namespace Re.Localization.Tests;

internal static class TestCatalogs
{
    internal static LocalizationCatalog Create(
        string locale,
        IReadOnlyDictionary<string, string> messages,
        string sourceLocale = LocalizationLocale.DefaultSourceLocale,
        TranslationProvenance? provenance = null,
        LocalizationLimits? limits = null)
    {
        var result = LocalizationCatalog.Create(locale, messages, sourceLocale, provenance, limits);
        result.IsSuccess.Should().BeTrue(Describe(result.Diagnostics));
        return result.Catalog!;
    }

    internal static LocalizationCatalog Create(
        string locale,
        string sourceLocale,
        params (string Key, string Message)[] messages) =>
        Create(locale, ToDictionary(messages), sourceLocale);

    internal static Dictionary<string, string> ToDictionary(params (string Key, string Message)[] messages)
    {
        var dictionary = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, message) in messages)
        {
            dictionary.Add(key, message);
        }

        return dictionary;
    }

    internal static TranslationProvenance MachineProvenance(string? sourceHash) =>
        new(
            TranslationProvenanceKind.MachineProvisional,
            "offline-provider",
            "model-v1",
            "1.0.0",
            sourceHash);

    internal static TranslationProvenance HumanProvenance(string? sourceHash = null) =>
        new(TranslationProvenanceKind.Human, SourceHash: sourceHash);

    internal static string Describe(IReadOnlyList<LocalizationDiagnostic> diagnostics) =>
        string.Join("; ", diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));
}
