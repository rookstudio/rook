using System.Text.Json;

namespace Re.Eco.Horizon;

/// <summary>The installed Horizon files one direct Play starts: the game binary, the prepared
/// resources it reads, and the folder that is its HORIZON_HOME.</summary>
public sealed record HorizonGameInstallation(
    string VersionTag,
    string BaseVersion,
    string VersionDirectory,
    string Executable,
    string ResourcesDirectory,
    string Home,
    string GameVersion,
    string SessionDirectory);

/// <summary>Resolves an installed Horizon version into the files a direct Play starts.</summary>
public interface IHorizonGames
{
    /// <summary>Locates the installed game files for one instance and version tag.</summary>
    HorizonGameInstallation Locate(HorizonInstance instance, string versionTag);
}

/// <summary>A Horizon install is missing the files a direct Play needs.</summary>
public sealed class HorizonGameException : HorizonLauncherException
{
    /// <summary>Creates a direct-launch failure with the command that repairs it.</summary>
    public HorizonGameException(string message) : base(message)
    {
    }
}

/// <summary>Reads Horizon's installed-version layout. The launcher owns installation and
/// preparation; this type only proves the files they leave behind are the ones the game needs.
/// A native build keeps its resources in its base version's folder, so the layout follows
/// <c>native-mods.json</c> exactly as Horizon's own Play does.</summary>
public sealed class HorizonGameLocator : IHorizonGames
{
    private readonly string _dataRoot;
    private readonly string _sessionHome;

    /// <summary>Creates a locator over the launcher data folder Horizon uses on this machine.</summary>
    public HorizonGameLocator()
        : this(null, null)
    {
    }

    /// <summary>Creates a locator over explicit roots; tests use this, production passes null so
    /// <c>HORIZON_LAUNCHER_HOME</c> and the platform data folder are honoured.</summary>
    public HorizonGameLocator(string? launcherDataRoot, string? gameHome = null)
    {
        _dataRoot = string.IsNullOrWhiteSpace(launcherDataRoot)
            ? DefaultDataRoot()
            : Path.GetFullPath(launcherDataRoot.Trim());
        _sessionHome = string.IsNullOrWhiteSpace(gameHome)
            ? DefaultGameHome()
            : Path.GetFullPath(gameHome.Trim());
    }

    /// <summary>The launcher data folder: <c>HORIZON_LAUNCHER_HOME</c>, else the platform's
    /// <c>horizon-launcher</c> data folder.</summary>
    public static string DefaultDataRoot()
    {
        var configured = Environment.GetEnvironmentVariable("HORIZON_LAUNCHER_HOME");
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.GetFullPath(configured.Trim());

        var data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            return Path.Combine(data, "horizon-launcher");

        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        return Path.Combine(
            string.IsNullOrWhiteSpace(xdg) ? Path.Combine(Home(), ".local", "share") : xdg,
            "horizon-launcher");
    }

    /// <summary>The game's default home: <c>HORIZON_HOME</c>, else the platform's
    /// <c>horizon</c> data folder.</summary>
    public static string DefaultGameHome()
    {
        var configured = Environment.GetEnvironmentVariable("HORIZON_HOME");
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.GetFullPath(configured.Trim());

        var data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            return Path.Combine(data, "horizon");

        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        return Path.Combine(
            string.IsNullOrWhiteSpace(xdg) ? Path.Combine(Home(), ".local", "share") : xdg,
            "horizon");
    }

    /// <inheritdoc />
    public HorizonGameInstallation Locate(HorizonInstance instance, string versionTag)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var tag = (versionTag ?? string.Empty).Trim();
        if (tag.Length == 0)
            throw new HorizonGameException(
                "No Horizon version is selected. Install one with: horizon-launcher install latest");

        if (tag is "." or ".."
            || tag.IndexOf(Path.DirectorySeparatorChar) >= 0
            || tag.IndexOf(Path.AltDirectorySeparatorChar) >= 0)
        {
            throw new HorizonGameException(
                $"Horizon reported an unusable version tag '{tag}'; refusing to resolve it as a path.");
        }

        var versionDir = Path.Combine(_dataRoot, "versions", tag);
        RequireInstalled(versionDir, tag);

        var baseTag = NativeBase(versionDir) ?? tag;
        if (!string.Equals(baseTag, tag, StringComparison.Ordinal))
        {
            var baseDir = Path.Combine(_dataRoot, "versions", baseTag);
            RequireInstalled(baseDir, baseTag);
        }

        var baseDirPath = Path.Combine(_dataRoot, "versions", baseTag);
        var gameVersion = GameVersion(baseDirPath, baseTag);
        var resources = Path.Combine(baseDirPath, ".local", "horizon-client", gameVersion);
        if (!File.Exists(Path.Combine(resources, "horizon-resources.json")))
        {
            throw new HorizonGameException(
                $"Horizon {baseTag} is installed but not prepared for {gameVersion}. Prepare it "
                + $"first: horizon-launcher prepare --version {baseTag}");
        }

        var executable = Path.Combine(
            versionDir,
            OperatingSystem.IsWindows() ? "horizon-client.exe" : "horizon-client");
        if (!File.Exists(executable))
        {
            throw new HorizonGameException(
                $"Horizon {tag} has no game binary. Reinstall it: horizon-launcher install {tag}");
        }

        var home = string.IsNullOrWhiteSpace(instance.Home)
            ? _sessionHome
            : Path.GetFullPath(instance.Home);
        return new HorizonGameInstallation(
            tag,
            baseTag,
            versionDir,
            executable,
            resources,
            home,
            gameVersion,
            Path.Combine(_sessionHome, "sessions"));
    }

    private static void RequireInstalled(string directory, string tag)
    {
        if (!Directory.Exists(directory) || !File.Exists(Path.Combine(directory, ".installed")))
        {
            throw new HorizonGameException(
                $"Horizon {tag} is not installed. Install it first: horizon-launcher install latest");
        }
    }

    private static string? NativeBase(string versionDir)
    {
        var path = Path.Combine(versionDir, "native-mods.json");
        if (!File.Exists(path))
            return null;

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            var target = root.TryGetProperty("target", out var targetValue)
                ? targetValue.GetString()
                : null;
            if (!string.IsNullOrEmpty(target)
                && !string.Equals(target, "client", StringComparison.Ordinal))
            {
                throw new HorizonGameException(
                    $"Horizon {Path.GetFileName(versionDir)} is a {target} build, not a playable "
                    + "client. Install a client version.");
            }

            var baseTag = root.TryGetProperty("base", out var baseValue)
                ? baseValue.GetString()
                : null;
            return string.IsNullOrWhiteSpace(baseTag) ? null : baseTag.Trim();
        }
        catch (JsonException exception)
        {
            throw new HorizonGameException(
                $"Horizon's native build record in {versionDir} is not valid JSON: "
                + exception.Message);
        }
        catch (IOException exception)
        {
            throw new HorizonGameException(
                $"Horizon's native build record in {versionDir} could not be read: "
                + exception.Message);
        }
    }

    private static string GameVersion(string versionDir, string tag)
    {
        var path = Path.Combine(versionDir, "research-lock.json");
        if (!File.Exists(path))
        {
            throw new HorizonGameException(
                $"Horizon {tag} has no research-lock.json, so the prepared resources cannot be "
                + $"resolved. Reinstall it: horizon-launcher install {tag}");
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.TryGetProperty("minecraft", out var minecraft)
                && minecraft.TryGetProperty("version", out var version)
                && version.GetString() is { Length: > 0 } game)
            {
                return game;
            }
        }
        catch (JsonException exception)
        {
            throw new HorizonGameException(
                $"Horizon {tag}'s research-lock.json is not valid JSON: {exception.Message}");
        }
        catch (IOException exception)
        {
            throw new HorizonGameException(
                $"Horizon {tag}'s research-lock.json could not be read: {exception.Message}");
        }

        throw new HorizonGameException(
            $"Horizon {tag}'s research-lock.json does not name its Minecraft version.");
    }

    private static string Home() =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) is { Length: > 0 } home
            ? home
            : Environment.GetEnvironmentVariable("HOME") ?? Environment.CurrentDirectory;
}
