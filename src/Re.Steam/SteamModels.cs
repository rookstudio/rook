namespace Re.Steam;

/// <summary>Where Steam and its libraries live. A library is a <c>steamapps</c> directory; the root
/// is the Steam client directory that owns the primary library.</summary>
public sealed record SteamLibrary(string Root, string SteamApps);

/// <summary>One app manifest under a library. <see cref="InstallDirectory"/> is the absolute
/// <c>steamapps/common/...</c> path the manifest names.</summary>
public sealed record SteamApp(
    uint AppId,
    string Name,
    string InstallDirectory,
    string LibraryRoot,
    string? BuildId,
    DateTimeOffset? LastUpdated,
    bool FullyInstalled);

/// <summary>The result of asking the Steam client to do something. Steam hands launches and
/// installs to its own UI, so an exit code describes the request, not the game process.</summary>
public sealed record SteamCommandResult(
    bool Started,
    int? ExitCode,
    string Output,
    string Error)
{
    /// <summary>The request was accepted when the client process started successfully.</summary>
    public bool AwaitingSteam => Started && ExitCode is 0;
}

/// <summary>An exact command line the Steam client should receive. Kept as data so tests can
/// assert arguments without spawning Steam.</summary>
public sealed record SteamCommandSpec(string Program, IReadOnlyList<string> Arguments);
