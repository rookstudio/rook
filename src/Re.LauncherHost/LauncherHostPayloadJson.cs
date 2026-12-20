using Re.Modules.Management;
using Re.Product;

namespace Re.LauncherHost;

/// <summary>Registers the launcher-host payload metadata before any passive or completion result
/// is serialized.</summary>
internal static class LauncherHostPayloadJson
{
    internal static void Register()
    {
        PayloadMetadata.Register(LauncherHostJsonContext.Default);
        // Passive module commands can return management payloads (for example `module schema`)
        // without composing ModuleManagementPlugin first; register their context here so JSON
        // output does not depend on another command having run in the same process.
        PayloadMetadata.Register(ModulesJsonContext.Default);
    }
}
