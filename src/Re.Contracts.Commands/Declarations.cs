using Re.Abi;

namespace Re.Contracts.Commands;

/// <summary>How a parameter is bound from the command line.</summary>
public enum ParamKind
{
    /// <summary>A positional argument, bound by position.</summary>
    Argument,

    /// <summary>A named option taking a value (<c>--name value</c>).</summary>
    Option,

    /// <summary>A named boolean switch (<c>--force</c>), no value.</summary>
    Flag,
}

/// <summary>The wire transport shape of a parameter value. Everything a command binds is one of
/// these; a <see cref="Id"/> is a domain id-type wrapped around a single string.</summary>
public enum WireType
{
    /// <summary>A string.</summary>
    String,

    /// <summary>A 32-bit integer.</summary>
    Int32,

    /// <summary>A boolean.</summary>
    Boolean,

    /// <summary>A GUID.</summary>
    Guid,

    /// <summary>An enum value, transported as its member name string.</summary>
    Enum,

    /// <summary>A domain id-type with a single public string constructor (e.g. PluginId, GameId).</summary>
    Id,
}

/// <summary>The declarative shape of a single command parameter: what binds it, how it is typed
/// on the wire, and — if it can be completed — which provider offers suggestions. Immutable and
/// JSON-serializable: the whole command surface is data, not C# binding.</summary>
public sealed record ParamDeclaration(
    string Name,
    ParamKind Kind,
    WireType WireType,
    bool Required,
    int? Position,
    string? LongName,
    string? ShortName,
    string? Help,
    string? CompleterTypeName,
    string[]? Dependencies,
    string? IdTypeName);

/// <summary>The declarative shape of a command, derived from its <c>TIn</c> record and attributes
/// by the host's declaration builder (a future source-generator optimizes the same builder — never
/// a second source of truth). Immutable and JSON-serializable.</summary>
public sealed record CommandDeclaration(
    CommandId Id,
    string? Summary,
    Stability Stability,
    IReadOnlyList<ParamDeclaration> Params);

/// <summary>A completion autosuggest request. The host fills it from the command's declaration,
/// its already-bound sibling values and the per-command completer config, then asks the provider.</summary>
public sealed record CompletionRequest(
    string Prefix,
    IReadOnlyDictionary<string, object?> SiblingValues,
    object? Config);

/// <summary>A completion provider for a single parameter. Resolved from the plug-in's container;
/// it may read sibling parameter values (by wire name) to filter its suggestions.</summary>
public interface ICompletionSource
{
    /// <summary>Returns the completions matching <paramref name="request"/>.</summary>
    Task<IReadOnlyList<string>> CompleteAsync(CompletionRequest request, CancellationToken ct);
}