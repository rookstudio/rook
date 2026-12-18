using System.Runtime.CompilerServices;
using Re.LauncherHost;
using Re.Modules.Management;
using Re.Product;

namespace Re.Cli.App;

/// <summary>Registers the application, module-management and launcher-host payload metadata when
/// the CLI app loads.</summary>
internal static class CliAppPayloadJson
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        PayloadMetadata.Register(CliAppJsonContext.Default);
        PayloadMetadata.Register(ModulesJsonContext.Default);
        PayloadMetadata.Register(LauncherHostJsonContext.Default);
    }
}
