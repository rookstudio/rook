using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Contracts.Commands;
using Re.Host;
using Re.Testing;
using Respect.CommandLine;

namespace Re.Cli.Tests;

public sealed class WorkerPromptTests
{
    private static readonly PluginId PromptPluginId = new("test.prompt");

    [Fact]
    public async Task Worker_prompt_round_trips_an_isolated_command_through_the_host_channel()
    {
        var host = new PluginHost(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault(),
            prompt: new WorkerPrompt(isInteractive: true));
        host.AddPlugin(PromptPluginId, new PromptPlugin(), TrustLevel.Trusted);
        await host.BuildAsync();
        var worker = ReCliApplication.CreateIsolatedWorker(
            host,
            new HashSet<string>([PromptPluginId.Value]),
            new ApplicationOptions
            {
                Name = "rl-test",
                Summary = "test",
                Terminal = TerminalCapabilities.Plain,
            });

        var request =
            "{\"protocol\":1,\"type\":\"invoke\",\"id\":\"1\",\"commandId\":\"test.ask\","
            + "\"commandPath\":[\"ask\"],\"values\":{\"entries\":[{\"name\":\"question\","
            + "\"source\":\"CommandLine\",\"occurrences\":1,\"values\":[{\"kind\":\"string\","
            + "\"text\":\"Who?\"}]}]}}";
        var answer =
            "{\"protocol\":1,\"type\":\"hostCallResult\",\"id\":\"host-1\",\"payload\":\"Ada\"}";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(request + "\n" + answer + "\n"));
        using var output = new MemoryStream();

        var exit = await worker.RunAsync(input, output, CancellationToken.None);

        exit.Should().Be(0);
        var lines = Encoding.UTF8.GetString(output.ToArray())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        using var hostCall = FindFrame(lines, "hostCall");
        hostCall.RootElement.GetProperty("method").GetString().Should().Be("prompt.ask");
        hostCall.RootElement.GetProperty("payload").GetProperty("label").GetString().Should().Be("Who?");
        using var result = FindFrame(lines, "result");
        result.RootElement.GetProperty("exitCode").GetInt32().Should().Be(0);
        lines.Should().Contain(line => line.Contains("Ada", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Worker_prompt_protocol_routes_each_intent_to_the_host_prompt()
    {
        var prompt = new RecordingPrompt();
        var cancellationToken = CancellationToken.None;

        var confirmed = await WorkerPromptProtocol.HandleAsync(
            prompt,
            WorkerPromptProtocol.ConfirmMethod,
            new JsonObject { ["question"] = "Continue?", ["defaultValue"] = true },
            cancellationToken);
        confirmed!.GetValue<bool>().Should().BeTrue();

        var asked = await WorkerPromptProtocol.HandleAsync(
            prompt,
            WorkerPromptProtocol.AskMethod,
            new JsonObject { ["label"] = "Name", ["defaultValue"] = "Steve" },
            cancellationToken);
        asked!.GetValue<string>().Should().Be("Ada");

        var secret = await WorkerPromptProtocol.HandleAsync(
            prompt,
            WorkerPromptProtocol.SecretMethod,
            new JsonObject { ["label"] = "Token" },
            cancellationToken);
        secret!.GetValue<string>().Should().Be("s3cret");

        var selected = await WorkerPromptProtocol.HandleAsync(
            prompt,
            WorkerPromptProtocol.SelectMethod,
            new JsonObject
            {
                ["label"] = "Loader",
                ["options"] = new JsonArray("vanilla", "fabric"),
            },
            cancellationToken);
        selected!.GetValue<int>().Should().Be(1);

        var shown = await WorkerPromptProtocol.HandleAsync(
            prompt,
            WorkerPromptProtocol.ShowMethod,
            new JsonObject
            {
                ["title"] = "Sign in",
                ["lines"] = new JsonArray("Open the URL"),
            },
            cancellationToken);
        shown.Should().BeNull();

        prompt.Calls.Should().Equal(
            "confirm:Continue?:True",
            "ask:Name:Steve",
            "secret:Token:",
            "select:Loader:vanilla|fabric",
            "show:Sign in:Open the URL");
    }

    private static JsonDocument FindFrame(IEnumerable<string> lines, string type)
    {
        var line = lines.Single(line =>
        {
            using var document = JsonDocument.Parse(line);
            return document.RootElement.GetProperty("type").GetString() == type;
        });
        return JsonDocument.Parse(line);
    }

    private sealed class PromptPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
            => builder.AddCommand<AskCommand, AskInput, AskOutput>();

        public Task ActivateAsync(IActivationContext context, CancellationToken ct)
            => Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct)
            => Task.CompletedTask;
    }

    [Command("test.ask", Summary = "Ask the host a question")]
    private sealed class AskCommand : ICommand<AskInput, AskOutput>
    {
        public async Task<AskOutput> HandleAsync(
            AskInput input, IExecutionContext context, CancellationToken ct)
        {
            if (!context.CanPrompt)
                throw new InvalidOperationException("the worker prompt should be interactive");
            var answer = await context.Prompt.AskAsync(input.Question, ct: ct);
            return new AskOutput(answer ?? string.Empty);
        }
    }

    private sealed record AskInput([property: Argument("question")] string Question);

    private sealed record AskOutput(string Answer);

    private sealed class RecordingPrompt : IPrompt
    {
        public List<string> Calls { get; } = [];

        public bool IsInteractive => true;

        public Task<bool> ConfirmAsync(
            string question, bool defaultValue = false, CancellationToken ct = default)
        {
            Calls.Add($"confirm:{question}:{defaultValue}");
            return Task.FromResult(true);
        }

        public Task<string?> AskAsync(
            string label, string? defaultValue = null, CancellationToken ct = default)
        {
            Calls.Add($"ask:{label}:{defaultValue}");
            return Task.FromResult<string?>("Ada");
        }

        public Task<string?> AskSecretAsync(
            string label, string? defaultValue = null, CancellationToken ct = default)
        {
            Calls.Add($"secret:{label}:{defaultValue}");
            return Task.FromResult<string?>("s3cret");
        }

        public Task<int?> SelectAsync(
            string label, IReadOnlyList<string> options, CancellationToken ct = default)
        {
            Calls.Add($"select:{label}:{string.Join('|', options)}");
            return Task.FromResult<int?>(1);
        }

        public Task ShowAsync(
            string title, IReadOnlyList<string> lines, CancellationToken ct = default)
        {
            Calls.Add($"show:{title}:{string.Join('|', lines)}");
            return Task.CompletedTask;
        }
    }
}
