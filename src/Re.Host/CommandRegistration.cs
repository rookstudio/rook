using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Host;

/// <summary>Per-command registry entry: the declaration plus the live types needed to dispatch it; <see cref="CompleterConfig"/> stays off the declaration because it is not serializable.</summary>
internal sealed record CommandRegistration(
    CommandDeclaration Declaration,
    Type CommandType,
    Type TIn,
    Type TOut,
    object? CompleterConfig);

/// <summary>Public view of a registered command: the declaration plus <c>TIn</c>/<c>TOut</c> for building input and picking a renderer.</summary>
public sealed record CommandDescriptor(CommandDeclaration Declaration, Type TIn, Type TOut);