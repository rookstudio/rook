using Re.Localization.Toolchain.Internal;

namespace Re.Localization.Toolchain;

/// <summary>Output forms supported by the catalog formatter. Canonical is the compact sorted JSON
/// used for hashing and signing; Pretty is the deterministic indented sorted JSON with LF line
/// endings and one trailing LF intended for human-edited files.</summary>
public enum CatalogFormat
{
    /// <summary>Compact sorted canonical JSON with no insignificant whitespace.</summary>
    Canonical,

    /// <summary>Indented sorted JSON with two-space indentation and one trailing LF.</summary>
    Pretty,
}

/// <summary>Deterministic catalog JSON codec and formatter. Both canonical and pretty input parse
/// through Re.Localization's strict catalog parser and produce the same content hash; output is
/// always sorted by key with fixed property order and deterministic escaping.</summary>
public static class CatalogFormatter
{
    /// <summary>Parses UTF-16 catalog JSON in canonical or pretty form.</summary>
    public static ToolchainResult<LocalizationCatalog> Parse(string json, ToolchainLimits? limits = null)
    {
        var effective = limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);
        var parsed = LocalizationCatalogJson.Parse(json, effective.EffectiveLocalization);
        MapCatalogDiagnostics(parsed.Diagnostics, diagnostics);
        if (!parsed.IsSuccess || diagnostics.HasDiagnostics)
        {
            return ToolchainResult<LocalizationCatalog>.Failure(diagnostics.ToList());
        }

        return ToolchainResult<LocalizationCatalog>.Success(parsed.Catalog!);
    }

    /// <summary>Parses UTF-8 catalog JSON in canonical or pretty form.</summary>
    public static ToolchainResult<LocalizationCatalog> ParseUtf8(
        ReadOnlyMemory<byte> utf8Json,
        ToolchainLimits? limits = null)
    {
        var effective = limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);
        var parsed = LocalizationCatalogJson.ParseUtf8(utf8Json, effective.EffectiveLocalization);
        MapCatalogDiagnostics(parsed.Diagnostics, diagnostics);
        if (!parsed.IsSuccess || diagnostics.HasDiagnostics)
        {
            return ToolchainResult<LocalizationCatalog>.Failure(diagnostics.ToList());
        }

        return ToolchainResult<LocalizationCatalog>.Success(parsed.Catalog!);
    }

    /// <summary>Formats a validated catalog as deterministic JSON text.</summary>
    public static string Format(LocalizationCatalog catalog, CatalogFormat format)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return format switch
        {
            CatalogFormat.Canonical => LocalizationCatalogJson.Serialize(catalog),
            CatalogFormat.Pretty => LocalizationCatalogJson.SerializePretty(catalog),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown catalog format."),
        };
    }

    /// <summary>Formats a validated catalog as deterministic UTF-8 JSON bytes.</summary>
    public static byte[] FormatUtf8(LocalizationCatalog catalog, CatalogFormat format)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return format switch
        {
            CatalogFormat.Canonical => LocalizationCatalogJson.SerializeUtf8(catalog),
            CatalogFormat.Pretty => LocalizationCatalogJson.SerializePrettyUtf8(catalog),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown catalog format."),
        };
    }

    /// <summary>Parses a canonical or pretty catalog and rewrites it in the requested format.
    /// Malformed input returns diagnostics and no output.</summary>
    public static ToolchainResult<byte[]> Reformat(
        ReadOnlyMemory<byte> input,
        CatalogFormat format,
        ToolchainLimits? limits = null)
    {
        var parsed = ParseUtf8(input, limits);
        if (!parsed.IsSuccess)
        {
            return ToolchainResult<byte[]>.Failure(parsed.Diagnostics);
        }

        return ToolchainResult<byte[]>.Success(FormatUtf8(parsed.Value!, format));
    }

    /// <summary>Writes a validated catalog in the requested deterministic format to a file,
    /// replacing any existing file content.</summary>
    public static void WriteFile(string path, LocalizationCatalog catalog, CatalogFormat format)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(catalog);
        File.WriteAllBytes(path, FormatUtf8(catalog, format));
    }

    internal static void MapCatalogDiagnostics(
        IReadOnlyList<LocalizationDiagnostic> source,
        DiagnosticBag diagnostics)
    {
        foreach (var diagnostic in source)
        {
            diagnostics.Add(new ToolchainDiagnostic(
                ToolchainDiagnosticCode.InvalidCatalog,
                diagnostic.Message,
                diagnostic.Key,
                diagnostic.Argument,
                diagnostic.Locale,
                diagnostic.Code));
        }
    }
}
