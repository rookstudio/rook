using Re.Abi;
using Re.Contracts.Commands;
using Re.Contracts.Games;
using Re.Host;

namespace Re.Cli.Commands;

/// <summary>Selects the active game context: validates the id against the
/// <c>re.games/definitions</c> contributions, then persists; a game with no definition is
/// refused.</summary>
[Command("re.cli/game.select", Summary = "Select the game context (persistent)")]
public sealed class GameSelectCommand : ICommand<GameSelectInput, GameSelectOutput>
{
    private readonly PluginHost _host;
    private readonly GameContextResolver _resolver;

    /// <summary>Creates the command.</summary>
    public GameSelectCommand(PluginHost host, GameContextResolver resolver)
    {
        _host = host;
        _resolver = resolver;
    }

    /// <inheritdoc />
    public Task<GameSelectOutput> HandleAsync(GameSelectInput input, IExecutionContext context, CancellationToken ct)
    {
        var id = new GameId(input.GameId);
        if (!IsKnownGame(id))
            throw new InvalidOperationException(
                $"Game '{input.GameId}' is not registered: no plugin contributed a GameDefinition for it " +
                $"to the re.games/definitions extension point.");

        _resolver.Select(id);
        return Task.FromResult(new GameSelectOutput(input.GameId));
    }

    // If nothing declared the point, no game exists — the refusal above, not a fault; asking the
    // other way throws KeyNotFoundException on every first run.
    private bool IsKnownGame(GameId id)
        => _host.TryExtensionPoint<GameDefinition>(GameExtensionPoints.Definitions, out var point)
            && point.Contributions.Any(c => c.Value.Id == id);
}

/// <summary>Input for <see cref="GameSelectCommand"/>: the game id to persist.</summary>
public sealed record GameSelectInput(
    [property: Argument("game-id", help: "The game to make the active context, e.g. minecraft.")]
    string GameId);

/// <summary>Output of <see cref="GameSelectCommand"/> — the selected game id.</summary>
public sealed record GameSelectOutput(string Game);