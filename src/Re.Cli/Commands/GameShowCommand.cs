using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Cli.Commands;

/// <summary>Shows the resolved game context (<c>--game</c> flag &gt; persistent file &gt; none).
/// Reads context; never mutates the persistent file.</summary>
/// <remarks>Mounted as the bare <c>game</c> command, not <c>game show</c>: it both answers on its
/// own and hosts <c>select</c> as a subcommand, which is how <c>rl game</c> keeps meaning "show me
/// the context" now that a command's declared path is the path the user types.</remarks>
[Command("re.cli/game", Summary = "Show the selected game context")]
public sealed class GameShowCommand : ICommand<GameShowInput, GameShowOutput>
{
    private readonly GameContextResolver _resolver;

    /// <summary>Creates the command.</summary>
    public GameShowCommand(GameContextResolver resolver) => _resolver = resolver;

    /// <inheritdoc />
    public Task<GameShowOutput> HandleAsync(GameShowInput input, IExecutionContext context, CancellationToken ct)
    {
        var game = _resolver.Resolve(input.Game);
        return Task.FromResult(new GameShowOutput(game?.Value));
    }
}

/// <summary>Input for <see cref="GameShowCommand"/>: the optional <c>--game</c> flag, transient
/// and never persisted.</summary>
public sealed record GameShowInput([property: Option("--game")] string? Game);

/// <summary>Output of <see cref="GameShowCommand"/>; <see cref="Game"/> is null when no context
/// is selected.</summary>
public sealed record GameShowOutput(string? Game);