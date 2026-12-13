using Microsoft.CodeAnalysis;

namespace Re.Module.Analyzers;

/// <summary>The diagnostics the opt-in module analyzer publishes. IDs are stable; the rule text
/// and links are documented in <c>docs/module-analyzers.md</c>.</summary>
internal static class RookDiagnostics
{
    private const string Category = "Rook.Module";
    private const string HelpLink = "https://github.com/rookstudio/rook/blob/main/docs/module-analyzers.md";

    public static readonly DiagnosticDescriptor MissingCommandAttribute = new(
        id: "ROOK1001",
        title: "Command type must declare [Command]",
        messageFormat: "Command type '{0}' is registered with IPluginBuilder.AddCommand but has no [Command] attribute",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The host throws while registering a command whose type has no [Command] attribute, so the module never loads. Declare the command id on the command type.",
        helpLinkUri: HelpLink + "#rook1001");

    public static readonly DiagnosticDescriptor InvalidCommandId = new(
        id: "ROOK1002",
        title: "Command id is invalid",
        messageFormat: "Command type '{0}' declares id '{1}', which is not a valid Rook command id",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A command id is one optional slash-separated namespace plus dot-separated lower-case segments. The host rejects a malformed id while registering the command.",
        helpLinkUri: HelpLink + "#rook1002");

    public static readonly DiagnosticDescriptor ContractStamp = new(
        id: "ROOK1010",
        title: "Module assembly must declare the module contract stamp",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The loader refuses a module assembly whose [assembly: LauncherModuleContract(ModuleContract.Version)] attribute is missing or names a different contract version.",
        helpLinkUri: HelpLink + "#rook1010",
        customTags: new[] { WellKnownDiagnosticTags.CompilationEnd });
}
