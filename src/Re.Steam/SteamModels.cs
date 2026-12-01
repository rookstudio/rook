namespace Re.Steam;

/// <summary>Where Steam and its libraries live. A library is a <c>steamapps</c> directory; the root
/// is the Steam client directory that owns the primary library.</summary>
public sealed record SteamLibrary(string Root, string SteamApps);

/// <summary>One locally cached image Steam associates with an app. Steam downloads these beside the
/// client; the launcher only reads the cache and never fetches artwork.</summary>
/// <param name="Path">The absolute image path.</param>
/// <param name="Kind">The cache role, one of <see cref="SteamArtworkKind"/>.</param>
public sealed record SteamArtwork(string Path, string Kind);

/// <summary>The stable cache roles a <see cref="SteamArtwork"/> names.</summary>
public static class SteamArtworkKind
{
    /// <summary>The transparent library logo, the best emblem source.</summary>
    public const string Logo = "logo";

    /// <summary>The portrait library capsule.</summary>
    public const string Capsule = "capsule";

    /// <summary>The store header image.</summary>
    public const string Header = "header";

    /// <summary>The wide hero image.</summary>
    public const string Hero = "hero";

    /// <summary>A small app icon, the last fallback before generated block letters.</summary>
    public const string Icon = "icon";
}

/// <summary>One app manifest under a library. <see cref="InstallDirectory"/> is the absolute
/// <c>steamapps/common/...</c> path the manifest names. <see cref="StateFlags"/> is Steam's raw
/// <c>AppState.StateFlags</c> value, so callers can report the manifest state without guessing.</summary>
public sealed record SteamApp(
    uint AppId,
    string Name,
    string InstallDirectory,
    string LibraryRoot,
    string? BuildId,
    DateTimeOffset? LastUpdated,
    bool FullyInstalled,
    int StateFlags)
{
    /// <summary>The stable install-state token for <see cref="StateFlags"/>.</summary>
    public string InstallState => SteamInstallState.FromStateFlags(StateFlags, FullyInstalled);
}

/// <summary>Stable install-state tokens shared with the product commands and the GUI. The names are
/// the only contract: <see cref="FromStateFlags"/> is a pure mapping from Steam's manifest flags and
/// never touches the filesystem.</summary>
public static class SteamInstallState
{
    /// <summary>Steam's flags carry no state this launcher recognizes.</summary>
    public const string Unknown = "unknown";

    /// <summary>Steam itself is not present, so no manifest state can be read.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>No manifest exists, or Steam marks the app uninstalled.</summary>
    public const string NotInstalled = "not-installed";

    /// <summary>Steam has an update queued.</summary>
    public const string Queued = "queued";

    /// <summary>Steam is installing, updating or validating app files.</summary>
    public const string Installing = "installing";

    /// <summary>The app is installed and Steam requires an update before it is current.</summary>
    public const string UpdatePending = "update-pending";

    /// <summary>Steam reports the app fully installed and its directory exists.</summary>
    public const string Installed = "installed";

    /// <summary>Steam reports installed files but they are missing, corrupt, or the install
    /// directory is gone.</summary>
    public const string FilesCorrupt = "files-corrupt";

    private const int UninstalledFlag = 1;
    private const int UpdateRequiredFlag = 2;
    private const int FullyInstalledFlag = 4;
    private const int UpdateQueuedFlag = 8;
    private const int FilesMissingFlag = 32;
    private const int FilesCorruptFlag = 128;

    private const int InstallingFlags =
        256 | 512 | 1024 | 8192 | 16384 | 32768 | 65536 | 131072 | 262144 | 524288 | 1048576;

    /// <summary>The app is installed and Steam allows launching it. A pending update is still
    /// launchable; a queued or active download is not.</summary>
    public static bool IsLaunchable(string state) =>
        state is Installed or UpdatePending;

    /// <summary>Steam has content on disk or a manifest that is not an uninstalled app.</summary>
    public static bool IsPresent(string state) =>
        state is not (NotInstalled or Unavailable);

    /// <summary>Maps Steam <c>AppState.StateFlags</c> to a stable install-state token.
    /// <paramref name="fullyInstalled"/> is the caller's <c>StateFlags &amp; 4</c> plus directory
    /// existence check, so the mapping agrees with <see cref="SteamApp.FullyInstalled"/>.</summary>
    public static string FromStateFlags(int flags, bool fullyInstalled)
    {
        if (flags == 0)
            return NotInstalled;
        if ((flags & (FilesMissingFlag | FilesCorruptFlag)) != 0)
            return FilesCorrupt;
        if ((flags & InstallingFlags) != 0)
            return Installing;
        if ((flags & UpdateQueuedFlag) != 0)
            return Queued;
        if ((flags & UpdateRequiredFlag) != 0)
            return fullyInstalled ? UpdatePending : NotInstalled;
        if ((flags & FullyInstalledFlag) != 0)
            return fullyInstalled ? Installed : FilesCorrupt;
        if ((flags & UninstalledFlag) != 0)
            return NotInstalled;
        return Unknown;
    }
}

/// <summary>The result of asking the Steam client to do something. Steam hands launches and
/// installs to its own UI, so an exit code describes the request, not the game process.</summary>
public sealed record SteamCommandResult(
    bool Started,
    int? ExitCode,
    string Output,
    string Error)
{
    /// <summary>The request was accepted when the client process started successfully. A handoff
    /// may have no exit code because the launcher deliberately does not wait for Steam's client.</summary>
    public bool AwaitingSteam => Started && ExitCode is null or 0;
}

/// <summary>An exact command line the Steam client should receive. Kept as data so tests can
/// assert arguments without spawning Steam.</summary>
public sealed record SteamCommandSpec(string Program, IReadOnlyList<string> Arguments)
{
    /// <summary>Whether the runner should wait for this short-lived front process. Launch and
    /// install are external handoffs: when Steam is closed the wrapper can stay in the foreground
    /// for the whole client lifetime, so those requests must not block the launcher.</summary>
    public bool WaitForExit { get; init; } = true;
}
