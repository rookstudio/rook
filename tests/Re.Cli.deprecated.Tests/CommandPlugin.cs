using Re.Abi;
using Re.Cli;
using Re.Cli.Commands;
using Re.Contracts.Games;
using Re.Host;
using Re.Testing;

namespace Re.Cli.Tests;

/// <summary>A plugin that registers a command via <c>AddCommand</c>, proving the dispatcher
/// consumes the plugin command registry end-to-end.</summary>
public sealed class CommandPlugin : IPlugin
{
    public static readonly PluginId Id = new("test.command");

    public void Configure(IPluginBuilder builder)
        => builder.AddCommand<TestEchoCommand, TestEchoInput, TestEchoOutput>();

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

public sealed record TestEchoInput(string Value);

public sealed record TestEchoOutput(string Message);

/// <summary>A command that also exercises the execution context (prompt surface is a stub in
/// v0.2 — see PendingInvariants).</summary>
[Command("test.echo")]
public sealed class TestEchoCommand : ICommand<TestEchoInput, TestEchoOutput>
{
    public Task<TestEchoOutput> HandleAsync(TestEchoInput input, IExecutionContext context, CancellationToken ct)
        => Task.FromResult(new TestEchoOutput(input.Value));
}