using System.Text;
using Re.Platform;

namespace Re.Sandbox.Guest;

/// <summary><see cref="IPlatformEnvironment"/> over the bootstrap snapshot only. No ambient
/// process environment or OS folder lookup is reached.</summary>
internal sealed class GuestPlatformEnvironment : IPlatformEnvironment
{
    private readonly GuestPlatformSnapshot _snapshot;
    private readonly Dictionary<string, string> _environment;

    public GuestPlatformEnvironment(GuestPlatformSnapshot snapshot)
    {
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _environment = new Dictionary<string, string>(
            snapshot.EnvironmentVariables,
            snapshot.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }

    public string? GetEnvironmentVariable(string name)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        return _environment.TryGetValue(name, out var value) ? value : null;
    }

    public string GetFolderPath(Environment.SpecialFolder folder) =>
        _snapshot.SpecialFolders.TryGetValue(folder.ToString(), out var value) ? value : string.Empty;

    public string ExpandEnvironmentVariables(string value)
    {
        if (string.IsNullOrEmpty(value))
            return value ?? string.Empty;
        var builder = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (character == '%')
            {
                var end = value.IndexOf('%', index + 1);
                if (end > index + 1)
                {
                    var name = value[(index + 1)..end];
                    if (_environment.TryGetValue(name, out var replacement))
                    {
                        builder.Append(replacement);
                        index = end;
                        continue;
                    }
                }
            }
            else if (character == '$' && index + 1 < value.Length)
            {
                if (value[index + 1] == '{')
                {
                    var end = value.IndexOf('}', index + 2);
                    if (end > index + 2)
                    {
                        var name = value[(index + 2)..end];
                        if (_environment.TryGetValue(name, out var replacement))
                        {
                            builder.Append(replacement);
                            index = end;
                            continue;
                        }
                    }
                }
                else
                {
                    var end = index + 1;
                    while (end < value.Length
                        && (char.IsAsciiLetterOrDigit(value[end]) || value[end] == '_'))
                    {
                        end++;
                    }

                    if (end > index + 1)
                    {
                        var name = value[(index + 1)..end];
                        if (_environment.TryGetValue(name, out var replacement))
                        {
                            builder.Append(replacement);
                            index = end - 1;
                            continue;
                        }
                    }
                }
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    public string UserName => _snapshot.UserName;

    public bool IsWindows => _snapshot.IsWindows;

    public bool IsLinux => _snapshot.IsLinux;
}

/// <summary><see cref="IPlatformPaths"/> over the bootstrap snapshot only.</summary>
internal sealed class GuestPlatformPaths(GuestPathsSnapshot snapshot) : IPlatformPaths
{
    public string Home { get; } = snapshot.Home;

    public string DataHome { get; } = snapshot.DataHome;

    public string ConfigHome { get; } = snapshot.ConfigHome;

    public string CacheHome { get; } = snapshot.CacheHome;
}

/// <summary><see cref="IHostInfo"/> over the bootstrap snapshot only.</summary>
internal sealed class GuestHostInfo(GuestHostInfoSnapshot snapshot) : IHostInfo
{
    public string Executable { get; } = snapshot.Executable;

    public string BaseDirectory { get; } = snapshot.BaseDirectory;

    public string ProductData { get; } = snapshot.ProductData;

    public string? ActiveRoot { get; } = snapshot.ActiveRoot;

    public string DaemonSocket { get; } = snapshot.DaemonSocket;

    public bool IsDaemon { get; } = snapshot.IsDaemon;
}
