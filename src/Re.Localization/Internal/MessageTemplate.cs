using System.Collections.ObjectModel;

namespace Re.Localization;

internal sealed class MessageTemplate
{
    internal MessageTemplate(string rawText, IReadOnlyList<MessageNode> nodes, MessageSignature signature)
    {
        RawText = rawText;
        Nodes = nodes;
        Signature = signature;
    }

    internal string RawText { get; }

    internal IReadOnlyList<MessageNode> Nodes { get; }

    internal MessageSignature Signature { get; }
}

internal abstract class MessageNode;

internal sealed class TextNode(string text) : MessageNode
{
    internal string Text { get; } = text;
}

internal sealed class ArgumentNode(string name) : MessageNode
{
    internal string Name { get; } = name;
}

internal sealed class PluralCountNode : MessageNode
{
    internal static PluralCountNode Instance { get; } = new();
}

internal sealed class PluralNode(
    string name,
    bool isOrdinal,
    IReadOnlyDictionary<long, IReadOnlyList<MessageNode>> exactBranches,
    IReadOnlyDictionary<string, IReadOnlyList<MessageNode>> keywordBranches) : MessageNode
{
    internal string Name { get; } = name;

    internal bool IsOrdinal { get; } = isOrdinal;

    internal IReadOnlyDictionary<long, IReadOnlyList<MessageNode>> ExactBranches { get; } = exactBranches;

    internal IReadOnlyDictionary<string, IReadOnlyList<MessageNode>> KeywordBranches { get; } = keywordBranches;

    internal IReadOnlyList<MessageNode> OtherBranch => KeywordBranches["other"];
}

internal enum ArgumentFormatKind
{
    Number,
    Date,
    Time,
    List,
}

internal sealed class FormatNode(string name, ArgumentFormatKind kind, string style) : MessageNode
{
    internal string Name { get; } = name;

    internal ArgumentFormatKind Kind { get; } = kind;

    internal string Style { get; } = style;
}

internal sealed class SelectNode(
    string name,
    IReadOnlyDictionary<string, IReadOnlyList<MessageNode>> branches) : MessageNode
{
    internal string Name { get; } = name;

    internal IReadOnlyDictionary<string, IReadOnlyList<MessageNode>> Branches { get; } = branches;

    internal IReadOnlyList<MessageNode> OtherBranch => Branches["other"];
}

internal sealed class ArgumentSignature
{
    internal bool HasSimple { get; init; }

    internal bool HasPlural { get; init; }

    internal bool HasSelectOrdinal { get; init; }

    internal bool HasSelect { get; init; }

    internal bool HasNumber { get; init; }

    internal bool HasDate { get; init; }

    internal bool HasTime { get; init; }

    internal bool HasList { get; init; }

    internal long[] ExplicitPluralSelectors { get; init; } = [];

    internal long[] ExplicitOrdinalSelectors { get; init; } = [];

    internal string[] SelectOptions { get; init; } = [];

    internal string[] NumberStyles { get; init; } = [];

    internal string[] DateStyles { get; init; } = [];

    internal string[] TimeStyles { get; init; } = [];

    internal string[] ListStyles { get; init; } = [];
}

internal sealed class MessageSignature
{
    private MessageSignature(IReadOnlyDictionary<string, ArgumentSignature> arguments)
    {
        Arguments = arguments;
    }

    internal IReadOnlyDictionary<string, ArgumentSignature> Arguments { get; }

    internal static MessageSignature Build(IReadOnlyList<MessageNode> nodes)
    {
        var builder = new Builder();
        builder.Visit(nodes);
        return builder.Build();
    }

    private sealed class Builder
    {
        private readonly Dictionary<string, ArgumentBuilder> _arguments = new(StringComparer.Ordinal);

        internal void Visit(IReadOnlyList<MessageNode> nodes)
        {
            foreach (var node in nodes)
            {
                switch (node)
                {
                    case ArgumentNode argument:
                        Get(argument.Name).HasSimple = true;
                        break;
                    case PluralNode plural:
                        var pluralBuilder = Get(plural.Name);
                        var selectors = plural.IsOrdinal
                            ? pluralBuilder.ExplicitOrdinalSelectors
                            : pluralBuilder.ExplicitSelectors;
                        if (plural.IsOrdinal)
                        {
                            pluralBuilder.HasSelectOrdinal = true;
                        }
                        else
                        {
                            pluralBuilder.HasPlural = true;
                        }

                        foreach (var selector in plural.ExactBranches.Keys)
                        {
                            selectors.Add(selector);
                        }

                        foreach (var branch in plural.ExactBranches.Values)
                        {
                            Visit(branch);
                        }

                        foreach (var branch in plural.KeywordBranches.Values)
                        {
                            Visit(branch);
                        }

                        break;
                    case SelectNode select:
                        var selectBuilder = Get(select.Name);
                        selectBuilder.HasSelect = true;
                        foreach (var pair in select.Branches)
                        {
                            selectBuilder.SelectOptions.Add(pair.Key);
                            Visit(pair.Value);
                        }

                        break;
                    case FormatNode format:
                        var formatBuilder = Get(format.Name);
                        switch (format.Kind)
                        {
                            case ArgumentFormatKind.Number:
                                formatBuilder.HasNumber = true;
                                formatBuilder.NumberStyles.Add(format.Style);
                                break;
                            case ArgumentFormatKind.Date:
                                formatBuilder.HasDate = true;
                                formatBuilder.DateStyles.Add(format.Style);
                                break;
                            case ArgumentFormatKind.Time:
                                formatBuilder.HasTime = true;
                                formatBuilder.TimeStyles.Add(format.Style);
                                break;
                            case ArgumentFormatKind.List:
                                formatBuilder.HasList = true;
                                formatBuilder.ListStyles.Add(format.Style);
                                break;
                        }

                        break;
                }
            }
        }

        internal MessageSignature Build()
        {
            var arguments = new SortedDictionary<string, ArgumentSignature>(StringComparer.Ordinal);
            foreach (var pair in _arguments)
            {
                arguments[pair.Key] = new ArgumentSignature
                {
                    HasSimple = pair.Value.HasSimple,
                    HasPlural = pair.Value.HasPlural,
                    HasSelectOrdinal = pair.Value.HasSelectOrdinal,
                    HasSelect = pair.Value.HasSelect,
                    HasNumber = pair.Value.HasNumber,
                    HasDate = pair.Value.HasDate,
                    HasTime = pair.Value.HasTime,
                    HasList = pair.Value.HasList,
                    ExplicitPluralSelectors = [.. pair.Value.ExplicitSelectors],
                    ExplicitOrdinalSelectors = [.. pair.Value.ExplicitOrdinalSelectors],
                    SelectOptions = [.. pair.Value.SelectOptions],
                    NumberStyles = [.. pair.Value.NumberStyles],
                    DateStyles = [.. pair.Value.DateStyles],
                    TimeStyles = [.. pair.Value.TimeStyles],
                    ListStyles = [.. pair.Value.ListStyles],
                };
            }

            return new MessageSignature(new ReadOnlyDictionary<string, ArgumentSignature>(arguments));
        }

        private ArgumentBuilder Get(string name)
        {
            if (!_arguments.TryGetValue(name, out var builder))
            {
                builder = new ArgumentBuilder();
                _arguments.Add(name, builder);
            }

            return builder;
        }
    }

    private sealed class ArgumentBuilder
    {
        internal bool HasSimple { get; set; }

        internal bool HasPlural { get; set; }

        internal bool HasSelectOrdinal { get; set; }

        internal bool HasSelect { get; set; }

        internal bool HasNumber { get; set; }

        internal bool HasDate { get; set; }

        internal bool HasTime { get; set; }

        internal bool HasList { get; set; }

        internal SortedSet<long> ExplicitSelectors { get; } = [];

        internal SortedSet<long> ExplicitOrdinalSelectors { get; } = [];

        internal SortedSet<string> SelectOptions { get; } = new(StringComparer.Ordinal);

        internal SortedSet<string> NumberStyles { get; } = new(StringComparer.Ordinal);

        internal SortedSet<string> DateStyles { get; } = new(StringComparer.Ordinal);

        internal SortedSet<string> TimeStyles { get; } = new(StringComparer.Ordinal);

        internal SortedSet<string> ListStyles { get; } = new(StringComparer.Ordinal);
    }
}
