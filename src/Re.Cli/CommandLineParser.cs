using Re.Contracts.Commands;

namespace Re.Cli;

/// <summary>The declarative command-line parser. A thin tokenizer over
/// <see cref="CommandDeclaration"/>s — Spectre.Console.Cli cannot register dynamic commands, so
/// the parser splits argv itself against the declarations. A concrete collaborator of
/// <see cref="CliApp"/>, not an interface seam. Verbs map to the last id segment word-wise; a bare
/// family word picks the command whose verb is the shortest extension (e.g. <c>game</c> →
/// <c>game.show</c>, <c>game select</c> → <c>game.select</c>).</summary>
public sealed class CommandLineParser
{
    /// <summary>Parses <paramref name="args"/> against <paramref name="commands"/> into a
    /// <see cref="ParseResult"/>.</summary>
    public Task<ParseResult> ParseAsync(string[] args, IReadOnlyList<CommandDeclaration> commands, CancellationToken ct)
    {
        var verbs = commands.ToDictionary(c => c, VerbWords);
        var filtered = FilterGlobalFlags(args);
        if (filtered.Length == 0)
            return Task.FromResult<ParseResult>(new ParseResult.Error("no command specified."));

        if (!TryResolveVerb(filtered, verbs, out var command, out var verbLength))
            return Task.FromResult<ParseResult>(new ParseResult.Error(
                $"unknown command '{filtered[0]}'."));

        var remaining = filtered.Skip(verbLength).ToArray();
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var resolved = command!;
        var positionals = resolved.Params
            .Where(p => p.Kind == ParamKind.Argument)
            .OrderBy(p => p.Position)
            .ToList();
        var positionalIndex = 0;
        var endOfOptions = false;

        for (var i = 0; i < remaining.Length; i++)
        {
            var token = remaining[i];
            if (!endOfOptions && token == "--")
            {
                endOfOptions = true;
                continue;
            }

            if (!endOfOptions && token.StartsWith("-", StringComparison.Ordinal) && token.Length > 1)
            {
                var optionError = BindOption(resolved, token, remaining, ref i, values);
                if (optionError is not null)
                    return Task.FromResult<ParseResult>(new ParseResult.Error(optionError));
                continue;
            }

            if (positionalIndex >= positionals.Count)
                return Task.FromResult<ParseResult>(new ParseResult.Error(
                    $"unexpected argument '{token}' for command '{resolved.Id.Value}'."));

            var parameter = positionals[positionalIndex++];
            var (value, valueError) = ParseValue(token, parameter);
            if (valueError is not null)
                return Task.FromResult<ParseResult>(new ParseResult.Error(valueError));
            values[parameter.Name] = value;
        }

        foreach (var parameter in resolved.Params.Where(p => p.Required && !values.ContainsKey(p.Name)))
            return Task.FromResult<ParseResult>(new ParseResult.Error(
                $"missing required {(parameter.Kind == ParamKind.Argument ? "argument" : "option")} " +
                $"'{(parameter.Kind == ParamKind.Argument ? parameter.Name : parameter.LongName)}' for command '{resolved.Id.Value}'."));

        return Task.FromResult<ParseResult>(new ParseResult.Ok(resolved.Id, values));
    }

    private static string? BindOption(
        CommandDeclaration command, string token, string[] remaining, ref int i,
        Dictionary<string, object?> values)
    {
        var (longName, attachedValue) = SplitOption(token);
        var parameter = MatchOptionParameter(command, longName);
        if (parameter is null)
            return $"unknown option '{token.TrimStart('-')}' for command '{command.Id.Value}'.";

        if (parameter.Kind == ParamKind.Flag)
        {
            if (attachedValue is not null)
                return $"flag '{token.TrimStart('-')}' for command '{command.Id.Value}' does not take a value.";
            values[parameter.Name] = true;
            return null;
        }

        var raw = attachedValue;
        if (raw is null)
        {
            if (i + 1 >= remaining.Length)
                return $"option '{token.TrimStart('-')}' for command '{command.Id.Value}' requires a value.";
            raw = remaining[++i];
        }

        var (value, valueError) = ParseValue(raw, parameter);
        if (valueError is not null)
            return valueError;
        values[parameter.Name] = value;
        return null;
    }

    private static ParamDeclaration? MatchOptionParameter(CommandDeclaration command, string longName)
    {
        foreach (var parameter in command.Params.Where(p => p.Kind is ParamKind.Option or ParamKind.Flag))
        {
            if (Trim(parameter.LongName) == longName || Trim(parameter.ShortName) == longName)
                return parameter;
        }

        return null;
    }

    private static string Trim(string? name) => name?.TrimStart('-') ?? string.Empty;

    private static (string LongName, string? Attached) SplitOption(string token)
    {
        var dash = token.TrimStart('-');
        var eq = dash.IndexOf('=');
        return eq >= 0
            ? (dash[..eq], dash[(eq + 1)..])
            : (dash, null);
    }

    private static (object? Value, string? Error) ParseValue(string raw, ParamDeclaration parameter)
        => parameter.WireType switch
        {
            WireType.String => (raw, null),
            WireType.Int32 => int.TryParse(raw, out var n) ? (n, null) : (null, $"value '{raw}' is not a valid integer."),
            WireType.Boolean => bool.TryParse(raw, out var b) ? (b, null) : (null, $"value '{raw}' is not a valid boolean."),
            WireType.Guid => Guid.TryParse(raw, out var g) ? (g, null) : (null, $"value '{raw}' is not a valid GUID."),
            WireType.Enum => (raw, null), // validated against the enum at input construction
            WireType.Id when parameter.IdTypeName is { } idTypeName
                => Type.GetType(idTypeName, throwOnError: false) is { } idType && HasSingleStringCtor(idType)
                    ? (raw, null)
                    : (null, $"value '{raw}' cannot be bound to id-type."),
            _ => (null, $"value '{raw}' cannot be bound."),
        };

    private static bool HasSingleStringCtor(Type type)
        => type.GetConstructors().Length == 1
            && type.GetConstructor(new[] { typeof(string) }) is not null;

    /// <summary>The CLI-global flag vocabulary (<c>--json</c>, <c>--game &lt;id&gt;</c>,
    /// <c>--help</c>/<c>-h</c>) is consumed by <see cref="CliApp"/> before parsing; the parser
    /// tolerates it anyway so it can be unit-tested against raw argv.</summary>
    private static string[] FilterGlobalFlags(string[] args)
    {
        var filtered = new List<string>(args.Length);
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--json" or "--help" or "-h":
                    break;
                case "--game":
                    i++; // the flag's value is global too
                    break;
                default:
                    filtered.Add(args[i]);
                    break;
            }
        }

        return filtered.ToArray();
    }

    private static bool TryResolveVerb(
        string[] args, IReadOnlyDictionary<CommandDeclaration, string[]> verbs,
        out CommandDeclaration? command, out int verbLength)
    {
        command = null;
        verbLength = 0;

        for (var n = args.Length; n >= 1; n--)
        {
            var words = args[..n].ToArray();
            var joined = string.Join('.', words);

            var exact = verbs.Keys.FirstOrDefault(
                c => joined == c.Id.Value
                     || joined == TailId(c.Id.Value)
                     || verbs[c].SequenceEqual(words, StringComparer.Ordinal));
            if (exact is not null)
            {
                command = exact;
                verbLength = n;
                return true;
            }

            var prefixes = verbs.Where(kv => IsWordPrefix(words, kv.Value)).Select(kv => kv.Key).ToList();
            if (prefixes.Count == 1)
            {
                command = prefixes[0];
                verbLength = n;
                return true;
            }

            if (prefixes.Count > 1)
            {
                // Ambiguous family word (e.g. bare "game"): prefer the shortest verb, then the
                // shortest trailing word ("show" over "select"), then alphabetical.
                command = prefixes
                    .OrderBy(c => verbs[c].Length)
                    .ThenBy(c => Trailing(verbs[c], words.Length).Length)
                    .ThenBy(c => Trailing(verbs[c], words.Length))
                    .First();
                verbLength = n;
                return true;
            }
        }

        return false;
    }

    private static string Trailing(string[] verb, int prefixLength)
        => string.Join('.', verb.Skip(prefixLength));

    private static bool IsWordPrefix(string[] prefix, string[] verb)
        => verb.Length > prefix.Length
            && verb.Take(prefix.Length).SequenceEqual(prefix, StringComparer.Ordinal);

    /// <summary>The id's verb: the part after the last slash, dot-split into words. An id without a
    /// slash is already the command id — its leading segment is the owner, not the verb, so it is
    /// dropped (<c>test.echo</c> → <c>echo</c>; <c>re.cli/game.show</c> → <c>game show</c>).</summary>
    private static string[] VerbWords(CommandDeclaration command)
    {
        var id = command.Id.Value;
        var slash = id.LastIndexOf('/');
        if (slash >= 0)
            return id[(slash + 1)..].Split('.');

        var words = id.Split('.');
        return words.Length <= 1 ? words : words[1..];
    }

    private static string TailId(string id)
    {
        var slash = id.LastIndexOf('/');
        return slash >= 0 ? id[(slash + 1)..] : id;
    }
}