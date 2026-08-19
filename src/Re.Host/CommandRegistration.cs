using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Host;

/// <summary>What the registry holds for one command: the derived declaration plus the live types
/// needed to dispatch it. <see cref="CompleterConfig"/> is the <c>[Completer]</c> per-command
/// config — not serializable, so deliberately kept off the declaration.</summary>
internal sealed record CommandRegistration(
    CommandDeclaration Declaration,
    Type CommandType,
    Type TIn,
    Type TOut,
    object? CompleterConfig);

/// <summary>Public view of a registered command for the surface layer: the declaration and the
/// strong <c>TIn</c>/<c>TOut</c> types the surface needs to build input and pick a renderer.</summary>
public sealed record CommandDescriptor(CommandDeclaration Declaration, Type TIn, Type TOut);