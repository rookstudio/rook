using System.Collections.Frozen;
using Re.Platform;

namespace Re.Platform.Local;

/// <summary>What one closed host trigger probe observed. <see cref="Detail"/> is a short,
/// path-free diagnostic token such as <c>present</c>, <c>absent</c>, <c>symlink-refused</c> or
/// <c>file-too-large</c>.</summary>
/// <param name="TriggerId">The closed trigger id that was probed.</param>
/// <param name="Detected">Whether the bounded presence probe found the application.</param>
/// <param name="Detail">The path-free observation reason.</param>
public sealed record ApplicationInstallObservation(
    string TriggerId,
    bool Detected,
    string? Detail);

/// <summary>A cached, bounded host-side presence result. <see cref="Triggers"/> carries only
/// known closed trigger ids and is a discovery suggestion, never authority to install or execute
/// anything.</summary>
/// <param name="Triggers">Detected closed trigger ids.</param>
/// <param name="Observations">Per-trigger diagnostics in canonical order.</param>
/// <param name="ObservedAt">When this observation was made.</param>
/// <param name="FromCache">Whether the result was served from the detector's TTL cache.</param>
public sealed record ApplicationInstallDetection(
    IReadOnlySet<string> Triggers,
    IReadOnlyList<ApplicationInstallObservation> Observations,
    DateTimeOffset ObservedAt,
    bool FromCache)
{
    /// <summary>True when <paramref name="triggerId"/> was detected.</summary>
    public bool Contains(string triggerId)
    {
        ArgumentNullException.ThrowIfNull(triggerId);
        return Triggers.Contains(triggerId);
    }
}

/// <summary>Host-owned detector of well-known application presences. Implementations are
/// read-only, never start a process and never accept registry-supplied paths or commands. Its
/// answer is a suggestion for discovery only and never authorizes execution.</summary>
public interface IApplicationInstallDetector
{
    /// <summary>Returns the detected closed trigger ids, using a fresh cached answer inside the
    /// TTL unless <paramref name="refresh"/> is true.</summary>
    ApplicationInstallDetection Detect(bool refresh = false, CancellationToken ct = default);

    /// <summary>Drops the cached observation so the next call probes again.</summary>
    void Invalidate();
}

/// <summary>Bounded, read-only host detector for Steam, Discord and Epic Games Launcher presence.
/// It checks a fixed per-OS set of well-known paths (bounded count, length, file size and wall
/// time), refuses symlinks, honors explicit <c>RL_APP_DETECT_*_PATH</c> test overrides, and caches
/// the result for a short TTL. No process is started and no registry value ever supplies a path,
/// command or script.</summary>
public sealed class ApplicationInstallDetector : IApplicationInstallDetector
{
    /// <summary>Test override path for the Steam presence marker.</summary>
    public const string SteamPathOverrideVariable = "RL_APP_DETECT_STEAM_PATH";

    /// <summary>Test override path for the Discord presence marker.</summary>
    public const string DiscordPathOverrideVariable = "RL_APP_DETECT_DISCORD_PATH";

    /// <summary>Test override path for the Epic Games Launcher presence marker.</summary>
    public const string EpicPathOverrideVariable = "RL_APP_DETECT_EPIC_PATH";

    /// <summary>Maximum candidate paths examined for one application.</summary>
    public const int MaximumCandidatesPerApplication = 8;

    /// <summary>Maximum accepted candidate path length.</summary>
    public const int MaximumPathLength = 1024;

    /// <summary>Maximum regular file size treated as a plausible application presence marker.</summary>
    public const long MaximumProbeFileBytes = 128L * 1024 * 1024;

    /// <summary>Default time-to-live for a cached detection result.</summary>
    public static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromMinutes(5);

    /// <summary>Default wall-clock budget for one full detection pass.</summary>
    public static readonly TimeSpan DefaultTimeBudget = TimeSpan.FromMilliseconds(200);

    private readonly IPlatformEnvironment _environment;
    private readonly IPlatformPaths _paths;
    private readonly TimeProvider _time;
    private readonly TimeSpan _cacheTtl;
    private readonly TimeSpan _timeBudget;
    private readonly bool _isMacOs;
    private readonly Lock _gate = new();
    private ApplicationInstallDetection? _cached;

    /// <summary>Creates a detector over host-supplied platform adapters.</summary>
    /// <param name="environment">The host process environment seam.</param>
    /// <param name="paths">The host per-user path roots.</param>
    /// <param name="timeProvider">Clock used for cache TTL and the time budget; defaults to
    /// <see cref="TimeProvider.System"/>.</param>
    /// <param name="cacheTtl">Result cache lifetime; defaults to <see cref="DefaultCacheTtl"/>.</param>
    /// <param name="timeBudget">Wall-clock budget for one probe pass; defaults to
    /// <see cref="DefaultTimeBudget"/>.</param>
    public ApplicationInstallDetector(
        IPlatformEnvironment environment,
        IPlatformPaths paths,
        TimeProvider? timeProvider = null,
        TimeSpan? cacheTtl = null,
        TimeSpan? timeBudget = null)
        : this(environment, paths, OperatingSystem.IsMacOS(), timeProvider, cacheTtl, timeBudget)
    {
    }

    /// <summary>Test seam that fixes the macOS branch without depending on the test host OS.</summary>
    internal ApplicationInstallDetector(
        IPlatformEnvironment environment,
        IPlatformPaths paths,
        bool isMacOs,
        TimeProvider? timeProvider = null,
        TimeSpan? cacheTtl = null,
        TimeSpan? timeBudget = null)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(paths);
        _environment = environment;
        _paths = paths;
        _isMacOs = isMacOs;
        _time = timeProvider ?? TimeProvider.System;
        _cacheTtl = cacheTtl ?? DefaultCacheTtl;
        _timeBudget = timeBudget ?? DefaultTimeBudget;
        if (_cacheTtl <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(cacheTtl), "The cache TTL must be positive.");
        if (_timeBudget <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeBudget), "The time budget must be positive.");
    }

    /// <inheritdoc />
    public ApplicationInstallDetection Detect(bool refresh = false, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (!refresh && _cached is { } cached
                && now - cached.ObservedAt < _cacheTtl)
            {
                return cached with { FromCache = true };
            }

            var prepared = Probe(now, ct);
            _cached = prepared;
            return prepared;
        }
    }

    /// <inheritdoc />
    public void Invalidate()
    {
        lock (_gate)
        {
            _cached = null;
        }
    }

    /// <summary>The bounded ordered candidate paths for one known trigger. Unknown triggers
    /// return an empty list and are ignored. Test overrides replace the per-OS defaults so a test
    /// never touches a real user home.</summary>
    internal IReadOnlyList<string> CandidatePaths(string triggerId)
    {
        if (!ApplicationTriggerIds.IsKnown(triggerId))
            return [];
        if (OverridePath(triggerId) is { } overridePath)
            return [overridePath];

        var candidates = new List<string>();
        AddDefaultCandidates(triggerId, candidates);
        var comparer = _environment.IsWindows
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var unique = new List<string>(Math.Min(candidates.Count, MaximumCandidatesPerApplication));
        var seen = new HashSet<string>(comparer);
        foreach (var candidate in candidates)
        {
            if (unique.Count >= MaximumCandidatesPerApplication)
                break;
            if (seen.Add(candidate))
                unique.Add(candidate);
        }

        return unique;
    }

    private ApplicationInstallDetection Probe(DateTimeOffset now, CancellationToken ct)
    {
        var startedAt = _time.GetTimestamp();
        var observations = new List<ApplicationInstallObservation>(
            ApplicationTriggerIds.All.Count);
        var detected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var triggerId in ApplicationTriggerIds.All)
        {
            ct.ThrowIfCancellationRequested();
            if (_time.GetElapsedTime(startedAt) >= _timeBudget)
            {
                observations.Add(new(triggerId, false, "time-budget-exhausted"));
                continue;
            }

            var outcome = ProbeTrigger(triggerId, startedAt, ct);
            if (outcome.Detected)
                detected.Add(triggerId);
            observations.Add(new(triggerId, outcome.Detected, outcome.Detail));
        }

        return new ApplicationInstallDetection(
            detected.ToFrozenSet(StringComparer.Ordinal),
            observations,
            now,
            FromCache: false);
    }

    private ProbeOutcome ProbeTrigger(string triggerId, long startedAt, CancellationToken ct)
    {
        var candidates = CandidatePaths(triggerId);
        if (candidates.Count == 0)
            return new ProbeOutcome(false, "no-candidates");

        var issue = "absent";
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (_time.GetElapsedTime(startedAt) >= _timeBudget)
                return new ProbeOutcome(false, "time-budget-exhausted");

            var outcome = ProbeCandidate(candidate);
            if (outcome.Detected)
                return outcome;
            if (outcome.Detail != "absent")
                issue = outcome.Detail;
        }

        return new ProbeOutcome(false, issue);
    }

    private string? OverridePath(string triggerId) =>
        _environment.GetEnvironmentVariable(triggerId switch
        {
            ApplicationTriggerIds.AppInstalledSteam => SteamPathOverrideVariable,
            ApplicationTriggerIds.AppInstalledDiscord => DiscordPathOverrideVariable,
            ApplicationTriggerIds.AppInstalledEpic => EpicPathOverrideVariable,
            _ => throw new ArgumentOutOfRangeException(nameof(triggerId)),
        });

    private void AddDefaultCandidates(string triggerId, List<string> candidates)
    {
        var home = _paths.Home;
        if (triggerId == ApplicationTriggerIds.AppInstalledSteam)
        {
            if (_environment.IsWindows)
            {
                Add(candidates, ProgramFilesX86(), "Steam");
                Add(candidates, ProgramFiles(), "Steam");
                Add(candidates, LocalApplicationData(), "Steam");
                return;
            }

            if (_environment.IsLinux)
            {
                Add(candidates, home, ".steam", "steam");
                Add(candidates, home, ".steam", "root");
                Add(candidates, _paths.DataHome, "Steam");
                Add(
                    candidates,
                    home,
                    ".var",
                    "app",
                    "com.valvesoftware.Steam",
                    ".local",
                    "share",
                    "Steam");
                Add(
                    candidates,
                    home,
                    "snap",
                    "steam",
                    "common",
                    ".local",
                    "share",
                    "Steam");
                return;
            }

            if (!_isMacOs)
                return;
            Add(candidates, Rooted("/Applications", "Steam.app"));
            Add(candidates, home, "Applications", "Steam.app");
            Add(candidates, home, "Library", "Application Support", "Steam");
            return;
        }

        if (triggerId == ApplicationTriggerIds.AppInstalledDiscord)
        {
            if (_environment.IsWindows)
            {
                Add(candidates, LocalApplicationData(), "Discord", "Update.exe");
                Add(candidates, LocalApplicationData(), "Discord");
                return;
            }

            if (_environment.IsLinux)
            {
                Add(candidates, _paths.ConfigHome, "discord");
                Add(candidates, home, ".var", "app", "com.discordapp.Discord");
                return;
            }

            if (!_isMacOs)
                return;
            Add(candidates, Rooted("/Applications", "Discord.app"));
            Add(candidates, home, "Applications", "Discord.app");
            return;
        }

        if (triggerId == ApplicationTriggerIds.AppInstalledEpic)
        {
            if (_environment.IsWindows)
            {
                Add(
                    candidates,
                    ProgramFilesX86(),
                    "Epic Games",
                    "Launcher",
                    "Portal",
                    "Binaries",
                    "Win32",
                    "EpicGamesLauncher.exe");
                Add(
                    candidates,
                    ProgramFiles(),
                    "Epic Games",
                    "Launcher",
                    "Portal",
                    "Binaries",
                    "Win32",
                    "EpicGamesLauncher.exe");
                Add(
                    candidates,
                    CommonApplicationData(),
                    "Epic",
                    "EpicGamesLauncher",
                    "Data",
                    "Manifests");
                return;
            }

            if (_environment.IsLinux || !_isMacOs)
                return;

            Add(candidates, Rooted("/Applications", "Epic Games Launcher.app"));
            Add(candidates, home, "Applications", "Epic Games Launcher.app");
            Add(
                candidates,
                home,
                "Library",
                "Application Support",
                "Epic",
                "EpicGamesLauncher",
                "Data",
                "Manifests");
        }
    }

    private string? ProgramFilesX86() => Folder(Environment.SpecialFolder.ProgramFilesX86);

    private string? ProgramFiles() => Folder(Environment.SpecialFolder.ProgramFiles);

    private string? CommonApplicationData() =>
        Folder(Environment.SpecialFolder.CommonApplicationData);

    private string? LocalApplicationData()
    {
        var folder = Folder(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrWhiteSpace(folder) ? _paths.DataHome : folder;
    }

    private string? Folder(Environment.SpecialFolder folder)
    {
        var value = _environment.GetFolderPath(folder);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static void Add(List<string> candidates, string? root, params string[] parts)
    {
        if (string.IsNullOrWhiteSpace(root))
            return;
        var path = root;
        foreach (var part in parts)
            path = Path.Combine(path, part);
        if (!string.IsNullOrWhiteSpace(path))
            candidates.Add(path);
    }

    private static string? Rooted(string root, params string[] parts)
    {
        var path = root;
        foreach (var part in parts)
            path = Path.Combine(path, part);
        return path;
    }

    private static ProbeOutcome ProbeCandidate(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return new(false, "path-invalid");
        if (path.Length > MaximumPathLength)
            return new(false, "path-too-long");

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return new(false, "path-invalid");
        }

        if (full.Length > MaximumPathLength)
            return new(false, "path-too-long");
        try
        {
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(full);
            }
            catch (FileNotFoundException)
            {
                return new(false, "absent");
            }
            catch (DirectoryNotFoundException)
            {
                return new(false, "absent");
            }

            var isDirectory = (attributes & FileAttributes.Directory) != 0;
            if ((attributes & FileAttributes.ReparsePoint) != 0
                || (isDirectory
                    ? new DirectoryInfo(full).LinkTarget is not null
                    : new FileInfo(full).LinkTarget is not null))
            {
                return new(false, "symlink-refused");
            }

            if (!isDirectory && new FileInfo(full).Length > MaximumProbeFileBytes)
                return new(false, "file-too-large");
            return new(true, "present");
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return new(false, "unreadable");
        }
    }

    private readonly record struct ProbeOutcome(bool Detected, string Detail);
}
