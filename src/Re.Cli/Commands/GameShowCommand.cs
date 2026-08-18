using Re.Abi;

namespace Re.Cli.Commands;

/// <summary>Shows the resolved game context (<c>--game</c> flag &gt; persistent file &gt; none).
/// Reads context; never mutates the persistent file.</summary>
[Command("re.cli/game.show", Summary = "Show the active game context")]
public sealed class GameShowCommand : ICommand<GameShowInput, GameShowOutput>
{
    private readonly GameContextResolver _resolver;

    /// <summary>Creates the command.</summary>
    public GameShowCommand(CliCommandContext context) => _resolver = context.Resolver;

    /// <inheritdoc />
    public Task<GameShowOutput> HandleAsync(GameShowInput input, IExecutionContext context, CancellationToken ct)
    {
        var game = _resolver.Resolve(input.FlagGame);
        return Task.FromResult(new GameShowOutput(game?.Value));
    }
}

/// <summary>Input for <see cref="GameShowCommand"/>.</summary>
public sealed record GameShowInput(string? FlagGame = null);

/// <summary>Output of <see cref="GameShowCommand"/>; <see cref="Game"/> is null when no context
/// is selected.</summary>
public sealed record GameShowOutput(string? Game);