namespace Re.Localization;

/// <summary>Result of creating or parsing a catalog. A failed result carries no catalog and at
/// least one diagnostic.</summary>
/// <param name="Catalog">The validated catalog, or <c>null</c> on failure.</param>
/// <param name="Diagnostics">All findings collected while validating the catalog data.</param>
public sealed record LocalizationCatalogResult(
    LocalizationCatalog? Catalog,
    IReadOnlyList<LocalizationDiagnostic> Diagnostics)
{
    /// <summary>True when a catalog was produced without diagnostics.</summary>
    public bool IsSuccess => Catalog is not null && Diagnostics.Count == 0;

    internal static LocalizationCatalogResult Success(LocalizationCatalog catalog) => new(catalog, []);

    internal static LocalizationCatalogResult Failure(IReadOnlyList<LocalizationDiagnostic> diagnostics) =>
        new(null, diagnostics);
}

/// <summary>Result of validating a key, message, catalog or translation overlay.</summary>
/// <param name="Diagnostics">All findings; empty when the input is valid.</param>
public sealed record LocalizationValidationResult(IReadOnlyList<LocalizationDiagnostic> Diagnostics)
{
    /// <summary>The shared successful result.</summary>
    public static LocalizationValidationResult Success { get; } = new([]);

    /// <summary>True when no diagnostics were reported.</summary>
    public bool IsValid => Diagnostics.Count == 0;

    internal static LocalizationValidationResult Failure(IReadOnlyList<LocalizationDiagnostic> diagnostics) =>
        new(diagnostics);
}

/// <summary>Result of rendering a message template. Malformed templates have no text; templates
/// that rendered with missing or mistyped arguments keep best-effort text and report
/// diagnostics.</summary>
/// <param name="Text">The rendered text, or <c>null</c> when the template could not be parsed.</param>
/// <param name="Diagnostics">All findings collected while parsing and rendering.</param>
public sealed record MessageFormatResult(string? Text, IReadOnlyList<LocalizationDiagnostic> Diagnostics)
{
    /// <summary>True when rendering produced text without diagnostics.</summary>
    public bool IsSuccess => Text is not null && Diagnostics.Count == 0;
}
