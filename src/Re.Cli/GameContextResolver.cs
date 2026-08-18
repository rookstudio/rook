using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Contracts.Games;

namespace Re.Cli;

/// <summary>Resolves the active game context per the rule: <c>--game</c> flag &gt; persistent
/// file &gt; none (§10.2). The persistent file is a small JSON document under the config dir
/// (default <c>~/.config/relauncher/context.json</c> on Linux; <c>RELAUNCHER_CONFIG_DIR</c>
/// overrides the directory for testability). Written only by <c>rl game select</c>; the flag
/// is transient and never persisted.</summary>
public sealed class GameContextResolver
{
    internal const string FileName = "context.json";

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _configDir;

    /// <summary>Creates a resolver over the default or environment-overridden config dir.</summary>
    public GameContextResolver()
        : this(DefaultConfigDir())
    {
    }

    /// <summary>Creates a resolver over an explicit config dir (test seam).</summary>
    /// <param name="configDir">Directory holding the context file; created on write if absent.</param>
    public GameContextResolver(string configDir) => _configDir = configDir;

    /// <summary>Resolves the active game id: <paramref name="flagGame"/> when provided, else the
    /// persistent selection, else null.</summary>
    /// <param name="flagGame">The <c>--game</c> flag value, or null when absent.</param>
    public GameId? Resolve(string? flagGame)
        => flagGame is { Length: > 0 } ? new GameId(flagGame) : Current;

    /// <summary>The persistent selection, or null when no context file exists or it is empty.</summary>
    public GameId? Current
    {
        get
        {
            var path = Path.Combine(_configDir, FileName);
            if (!File.Exists(path))
                return null;

            try
            {
                var doc = JsonSerializer.Deserialize<ContextDocument>(File.ReadAllText(path), ReadOptions);
                return doc?.Game is { Length: > 0 } game ? new GameId(game) : null;
            }
            catch (JsonException)
            {
                // A corrupt context file degrades to "no selection" rather than failing the CLI.
                return null;
            }
        }
    }

    /// <summary>Persists <paramref name="id"/> as the active game context.</summary>
    public void Select(GameId id)
    {
        Directory.CreateDirectory(_configDir);
        var path = Path.Combine(_configDir, FileName);
        File.WriteAllText(path, JsonSerializer.Serialize(new ContextDocument(id.Value)));
    }

    /// <summary>Removes the persistent context file.</summary>
    public void Clear()
    {
        var path = Path.Combine(_configDir, FileName);
        if (File.Exists(path))
            File.Delete(path);
    }

    private static string DefaultConfigDir()
    {
        var env = Environment.GetEnvironmentVariable("RELAUNCHER_CONFIG_DIR");
        if (!string.IsNullOrEmpty(env))
            return env;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".config", "relauncher");
    }

    private sealed record ContextDocument([property: JsonPropertyName("game")] string? Game);
}