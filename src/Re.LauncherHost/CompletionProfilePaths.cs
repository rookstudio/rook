namespace Re.LauncherHost;

/// <summary>Resolves the completion snapshot for the profile the current process belongs to.</summary>
/// <remarks>
/// The installed shell script deliberately does not bake an absolute cache path: the same script is
/// sourced by every profile, and <c>--root</c>/<c>--profile</c>/<c>RL_PORTABLE_ROOT</c>/<c>RL_PROFILE</c>/XDG
/// switches must carry the snapshot with them. This type is linked into <c>rl-complete</c> so the AOT
/// frontend and the live CLI agree without pulling the SQLite-backed product path assembly into the
/// frontend.
/// </remarks>
internal static partial class CompletionProfilePaths
{
    /// <summary>The snapshot file name under a profile's <c>rook</c> cache directory.</summary>
    internal const string SnapshotFileName = "completion.json";

    /// <summary>An explicit snapshot path that overrides the profile location.</summary>
    internal const string ExplicitVariable = "RL_COMPLETION_SNAPSHOT";

    private const string PortableRootVariable = "RL_PORTABLE_ROOT";
    private const string ProfileRootVariable = "RL_PROFILE";
    private const string PortableMarker = "rook.portable";
    private const string ProductDirectory = "rook";

    /// <summary>Resolves the snapshot path from environment alone, as the AOT frontend does.</summary>
    internal static string FromEnvironment(
        Func<string, string?>? environment = null,
        string? baseDirectory = null,
        string? userProfile = null,
        bool? windows = null)
    {
        var read = environment ?? Environment.GetEnvironmentVariable;
        var explicitPath = read(ExplicitVariable);
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return Path.GetFullPath(explicitPath);
        }

        var profileRoot = read(ProfileRootVariable);
        if (!string.IsNullOrWhiteSpace(profileRoot))
        {
            return Path.Combine(
                Path.GetFullPath(profileRoot), "cache", ProductDirectory, SnapshotFileName);
        }

        var portableRoot = read(PortableRootVariable);
        if (string.IsNullOrWhiteSpace(portableRoot))
        {
            var root = baseDirectory ?? AppContext.BaseDirectory;
            if (File.Exists(Path.Combine(root, PortableMarker)))
            {
                portableRoot = root;
            }
        }

        if (!string.IsNullOrWhiteSpace(portableRoot))
        {
            return Path.Combine(Path.GetFullPath(portableRoot), "cache", ProductDirectory, SnapshotFileName);
        }

        var home = read("HOME");
        if (string.IsNullOrWhiteSpace(home))
        {
            home = userProfile
                ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        if (string.IsNullOrWhiteSpace(home))
        {
            throw new InvalidOperationException("The current user's home directory is unavailable.");
        }

        if (windows ?? OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local))
            {
                local = Path.Combine(home, "AppData", "Local");
            }

            // LocalApplicationData is already the per-host state root. The live CLI writes the
            // snapshot under ProductPaths.Cache, which adds the product's cache directory.
            return Path.Combine(local, ProductDirectory, "cache", SnapshotFileName);
        }

        var cache = AbsoluteOrNull(read("XDG_CACHE_HOME")) ?? Path.Combine(home, ".cache");
        return Path.Combine(cache, ProductDirectory, SnapshotFileName);
    }

    private static string? AbsoluteOrNull(string? value)
        => string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value) ? null : value;
}
