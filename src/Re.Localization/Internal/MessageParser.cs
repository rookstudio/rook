using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Re.Localization;

internal static class MessageParser
{
    internal static bool TryParse(
        string message,
        LocalizationLimits limits,
        string? key,
        List<LocalizationDiagnostic> diagnostics,
        [NotNullWhen(true)] out MessageTemplate? template)
    {
        template = null;
        if (message is null)
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.InvalidMessage,
                "Message text must not be null.",
                Key: key));
            return false;
        }

        if (!ValidatePlainText(message, limits, key, diagnostics))
        {
            return false;
        }

        var parser = new Parser(message, limits, key, diagnostics);
        try
        {
            var nodes = parser.ParseRoot();
            template = new MessageTemplate(message, nodes, MessageSignature.Build(nodes));
            return true;
        }
        catch (MessageParseException)
        {
            return false;
        }
    }

    internal static bool ValidatePlainText(
        string message,
        LocalizationLimits limits,
        string? key,
        List<LocalizationDiagnostic> diagnostics)
    {
        if (message.Length > limits.MaxMessageLength)
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.MessageTooLong,
                $"Message length {message.Length} exceeds the limit of {limits.MaxMessageLength} characters.",
                Key: key));
            return false;
        }

        if (LocalizationRules.ContainsUnpairedSurrogate(message))
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.InvalidMessage,
                "Message contains an unpaired UTF-16 surrogate.",
                Key: key));
            return false;
        }

        foreach (var character in message)
        {
            if (character is '\n' or '\t')
            {
                continue;
            }

            if (char.IsControl(character) || character is '\u2028' or '\u2029')
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.InvalidMessage,
                    "Message contains a control character; only tab and line feed are allowed.",
                    Key: key));
                return false;
            }

            if (IsBidiControl(character))
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.InvalidMessage,
                    "Message contains a bidirectional control character.",
                    Key: key));
                return false;
            }

            if (character is '<' or '>')
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.InvalidMessage,
                    "Message contains '<' or '>'; catalog text is plain text, not HTML or markup.",
                    Key: key));
                return false;
            }
        }

        return true;
    }

    private static bool IsBidiControl(char character) => BidiSafety.IsBidiControl(character);

    private sealed class MessageParseException : Exception;

    private sealed class Parser(string text, LocalizationLimits limits, string? key, List<LocalizationDiagnostic> diagnostics)
    {
        private int _position;
        private int _argumentExpressions;

        internal IReadOnlyList<MessageNode> ParseRoot()
        {
            var nodes = ParseNodes(stopAtClosingBrace: false, depth: 0, inPlural: false);
            if (_position < text.Length)
            {
                Fail(LocalizationDiagnosticCode.MalformedMessage, "Unexpected closing brace.");
            }

            return nodes;
        }

        private List<MessageNode> ParseNodes(bool stopAtClosingBrace, int depth, bool inPlural)
        {
            var nodes = new List<MessageNode>();
            var buffer = new StringBuilder();
            while (_position < text.Length)
            {
                var character = text[_position];
                if (character == '}')
                {
                    if (stopAtClosingBrace)
                    {
                        Flush();
                        return nodes;
                    }

                    Fail(LocalizationDiagnosticCode.MalformedMessage, "Unexpected closing brace.");
                }

                if (character == '\'')
                {
                    if (_position + 1 < text.Length && text[_position + 1] == '\'')
                    {
                        buffer.Append('\'');
                        _position += 2;
                        continue;
                    }

                    if (_position + 1 < text.Length && IsQuoteTrigger(text[_position + 1], inPlural))
                    {
                        ParseQuotedLiteral(buffer);
                        continue;
                    }

                    buffer.Append('\'');
                    _position++;
                    continue;
                }

                if (character == '{')
                {
                    Flush();
                    nodes.Add(ParseArgument(depth, inPlural));
                    continue;
                }

                if (character == '#' && inPlural)
                {
                    Flush();
                    nodes.Add(PluralCountNode.Instance);
                    _position++;
                    continue;
                }

                buffer.Append(character);
                _position++;
            }

            Flush();
            return nodes;

            void Flush()
            {
                if (buffer.Length > 0)
                {
                    nodes.Add(new TextNode(buffer.ToString()));
                    buffer.Clear();
                }
            }
        }

        private MessageNode ParseArgument(int depth, bool inPlural)
        {
            _position++;
            _argumentExpressions++;
            if (_argumentExpressions > limits.MaxArgumentsPerMessage)
            {
                Fail(
                    LocalizationDiagnosticCode.TooManyArguments,
                    $"Message contains more than {limits.MaxArgumentsPerMessage} argument expressions.");
            }

            SkipSyntaxWhitespace();
            var name = ReadToken();
            if (!IsValidArgumentName(name))
            {
                Fail(
                    LocalizationDiagnosticCode.InvalidArgumentName,
                    $"'{name}' is not a valid argument name.",
                    name);
            }

            SkipSyntaxWhitespace();
            if (_position >= text.Length)
            {
                Fail(LocalizationDiagnosticCode.MalformedMessage, $"Argument '{name}' is not closed.");
            }

            if (text[_position] == '}')
            {
                _position++;
                return new ArgumentNode(name);
            }

            if (text[_position] != ',')
            {
                Fail(
                    LocalizationDiagnosticCode.MalformedMessage,
                    $"Expected ',' or '}}' after argument '{name}'.");
            }

            _position++;
            SkipSyntaxWhitespace();
            var type = ReadToken();
            if (type.Length == 0)
            {
                Fail(LocalizationDiagnosticCode.MalformedMessage, $"Argument '{name}' is missing a type.");
            }

            if (type is "plural" or "selectordinal" or "select")
            {
                SkipSyntaxWhitespace();
                if (_position >= text.Length || text[_position] != ',')
                {
                    Fail(
                        LocalizationDiagnosticCode.MalformedMessage,
                        $"Expected ',' after argument type '{type}'.");
                }

                _position++;
                return ParseBranches(
                    name,
                    isPluralLike: type is "plural" or "selectordinal",
                    isOrdinal: type == "selectordinal",
                    depth,
                    inPlural);
            }

            if (type == "number")
            {
                return ParseFormatArgument(name, ArgumentFormatKind.Number);
            }

            if (type == "date")
            {
                return ParseFormatArgument(name, ArgumentFormatKind.Date);
            }

            if (type == "time")
            {
                return ParseFormatArgument(name, ArgumentFormatKind.Time);
            }

            if (type == "list")
            {
                return ParseFormatArgument(name, ArgumentFormatKind.List);
            }

            Fail(
                LocalizationDiagnosticCode.UnsupportedArgumentType,
                $"Argument '{name}' uses unsupported ICU type '{type}'; supported types are 'plural', 'selectordinal', 'select', 'number', 'date', 'time' and 'list'.",
                name);
            return null!;
        }

        private MessageNode ParseFormatArgument(string name, ArgumentFormatKind kind)
        {
            SkipSyntaxWhitespace();
            if (_position >= text.Length)
            {
                Fail(LocalizationDiagnosticCode.MalformedMessage, $"Argument '{name}' is not closed.");
            }

            if (text[_position] == '}')
            {
                _position++;
                return new FormatNode(name, kind, FormatStyles.GetDefault(kind));
            }

            if (text[_position] != ',')
            {
                Fail(
                    LocalizationDiagnosticCode.MalformedMessage,
                    $"Expected ',' or '}}' after argument type for '{name}'.");
            }

            _position++;
            SkipSyntaxWhitespace();
            var style = ReadToken();
            if (style.Length == 0)
            {
                Fail(
                    LocalizationDiagnosticCode.MalformedMessage,
                    $"Formatting argument '{name}' is missing a style name.");
            }

            if (!FormatStyles.IsSupported(kind, style))
            {
                Fail(
                    LocalizationDiagnosticCode.UnsupportedArgumentStyle,
                    $"Style '{style}' is not supported for argument '{name}'; allowed named styles are {FormatStyles.DescribeAllowed(kind)}.",
                    name);
            }

            SkipSyntaxWhitespace();
            if (_position >= text.Length || text[_position] != '}')
            {
                Fail(
                    LocalizationDiagnosticCode.MalformedMessage,
                    $"Formatting argument '{name}' accepts only the single named style '{style}', not patterns, skeletons or markup.");
            }

            _position++;
            return new FormatNode(name, kind, style);
        }

        private MessageNode ParseBranches(
            string name,
            bool isPluralLike,
            bool isOrdinal,
            int depth,
            bool inPlural)
        {
            var exact = new Dictionary<long, IReadOnlyList<MessageNode>>();
            var keywords = new Dictionary<string, IReadOnlyList<MessageNode>>(StringComparer.Ordinal);
            var branches = new Dictionary<string, IReadOnlyList<MessageNode>>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var branchCount = 0;
            var hasOther = false;

            while (true)
            {
                SkipSyntaxWhitespace();
                if (_position >= text.Length)
                {
                    Fail(
                        LocalizationDiagnosticCode.MalformedMessage,
                        $"{(isPluralLike ? (isOrdinal ? "Selectordinal" : "Plural") : "Select")} expression for argument '{name}' is not closed.");
                }

                if (text[_position] == '}')
                {
                    _position++;
                    break;
                }

                var selector = ReadToken();
                if (selector.Length == 0)
                {
                    Fail(
                        LocalizationDiagnosticCode.MalformedMessage,
                        $"Missing branch selector in argument '{name}'.");
                }

                SkipSyntaxWhitespace();
                if (_position >= text.Length || text[_position] != '{')
                {
                    Fail(
                        LocalizationDiagnosticCode.MalformedMessage,
                        $"Expected '{{' before the '{selector}' branch body in argument '{name}'.");
                }

                _position++;
                branchCount++;
                if (branchCount > limits.MaxBranchesPerArgument)
                {
                    Fail(
                        LocalizationDiagnosticCode.TooManyBranches,
                        $"Argument '{name}' has more than {limits.MaxBranchesPerArgument} branches.");
                }

                var childDepth = depth + 1;
                if (childDepth > limits.MaxNestingDepth)
                {
                    Fail(
                        LocalizationDiagnosticCode.NestingTooDeep,
                        $"Message exceeds the nesting depth limit of {limits.MaxNestingDepth}.");
                }

                var body = ParseNodes(stopAtClosingBrace: true, childDepth, inPlural: inPlural || isPluralLike);
                if (_position >= text.Length || text[_position] != '}')
                {
                    Fail(
                        LocalizationDiagnosticCode.MalformedMessage,
                        $"Branch '{selector}' in argument '{name}' is not closed.");
                }

                _position++;

                if (isPluralLike)
                {
                    if (selector.StartsWith('='))
                    {
                        if (!TryParseExplicitPlural(selector, out var exactNumber))
                        {
                            Fail(
                                LocalizationDiagnosticCode.InvalidPluralOption,
                                $"{(isOrdinal ? "Selectordinal" : "Plural")} selector '{selector}' is not a valid '=N' form.",
                                name);
                        }

                        var normalized = "=" + exactNumber.ToString(CultureInfo.InvariantCulture);
                        if (!seen.Add(normalized))
                        {
                            Fail(
                                LocalizationDiagnosticCode.DuplicateBranch,
                                $"Argument '{name}' defines branch '{normalized}' more than once.",
                                name);
                        }

                        exact[exactNumber] = body;
                    }
                    else
                    {
                        if (!IsPluralKeyword(selector))
                        {
                            Fail(
                                LocalizationDiagnosticCode.InvalidPluralOption,
                                $"'{selector}' is not a supported {(isOrdinal ? "selectordinal" : "plural")} category.",
                                name);
                        }

                        if (!seen.Add(selector))
                        {
                            Fail(
                                LocalizationDiagnosticCode.DuplicateBranch,
                                $"Argument '{name}' defines branch '{selector}' more than once.",
                                name);
                        }

                        if (selector == "other")
                        {
                            hasOther = true;
                        }

                        keywords[selector] = body;
                    }
                }
                else
                {
                    if (!IsValidSelectSelector(selector))
                    {
                        Fail(
                            LocalizationDiagnosticCode.InvalidSelectOption,
                            $"'{selector}' is not a valid select option.",
                            name);
                    }

                    if (!seen.Add(selector))
                    {
                        Fail(
                            LocalizationDiagnosticCode.DuplicateBranch,
                            $"Argument '{name}' defines branch '{selector}' more than once.",
                            name);
                    }

                    if (selector == "other")
                    {
                        hasOther = true;
                    }

                    branches[selector] = body;
                }
            }

            if (!hasOther)
            {
                Fail(
                    LocalizationDiagnosticCode.MissingOtherBranch,
                    $"Argument '{name}' must define an 'other' branch.",
                    name);
            }

            return isPluralLike
                ? new PluralNode(name, isOrdinal, exact, keywords)
                : new SelectNode(name, branches);
        }

        private void ParseQuotedLiteral(StringBuilder buffer)
        {
            _position++;
            while (_position < text.Length)
            {
                var character = text[_position];
                if (character == '\'')
                {
                    if (_position + 1 < text.Length && text[_position + 1] == '\'')
                    {
                        buffer.Append('\'');
                        _position += 2;
                        continue;
                    }

                    _position++;
                    return;
                }

                buffer.Append(character);
                _position++;
            }

            Fail(LocalizationDiagnosticCode.MalformedMessage, "Quoted literal is not terminated.");
        }

        private string ReadToken()
        {
            var start = _position;
            while (_position < text.Length && !IsTokenDelimiter(text[_position]))
            {
                _position++;
            }

            return text[start.._position];
        }

        private void SkipSyntaxWhitespace()
        {
            while (_position < text.Length && text[_position] is ' ' or '\t' or '\n')
            {
                _position++;
            }
        }

        private bool IsValidArgumentName(string name)
        {
            if (name.Length is 0 || name.Length > limits.MaxArgumentNameLength)
            {
                return false;
            }

            if (!IsIdentifierStart(name[0]))
            {
                return false;
            }

            foreach (var character in name)
            {
                if (!IsIdentifierPart(character))
                {
                    return false;
                }
            }

            return true;
        }

        private bool IsValidSelectSelector(string selector)
        {
            if (selector.Length is 0 || selector.Length > limits.MaxArgumentNameLength)
            {
                return false;
            }

            if (!IsIdentifierStart(selector[0]))
            {
                return false;
            }

            foreach (var character in selector)
            {
                if (!IsIdentifierPart(character) && character != '-')
                {
                    return false;
                }
            }

            return true;
        }

        private void Fail(LocalizationDiagnosticCode code, string message, string? argument = null)
        {
            diagnostics.Add(new LocalizationDiagnostic(code, message, Key: key, Argument: argument));
            throw new MessageParseException();
        }

        private static bool IsQuoteTrigger(char character, bool inPlural) =>
            character is '{' or '}' || (inPlural && character == '#');

        private static bool IsTokenDelimiter(char character) =>
            character is ' ' or '\t' or '\n' or ',' or '{' or '}';

        private static bool IsIdentifierStart(char character) =>
            char.IsAsciiLetter(character) || character == '_';

        private static bool IsIdentifierPart(char character) =>
            char.IsAsciiLetterOrDigit(character) || character == '_';

        private static bool IsPluralKeyword(string selector) =>
            selector is "zero" or "one" or "two" or "few" or "many" or "other";

        private static bool TryParseExplicitPlural(string selector, out long value)
        {
            value = 0;
            if (selector.Length < 2 || selector[0] != '=')
            {
                return false;
            }

            var digits = selector.AsSpan(1);
            var start = 0;
            if (digits[0] == '-')
            {
                if (digits.Length == 1)
                {
                    return false;
                }

                start = 1;
            }

            for (var index = start; index < digits.Length; index++)
            {
                if (!char.IsAsciiDigit(digits[index]))
                {
                    return false;
                }
            }

            return long.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }
    }
}
