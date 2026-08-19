using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Cli;

/// <summary>Outcome of parsing command-line arguments against command declarations. Values are
/// keyed by parameter wire name and carry the parameter's typed value: string/int/bool/GUID, and
/// raw strings for enum members and id-types (the CLI converts those at input construction).</summary>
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