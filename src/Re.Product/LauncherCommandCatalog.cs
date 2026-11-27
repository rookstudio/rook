namespace Re.Product;

/// <summary>Every command the installed plugins declared, as a surface discovers it. The flat
/// fields summarize the same facts for plain text; this payload is the machine truth a GUI reads
/// so it never hardcodes a game's command tree.</summary>
public sealed record LauncherCommandCatalog(IReadOnlyList<LauncherCommandView> Commands);

/// <summary>One declared command: the argv path it answers to and its parameter shape. A surface
/// builds menus and forms from this without knowing which plugin, module or game supplied it.</summary>
public sealed record LauncherCommandView(
    string Id,
    IReadOnlyList<string> Path,
    string? Summary,
    string? Description,
    IReadOnlyList<string> Examples,
    IReadOnlyList<LauncherCommandParamView> Params,
    string Execution = "standard",
    string? Preflight = null,
    string? PayloadType = null);

/// <summary>One declared parameter, with the enum member names kept as strings so the payload
/// does not depend on the declaration assembly.</summary>
public sealed record LauncherCommandParamView(
    string Name,
    string Kind,
    string WireType,
    bool Required,
    int? Position,
    string? LongName,
    string? ShortName,
    string? Help,
    IReadOnlyList<string> EnumValues,
    string? Effect,
    IReadOnlyList<string>? Dependencies = null,
    IReadOnlyList<string>? Requires = null,
    bool HasCompleter = false,
    string Control = "Text");
