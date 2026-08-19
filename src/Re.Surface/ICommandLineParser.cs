using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Surface;

/// <summary>Parses a command line against a set of declarations. A seam: the shipped
/// Spectre-based adapter lives in Re.Surface.Spectre; a System.CommandLine adapter could replace
/// it without touching <see cref="CliApp"/>.</summary>
public interface ICommandLineParser
{
    /// <summary>Parses <paramref name="args"/> against <paramref name="commands"/> into a
    /// <see cref="ParseResult"/>.</summary>
    Task<ParseResult> ParseAsync(string[] args, IReadOnlyList<CommandDeclaration> commands, CancellationToken ct);
}

/// <summary>Outcome of a parse. Values are keyed by parameter wire name and carry the
/// parameter's typed value: <see cref="WireType.String"/> strings, parsed ints/bools/GUIDs, and
/// raw strings for enum members and id-types (the surface converts those at input construction).</summary>
public abstract record ParseResult
{
    private ParseResult()
    {
    }

    /// <summary>A resolved command with its bound values.</summary>
    public sealed record Ok(CommandId Id, IReadOnlyDictionary<string, object?> Values) : ParseResult;

    /// <summary>A malformed or unmatched command line; the message describes the failure.</summary>
    public sealed record Error(string Message) : ParseResult;
}

/// <summary>A command line that could not be parsed. The surface renders it as an error and
/// exits non-zero.</summary>
public sealed class CommandParseException : Exception
{
    /// <summary>Creates the exception from the parser's failure message.</summary>
    public CommandParseException(string message)
        : base(message)
    {
    }
}