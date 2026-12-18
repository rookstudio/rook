using System.Globalization;
using System.Text;

namespace Re.Localization;

internal static class MessageRenderer
{
    internal static MessageFormatResult Render(
        MessageTemplate template,
        IReadOnlyDictionary<string, object?>? arguments,
        CultureInfo culture,
        string? pluralLocale = null,
        LocalizationLimits? limits = null)
    {
        var effectivePluralLocale = pluralLocale ?? culture.Name;
        var messageRightToLeft = pluralLocale is null
            ? culture.TextInfo.IsRightToLeft
            : BidiSafety.IsRightToLeftLocale(pluralLocale);
        var context = new RenderContext(
            arguments,
            culture,
            effectivePluralLocale,
            messageRightToLeft,
            limits ?? LocalizationLimits.Default);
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

        return Render(template, arguments, culture, pluralLocale: null, limits);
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
                case FormatNode format:
                    RenderFormat(format, builder, context);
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

        builder.Append(FormatAndProtectValue(value, context));
    }

    private static string FormatAndProtectValue(object value, RenderContext context)
    {
        var formatted = FormatValue(value, context.Culture);
        return IsTrustedBclFormattedValue(value)
            ? BidiSafety.ProtectFormatted(formatted, context.MessageRightToLeft)
            : BidiSafety.Protect(formatted, context.MessageRightToLeft);
    }

    private static bool IsTrustedBclFormattedValue(object value) =>
        CultureFormatting.IsSupportedNumber(value)
        || value is float or double or Half or bool or DateTime or DateTimeOffset or DateOnly or TimeOnly or Guid or TimeSpan;

    private static void RenderPlural(PluralNode plural, StringBuilder builder, RenderContext context)
    {
        if (!context.TryGetPluralValue(plural.Name, plural.IsOrdinal, out var count))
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
            var category = context.SelectPluralCategory(count, plural.IsOrdinal);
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

    private static void RenderFormat(FormatNode format, StringBuilder builder, RenderContext context)
    {
        if (!context.TryGetArgument(format.Name, out var value))
        {
            context.ReportMissing(format.Name);
            return;
        }

        switch (format.Kind)
        {
            case ArgumentFormatKind.Number:
                if (CultureFormatting.TryFormatNumber(format.Style, value, context.Culture, out var numberText))
                {
                    builder.Append(BidiSafety.ProtectFormatted(numberText, context.MessageRightToLeft));
                }
                else
                {
                    context.ReportTypeMismatch(
                        format.Name,
                        $"a finite number is required for a '{format.Style}' number argument");
                    builder.Append(FormatAndProtectValue(value, context));
                }

                break;
            case ArgumentFormatKind.Date:
                if (CultureFormatting.TryFormatDate(format.Style, value, context.Culture, out var dateText))
                {
                    builder.Append(BidiSafety.ProtectFormatted(dateText, context.MessageRightToLeft));
                }
                else
                {
                    context.ReportTypeMismatch(
                        format.Name,
                        $"a date value is required for a '{format.Style}' date argument");
                    builder.Append(FormatAndProtectValue(value, context));
                }

                break;
            case ArgumentFormatKind.Time:
                if (CultureFormatting.TryFormatTime(format.Style, value, context.Culture, out var timeText))
                {
                    builder.Append(BidiSafety.ProtectFormatted(timeText, context.MessageRightToLeft));
                }
                else
                {
                    context.ReportTypeMismatch(
                        format.Name,
                        $"a time value is required for a '{format.Style}' time argument");
                    builder.Append(FormatAndProtectValue(value, context));
                }

                break;
            case ArgumentFormatKind.List:
                RenderList(format, value, builder, context);
                break;
        }
    }

    private static void RenderList(
        FormatNode format,
        object value,
        StringBuilder builder,
        RenderContext context)
    {
        if (value is not IEnumerable<string> sequence)
        {
            context.ReportTypeMismatch(
                format.Name,
                "an enumerable of strings is required for a list argument");
            builder.Append(FormatAndProtectValue(value, context));
            return;
        }

        var maximum = Math.Max(0, context.Limits.MaxListItems);
        var items = new List<string>();
        var hadNullItem = false;
        var exceeded = false;
        foreach (var item in sequence)
        {
            if (items.Count >= maximum)
            {
                exceeded = true;
                break;
            }

            if (item is null)
            {
                hadNullItem = true;
                items.Add(string.Empty);
            }
            else
            {
                items.Add(item);
            }
        }

        if (exceeded)
        {
            context.ReportTooManyListItems(format.Name, maximum);
        }

        if (hadNullItem)
        {
            context.ReportTypeMismatch(format.Name, "list items must be non-null strings");
        }

        var listRightToLeft = context.Culture.TextInfo.IsRightToLeft;
        var protectedItems = new string[items.Count];
        for (var index = 0; index < items.Count; index++)
        {
            protectedItems[index] = BidiSafety.Protect(items[index], listRightToLeft);
        }

        var listLocale = context.Culture.Name;
        if (!ListFormatting.TryGetPatterns(
                listLocale,
                format.Style == FormatStyles.ListDisjunction,
                out var patterns))
        {
            context.ReportUnsupportedLocale(listLocale, "list");
            patterns = ListFormatting.CreateSeparatorFallback(context.Culture.TextInfo.ListSeparator);
        }

        var text = ListFormatting.Format(protectedItems, patterns);
        if (listRightToLeft != context.MessageRightToLeft)
        {
            text = BidiSafety.Isolate(text, listRightToLeft);
        }

        builder.Append(text);
    }

    private static string FormatValue(object value, CultureInfo culture) => value switch
    {
        string text => text,
        bool flag => flag ? "true" : "false",
        IFormattable formattable => formattable.ToString(null, culture) ?? string.Empty,
        _ => value.ToString() ?? string.Empty,
    };

    private sealed class RenderContext(
        IReadOnlyDictionary<string, object?>? arguments,
        CultureInfo culture,
        string pluralLocale,
        bool messageRightToLeft,
        LocalizationLimits limits)
    {
        private readonly List<LocalizationDiagnostic> _diagnostics = [];
        private readonly HashSet<string> _reported = new(StringComparer.Ordinal);

        internal CultureInfo Culture { get; } = culture;

        internal string PluralLocale { get; } = pluralLocale;

        internal bool MessageRightToLeft { get; } = messageRightToLeft;

        internal LocalizationLimits Limits { get; } = limits;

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

        internal string SelectPluralCategory(decimal value, bool ordinal)
        {
            if (!PluralRules.TrySelect(PluralLocale, value, ordinal, out var category))
            {
                ReportUnsupportedLocale(PluralLocale, ordinal ? "ordinal plural" : "cardinal plural");
                return "other";
            }

            return category;
        }

        internal bool TryGetPluralValue(string name, bool ordinal, out decimal value)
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

            ReportTypeMismatch(
                name,
                $"a finite number is required for a {(ordinal ? "selectordinal" : "plural")} argument");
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

        internal void ReportTooManyListItems(string name, int maximum)
        {
            if (_reported.Add("list:" + name))
            {
                _diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.TooManyListItems,
                    $"Argument '{name}' has more than {maximum} list items; only the first {maximum} were rendered.",
                    Argument: name));
            }
        }

        internal void ReportUnsupportedLocale(string locale, string operation)
        {
            var key = "locale:" + operation + ":" + locale;
            if (_reported.Add(key))
            {
                _diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.UnsupportedLocale,
                    $"Locale '{locale}' has no bundled CLDR {operation} data; using a safe fallback.",
                    Locale: locale));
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
