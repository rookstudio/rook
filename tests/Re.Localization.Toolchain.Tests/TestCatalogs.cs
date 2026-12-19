using FluentAssertions;
using Re.Localization;
using Re.Localization.Toolchain;

namespace Re.Localization.Toolchain.Tests;

internal static class TestCatalogs
{
    internal static LocalizationCatalog Create(
        string locale,
        string sourceLocale,
        TranslationProvenance? provenance,
        params (string Key, string Message)[] messages)
    {
        var dictionary = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, message) in messages)
        {
            dictionary.Add(key, message);
        }

        var result = LocalizationCatalog.Create(locale, dictionary, sourceLocale, provenance);
        result.IsSuccess.Should().BeTrue(Describe(result.Diagnostics));
        return result.Catalog!;
    }

    internal static LocalizationCatalog Source(params (string Key, string Message)[] messages) =>
        Create("en", "en", null, messages);

    internal static TranslationProvenance MachineProvenance(
        string sourceHash,
        TranslationProvenanceKind kind = TranslationProvenanceKind.MachineProvisional,
        string provider = "test-provider",
        string model = "test-model",
        string version = "1.0.0") =>
        new(kind, provider, model, version, sourceHash);

    internal static TranslationProvenance HumanProvenance(string? sourceHash = null) =>
        new(TranslationProvenanceKind.Human, SourceHash: sourceHash);

    internal static string Describe(IReadOnlyList<LocalizationDiagnostic> diagnostics) =>
        string.Join("; ", diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));

    internal static string Describe(IReadOnlyList<ToolchainDiagnostic> diagnostics) =>
        string.Join("; ", diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));

    internal static byte[] ReadFixture(string fileName) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", fileName));

    internal static LocalizationCatalog LoadFixture(string fileName)
    {
        var result = CatalogFormatter.ParseUtf8(ReadFixture(fileName));
        result.IsSuccess.Should().BeTrue(Describe(result.Diagnostics));
        return result.Value!;
    }
}
