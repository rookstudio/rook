using Re.Platform.Local;

namespace Re.LauncherHost;

internal static partial class CompletionProfilePaths
{
    /// <summary>Resolves the snapshot path for an already-computed product profile.</summary>
    internal static string ForProductPaths(ProductPaths paths, Func<string, string?>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var read = environment ?? Environment.GetEnvironmentVariable;
        var explicitPath = read(ExplicitVariable);
        return string.IsNullOrWhiteSpace(explicitPath)
            ? Path.Combine(paths.Cache, SnapshotFileName)
            : Path.GetFullPath(explicitPath);
    }
}
