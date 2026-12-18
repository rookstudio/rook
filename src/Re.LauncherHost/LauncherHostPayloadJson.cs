using Re.Product;

namespace Re.LauncherHost;

/// <summary>Registers the launcher-host payload metadata before any passive or completion result
/// is serialized.</summary>
internal static class LauncherHostPayloadJson
{
    internal static void Register() => PayloadMetadata.Register(LauncherHostJsonContext.Default);
}
