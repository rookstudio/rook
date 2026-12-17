using System.Globalization;
using System.Text;

namespace Re.Localization;

internal static class MessageRenderer
{
    internal static MessageFormatResult Render(
        MessageTemplate template,
        IReadOnlyDictionary<string, object?>? arguments,
        CultureInfo culture,
        string? pluralLocale = null)
    {
        var context = new RenderContext(arguments, culture, pluralLocale ?? culture.Name);
        var builder = new StringBuilder(template.RawText.Length);
        RenderNodes(template.Nodes, builder, context, pluralValue: null);
        return new MessageFormatResult(builder.ToString(), context.Diagnostics);
    }

    internal static MessageFormatResult Render(
        string templateText,
        IReadOnlyDictionary<string, object?>? arguments,
        CultureInfo culture,
        LocalizationLimits limits)
    {
        var diagnostics = new List<LocalizationDiagnostic>();
        if (!MessageParser.TryParse(templateText, limits, key: null, diagnostics, out var template))
        {
            return new MessageFormatResult(null, diagnostics);
        }

        return Render(template, arguments, culture);
    }

    private static void RenderNodes(
        IReadOnlyList<MessageNode> nodes,
        StringBuilder builder,
        RenderContext context,
        decimal? pluralValue)
    {
        foreach (var node in nodes)
        {
            switch (node)
            {
                case TextNode text:
                    builder.Append(text.Text);
                    break;
                case PluralCountNode:
                    if (pluralValue is { } count)
                    {
                        builder.Append(count.ToString(null, context.Culture));
                    }

                    break;
                case ArgumentNode argument:
                    RenderSimpleArgument(argument.Name, builder, context);
                    break;
                case PluralNode plural:
                    RenderPlural(plural, builder, context);
                    break;
                case SelectNode select:
                    RenderSelect(select, builder, context, pluralValue);
                    break;
            }
        }
    }

    private static void RenderSimpleArgument(string name, StringBuilder builder, RenderContext context)
    {
        if (!context.TryGetArgument(name, out var value))
        {
            context.ReportMissing(name);
            return;
        }

        builder.Append(FormatValue(value, context.Culture));
    }

    private static void RenderPlural(PluralNode plural, StringBuilder builder, RenderContext context)
    {
        if (!context.TryGetPluralValue(plural.Name, out var count))
        {
            RenderNodes(plural.OtherBranch, builder, context, pluralValue: null);
            return;
        }

        IReadOnlyList<MessageNode>? branch = null;
        if (count == decimal.Truncate(count) && count >= long.MinValue && count <= long.MaxValue)
        {
            if (plural.ExactBranches.TryGetValue((long)count, out var exactBranch))
            {
                branch = exactBranch;
            }
        }

        if (branch is null)
        {
            var category = PluralRules.Select(context.PluralLocale, count);
            if (!plural.KeywordBranches.TryGetValue(category, out branch))
            {
                branch = plural.OtherBranch;
            }
        }

        RenderNodes(branch, builder, context, count);
    }

    private static void RenderSelect(
        SelectNode select,
        StringBuilder builder,
        RenderContext context,
        decimal? pluralValue)
    {
        if (context.TryGetSelectValue(select.Name, out var value) && select.Branches.TryGetValue(value, out var branch))
        {
            RenderNodes(branch, builder, context, pluralValue);
            return;
        }

        RenderNodes(select.OtherBranch, builder, context, pluralValue);
    }

    private static string FormatValue(object value, CultureInfo culture) => value switch
    {
        string text => text,
        bool flag => flag ? "true" : "false",
        IFormattable formattable => formattable.ToString(null, culture) ?? string.Empty,
        _ => value.ToString() ?? string.Empty,
    };

    private sealed class RenderContext(IReadOnlyDictionary<string, object?>? arguments, CultureInfo culture, string pluralLocale)
    {
        private readonly List<LocalizationDiagnostic> _diagnostics = [];
        private readonly HashSet<string> _reported = new(StringComparer.Ordinal);

        internal CultureInfo Culture { get; } = culture;

        internal string PluralLocale { get; } = pluralLocale;

        internal IReadOnlyList<LocalizationDiagnostic> Diagnostics => _diagnostics;

        internal bool TryGetArgument(string name, out object value)
        {
            if (arguments is not null
                && arguments.TryGetValue(name, out var valueOrNull)
                && valueOrNull is not null)
            {
                value = valueOrNull;
                return true;
            }

            value = string.Empty;
            return false;
        }

        internal bool TryGetPluralValue(string name, out decimal value)
        {
            if (!TryGetArgument(name, out var argument))
            {
                ReportMissing(name);
                value = 0;
                return false;
            }

            if (TryConvertToDecimal(argument, out value))
            {
                return true;
            }

            ReportTypeMismatch(name, "a finite number is required for a plural argument");
            value = 0;
            return false;
        }

        internal bool TryGetSelectValue(string name, out string value)
        {
            if (!TryGetArgument(name, out var argument))
            {
                ReportMissing(name);
                value = string.Empty;
                return false;
            }

            switch (argument)
            {
                case string text:
                    value = text;
                    return true;
                case bool flag:
                    value = flag ? "true" : "false";
                    return true;
                default:
                    value = string.Empty;
                    ReportTypeMismatch(name, "a string or boolean is required for a select argument");
                    return false;
            }
        }

        internal void ReportMissing(string name)
        {
            if (_reported.Add("missing:" + name))
            {
                _diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.MissingArgument,
                    $"Argument '{name}' is required by the message but was not supplied.",
                    Argument: name));
            }
        }

        internal void ReportTypeMismatch(string name, string requirement)
        {
            if (_reported.Add("type:" + name))
            {
                _diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.ArgumentTypeMismatch,
                    $"Argument '{name}' has an unsupported value type: {requirement}.",
                    Argument: name));
            }
        }

        private static bool TryConvertToDecimal(object value, out decimal number)
        {
            switch (value)
            {
                case byte byteValue:
                    number = byteValue;
                    return true;
                case sbyte signedByteValue:
                    number = signedByteValue;
                    return true;
                case short shortValue:
                    number = shortValue;
                    return true;
                case ushort unsignedShortValue:
                    number = unsignedShortValue;
                    return true;
                case int intValue:
                    number = intValue;
                    return true;
                case uint unsignedIntValue:
                    number = unsignedIntValue;
                    return true;
                case long longValue:
                    number = longValue;
                    return true;
                case ulong unsignedLongValue:
                    number = unsignedLongValue;
                    return true;
                case decimal decimalValue:
                    number = decimalValue;
                    return true;
                case float floatValue when float.IsFinite(floatValue):
                    try
                    {
                        number = (decimal)floatValue;
                        return true;
                    }
                    catch (OverflowException)
                    {
                        break;
                    }

                case double doubleValue when double.IsFinite(doubleValue):
                    try
                    {
                        number = (decimal)doubleValue;
                        return true;
                    }
                    catch (OverflowException)
                    {
                        break;
                    }
            }

            number = 0;
            return false;
        }
    }
}
