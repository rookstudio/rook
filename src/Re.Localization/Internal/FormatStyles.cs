namespace Re.Localization;

/// <summary>Strict named-style whitelist for typed formatting arguments. Catalog templates can
/// only select one of these names; arbitrary patterns, skeletons, code and markup are rejected.
/// Omitting a style selects the default named style.</summary>
internal static class FormatStyles
{
    internal const string NumberInteger = "integer";
    internal const string NumberDecimal = "decimal";
    internal const string NumberPercent = "percent";
    internal const string DateShort = "short";
    internal const string DateMedium = "medium";
    internal const string DateLong = "long";
    internal const string DateFull = "full";
    internal const string ListConjunction = "conjunction";
    internal const string ListDisjunction = "disjunction";

    internal static string GetDefault(ArgumentFormatKind kind) => kind switch
    {
        ArgumentFormatKind.Number => NumberDecimal,
        ArgumentFormatKind.Date => DateMedium,
        ArgumentFormatKind.Time => DateMedium,
        ArgumentFormatKind.List => ListConjunction,
        _ => NumberDecimal,
    };

    internal static bool IsSupported(ArgumentFormatKind kind, string style) => kind switch
    {
        ArgumentFormatKind.Number => style is NumberInteger or NumberDecimal or NumberPercent,
        ArgumentFormatKind.Date => style is DateShort or DateMedium or DateLong or DateFull,
        ArgumentFormatKind.Time => style is DateShort or DateMedium or DateLong or DateFull,
        ArgumentFormatKind.List => style is ListConjunction or ListDisjunction,
        _ => false,
    };

    internal static string DescribeAllowed(ArgumentFormatKind kind) => kind switch
    {
        ArgumentFormatKind.Number => "integer, decimal, percent",
        ArgumentFormatKind.Date => "short, medium, long, full",
        ArgumentFormatKind.Time => "short, medium, long, full",
        ArgumentFormatKind.List => "conjunction, disjunction",
        _ => string.Empty,
    };
}
