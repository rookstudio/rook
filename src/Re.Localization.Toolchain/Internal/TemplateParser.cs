using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;

namespace Re.Localization.Toolchain.Internal;

internal sealed class TemplateParseException(string message) : Exception(message);

internal static class TemplateParser
{
    internal static IReadOnlyList<MessagePart> Parse(
        string template,
        LocalizationLimits limits)
    {
        var parser = new Parser(template, limits);
        return parser.ParseRoot();
    }

    internal static MessageLayout BuildLayout(IReadOnlyList<MessagePart> parts)
    {
        var arguments = new Dictionary<string, ArgumentBuilder>(StringComparer.Ordinal);
        Visit(parts);
        var result = new List<ArgumentRequirement>(arguments.Count);
        foreach (var pair in arguments.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            result.Add(pair.Value.Build(pair.Key));
        }

        return new MessageLayout(
            new ReadOnlyCollection<MessagePart>(parts.ToArray()),
            new ReadOnlyCollection<ArgumentRequirement>(result));

        void Visit(IReadOnlyList<MessagePart> nodes)
        {
            foreach (var part in nodes)
            {
                switch (part)
                {
                    case TextPart:
                        break;
                    case PluralCountPart:
                        break;
                    case PlaceholderPart placeholder:
                        Get(placeholder.Name).AddKind(MessageArgumentKind.Placeholder);
                        break;
                    case FormatPart format:
                        Get(format.Name).AddKind(format.Kind switch
                        {
                            MessageFormatKind.Number => MessageArgumentKind.Number,
                            MessageFormatKind.Date => MessageArgumentKind.Date,
                            MessageFormatKind.Time => MessageArgumentKind.Time,
                            MessageFormatKind.List => MessageArgumentKind.List,
                            _ => throw new ArgumentOutOfRangeException(nameof(parts), format.Kind, "Unknown format kind."),
                        });
                        break;
                    case PluralPart plural:
                        var pluralBuilder = Get(plural.Name);
                        pluralBuilder.AddKind(plural.IsOrdinal
                            ? MessageArgumentKind.SelectOrdinal
                            : MessageArgumentKind.Plural);
                        foreach (var branch in plural.Branches)
                        {
                            if (branch.ExplicitValue is { } explicitValue)
                            {
                                pluralBuilder.AddExplicit(plural.IsOrdinal, explicitValue);
                            }
                            else
                            {
                                pluralBuilder.AddCategory(plural.IsOrdinal, branch.Selector);
                            }

                            Visit(branch.Body);
                        }

                        break;
                    case SelectPart select:
                        var selectBuilder = Get(select.Name);
                        selectBuilder.AddKind(MessageArgumentKind.Select);
                        foreach (var branch in select.Branches)
                        {
                            selectBuilder.AddSelectOption(branch.Selector);
                            Visit(branch.Body);
                        }

                        break;
                    default:
                        throw new TemplateParseException("Unsupported message part.");
                }
            }
        }

        ArgumentBuilder Get(string name)
        {
            if (!arguments.TryGetValue(name, out var builder))
            {
                builder = new ArgumentBuilder();
                arguments.Add(name, builder);
            }

            return builder;
        }
    }

    private sealed class ArgumentBuilder
    {
        private bool _placeholder;
        private bool _plural;
        private bool _selectOrdinal;
        private bool _select;
        private bool _number;
        private bool _date;
        private bool _time;
        private bool _list;
        private readonly SortedSet<string> _selectOptions = new(StringComparer.Ordinal);
        private readonly SortedSet<long> _explicitPlural = [];
        private readonly SortedSet<long> _explicitOrdinal = [];
        private readonly HashSet<string> _pluralCategories = new(StringComparer.Ordinal);
        private readonly HashSet<string> _ordinalCategories = new(StringComparer.Ordinal);

        internal void AddKind(MessageArgumentKind kind)
        {
            switch (kind)
            {
                case MessageArgumentKind.Placeholder:
                    _placeholder = true;
                    break;
                case MessageArgumentKind.Plural:
                    _plural = true;
                    break;
                case MessageArgumentKind.SelectOrdinal:
                    _selectOrdinal = true;
                    break;
                case MessageArgumentKind.Select:
                    _select = true;
                    break;
                case MessageArgumentKind.Number:
                    _number = true;
                    break;
                case MessageArgumentKind.Date:
                    _date = true;
                    break;
                case MessageArgumentKind.Time:
                    _time = true;
                    break;
                case MessageArgumentKind.List:
                    _list = true;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown argument kind.");
            }
        }

        internal void AddSelectOption(string option) => _selectOptions.Add(option);

        internal void AddExplicit(bool ordinal, long value)
        {
            if (ordinal)
            {
                _explicitOrdinal.Add(value);
            }
            else
            {
                _explicitPlural.Add(value);
            }
        }

        internal void AddCategory(bool ordinal, string category)
        {
            if (ordinal)
            {
                _ordinalCategories.Add(category);
            }
            else
            {
                _pluralCategories.Add(category);
            }
        }

        internal ArgumentRequirement Build(string name)
        {
            var kinds = new List<MessageArgumentKind>(8);
            if (_placeholder)
            {
                kinds.Add(MessageArgumentKind.Placeholder);
            }

            if (_plural)
            {
                kinds.Add(MessageArgumentKind.Plural);
            }

            if (_selectOrdinal)
            {
                kinds.Add(MessageArgumentKind.SelectOrdinal);
            }

            if (_select)
            {
                kinds.Add(MessageArgumentKind.Select);
            }

            if (_number)
            {
                kinds.Add(MessageArgumentKind.Number);
            }

            if (_date)
            {
                kinds.Add(MessageArgumentKind.Date);
            }

            if (_time)
            {
                kinds.Add(MessageArgumentKind.Time);
            }

            if (_list)
            {
                kinds.Add(MessageArgumentKind.List);
            }

            return new ArgumentRequirement(
                name,
                new ReadOnlyCollection<MessageArgumentKind>(kinds.ToArray()),
                new ReadOnlyCollection<string>(_selectOptions.ToArray()),
                new ReadOnlyCollection<long>(_explicitPlural.ToArray()),
                new ReadOnlyCollection<long>(_explicitOrdinal.ToArray()),
                new ReadOnlyCollection<string>(OrderCategories(_pluralCategories)),
                new ReadOnlyCollection<string>(OrderCategories(_ordinalCategories)));
        }

        private static string[] OrderCategories(IReadOnlySet<string> categories)
        {
            var ordered = new List<string>(categories.Count);
            foreach (var category in new[] { "zero", "one", "two", "few", "many", "other" })
            {
                if (categories.Contains(category))
                {
                    ordered.Add(category);
                }
            }

            return [.. ordered];
        }
    }

    private sealed class Parser(string text, LocalizationLimits limits)
    {
        private int _position;
        private int _arguments;

        internal IReadOnlyList<MessagePart> ParseRoot()
        {
            var parts = ParseNodes(stopAtClosingBrace: false, depth: 0, inPlural: false);
            if (_position < text.Length)
            {
                throw new TemplateParseException("Unexpected trailing message syntax.");
            }

            return new ReadOnlyCollection<MessagePart>(parts.ToArray());
        }

        private List<MessagePart> ParseNodes(bool stopAtClosingBrace, int depth, bool inPlural)
        {
            var nodes = new List<MessagePart>();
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

                    throw new TemplateParseException("Unexpected closing brace.");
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
                    nodes.Add(new PluralCountPart());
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
                    nodes.Add(new TextPart(buffer.ToString()));
                    buffer.Clear();
                }
            }
        }

        private MessagePart ParseArgument(int depth, bool inPlural)
        {
            _position++;
            _arguments++;
            if (_arguments > limits.MaxArgumentsPerMessage)
            {
                throw new TemplateParseException("Message has too many argument expressions.");
            }

            SkipSyntaxWhitespace();
            var name = ReadToken();
            if (name.Length == 0)
            {
                throw new TemplateParseException("Argument name is empty.");
            }

            SkipSyntaxWhitespace();
            if (_position >= text.Length)
            {
                throw new TemplateParseException("Argument is not closed.");
            }

            if (text[_position] == '}')
            {
                _position++;
                return new PlaceholderPart(name);
            }

            if (text[_position] != ',')
            {
                throw new TemplateParseException("Expected ',' or '}' after argument name.");
            }

            _position++;
            SkipSyntaxWhitespace();
            var type = ReadToken();
            if (type is "plural" or "selectordinal" or "select")
            {
                SkipSyntaxWhitespace();
                if (_position >= text.Length || text[_position] != ',')
                {
                    throw new TemplateParseException("Expected ',' after argument type.");
                }

                _position++;
                return ParseBranches(
                    name,
                    isPluralLike: type is "plural" or "selectordinal",
                    isOrdinal: type == "selectordinal",
                    depth,
                    inPlural);
            }

            var formatKind = type switch
            {
                "number" => MessageFormatKind.Number,
                "date" => MessageFormatKind.Date,
                "time" => MessageFormatKind.Time,
                "list" => MessageFormatKind.List,
                _ => throw new TemplateParseException("Unsupported argument type."),
            };
            return ParseFormatArgument(name, formatKind);
        }

        private MessagePart ParseFormatArgument(string name, MessageFormatKind kind)
        {
            SkipSyntaxWhitespace();
            if (_position >= text.Length)
            {
                throw new TemplateParseException("Formatting argument is not closed.");
            }

            if (text[_position] == '}')
            {
                _position++;
                return new FormatPart(name, kind, DefaultStyle(kind));
            }

            if (text[_position] != ',')
            {
                throw new TemplateParseException("Expected ',' or '}' after formatting argument type.");
            }

            _position++;
            SkipSyntaxWhitespace();
            var style = ReadToken();
            if (style.Length == 0)
            {
                throw new TemplateParseException("Formatting argument is missing a style.");
            }

            SkipSyntaxWhitespace();
            if (_position >= text.Length || text[_position] != '}')
            {
                throw new TemplateParseException("Formatting argument is not closed.");
            }

            _position++;
            return new FormatPart(name, kind, style);
        }

        private MessagePart ParseBranches(
            string name,
            bool isPluralLike,
            bool isOrdinal,
            int depth,
            bool inPlural)
        {
            var explicitBranches = new SortedDictionary<long, IReadOnlyList<MessagePart>>();
            var keywordBranches = new Dictionary<string, IReadOnlyList<MessagePart>>(StringComparer.Ordinal);
            var selectBranches = new SortedDictionary<string, IReadOnlyList<MessagePart>>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var hasOther = false;
            var branchCount = 0;

            while (true)
            {
                SkipSyntaxWhitespace();
                if (_position >= text.Length)
                {
                    throw new TemplateParseException("Branch expression is not closed.");
                }

                if (text[_position] == '}')
                {
                    _position++;
                    break;
                }

                var selector = ReadToken();
                if (selector.Length == 0)
                {
                    throw new TemplateParseException("Branch selector is empty.");
                }

                SkipSyntaxWhitespace();
                if (_position >= text.Length || text[_position] != '{')
                {
                    throw new TemplateParseException("Expected '{' before branch body.");
                }

                _position++;
                branchCount++;
                if (branchCount > limits.MaxBranchesPerArgument)
                {
                    throw new TemplateParseException("Branch expression has too many branches.");
                }

                var childDepth = depth + 1;
                if (childDepth > limits.MaxNestingDepth)
                {
                    throw new TemplateParseException("Message exceeds the nesting depth limit.");
                }

                var body = ParseNodes(stopAtClosingBrace: true, childDepth, inPlural || isPluralLike);
                if (_position >= text.Length || text[_position] != '}')
                {
                    throw new TemplateParseException("Branch body is not closed.");
                }

                _position++;

                if (isPluralLike)
                {
                    if (selector.StartsWith('='))
                    {
                        if (!TryParseExplicitPlural(selector, out var value) || !seen.Add("=" + value.ToString(CultureInfo.InvariantCulture)))
                        {
                            throw new TemplateParseException("Invalid or duplicate explicit plural selector.");
                        }

                        explicitBranches.Add(value, new ReadOnlyCollection<MessagePart>(body.ToArray()));
                    }
                    else
                    {
                        if (!seen.Add(selector))
                        {
                            throw new TemplateParseException("Duplicate plural category selector.");
                        }

                        if (selector == "other")
                        {
                            hasOther = true;
                        }

                        keywordBranches.Add(selector, new ReadOnlyCollection<MessagePart>(body.ToArray()));
                    }
                }
                else
                {
                    if (!seen.Add(selector))
                    {
                        throw new TemplateParseException("Duplicate select option.");
                    }

                    if (selector == "other")
                    {
                        hasOther = true;
                    }

                    selectBranches.Add(selector, new ReadOnlyCollection<MessagePart>(body.ToArray()));
                }
            }

            if (!hasOther)
            {
                throw new TemplateParseException("Branch expression is missing the required 'other' branch.");
            }

            if (!isPluralLike)
            {
                var branches = new List<SelectBranch>(selectBranches.Count);
                foreach (var pair in selectBranches)
                {
                    branches.Add(new SelectBranch(pair.Key, pair.Value));
                }

                return new SelectPart(name, new ReadOnlyCollection<SelectBranch>(branches.ToArray()));
            }

            var pluralBranches = new List<PluralBranch>(explicitBranches.Count + keywordBranches.Count);
            foreach (var pair in explicitBranches)
            {
                pluralBranches.Add(new PluralBranch("=" + pair.Key.ToString(CultureInfo.InvariantCulture), pair.Key, pair.Value));
            }

            foreach (var category in new[] { "zero", "one", "two", "few", "many", "other" })
            {
                if (keywordBranches.TryGetValue(category, out var body))
                {
                    pluralBranches.Add(new PluralBranch(category, null, body));
                }
            }

            return new PluralPart(name, isOrdinal, new ReadOnlyCollection<PluralBranch>(pluralBranches.ToArray()));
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

            throw new TemplateParseException("Quoted literal is not terminated.");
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

        private static bool IsQuoteTrigger(char character, bool inPlural) =>
            character is '{' or '}' || (inPlural && character == '#');

        private static bool IsTokenDelimiter(char character) =>
            character is ' ' or '\t' or '\n' or ',' or '{' or '}';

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

        private static string DefaultStyle(MessageFormatKind kind) => kind switch
        {
            MessageFormatKind.Number => "decimal",
            MessageFormatKind.Date => "medium",
            MessageFormatKind.Time => "medium",
            MessageFormatKind.List => "conjunction",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown format kind."),
        };
    }
}
