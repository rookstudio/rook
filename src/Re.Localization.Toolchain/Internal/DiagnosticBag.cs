namespace Re.Localization.Toolchain.Internal;

internal sealed class DiagnosticBag
{
    internal const int MaxMessageLength = 512;
    internal const int MaxFieldLength = 256;
    private readonly List<ToolchainDiagnostic> _items = [];
    private readonly int _max;
    private bool _truncated;

    internal DiagnosticBag(int max)
    {
        _max = Math.Max(1, max);
    }

    internal int Count => _items.Count;

    internal bool HasDiagnostics => _truncated || _items.Count > 0;

    internal void Add(
        ToolchainDiagnosticCode code,
        string message,
        string? key = null,
        string? argument = null,
        string? locale = null,
        LocalizationDiagnosticCode? sourceCode = null)
    {
        Add(new ToolchainDiagnostic(code, message, key, argument, locale, sourceCode));
    }

    internal void Add(ToolchainDiagnostic? diagnostic)
    {
        if (_truncated)
        {
            return;
        }

        if (_items.Count >= _max)
        {
            MarkTruncated();
            return;
        }

        var bounded = diagnostic is null
            ? new ToolchainDiagnostic(
                ToolchainDiagnosticCode.InvalidCatalog,
                "A null diagnostic was omitted.")
            : Trim(diagnostic);
        _items.Add(bounded);
    }

    internal void AddRange(IEnumerable<ToolchainDiagnostic> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            Add(diagnostic);
            if (_truncated)
            {
                break;
            }
        }
    }

    internal IReadOnlyList<ToolchainDiagnostic> ToList()
    {
        if (_items.Count == 0)
        {
            return [];
        }

        return _items.ToArray();
    }

    internal static string BoundValue(string? value, int maxLength) =>
        BoundText(value, Math.Max(1, maxLength));

    private void MarkTruncated()
    {
        _truncated = true;
        var marker = new ToolchainDiagnostic(
            ToolchainDiagnosticCode.DiagnosticsTruncated,
            $"Diagnostics were truncated at the configured limit of {_max} entries.");
        _items[^1] = marker;
    }

    private static ToolchainDiagnostic Trim(ToolchainDiagnostic diagnostic) =>
        diagnostic with
        {
            Message = BoundText(diagnostic.Message, MaxMessageLength),
            Key = BoundOptional(diagnostic.Key, MaxFieldLength),
            Argument = BoundOptional(diagnostic.Argument, MaxFieldLength),
            Locale = BoundOptional(diagnostic.Locale, MaxFieldLength),
        };

    private static string? BoundOptional(string? value, int maxLength) =>
        value is null ? null : BoundText(value, maxLength);

    private static string BoundText(string? value, int maxLength)
    {
        if (value is null)
        {
            return string.Empty;
        }

        if (value.Length <= maxLength)
        {
            return value;
        }

        if (maxLength <= 3)
        {
            var rawLength = maxLength;
            if (rawLength > 0 && char.IsHighSurrogate(value[rawLength - 1]))
            {
                rawLength--;
            }

            return value[..rawLength];
        }

        var length = maxLength - 3;
        if (length > 0 && char.IsHighSurrogate(value[length - 1]))
        {
            length--;
        }

        return value[..length] + "...";
    }
}
