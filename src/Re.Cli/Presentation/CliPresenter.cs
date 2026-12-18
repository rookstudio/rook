using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Re.Contracts.Commands;
using Re.Product;
using Re.Product.Api;
using Respect.CommandLine;
using Spectre.Console;
using RespectCommandId = Respect.CommandLine.CommandId;

namespace Re.Cli;

/// <summary>Renders one result type: it turns the handler output into the CLI result boundary and
/// draws the human presentation. This is the only seam between commands and the terminal; the
/// adapter never inspects result properties or field labels.</summary>
internal interface ICliPresenter
{
    Type ResultType { get; }

    ICliResult ToResult(object result);

    void Render(IAnsiConsole console, object result, ICliResult presented, CliRenderContext context);
}

/// <summary>What a presenter needs to know about the invocation it is drawing.</summary>
internal sealed record CliRenderContext(
    string ApplicationName,
    string Route,
    string? Summary,
    IReadOnlyList<NextCommand> NextCommands);

/// <summary>Maps typed CLI outcomes to the stable process exit codes: 0 success or a declined
/// consent gate, 1 failure, 2 usage error.</summary>
internal static class CliExitCodes
{
    public static int Map(ICliResult result) => result.Outcome switch
    {
        CliOutcome.Success => ExitCodes.Success,
        CliOutcome.Failure => ExitCodes.Failure,
        CliOutcome.UsageError => ExitCodes.UsageError,
        _ => ExitCodes.Failure,
    };
}

/// <summary>One serializer for machine payloads and diagnostic details. Payload metadata comes
/// from source-generated contexts registered with <see cref="PayloadMetadata"/>; the envelope shape is
/// camelCase members and enum names as strings.</summary>
internal static class CliJson
{
    static CliJson() => PayloadMetadata.Register(ReCliJsonContext.Default);

    /// <summary>Serializes the typed payload boundary for the envelope's <c>data</c> member.</summary>
    public static JsonNode? ToNode(ICliResult result) =>
        PayloadJson.ToNode(result.Data, result.DataType);

    /// <summary>Serializes a typed payload for the envelope's <c>data</c> member.</summary>
    public static JsonNode? ToNode(object? value, Type? declaredType = null) =>
        PayloadJson.ToNode(value, declaredType);

    /// <summary>Serializes diagnostic details for Respect's <see cref="Diagnostic.Details"/>.</summary>
    public static JsonElement? ToElement(IReadOnlyDictionary<string, string>? details) =>
        PayloadJson.ToElement(details);
}

/// <summary>A command the next-action resolver can turn a typed <see cref="NextAction"/> into.</summary>
internal sealed record NextCommandTarget(
    CommandDeclaration Declaration,
    ImmutableArray<string> Path,
    RespectCommandId RespectId);

/// <summary>Resolves typed <see cref="NextAction"/> records to Respect continuations using the
/// admitted command declarations. There is no prose or argv tokenization: an action names a
/// command by id or route and passes its parameters through the declaration's own parameter
/// metadata. An action that names no admitted command is dropped rather than guessed.</summary>
internal sealed class NextActionResolver
{
    private readonly Dictionary<string, NextCommandTarget> _targets = new(StringComparer.Ordinal);

    public NextActionResolver(IEnumerable<NextCommandTarget> targets)
    {
        foreach (var target in targets)
        {
            _targets[target.Declaration.Id.Value] = target;
            _targets[target.RespectId.Value] = target;
            var route = string.Join(' ', target.Path);
            if (route.Length > 0)
                _targets[route] = target;
        }
    }

    public static NextActionResolver Empty { get; } = new([]);

    public static NextActionResolver ForCommands(
        IEnumerable<ReCliCommand> commands,
        IEnumerable<ReCliDynamicCommand> dynamicCommands)
    {
        var targets = new List<NextCommandTarget>();
        foreach (var command in commands)
            targets.Add(new NextCommandTarget(
                command.Declaration, command.Path, command.RespectId));
        foreach (var command in dynamicCommands)
            targets.Add(new NextCommandTarget(
                command.Declaration, command.Path, command.RespectId));
        return new NextActionResolver(targets);
    }

    public static NextActionResolver ForDeclaration(
        CommandDeclaration declaration, RespectCommandId respectId, ImmutableArray<string> path) =>
        new([new NextCommandTarget(declaration, path, respectId)]);

    public NextCommand? Resolve(NextAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (!_targets.TryGetValue(action.Kind, out var target))
            return null;

        var arguments = new List<string>();
        foreach (var parameter in target.Declaration.Params)
        {
            if (action.Parameters is not { } parameters
                || !parameters.TryGetValue(parameter.Name, out var value))
                continue;
            switch (parameter.Kind)
            {
                case ParamKind.Argument:
                    arguments.Add(value);
                    break;
                case ParamKind.Option:
                    arguments.Add("--" + parameter.Name);
                    arguments.Add(value);
                    break;
                case ParamKind.Flag:
                    if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase))
                        break;
                    if (!string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
                    {
                        arguments.Add("--" + parameter.Name);
                        arguments.Add(value);
                    }
                    else
                    {
                        arguments.Add("--" + parameter.Name);
                    }

                    break;
            }
        }

        return new NextCommand
        {
            Command = string.Join(' ', target.Path),
            CommandId = target.RespectId,
            Arguments = [.. arguments],
        };
    }

    /// <summary>Resolves several actions, dropping those no admitted command answers.</summary>
    public IReadOnlyList<NextCommand> ResolveAll(IReadOnlyList<NextAction> actions)
    {
        if (actions.Count == 0)
            return Array.Empty<NextCommand>();
        var resolved = new List<NextCommand>(actions.Count);
        foreach (var action in actions)
        {
            if (Resolve(action) is { } command)
                resolved.Add(command);
        }

        return resolved;
    }

    /// <summary>The human form of a resolved continuation, including the program name.</summary>
    public static string Format(string applicationName, NextCommand command)
    {
        var builder = new System.Text.StringBuilder(applicationName)
            .Append(' ').Append(command.Command);
        foreach (var argument in command.Arguments)
        {
            builder.Append(' ').Append(Quote(argument));
        }

        return builder.ToString();
    }

    private static string Quote(string argument)
    {
        if (argument.Length == 0)
            return "''";
        foreach (var character in argument)
        {
            if (char.IsWhiteSpace(character) || character is '\'' or '"' or '\\')
                return "'" + argument.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        }

        return argument;
    }
}
