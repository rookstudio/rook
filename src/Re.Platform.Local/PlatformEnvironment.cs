using Re.Platform;

namespace Re.Platform.Local;

/// <summary>The host process environment, delegating to <see cref="System.Environment"/> so games
/// depend on the seam rather than the static API.</summary>
public sealed class SystemPlatformEnvironment : IPlatformEnvironment
{
    /// <inheritdoc />
    public string? GetEnvironmentVariable(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Environment.GetEnvironmentVariable(name);
    }

    /// <inheritdoc />
    public string GetFolderPath(Environment.SpecialFolder folder) =>
        Environment.GetFolderPath(folder);

    /// <inheritdoc />
    public string ExpandEnvironmentVariables(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Environment.ExpandEnvironmentVariables(value);
    }

    /// <inheritdoc />
    public string UserName => Environment.UserName;

    /// <inheritdoc />
    public bool IsWindows => OperatingSystem.IsWindows();

    /// <inheritdoc />
    public bool IsLinux => OperatingSystem.IsLinux();
}
