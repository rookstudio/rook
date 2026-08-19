using Re.Abi;

namespace Re.Cli.Commands;

/// <summary>End-to-end demo command: CLI parse → dispatcher → container → ICommand → TOut →
/// render. Echoes a greeting for <see cref="HelloInput.Name"/>.</summary>
[Command("re.cli/hello", Summary = "Greet a user (end-to-end dispatch demo)")]
public sealed class HelloCommand : ICommand<HelloInput, HelloOutput>
{
    /// <inheritdoc />
    public Task<HelloOutput> HandleAsync(HelloInput input, IExecutionContext context, CancellationToken ct)
        => Task.FromResult(new HelloOutput($"Привет, {input.Name}!"));
}

/// <summary>Input for <see cref="HelloCommand"/>.</summary>
public sealed record HelloInput(string Name);

/// <summary>Output of <see cref="HelloCommand"/>.</summary>
public sealed record HelloOutput(string Message);