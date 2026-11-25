using Re.Abi;
using Re.Contracts.Commands;
using Re.Vocab.Core;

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
/// is selected. A human surface names the discovery path when nothing is selected, while the
/// machine-readable shape stays <c>game: null</c>.</summary>
public sealed record GameShowOutput(string? Game) : IPresentableResult
{
    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe() => Game is null
        ?
        [
            new ResultField("Game", "no game is selected"),
            new ResultField(
                "Next", "run 'rl status' to see the next command for each installed game"),
        ]
        : [new ResultField("Game", Game)];
}