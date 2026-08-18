using Re.Abi;

namespace Re.Host;

/// <summary>Thrown when a command id cannot be dispatched: either no plugin registered it, or the
/// registered type does not implement the requested <c>ICommand&lt;TIn,TOut&gt;</c> shape. Carries
/// the requested id and the set of ids the source plugin actually knows, so a CLI can render a
/// helpful "did you mean" list.</summary>
internal sealed class CommandResolutionException : KeyNotFoundException
{
    public CommandResolutionException(
        CommandId id, IEnumerable<CommandId> knownCommands, string? detail = null)
        : base(BuildMessage(id, knownCommands, detail))
    {
        CommandId = id;
        KnownCommands = knownCommands.ToList();
    }

    /// <summary>The command id that could not be resolved.</summary>
    public CommandId CommandId { get; }

    /// <summary>Ids the source plugin registered, for help/error rendering.</summary>
    public IReadOnlyList<CommandId> KnownCommands { get; }

    private static string BuildMessage(CommandId id, IEnumerable<CommandId> known, string? detail)
    {
        var found = known.Any() ? string.Join(", ", known.Select(c => "'" + c.Value + "'")) : "none";
        var tail = detail is null ? "" : $" {detail}";
        return $"Command '{id.Value}' is not dispatchable; the source plugin knows: {found}.{tail}";
    }
}