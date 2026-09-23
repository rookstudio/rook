using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Cli.Commands;

/// <summary>Shows the resolved game context (<c>--game</c> flag &gt; persistent file &gt; none);
/// reads, never mutates. Mounted as the bare <c>game</c> command, which answers on its own while
/// hosting <c>select</c> as a subcommand.</summary>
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
public sealed record GameShowInput(
    [property: Option("--game", help:
        "Resolve as if this game were the context, without persisting the choice.")]
    string? Game);

/// <summary>Output of <see cref="GameShowCommand"/>; <see cref="Game"/> is null when no context
/// is selected.</summary>
public sealed record GameShowOutput(string? Game);