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
    IReadOnlyDictionary<long, IReadOnlyList<MessageNode>> exactBranches,
    IReadOnlyDictionary<string, IReadOnlyList<MessageNode>> keywordBranches) : MessageNode
{
    internal string Name { get; } = name;

    internal IReadOnlyDictionary<long, IReadOnlyList<MessageNode>> ExactBranches { get; } = exactBranches;

    internal IReadOnlyDictionary<string, IReadOnlyList<MessageNode>> KeywordBranches { get; } = keywordBranches;

    internal IReadOnlyList<MessageNode> OtherBranch => KeywordBranches["other"];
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

    internal bool HasSelect { get; init; }

    internal long[] ExplicitPluralSelectors { get; init; } = [];

    internal string[] SelectOptions { get; init; } = [];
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
                        pluralBuilder.HasPlural = true;
                        foreach (var selector in plural.ExactBranches.Keys)
                        {
                            pluralBuilder.ExplicitSelectors.Add(selector);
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
                    HasSelect = pair.Value.HasSelect,
                    ExplicitPluralSelectors = [.. pair.Value.ExplicitSelectors],
                    SelectOptions = [.. pair.Value.SelectOptions],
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

        internal bool HasSelect { get; set; }

        internal SortedSet<long> ExplicitSelectors { get; } = [];

        internal SortedSet<string> SelectOptions { get; } = new(StringComparer.Ordinal);
    }
}
