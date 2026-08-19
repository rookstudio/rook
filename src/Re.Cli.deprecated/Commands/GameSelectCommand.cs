using Re.Abi;
using Re.Contracts.Games;
using Re.Host;

namespace Re.Cli.Commands;

/// <summary>Selects the active game context. Validates the requested id against the
/// <c>re.games/definitions</c> contributions (a game plugin must have registered a
/// <see cref="GameDefinition"/>), then persists the selection. A game that registered no
/// definition is refused with a clear error — there is no plugin-list fallback.</summary>
[Command("re.cli/game.select", Summary = "Select the active game context")]
public sealed class GameSelectCommand : ICommand<GameSelectInput, GameSelectOutput>
{
    private readonly PluginHost _host;
    private readonly GameContextResolver _resolver;

    /// <summary>Creates the command.</summary>
    public GameSelectCommand(CliCommandContext context)
    {
        _host = context.Host;
        _resolver = context.Resolver;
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

    private bool IsKnownGame(GameId id)
    {
        // The point is declared by the game-contract owner; if nothing declared it, no game exists.
        var point = _host.ExtensionPoint<GameDefinition>(GameExtensionPoints.Definitions);
        return point.Contributions.Any(c => c.Value.Id == id);
    }
}

/// <summary>Input for <see cref="GameSelectCommand"/>.</summary>
public sealed record GameSelectInput(string GameId);

/// <summary>Output of <see cref="GameSelectCommand"/> — the selected game id.</summary>
public sealed record GameSelectOutput(string Game);