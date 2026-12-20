namespace Re.Sandbox.Guest;

/// <summary>Projects the validated host bootstrap environment onto the confined worker process
/// before module code runs. The worker starts with a minimal helper-owned environment; modules
/// that read <c>Environment.GetEnvironmentVariable</c> or
/// <see cref="Environment.GetFolderPath(Environment.SpecialFolder)"/> directly see the same
/// sanitized host values they would see in-process. Secret-valued settings were already removed
/// by the host bootstrap filter and can never appear here.</summary>
internal static class GuestProcessEnvironment
{
    private static int _applied;

    internal static void Apply(GuestBootstrapConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (Interlocked.Exchange(ref _applied, 1) != 0)
            return;

        foreach (var (key, value) in config.Platform.EnvironmentVariables)
        {
            if (ValidName(key) && value is not null && !value.Contains('\0', StringComparison.Ordinal))
                Environment.SetEnvironmentVariable(key, value);
        }

        SetIfUnset("HOME", config.Paths.Home);
        SetIfUnset("XDG_DATA_HOME", config.Paths.DataHome);
        SetIfUnset("XDG_CONFIG_HOME", config.Paths.ConfigHome);
        SetIfUnset("XDG_CACHE_HOME", config.Paths.CacheHome);

        if (config.Platform.SpecialFolders.TryGetValue(
                nameof(Environment.SpecialFolder.UserProfile),
                out var userProfile))
        {
            SetIfUnset("USERPROFILE", userProfile);
        }
        if (config.Platform.SpecialFolders.TryGetValue(
                nameof(Environment.SpecialFolder.ApplicationData),
                out var applicationData))
        {
            SetIfUnset("APPDATA", applicationData);
        }
        if (config.Platform.SpecialFolders.TryGetValue(
                nameof(Environment.SpecialFolder.LocalApplicationData),
                out var localAppData))
        {
            SetIfUnset("LOCALAPPDATA", localAppData);
        }
        if (config.Platform.SpecialFolders.TryGetValue(
                nameof(Environment.SpecialFolder.ProgramFiles),
                out var programFiles))
        {
            SetIfUnset("ProgramFiles", programFiles);
        }
        if (config.Platform.SpecialFolders.TryGetValue(
                nameof(Environment.SpecialFolder.ProgramFilesX86),
                out var programFilesX86))
        {
            SetIfUnset("ProgramFiles(x86)", programFilesX86);
        }
    }

    private static void SetIfUnset(string name, string value)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))
            && !string.IsNullOrEmpty(value))
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    private static bool ValidName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 128)
            return false;
        if (name[0] is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_'))
            return false;
        for (var index = 1; index < name.Length; index++)
        {
            var character = name[index];
            if (character is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z')
                or (>= '0' and <= '9') or '_'))
            {
                return false;
            }
        }
        return true;
    }
}
