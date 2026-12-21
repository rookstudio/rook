using Re.LauncherHost;
using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Re.Daemon.Client;
using Re.GameKit;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;

namespace Re.Cli.App;

/// <summary>An update refusal with a stable code and an actionable message.</summary>
internal sealed class ProductUpdateException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>The optional desktop archive named by the signed update manifest.</summary>
internal sealed record UpdateDesktopArtifact(string Archive, string? Sha256);

/// <summary>The signed launcher update document. The detached <c>.sig</c> beside the document is
/// verified before any field is trusted. <see cref="Sha256"/> binds the manifest to one exact
/// archive; the signed <c>SHA256SUMS</c> remains the independent transport check.</summary>
internal sealed record UpdateManifestDocument(
    string Version,
    string Channel,
    string Archive,
    string? Notes)
{
    /// <summary>The archive digest named by the manifest, when the publisher supplies one.</summary>
    public string? Sha256 { get; init; }

    /// <summary>The optional desktop bundle published with the same launcher version.</summary>
    public UpdateDesktopArtifact? Desktop { get; init; }
}

internal sealed record LoadedUpdateManifest(
    UpdateManifestDocument Document,
    string Source,
    string LatestVersion);

/// <summary>The CLI tree restored by <c>rl update rollback</c>.</summary>
internal sealed record LauncherUpdateRollbackView(
    string Version,
    string Path,
    string RestoredFrom,
    string Previous);

/// <summary>A desktop bundle check. The shell shares the launcher version but has its own tree.</summary>
internal sealed record DesktopUpdateView(
    string Channel,
    string CurrentVersion,
    string LatestVersion,
    bool Available,
    bool Verified,
    string Source,
    string? Notes,
    string Path);

internal sealed record DesktopUpdateApplyView(
    string Version,
    string Path,
    string Source,
    bool RestartRequired)
{
    /// <summary>True when the bundle is staged beside the install root and will be swapped by
    /// <c>run.sh</c> on the next launch instead of replacing a running shell now.</summary>
    public bool Staged { get; init; }
}

internal sealed record DesktopUpdateRollbackView(
    string Version,
    string Path,
    string RestoredFrom,
    string Previous);

/// <summary>Checks and applies a signed launcher update using the same release key and atomic
/// directory swap the shell installer uses. The service never trusts a manifest field before the
/// detached signature verifies, and never trusts an archive before the signed checksum names it.</summary>
internal sealed class ProductUpdateService(
    HttpClient http,
    ProductPaths paths,
    ISettingsService settings,
    string? currentVersion = null,
    string? binDirectory = null,
    string? releaseKeyPem = null,
    IDaemonControl? daemon = null,
    Func<CancellationToken, Task<int>>? runningGameSessions = null,
    string? previousReleaseKeyPem = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const int MaximumDocumentBytes = 1024 * 1024;
    private const int MaximumSignatureBytes = 16 * 1024;
    private const long MaximumArchiveBytes = 4L * 1024 * 1024 * 1024;
    private readonly string _currentVersion = Normalize(
        currentVersion ?? Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "0.2.0-pre");
    private readonly string _releaseKeyPem = releaseKeyPem ?? string.Empty;
    private readonly string _previousReleaseKeyPem = previousReleaseKeyPem ?? string.Empty;

    public async Task<LauncherUpdateView> CheckAsync(CancellationToken ct)
    {
        var channel = await ChannelAsync(ct).ConfigureAwait(false);
        var configured = (await settings.GetAsync(ProductSettingKeys.UpdateManifest, ct)
            .ConfigureAwait(false)).Value.Trim();
        var loaded = await ReadManifestAsync(ct).ConfigureAwait(false);
        if (loaded is null)
        {
            return new LauncherUpdateView(
                channel,
                _currentVersion,
                _currentVersion,
                Available: false,
                Verified: false,
                Source: configured,
                Notes: configured.Length == 0
                    ? "No signed update source is configured. Set updates.manifest or RL_UPDATE_MANIFEST."
                    : "No signed update manifest is published at the configured source yet.");
        }
        var available = IsNewer(loaded.LatestVersion, _currentVersion)
            && ChannelAllows(channel, loaded.Document.Channel);
        return new LauncherUpdateView(
            channel,
            _currentVersion,
            loaded.LatestVersion,
            available,
            Verified: true,
            loaded.Source,
            loaded.Document.Notes);
    }

    public async Task<DesktopUpdateView> CheckDesktopAsync(CancellationToken ct)
    {
        var channel = await ChannelAsync(ct).ConfigureAwait(false);
        var configured = (await settings.GetAsync(ProductSettingKeys.UpdateManifest, ct)
            .ConfigureAwait(false)).Value.Trim();
        var current = ReadDesktopVersion();
        var loaded = await ReadManifestAsync(ct).ConfigureAwait(false);
        if (loaded is null)
        {
            return new DesktopUpdateView(
                channel,
                current,
                current,
                Available: false,
                Verified: false,
                Source: configured,
                Notes: configured.Length == 0
                    ? "No signed update source is configured. Set updates.manifest or RL_UPDATE_MANIFEST."
                    : "No signed update manifest is published at the configured source yet.",
                paths.DesktopRoot);
        }

        var artifact = loaded.Document.Desktop;
        var available = artifact is not null
            && current != "unknown"
            && IsNewer(loaded.LatestVersion, current)
            && ChannelAllows(channel, loaded.Document.Channel);
        return new DesktopUpdateView(
            channel,
            current,
            loaded.LatestVersion,
            available,
            Verified: true,
            loaded.Source,
            artifact is null
                ? "The signed manifest does not name a desktop bundle."
                : loaded.Document.Notes,
            paths.DesktopRoot);
    }

    public async Task<DesktopUpdateApplyView> ApplyDesktopAsync(
        CancellationToken ct,
        bool allowRunning = false,
        bool stage = false)
    {
        if (RelocateUpdaterIfNeeded())
            throw new InvalidOperationException("The updating process was replaced.");
        var channel = await ChannelAsync(ct).ConfigureAwait(false);
        var loaded = await ReadManifestAsync(ct).ConfigureAwait(false)
            ?? throw new ProductUpdateException(
                "UPDATE_SOURCE_MISSING",
                "No signed update source is configured. Set updates.manifest or RL_UPDATE_MANIFEST.");
        var artifact = loaded.Document.Desktop
            ?? throw new ProductUpdateException(
                "UPDATE_DESKTOP_UNAVAILABLE",
                "The signed manifest does not name a desktop bundle.");
        if (!ChannelAllows(channel, loaded.Document.Channel))
            throw new ProductUpdateException(
                "UPDATE_CHANNEL_MISMATCH",
                $"The manifest publishes the {loaded.Document.Channel} channel; "
                + $"this launcher follows {channel}.");
        if (!Directory.Exists(paths.DesktopRoot)
            || !File.Exists(Path.Combine(paths.DesktopRoot, "VERSION")))
        {
            throw new ProductUpdateException(
                "UPDATE_DESKTOP_NOT_INSTALLED",
                $"No desktop bundle is installed at {paths.DesktopRoot}. "
                + "Install a desktop bundle there before applying desktop updates.");
        }

        if (!stage)
            EnsureDesktopStopped(allowRunning);
        var current = ReadDesktopVersion();
        if (!IsNewer(loaded.LatestVersion, current))
            throw new ProductUpdateException(
                "UPDATE_UNAVAILABLE",
                $"The latest published version is {loaded.LatestVersion}; "
                + $"the desktop bundle is already {current}.");

        RecoverLauncherTransaction();
        var archiveSource = ResolveSibling(loaded.Source, artifact.Archive);
        var directory = Path.Combine(Path.GetTempPath(), $"re-desktop-update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var parent = Path.GetDirectoryName(paths.DesktopRoot)
            ?? throw new ProductUpdateException(
                "UPDATE_INSTALL_FAILED", "The desktop root has no parent directory.");
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, $".desktop-update-{Guid.NewGuid():N}");
        try
        {
            var archive = Path.Combine(directory, Path.GetFileName(archiveSource));
            await DownloadAsync(archiveSource, archive, ct).ConfigureAwait(false);
            await VerifyArchiveAsync(archive, archiveSource, artifact.Sha256, ct)
                .ConfigureAwait(false);
            Extract(archive, staging);
            FlattenSingleRoot(staging);
            ValidateDesktopTree(staging, loaded.LatestVersion);
            MakeDesktopExecutable(staging);
            if (stage)
            {
                StageDesktop(staging);
                return new DesktopUpdateApplyView(
                    loaded.LatestVersion,
                    paths.DesktopRoot + ".pending",
                    archiveSource,
                    RestartRequired: true)
                {
                    Staged = true,
                };
            }

            InstallDesktop(staging, current);
            return new DesktopUpdateApplyView(
                loaded.LatestVersion,
                paths.DesktopRoot,
                archiveSource,
                RestartRequired: true);
        }
        finally
        {
            TryDeleteDirectory(staging);
            TryDeleteDirectory(directory);
        }
    }

    public DesktopUpdateRollbackView RollbackDesktop(bool allowRunning = false)
    {
        if (RelocateUpdaterIfNeeded())
            throw new InvalidOperationException("The updating process was replaced.");
        RecoverLauncherTransaction();
        EnsureDesktopStopped(allowRunning);
        var previous = DesktopPreviousRoot;
        if (!File.Exists(Path.Combine(previous, "VERSION"))
            || !File.Exists(Path.Combine(previous, "run.sh"))
            || !File.Exists(Path.Combine(previous, "rook_desktop")))
        {
            throw new ProductUpdateException(
                "UPDATE_ROLLBACK_UNAVAILABLE",
                $"No retained desktop bundle exists at {previous}.");
        }

        var current = paths.DesktopRoot;
        var aside = $"{current}.failed-{Guid.NewGuid():N}";
        try
        {
            using var transaction = DeliveryTransaction.Begin(
                JournalDirectory(Path.GetDirectoryName(current)!),
                "desktop-rollback");
            transaction.Plan(current, previous, aside);
            transaction.Commit();
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            throw new ProductUpdateException(
                "UPDATE_INSTALL_FAILED",
                $"Could not restore {previous}: {exception.Message}");
        }

        return new DesktopUpdateRollbackView(
            ReadDesktopVersionAt(current),
            current,
            previous,
            aside);
    }

    public async Task<LauncherUpdateApplyView> ApplyAsync(
        CancellationToken ct,
        bool allowSameVersion = false)
    {
        var channel = await ChannelAsync(ct).ConfigureAwait(false);
        var loaded = await ReadManifestAsync(ct).ConfigureAwait(false)
            ?? throw new ProductUpdateException(
                "UPDATE_SOURCE_MISSING",
                "No signed update source is configured. Set updates.manifest or RL_UPDATE_MANIFEST.");
        var sameVersion = string.Equals(
            loaded.LatestVersion,
            _currentVersion,
            StringComparison.Ordinal);
        if (!IsNewer(loaded.LatestVersion, _currentVersion)
            && !(allowSameVersion && sameVersion))
        {
            throw new ProductUpdateException(
                "UPDATE_UNAVAILABLE",
                $"The latest published version is {loaded.LatestVersion}; "
                + $"this launcher is already {_currentVersion}. "
                + (sameVersion && !allowSameVersion
                    ? "Pass --repair to reinstall the same signed release."
                    : "A repair cannot downgrade the launcher."));
        }
        if (!ChannelAllows(channel, loaded.Document.Channel))
            throw new ProductUpdateException(
                "UPDATE_CHANNEL_MISMATCH",
                $"The manifest publishes the {loaded.Document.Channel} channel; "
                + $"this launcher follows {channel}.");

        if (RelocateUpdaterIfNeeded())
            throw new InvalidOperationException("The updating process was replaced.");
        RecoverLauncherTransaction();
        var archiveSource = ResolveSibling(loaded.Source, loaded.Document.Archive);
        var directory = Path.Combine(Path.GetTempPath(), $"re-update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        // The staging tree must share the CLI root's filesystem: /tmp is often tmpfs, and a
        // cross-device Directory.Move would fail after a successful download and verification.
        var cliParent = Path.GetDirectoryName(paths.CliRoot)
            ?? throw new ProductUpdateException(
                "UPDATE_INSTALL_FAILED", "The CLI root has no parent directory.");
        Directory.CreateDirectory(cliParent);
        var staging = Path.Combine(cliParent, $".rl-update-{Guid.NewGuid():N}");
        try
        {
            var archive = Path.Combine(directory, Path.GetFileName(archiveSource));
            await DownloadAsync(archiveSource, archive, ct).ConfigureAwait(false);
            await VerifyArchiveAsync(
                    archive,
                    archiveSource,
                    loaded.Document.Sha256,
                    ct)
                .ConfigureAwait(false);

            Extract(archive, staging);
            if (!File.Exists(Path.Combine(staging, "rl")))
                throw new ProductUpdateException(
                    "UPDATE_INVALID_ARCHIVE", "The update archive has no rl executable.");
            if (!Directory.Exists(Path.Combine(staging, "modules")))
                throw new ProductUpdateException(
                    "UPDATE_INVALID_ARCHIVE", "The update archive has no modules directory.");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(
                    Path.Combine(staging, "rl"),
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            await SmokeTestAsync(
                    Path.Combine(staging, "rl"),
                    loaded.LatestVersion,
                    ct)
                .ConfigureAwait(false);
            Install(staging);
            return new LauncherUpdateApplyView(
                loaded.LatestVersion,
                paths.CliRoot,
                archiveSource,
                RestartRequired: true);
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // The OS may still hold an extracted file; the temp tree is disposable.
            }
        }
    }

    private async Task<LoadedUpdateManifest?> ReadManifestAsync(CancellationToken ct)
    {
        var source = (await settings.GetAsync(ProductSettingKeys.UpdateManifest, ct)
            .ConfigureAwait(false)).Value.Trim();
        if (source.Length == 0)
            return null;

        // Resolve both anchors before touching the manifest so a malformed configured key fails
        // closed instead of being masked by a missing document.
        var keys = ReleaseKeys();
        try
        {
            return await ReadManifestWithKeysAsync(source, keys, ct).ConfigureAwait(false);
        }
        finally
        {
            DisposeReleaseKeys(keys);
        }
    }

    private async Task<LoadedUpdateManifest?> ReadManifestWithKeysAsync(
        string source,
        ECDsa[] keys,
        CancellationToken ct)
    {
        byte[] bytes;
        try
        {
            bytes = await ReadResourceAsync(source, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // The default source points at the latest public release. Before the first release is
            // published, that URL has no manifest; an absent release is "not configured", while a
            // present manifest with a missing or invalid signature remains a hard refusal.
            return null;
        }
        await VerifyReleaseSignatureAsync(
            keys,
            bytes,
            source,
            "UPDATE_SIGNATURE_INVALID",
            "The update manifest signature",
            ct).ConfigureAwait(false);

        UpdateManifestDocument document;
        try
        {
            document = JsonSerializer.Deserialize<UpdateManifestDocument>(bytes, Json)
                ?? throw new JsonException("the document is empty");
        }
        catch (JsonException exception)
        {
            throw new ProductUpdateException(
                "UPDATE_MANIFEST_INVALID",
                $"The signed update manifest is not readable: {exception.Message}");
        }
        if (string.IsNullOrWhiteSpace(document.Version)
            || string.IsNullOrWhiteSpace(document.Channel)
            || string.IsNullOrWhiteSpace(document.Archive))
            throw new ProductUpdateException(
                "UPDATE_MANIFEST_INVALID",
                "The signed update manifest must name version, channel and archive.");
        if (!IsBareArchiveName(document.Archive))
            throw new ProductUpdateException(
                "UPDATE_MANIFEST_INVALID",
                "The signed update manifest must name the archive as a bare file name.");
        if (document.Desktop is { } desktop)
        {
            if (!IsBareArchiveName(desktop.Archive))
                throw new ProductUpdateException(
                    "UPDATE_MANIFEST_INVALID",
                    "The signed update manifest must name the desktop archive as a bare file name.");
            if (desktop.Sha256 is { Length: > 0 } desktopDigest
                && (desktopDigest.Length != 64
                    || !desktopDigest.All(char.IsAsciiHexDigit)))
            {
                throw new ProductUpdateException(
                    "UPDATE_MANIFEST_INVALID",
                    "The signed update manifest's desktop sha256 is not 64 hexadecimal characters.");
            }
        }

        if (document.Notes is { Length: > 16 * 1024 })
            throw new ProductUpdateException(
                "UPDATE_MANIFEST_INVALID",
                "The signed update manifest's notes exceed 16 KiB.");
        if (document.Sha256 is { Length: > 0 } digest
            && (digest.Length != 64 || !digest.All(char.IsAsciiHexDigit)))
            throw new ProductUpdateException(
                "UPDATE_MANIFEST_INVALID",
                "The signed update manifest's sha256 is not 64 hexadecimal characters.");
        var latest = Normalize(document.Version);
        return new LoadedUpdateManifest(document, source, latest);
    }

    private static bool IsBareArchiveName(string? archive) =>
        !string.IsNullOrWhiteSpace(archive)
        && !archive.Contains('/', StringComparison.Ordinal)
        && !archive.Contains('\\', StringComparison.Ordinal)
        && archive is not "." and not "..";

    private async Task VerifyArchiveAsync(
        string archive,
        string archiveSource,
        string? manifestDigest,
        CancellationToken ct)
    {
        var sumsSource = ResolveSibling(archiveSource, "SHA256SUMS");
        var sums = await ReadResourceAsync(sumsSource, ct).ConfigureAwait(false);
        var keys = ReleaseKeys();
        try
        {
            await VerifyReleaseSignatureAsync(
                keys,
                sums,
                sumsSource,
                "UPDATE_CHECKSUM_SIGNATURE_INVALID",
                "SHA256SUMS",
                ct).ConfigureAwait(false);
        }
        finally
        {
            DisposeReleaseKeys(keys);
        }

        var name = Path.GetFileName(archiveSource);
        var expected = ParseSums(sums, name)
            ?? throw new ProductUpdateException(
                "UPDATE_CHECKSUM_MISSING", $"SHA256SUMS has no entry for {name}.");
        await using var stream = File.OpenRead(archive);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false))
            .ToLowerInvariant();
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            throw new ProductUpdateException(
                "UPDATE_CHECKSUM_MISMATCH",
                $"The update archive does not match the signed checksum "
                + $"(expected {expected}, got {actual}).");
        if (manifestDigest is { Length: > 0 }
            && !string.Equals(manifestDigest, actual, StringComparison.OrdinalIgnoreCase))
            throw new ProductUpdateException(
                "UPDATE_ARCHIVE_DIGEST_MISMATCH",
                $"The update archive does not match the signed manifest "
                + $"(manifest {manifestDigest.ToLowerInvariant()}, got {actual}).");
    }

    /// <summary>Runs the staged executable once before it replaces a working tree. A binary that
    /// cannot start on this host must not become the installed launcher.</summary>
    private static async Task SmokeTestAsync(
        string executable,
        string expectedVersion,
        CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
            return;

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { "--version" },
            },
        };
        try
        {
            if (!process.Start())
                throw new ProductUpdateException(
                    "UPDATE_SMOKE_FAILED", "The staged launcher could not be started.");
            // Drain both pipes: a build that prints module warnings must not fill the pipe buffer
            // and hang before `--version` exits.
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var output = (await stdout.ConfigureAwait(false)).Trim();
            await stderr.ConfigureAwait(false);
            if (process.ExitCode == 0)
            {
                var reported = output.StartsWith("rl ", StringComparison.Ordinal)
                    ? output[3..].Split(' ', 2)[0]
                    : "unknown";
                if (!string.Equals(
                        Normalize(reported),
                        Normalize(expectedVersion),
                        StringComparison.Ordinal))
                {
                    throw new ProductUpdateException(
                        "UPDATE_VERSION_MISMATCH",
                        $"The staged launcher reports {reported}, but the signed manifest names "
                        + $"{expectedVersion}.");
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKill(process);
            throw new ProductUpdateException(
                "UPDATE_SMOKE_FAILED",
                "The staged launcher did not answer `--version` within 20 seconds.");
        }
        catch (Exception exception) when (exception is not ProductUpdateException
            and not OperationCanceledException)
        {
            throw new ProductUpdateException(
                "UPDATE_SMOKE_FAILED",
                $"The staged launcher could not run: {exception.Message}");
        }

        if (process.ExitCode != 0)
            throw new ProductUpdateException(
                "UPDATE_SMOKE_FAILED",
                $"The staged launcher exited {process.ExitCode} for `--version`.");
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or System.ComponentModel.Win32Exception
            or NotSupportedException)
        {
            // The process is already gone or cannot be signalled; the update is refused either way.
        }
    }

    /// <summary>Restarts an idle typed daemon after a launcher update: drain refuses new work,
    /// stop persists a graceful shutdown, and start brings up the replaced image. A daemon with
    /// active work, active games, an incompatible protocol or any failure is left running and the
    /// returned sentence says why; a drain that did not restart is cancelled best-effort so the
    /// daemon never stays stuck in draining.</summary>
    internal async Task<string?> RestartDaemonIfIdleAsync(CancellationToken ct)
    {
        if (daemon is null)
            return null;
        try
        {
            var status = await daemon.GetStatusAsync(ct).ConfigureAwait(false);
            if (!status.Listening)
                return "not running";
            if (status.IncompatibleReason is not null || status.Snapshot is null)
            {
                return $"running {status.Snapshot?.DaemonVersion ?? "unknown"}; "
                    + "restart required (incompatible daemon)";
            }
            var snapshot = status.Snapshot;
            var version = snapshot.DaemonVersion;
            if (snapshot.ActiveOperations > 0)
                return $"running {version}; restart deferred ({snapshot.ActiveOperations} active operation(s))";
            if (runningGameSessions is not null)
            {
                var games = await runningGameSessions(ct).ConfigureAwait(false);
                if (games > 0)
                    return $"running {version}; restart deferred ({games} running game session(s))";
            }
            if (snapshot.Draining)
                return $"running {version}; restart deferred (daemon is draining)";

            bool drained;
            try
            {
                drained = await daemon.DrainForUpdateAsync(TimeSpan.FromSeconds(5), ct)
                    .ConfigureAwait(false);
            }
            catch (ApiException exception) when (exception.Error.Code == ApiErrorCodes.DaemonBusy)
            {
                await CancelDrainBestEffortAsync().ConfigureAwait(false);
                return $"running {version}; restart deferred ({ActiveOperationsDetail(exception.Error)})";
            }
            catch (OperationCanceledException)
            {
                await CancelDrainBestEffortAsync().ConfigureAwait(false);
                throw;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await CancelDrainBestEffortAsync().ConfigureAwait(false);
                return $"running {version}; restart deferred ({exception.Message})";
            }
            if (!drained)
            {
                await CancelDrainBestEffortAsync().ConfigureAwait(false);
                return $"running {version}; restart deferred (daemon did not drain)";
            }

            try
            {
                var stop = await daemon.StopAsync(
                    graceSeconds: 10, cancelActive: false, ct).ConfigureAwait(false);
                if (stop is DaemonLifecycle.StalePid)
                {
                    await CancelDrainBestEffortAsync().ConfigureAwait(false);
                    return $"running {version}; restart failed: the daemon pid file is stale";
                }
                if (stop is DaemonLifecycle.RestartRequired)
                {
                    await CancelDrainBestEffortAsync().ConfigureAwait(false);
                    return $"running {version}; restart failed: incompatible daemon";
                }
                if (stop is not (
                    DaemonLifecycle.Stopped
                    or DaemonLifecycle.Signalled
                    or DaemonLifecycle.NotRunning))
                {
                    await CancelDrainBestEffortAsync().ConfigureAwait(false);
                    return $"running {version}; restart failed: stop returned {stop}";
                }

                var start = await daemon.StartAsync(ct).ConfigureAwait(false);
                if (start is not (DaemonLifecycle.Started or DaemonLifecycle.AlreadyRunning))
                {
                    await CancelDrainBestEffortAsync().ConfigureAwait(false);
                }
                return start switch
                {
                    DaemonLifecycle.Started or DaemonLifecycle.AlreadyRunning => "restarted",
                    DaemonLifecycle.StartTimedOut =>
                        "restart failed: daemon did not start in time",
                    DaemonLifecycle.RestartRequired =>
                        "restart failed: incompatible daemon",
                    _ => $"restart failed: start returned {start}",
                };
            }
            catch (OperationCanceledException)
            {
                await CancelDrainBestEffortAsync().ConfigureAwait(false);
                throw;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await CancelDrainBestEffortAsync().ConfigureAwait(false);
                return $"running {version}; restart failed: {exception.Message}";
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return $"status unavailable: {exception.Message}";
        }
    }

    private static string ActiveOperationsDetail(ApiError error)
    {
        if (error.Details is { } details)
        {
            if (details.TryGetValue("activeCount", out var count)
                && int.TryParse(count, NumberStyles.Integer, CultureInfo.InvariantCulture, out var active)
                && active > 0)
            {
                return $"{active} active operation(s)";
            }
            if (details.TryGetValue("activeOperationIds", out var ids)
                && !string.IsNullOrWhiteSpace(ids))
            {
                return $"active operations: {ids}";
            }
        }
        return error.Message;
    }

    private async Task CancelDrainBestEffortAsync()
    {
        if (daemon is null)
            return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await daemon.CancelDrainAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The restart already failed or was cancelled; a drain that cannot be cancelled must
            // not mask that outcome. The fresh deadline keeps cleanup from hanging on a dead peer.
        }
    }

    /// <summary>The one retained tree a rollback can restore. A successful update keeps the
    /// replaced tree here; the next update rotates it out.</summary>
    internal string PreviousRoot => paths.CliRoot + ".previous";

    /// <summary>Restores the retained tree and keeps the failed tree beside it for diagnosis.</summary>
    internal LauncherUpdateRollbackView Rollback()
    {
        if (RelocateUpdaterIfNeeded())
            throw new InvalidOperationException("The updating process was replaced.");
        RecoverLauncherTransaction();
        var previous = PreviousRoot;
        if (!File.Exists(Path.Combine(previous, "rl"))
            || !Directory.Exists(Path.Combine(previous, "modules")))
        {
            throw new ProductUpdateException(
                "UPDATE_ROLLBACK_UNAVAILABLE",
                $"No retained launcher tree exists at {previous}.");
        }

        var current = paths.CliRoot;
        var aside = $"{current}.failed-{Guid.NewGuid():N}";
        // Keep the convenience link pointing at the stable `cli/rl` path before the swap. If it is
        // recreated after the directory move, the runtime may reopen its own old executable path,
        // now owned by the new tree, and fault while resolving native APIs.
        LinkExecutable();
        try
        {
            using var transaction = DeliveryTransaction.Begin(
                JournalDirectory(Path.GetDirectoryName(current)!),
                "launcher-rollback");
            transaction.Plan(current, previous, aside);
            transaction.Commit();
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            throw new ProductUpdateException(
                "UPDATE_INSTALL_FAILED",
                $"Could not restore {previous}: {exception.Message}");
        }

        return new LauncherUpdateRollbackView(
            ReadExecutableVersion(Path.Combine(current, "rl")),
            current,
            previous,
            aside);
    }

    private void Install(string staging)
    {
        var parent = Path.GetDirectoryName(paths.CliRoot)
            ?? throw new ProductUpdateException(
                "UPDATE_INSTALL_FAILED", "The CLI root has no parent directory.");
        Directory.CreateDirectory(parent);
        var previous = PreviousRoot;
        RotateRetainedTree(previous);

        var installedVersion = ReadExecutableVersion(Path.Combine(paths.CliRoot, "rl"));
        if (installedVersion != "unknown"
            && !string.Equals(installedVersion, _currentVersion, StringComparison.Ordinal))
        {
            throw new ProductUpdateException(
                "UPDATE_TREE_CHANGED",
                $"The CLI tree now reports {installedVersion}, but this updater started as "
                + $"{_currentVersion}. Another update won the race; retry the command.");
        }

        // Create or repair the link while `cli/rl` still exists. The target path does not change
        // across the swap, so the link remains valid; touching it after the move can make the
        // running single-file host reopen its replaced executable path.
        LinkExecutable();
        using (var transaction = DeliveryTransaction.Begin(
                   JournalDirectory(parent),
                   "launcher-update"))
        {
            transaction.Plan(paths.CliRoot, staging, previous);
            transaction.Commit();
        }
    }

    /// <summary>A running single-file launcher may reopen its own executable path after the CLI
    /// tree is moved. Run update/rollback from a copy outside the tree so the swap can never
    /// replace the executable the process is paging from. Returns false when relocation does not
    /// apply (tests, an already-relocated child, or an executable outside this CLI root).</summary>
    private bool RelocateUpdaterIfNeeded()
    {
        if (string.Equals(
                Environment.GetEnvironmentVariable("RL_UPDATE_STABLE_PROCESS"),
                "1",
                StringComparison.Ordinal))
        {
            return false;
        }

        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable))
            return false;
        var fullExecutable = Path.GetFullPath(executable);
        var cliRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths.CliRoot))
            + Path.DirectorySeparatorChar;
        var desktopRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths.DesktopRoot))
            + Path.DirectorySeparatorChar;
        if (!fullExecutable.StartsWith(cliRoot, StringComparison.Ordinal)
            && !fullExecutable.StartsWith(desktopRoot, StringComparison.Ordinal))
        {
            return false;
        }

        var updaterRoot = Path.Combine(paths.Data, ".updater");
        try
        {
            // A previous updater copy is never the running executable of this process; prune it
            // before the swap, not after, so the parent performs no file work once `cli` moved.
            if (Directory.Exists(updaterRoot))
            {
                foreach (var stale in Directory.EnumerateDirectories(updaterRoot))
                    TryDeleteDirectory(stale);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover copy is harmless; never fail the update because cleanup was refused.
        }

        var directory = Path.Combine(updaterRoot, Environment.ProcessId.ToString());
        var copy = Path.Combine(directory, "rl");
        try
        {
            Directory.CreateDirectory(directory);
            File.Copy(executable, copy, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    copy,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            // Native dependencies travel beside the single-file launcher. The relocated updater
            // runs outside that tree and must carry them too, or SQLite/Skia fail to load before
            // the swap starts.
            var executableDirectory = Path.GetDirectoryName(fullExecutable)!;
            var nativeNames = OperatingSystem.IsWindows()
                ? new[] { "e_sqlite3.dll", "libSkiaSharp.dll" }
                : new[] { "libSkiaSharp.so", "libe_sqlite3.so" };
            foreach (var nativeName in nativeNames)
            {
                var sourceNative = Path.Combine(executableDirectory, nativeName);
                if (!File.Exists(sourceNative))
                    continue;
                var destinationNative = Path.Combine(directory, nativeName);
                File.Copy(sourceNative, destinationNative, overwrite: true);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(
                        destinationNative,
                        UnixFileMode.UserRead | UnixFileMode.GroupRead
                        | UnixFileMode.OtherRead | UnixFileMode.UserExecute
                        | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
                }
            }

            var start = new ProcessStartInfo(copy)
            {
                UseShellExecute = false,
            };
            foreach (var argument in Environment.GetCommandLineArgs().Skip(1))
                start.ArgumentList.Add(argument);
            start.Environment["RL_UPDATE_STABLE_PROCESS"] = "1";
            using var child = Process.Start(start)
                ?? throw new ProductUpdateException(
                    "UPDATE_INSTALL_FAILED", "Could not start the relocated updater.");
            child.WaitForExit();
            // The child exits before the swapped tree is used; the parent must not touch the new
            // tree or its own old path again. The copy is pruned by the next relocation or uninstall.
            Environment.Exit(child.ExitCode);
            return true;
        }
        catch (ProductUpdateException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception
            or InvalidOperationException)
        {
            TryDeleteDirectory(directory);
            throw new ProductUpdateException(
                "UPDATE_INSTALL_FAILED",
                $"Could not start the updater outside the CLI tree: {exception.Message}");
        }
    }

    internal string DesktopPreviousRoot => paths.DesktopRoot + ".previous";

    /// <summary>Keeps one previous tree at a stable path. An old copy is rotated aside first so a
    /// failed update never has to overwrite the tree a rollback would restore.</summary>
    private static void RotateRetainedTree(string previous)
    {
        if (!Directory.Exists(previous))
            return;
        var stale = $"{previous}-{Guid.NewGuid():N}";
        try
        {
            Directory.Move(previous, stale);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
            try
            {
                Directory.Delete(previous, recursive: true);
            }
            catch (Exception deleteFailure) when (deleteFailure is IOException
                or UnauthorizedAccessException)
            {
                throw new ProductUpdateException(
                    "UPDATE_INSTALL_FAILED",
                    $"Could not rotate the retained tree '{previous}': "
                    + deleteFailure.Message);
            }
        }

        TryDeleteDirectory(stale);
    }

    /// <summary>Stages a validated desktop tree beside the install root. The next run.sh launch
    /// swaps it in, so a running desktop client never loses files to a rename underneath it.</summary>
    private void StageDesktop(string staging)
    {
        var parent = Path.GetDirectoryName(paths.DesktopRoot)
            ?? throw new ProductUpdateException(
                "UPDATE_INSTALL_FAILED", "The desktop root has no parent directory.");
        var pending = paths.DesktopRoot + ".pending";
        var backup = pending + ".previous-" + Guid.NewGuid().ToString("N");
        try
        {
            using var transaction = DeliveryTransaction.Begin(
                JournalDirectory(parent),
                "desktop-stage");
            transaction.Plan(
                pending,
                staging,
                Directory.Exists(pending) ? backup : null);
            transaction.Commit();
            TryDeleteDirectory(backup);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            throw new ProductUpdateException(
                "UPDATE_INSTALL_FAILED",
                $"Could not stage the desktop bundle at {pending}: {exception.Message}");
        }
    }

    private void InstallDesktop(string staging, string expectedVersion)
    {
        var parent = Path.GetDirectoryName(paths.DesktopRoot)
            ?? throw new ProductUpdateException(
                "UPDATE_INSTALL_FAILED", "The desktop root has no parent directory.");
        Directory.CreateDirectory(parent);
        var previous = DesktopPreviousRoot;
        RotateRetainedTree(previous);

        using (var transaction = DeliveryTransaction.Begin(
                   JournalDirectory(parent),
                   "desktop-update"))
        {
            var current = ReadDesktopVersion();
            if (current != "unknown"
                && !string.Equals(current, expectedVersion, StringComparison.Ordinal))
            {
                throw new ProductUpdateException(
                    "UPDATE_DESKTOP_TREE_CHANGED",
                    $"The desktop bundle now reports {current}, but this update started as "
                    + $"{expectedVersion}. Another update won the race; retry the command.");
            }

            transaction.Plan(paths.DesktopRoot, staging, previous);
            transaction.Commit();
        }
    }

    private void EnsureDesktopStopped(bool allowRunning = false)
    {
        if (allowRunning || !Directory.Exists(paths.DesktopRoot))
            return;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths.DesktopRoot))
            + Path.DirectorySeparatorChar;
        foreach (var process in Process.GetProcessesByName("rook_desktop"))
        {
            using (process)
            {
                try
                {
                    var executable = process.MainModule?.FileName;
                    if (executable is not null
                        && Path.GetFullPath(executable).StartsWith(root, StringComparison.Ordinal))
                    {
                        throw new ProductUpdateException(
                            "UPDATE_DESKTOP_RUNNING",
                            $"Rook desktop is running from {paths.DesktopRoot}; quit it before "
                            + "updating or rolling back the bundle.");
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException
                    or System.ComponentModel.Win32Exception
                    or NotSupportedException
                    or UnauthorizedAccessException)
                {
                    // A process we cannot inspect cannot be proven to be this bundle; the swap
                    // still uses rename, so an open old image remains valid until restart.
                }
            }
        }
    }

    private string ReadDesktopVersion() => ReadDesktopVersionAt(paths.DesktopRoot);

    private static string ReadDesktopVersionAt(string root)
    {
        try
        {
            var path = Path.Combine(root, "VERSION");
            return File.Exists(path) ? File.ReadAllText(path).Trim() : "unknown";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "unknown";
        }
    }

    private static void ValidateDesktopTree(string root, string expectedVersion)
    {
        if (!File.Exists(Path.Combine(root, "VERSION"))
            || !File.Exists(Path.Combine(root, "run.sh"))
            || !File.Exists(Path.Combine(root, "rook_desktop")))
        {
            throw new ProductUpdateException(
                "UPDATE_INVALID_ARCHIVE",
                "The desktop archive has no VERSION, run.sh and rook_desktop.");
        }

        var version = ReadDesktopVersionAt(root);
        if (!string.Equals(version, expectedVersion, StringComparison.Ordinal))
        {
            throw new ProductUpdateException(
                "UPDATE_DESKTOP_VERSION_MISMATCH",
                $"The desktop archive reports {version}, but the signed manifest names "
                + $"{expectedVersion}.");
        }
    }

    /// <summary>A packaged desktop archive stores the bundle directory at its root; accept either
    /// shape while keeping every file under the staging directory.</summary>
    private static void FlattenSingleRoot(string staging)
    {
        if (File.Exists(Path.Combine(staging, "VERSION")))
            return;
        var directories = Directory.GetDirectories(staging);
        if (directories.Length != 1)
            return;
        var inner = directories[0];
        if (!File.Exists(Path.Combine(inner, "VERSION")))
            return;
        var aside = staging + ".root-" + Guid.NewGuid().ToString("N");
        Directory.Move(inner, aside);
        Directory.Delete(staging, recursive: true);
        Directory.Move(aside, staging);
    }

    private static void MakeDesktopExecutable(string root)
    {
        if (OperatingSystem.IsWindows())
            return;
        foreach (var name in new[] { "run.sh", "rook_desktop", "rl" })
        {
            var path = Path.Combine(root, name);
            if (!File.Exists(path))
                continue;
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    private static string JournalDirectory(string parent) =>
        Path.Combine(parent, ".transactions");

    private void RecoverLauncherTransaction()
    {
        var parent = Path.GetDirectoryName(paths.CliRoot)
            ?? throw new ProductUpdateException(
                "UPDATE_INSTALL_FAILED", "The CLI root has no parent directory.");
        try
        {
            DeliveryTransaction.Recover(JournalDirectory(parent));
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            throw new ProductUpdateException(
                "UPDATE_RECOVERY_FAILED",
                $"An interrupted launcher transaction could not be recovered: {exception.Message}");
        }
    }

    private void LinkExecutable()
    {
        var bin = binDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin");
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            Directory.CreateDirectory(bin);
            var link = Path.Combine(bin, "rl");
            if (File.Exists(link) || Directory.Exists(link))
                File.Delete(link);
            File.CreateSymbolicLink(link, Path.Combine(paths.CliRoot, "rl"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The tree is installed; a missing convenience link is not worth failing the update.
            _ = exception.Message;
        }
    }

    private static string ReadExecutableVersion(string executable)
    {
        if (!File.Exists(executable))
            return "unknown";
        try
        {
            using var process = Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { "--version" },
            });
            if (process is null)
                return "unknown";
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            _ = process.StandardError.ReadToEndAsync();
            process.WaitForExit(10_000);
            if (!process.HasExited)
            {
                TryKill(process);
                return "unknown";
            }

            var text = output.GetAwaiter().GetResult().Trim();
            return text.StartsWith("rl ", StringComparison.Ordinal)
                ? text[3..].Split(' ', 2)[0]
                : "unknown";
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or System.ComponentModel.Win32Exception
            or OperationCanceledException)
        {
            return "unknown";
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover tree is recoverable; the installed tree is already correct.
        }
    }

    private static void Extract(string archive, string staging)
    {
        Directory.CreateDirectory(staging);
        using var file = File.OpenRead(archive);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        while (reader.GetNextEntry() is { } entry)
        {
            if (!PathSafety.TryRelative(entry.Name, out var normalized))
                throw new ProductUpdateException(
                    "UPDATE_INVALID_ARCHIVE",
                    $"The archive contains an unsafe path: {entry.Name}");
            string destination;
            try
            {
                destination = PathSafety.CombineWithin(staging, normalized);
            }
            catch (PathSafetyException)
            {
                throw new ProductUpdateException(
                    "UPDATE_INVALID_ARCHIVE",
                    $"The archive escapes the staging root: {entry.Name}");
            }
            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(destination);
                continue;
            }
            if (entry.EntryType != TarEntryType.RegularFile)
                throw new ProductUpdateException(
                    "UPDATE_INVALID_ARCHIVE",
                    $"The archive contains unsupported entry {entry.EntryType}: {entry.Name}");
            if (new FileInfo(destination).LinkTarget is not null)
                throw new ProductUpdateException(
                    "UPDATE_INVALID_ARCHIVE",
                    $"The archive extracts through a symbolic link: {entry.Name}");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);
        }
    }

    private async Task DownloadAsync(string source, string destination, CancellationToken ct)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
        {
            await using var stream = await http.GetStreamAsync(uri, ct).ConfigureAwait(false);
            await using var output = File.Create(destination);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > MaximumArchiveBytes)
                    throw ArchiveTooLarge(source, total);
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            }
            return;
        }

        var local = LocalPath(source);
        var length = new FileInfo(local).Length;
        if (length > MaximumArchiveBytes)
            throw ArchiveTooLarge(source, length);
        File.Copy(local, destination, overwrite: true);
    }

    private static ProductUpdateException ArchiveTooLarge(string source, long bytes) =>
        new(
            "UPDATE_ARCHIVE_TOO_LARGE",
            $"The update archive '{source}' is at least {bytes} bytes; the limit is "
            + $"{MaximumArchiveBytes}.");

    private async Task<byte[]> ReadResourceAsync(
        string source,
        CancellationToken ct,
        int maximumBytes = MaximumDocumentBytes)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme is "http" or "https")
            {
                using var response = await http.GetAsync(
                    uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is { } declared
                    && declared > maximumBytes)
                {
                    throw TooLarge(source, declared, maximumBytes);
                }
                await using var stream = await response.Content
                    .ReadAsStreamAsync(ct).ConfigureAwait(false);
                return await ReadCappedAsync(stream, source, maximumBytes, ct)
                    .ConfigureAwait(false);
            }
            if (uri.Scheme == "file")
                return await ReadCappedFileAsync(uri.LocalPath, source, maximumBytes, ct)
                    .ConfigureAwait(false);
        }
        return await ReadCappedFileAsync(LocalPath(source), source, maximumBytes, ct)
            .ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadCappedFileAsync(
        string path,
        string source,
        int maximumBytes,
        CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (info.Exists && info.Length > maximumBytes)
            throw TooLarge(source, info.Length, maximumBytes);
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await ReadCappedAsync(stream, source, maximumBytes, ct).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadCappedAsync(
        Stream stream,
        string source,
        int maximumBytes,
        CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maximumBytes)
                throw TooLarge(source, buffer.Length + read, maximumBytes);
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private static ProductUpdateException TooLarge(string source, long bytes, long maximum) =>
        new(
            "UPDATE_DOCUMENT_TOO_LARGE",
            $"The update resource '{source}' is {bytes} bytes; the limit is {maximum}.");

    private static string LocalPath(string source)
    {
        if (source.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            return new Uri(source).LocalPath;
        return Path.GetFullPath(source);
    }

    private static string ResolveSibling(string source, string sibling)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
            return new Uri(uri, sibling).AbsoluteUri;
        if (Uri.TryCreate(sibling, UriKind.Absolute, out var absolute))
            return absolute.AbsoluteUri;
        var directory = Path.GetDirectoryName(LocalPath(source)) ?? ".";
        return Path.Combine(directory, sibling);
    }

    private static string? ParseSums(byte[] sums, string name)
    {
        foreach (var line in System.Text.Encoding.UTF8.GetString(sums)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
                continue;
            var file = parts[1].TrimStart('*').TrimStart('.', '/');
            if (string.Equals(file, name, StringComparison.Ordinal))
                return parts[0].ToLowerInvariant();
        }
        return null;
    }

    private async Task<string> ChannelAsync(CancellationToken ct) =>
        (await settings.GetAsync(ProductSettingKeys.UpdateChannel, ct).ConfigureAwait(false))
        .Value.Trim().ToLowerInvariant() is { Length: > 0 } channel ? channel : "stable";

    private static bool ChannelAllows(string configured, string published) =>
        string.Equals(configured, "beta", StringComparison.OrdinalIgnoreCase)
            ? published is "stable" or "beta"
            : string.Equals(published, "stable", StringComparison.OrdinalIgnoreCase);

    private static bool IsNewer(string latest, string current) =>
        CompareSemVer(latest, current) > 0;

    private readonly record struct SemVer(int Major, int Minor, int Patch, string? Pre);

    private static int CompareSemVer(string left, string right)
    {
        if (!TryParseSemVer(left, out var l) || !TryParseSemVer(right, out var r))
            return 0;
        var core = l.Major.CompareTo(r.Major);
        if (core == 0) core = l.Minor.CompareTo(r.Minor);
        if (core == 0) core = l.Patch.CompareTo(r.Patch);
        return core != 0 ? core : ComparePrerelease(l.Pre, r.Pre);
    }

    private static bool TryParseSemVer(string version, out SemVer parsed)
    {
        parsed = default;
        var text = version.Trim();
        var plus = text.IndexOf('+');
        if (plus >= 0) text = text[..plus];
        string? pre = null;
        var dash = text.IndexOf('-');
        if (dash >= 0)
        {
            pre = text[(dash + 1)..];
            text = text[..dash];
        }
        var parts = text.Split('.');
        if (parts.Length < 3
            || !int.TryParse(parts[0], out var major)
            || !int.TryParse(parts[1], out var minor)
            || !int.TryParse(parts[2], out var patch))
            return false;
        parsed = new SemVer(major, minor, patch, pre);
        return true;
    }

    private static int ComparePrerelease(string? left, string? right)
    {
        if (left is null && right is null) return 0;
        if (left is null) return 1;
        if (right is null) return -1;
        var l = left.Split('.');
        var r = right.Split('.');
        for (var i = 0; i < Math.Min(l.Length, r.Length); i++)
        {
            var ln = int.TryParse(l[i], out var li);
            var rn = int.TryParse(r[i], out var ri);
            int cmp;
            if (ln && rn) cmp = li.CompareTo(ri);
            else if (ln) cmp = -1;
            else if (rn) cmp = 1;
            else cmp = string.CompareOrdinal(l[i], r[i]);
            if (cmp != 0) return cmp;
        }
        return l.Length.CompareTo(r.Length);
    }

    private static string Normalize(string version)
    {
        var text = version.Trim();
        var plus = text.IndexOf('+');
        if (plus >= 0) text = text[..plus];
        var dash = text.IndexOf('-');
        var core = dash < 0 ? text : text[..dash];
        if (!Version.TryParse(core, out var parsed))
            return text;
        var normalized = parsed.Revision > 0
            ? $"{parsed.Major}.{parsed.Minor}.{parsed.Build}.{parsed.Revision}"
            : $"{parsed.Major}.{parsed.Minor}.{parsed.Build}";
        return dash < 0 ? normalized : $"{normalized}{text[dash..]}";
    }

    /// <summary>The current and, during a rotation window, previous update anchors. Both are
    /// imported up front so an explicitly configured key that does not parse fails closed.</summary>
    private ECDsa[] ReleaseKeys()
    {
        var keys = new List<ECDsa>(2);
        try
        {
            var currentPem = ResolveReleaseKeyPem(_releaseKeyPem, "RL_UPDATE_TRUST_KEY")
                ?? OfficialTrust.UpdatePublicKeyPem;
            keys.Add(ImportReleaseKey(currentPem, "current"));
            var previousPem = ResolveReleaseKeyPem(
                _previousReleaseKeyPem, "RL_UPDATE_PREVIOUS_TRUST_KEY");
            if (previousPem is not null)
                keys.Add(ImportReleaseKey(previousPem, "previous"));
            return keys.ToArray();
        }
        catch
        {
            DisposeReleaseKeys(keys);
            throw;
        }
    }

    private static string? ResolveReleaseKeyPem(string explicitPem, string environmentVariable)
    {
        if (explicitPem.Length > 0)
            return explicitPem;
        var path = Environment.GetEnvironmentVariable(environmentVariable);
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ProductUpdateException(
                "UPDATE_TRUST_KEY_INVALID",
                $"The {environmentVariable} release key '{path}' could not be read: "
                + exception.Message);
        }
    }

    private static ECDsa ImportReleaseKey(string pem, string role)
    {
        if (!ModuleTrustVerifier.TryImportPublicKey(pem, out var key, out var error))
            throw new ProductUpdateException(
                "UPDATE_TRUST_KEY_INVALID",
                $"The {role} release key is invalid: {error ?? "the public key could not be loaded."}");
        return key!;
    }

    /// <summary>Accepts a signature from either configured anchor. The payload is unchanged;
    /// only the set of trusted public keys widens during a rotation window.</summary>
    private static string? VerifyWithKeys(ECDsa[] keys, byte[] data, byte[] signature)
    {
        var encoded = Convert.ToBase64String(signature);
        string? error = null;
        foreach (var key in keys)
        {
            error = ModuleTrustVerifier.VerifySignature(key, data, encoded);
            if (error is null)
                return null;
        }
        return error ?? "signature does not match any configured key.";
    }

    /// <summary>Verifies the primary <c>.sig</c>. A transition release also publishes
    /// <c>.sig.next</c>, signed by the replacement anchor, so a launcher that already embeds the
    /// next anchor can verify a release old clients still accept through the primary signature.</summary>
    private async Task VerifyReleaseSignatureAsync(
        ECDsa[] keys,
        byte[] data,
        string source,
        string code,
        string subject,
        CancellationToken ct)
    {
        var primary = await ReadResourceAsync(
            source + ".sig", ct, MaximumSignatureBytes).ConfigureAwait(false);
        var error = VerifyWithKeys(keys, data, primary);
        if (error is null)
            return;

        var alternate = await TryReadOptionalAsync(source + ".sig.next", ct).ConfigureAwait(false);
        if (alternate is not null && VerifyWithKeys(keys, data, alternate) is null)
            return;

        throw new ProductUpdateException(
            code, $"{subject} is not from a configured release key: {error}");
    }

    private async Task<byte[]?> TryReadOptionalAsync(string source, CancellationToken ct)
    {
        try
        {
            return await ReadResourceAsync(
                source, ct, MaximumSignatureBytes).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
            when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private static void DisposeReleaseKeys(IEnumerable<ECDsa> keys)
    {
        foreach (var key in keys)
            key.Dispose();
    }
}
