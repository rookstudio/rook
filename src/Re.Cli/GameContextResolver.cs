using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Abi;
using Re.Contracts.Games;

namespace Re.Cli;

/// <summary>Resolves the active game context: a transient flag, then durable product state, then a
/// one-time import of the legacy config file.</summary>
public sealed class GameContextResolver
{
    internal const string FileName = "context.json";

    private const int CurrentSchemaVersion = 1;
    private static readonly EntityRef SelectionEntity = new("re.cli.game-context", "selection");
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _configDir;
    private readonly IStore? _store;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Creates a legacy file-backed resolver over the default config directory.</summary>
    public GameContextResolver()
        : this(DefaultConfigDir())
    {
    }

    /// <summary>Creates a legacy file-backed resolver over an explicit config directory.</summary>
    public GameContextResolver(string configDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDir);
        _configDir = configDir;
    }

    /// <summary>Creates a durable resolver and imports an existing legacy file on first read.</summary>
    public GameContextResolver(IStore store)
        : this(store, DefaultConfigDir())
    {
    }

    /// <summary>Creates a durable resolver with an explicit legacy import directory.</summary>
    public GameContextResolver(IStore store, string configDir)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(configDir);
        _store = store;
        _configDir = configDir;
    }

    /// <summary>Resolves the active game id without persisting a transient flag.</summary>
    public GameId? Resolve(string? flagGame)
        => flagGame is { Length: > 0 } ? new GameId(flagGame) : Current;

    /// <summary>Resolves the active game id asynchronously.</summary>
    public async Task<GameId?> ResolveAsync(string? flagGame, CancellationToken ct = default)
        => flagGame is { Length: > 0 }
            ? new GameId(flagGame)
            : await GetCurrentAsync(ct).ConfigureAwait(false);

    /// <summary>The persistent selection, or null when none exists.</summary>
    public GameId? Current => GetCurrentAsync().GetAwaiter().GetResult();

    /// <summary>Reads durable state, importing the legacy file exactly once after a successful write.</summary>
    public async Task<GameId?> GetCurrentAsync(CancellationToken ct = default)
    {
        if (_store is null)
            return ReadLegacy();

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = await _store.GetAsync<GameContextState>(SelectionEntity, ct).ConfigureAwait(false);
            if (current is not null)
                return Validate(current);

            return await ImportLegacyAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Persists <paramref name="id"/> as the active game context.</summary>
    public void Select(GameId id) => SelectAsync(id).GetAwaiter().GetResult();

    /// <summary>Persists <paramref name="id"/> asynchronously.</summary>
    public async Task SelectAsync(GameId id, CancellationToken ct = default)
    {
        if (_store is null)
        {
            Directory.CreateDirectory(_configDir);
            File.WriteAllText(LegacyPath, JsonSerializer.Serialize(new ContextDocument(id.Value)));
            return;
        }

        await _store.SetAsync(
            SelectionEntity,
            new GameContextState(CurrentSchemaVersion, id.Value),
            ct).ConfigureAwait(false);
    }

    /// <summary>Removes the persistent selection.</summary>
    public void Clear() => ClearAsync().GetAwaiter().GetResult();

    /// <summary>Removes the persistent selection asynchronously.</summary>
    public async Task ClearAsync(CancellationToken ct = default)
    {
        if (_store is null)
        {
            if (File.Exists(LegacyPath))
                File.Delete(LegacyPath);
            return;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _store.SetAsync(
                SelectionEntity,
                new GameContextState(CurrentSchemaVersion, null),
                ct).ConfigureAwait(false);
            if (File.Exists(LegacyPath))
                File.Delete(LegacyPath);
        }
        finally
        {
            _gate.Release();
        }
    }

    private string LegacyPath => Path.Combine(_configDir, FileName);

    private async Task<GameId?> ImportLegacyAsync(CancellationToken ct)
    {
        if (!File.Exists(LegacyPath))
            return null;

        var game = ReadLegacy();
        if (game is null)
            return null;

        await _store!.SetAsync(
            SelectionEntity,
            new GameContextState(CurrentSchemaVersion, game.Value.Value),
            ct).ConfigureAwait(false);

        // The durable write is the import commit. Removing the source before it succeeds would lose
        // the only evidence; a deletion failure is harmless because durable state wins on later reads.
        try
        {
            File.Delete(LegacyPath);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return game;
    }

    private GameId? ReadLegacy()
    {
        if (!File.Exists(LegacyPath))
            return null;

        try
        {
            var doc = JsonSerializer.Deserialize<ContextDocument>(File.ReadAllText(LegacyPath), ReadOptions);
            return doc?.Game is { Length: > 0 } game ? new GameId(game) : null;
        }
        catch (JsonException ex)
        {
            throw new GameContextException(
                $"Legacy game context '{LegacyPath}' is corrupt. Preserve or repair the file before retrying.",
                LegacyPath,
                ex);
        }
    }

    private static GameId? Validate(GameContextState state)
    {
        if (state.SchemaVersion != CurrentSchemaVersion)
            throw new GameContextException(
                $"Game context schema version {state.SchemaVersion} is unsupported; expected {CurrentSchemaVersion}.");

        return state.Game is { Length: > 0 } game ? new GameId(game) : null;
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

    private sealed record GameContextState(
        [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
        [property: JsonPropertyName("game")] string? Game);
}

/// <summary>Indicates that persisted game context cannot be read without risking evidence loss.</summary>
public sealed class GameContextException : InvalidOperationException
{
    /// <summary>Creates a context persistence diagnostic.</summary>
    public GameContextException(string message, string? path = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Path = path;
    }

    /// <summary>The legacy file requiring repair, when applicable.</summary>
    public string? Path { get; }
}
