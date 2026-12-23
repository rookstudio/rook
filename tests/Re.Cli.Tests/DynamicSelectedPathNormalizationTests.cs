using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Contracts.Commands;
using Re.Host;
using Re.LauncherHost;
using Respect.CommandLine;

namespace Re.Cli.Tests;

internal sealed record SelectedPathCliInput(
    [property: Argument("source", Control = ParamControl.File)] string? Source = null,
    [property: Option("--destination", Control = ParamControl.File, Effect = ParamEffect.Write)]
    string? Destination = null,
    [property: Option("--root", Control = ParamControl.Directory, Effect = ParamEffect.Write)]
    string? Root = null,
    [property: Option("--label")] string? Label = null,
    [property: Flag("--allow-launch", Effect = ParamEffect.Process)] bool AllowLaunch = false);

public sealed class DynamicSelectedPathNormalizationTests
{
    private const string SourceId = "dyn.path";

    private static readonly CommandDeclaration Declaration = CommandDeclarationBuilder.Build<
        SelectedPathCliInput>(
        new CommandAttribute("dyn.path/probe")
        {
            Summary = "Selected-path normalization fixture.",
        });

    [Fact]
    public void NormalizeSelectedPathValue_NormalizesRelativeStringsAndCollections()
    {
        var file = Declaration.Params.Single(parameter => parameter.Name == "destination");
        var directory = Declaration.Params.Single(parameter => parameter.Name == "root");
        var text = Declaration.Params.Single(parameter => parameter.Name == "label");
        var relative = Path.Combine(".rook-cli-path-test", "input.bin");
        var expected = Path.GetFullPath(relative);
        var absolute = Path.GetFullPath(Path.Combine(".rook-cli-path-test", "absolute.bin"));

        RespectAdapter.NormalizeSelectedPathValue(file, relative).Should().Be(expected);
        RespectAdapter.NormalizeSelectedPathValue(directory, relative).Should().Be(expected);
        RespectAdapter.NormalizeSelectedPathValue(text, relative).Should().Be(relative);
        RespectAdapter.NormalizeSelectedPathValue(file, absolute).Should().Be(absolute);

        RespectAdapter.NormalizeSelectedPathValue(file, new[] { relative, absolute })
            .Should().BeEquivalentTo(new[] { expected, absolute });
        RespectAdapter.NormalizeSelectedPathValue(file, new object?[] { relative, null, 7 })
            .Should().BeEquivalentTo(new object?[] { expected, null, 7 });
    }

    [Fact]
    public void NormalizeSelectedPathValue_KeepsAbsentEmptyAndInvalidValuesUnchanged()
    {
        var file = Declaration.Params.Single(parameter => parameter.Name == "destination");
        var overlong = new string('a', 4097);
        const string invalid = "relative/\u0001bad";

        RespectAdapter.NormalizeSelectedPathValue(file, null).Should().BeNull();
        RespectAdapter.NormalizeSelectedPathValue(file, string.Empty).Should().Be(string.Empty);
        RespectAdapter.NormalizeSelectedPathValue(file, "   ").Should().Be("   ");
        RespectAdapter.NormalizeSelectedPathValue(file, invalid).Should().Be(invalid);
        RespectAdapter.NormalizeSelectedPathValue(file, overlong).Should().Be(overlong);
    }

    [Fact]
    public void NormalizeSelectedPathValue_NormalizesJsonArraysAndDerivesGuestConsent()
    {
        var file = Declaration.Params.Single(parameter => parameter.Name == "destination");
        var relativeA = Path.Combine(".rook-cli-path-array-a", "a.bin");
        var relativeB = Path.Combine(".rook-cli-path-array-b", "b.bin");
        var absolute = Path.GetFullPath(Path.Combine(".rook-cli-path-array", "c.bin"));
        const string invalid = "bad\u0001path";

        var source = JsonSerializer.SerializeToElement(
            new object?[] { relativeA, null, string.Empty, relativeB, absolute, invalid });
        var normalized = RespectAdapter.NormalizeSelectedPathValue(file, source)
            .Should().BeOfType<JsonElement>().Subject;

        normalized.ValueKind.Should().Be(JsonValueKind.Array);
        var items = normalized.EnumerateArray().ToArray();
        items[0].GetString().Should().Be(Path.GetFullPath(relativeA));
        items[1].ValueKind.Should().Be(JsonValueKind.Null);
        items[2].GetString().Should().Be(string.Empty);
        items[3].GetString().Should().Be(Path.GetFullPath(relativeB));
        items[4].GetString().Should().Be(absolute);
        items[5].GetString().Should().Be(invalid);

        var consent = GuestDispatchConsent.Derive(
            Declaration,
            new Dictionary<string, object?> { ["destination"] = normalized });
        consent.Should().NotBeNull();
        consent!.AllowsWritePath(Path.GetFullPath(relativeA)).Should().BeTrue();
        consent.AllowsWritePath(Path.GetFullPath(relativeB)).Should().BeTrue();
        consent.AllowsWritePath(absolute).Should().BeTrue();
        consent.AllowsReadPath(Path.GetFullPath(relativeA)).Should().BeTrue();
        consent.AllowsWritePath(Path.GetFullPath(relativeA) + ".extra").Should().BeFalse();

        RespectAdapter.NormalizeSelectedPathValue(file, JsonSerializer.SerializeToElement(relativeA))
            .Should().BeOfType<JsonElement>().Which.GetString()
            .Should().Be(Path.GetFullPath(relativeA));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CliResolvesRelativeFileAndDirectoryOptionsBeforeGuestDispatch(bool inlineOption)
    {
        var source = new RecordingSource();
        var (app, output, _) = await CreateAppAsync(source);
        var rootName = ".rook-cli-path-" + Guid.NewGuid().ToString("N");
        var relativeSource = Path.Combine(rootName, "source.txt");
        var relativeDestination = Path.Combine(rootName, "out", "result.bin");
        var relativeRoot = Path.Combine(rootName, "directory");
        var relativeLabel = Path.Combine("keep", "relative-label.txt");

        string[] destinationArgs = inlineOption
            ? ["--destination=" + relativeDestination]
            : ["--destination", relativeDestination];
        string[] args =
        [
            "probe",
            relativeSource,
            .. destinationArgs,
            "--root",
            relativeRoot,
            "--label",
            relativeLabel,
        ];

        var previous = Spectre.Console.AnsiConsole.Console;
        Spectre.Console.AnsiConsole.Console = Spectre.Console.AnsiConsole.Create(
            new Spectre.Console.AnsiConsoleSettings
            {
                Out = new Spectre.Console.AnsiConsoleOutput(output),
            });
        int exit;
        try
        {
            exit = await app.RunAsync(args);
        }
        finally
        {
            Spectre.Console.AnsiConsole.Console = previous;
        }

        exit.Should().Be(0);
        source.LastInvocation.Should().NotBeNull();
        var invocation = source.LastInvocation!;
        invocation.Values["source"].Should().Be(Path.GetFullPath(relativeSource));
        invocation.Values["destination"].Should().Be(Path.GetFullPath(relativeDestination));
        invocation.Values["root"].Should().Be(Path.GetFullPath(relativeRoot));
        invocation.Values["label"].Should().Be(relativeLabel);
        invocation.Values["allow-launch"].Should().Be(false);

        source.LastConsent.Should().NotBeNull();
        var consent = source.LastConsent!;
        consent.AllowsReadPath(Path.GetFullPath(relativeSource)).Should().BeTrue();
        consent.AllowsWritePath(Path.GetFullPath(relativeDestination)).Should().BeTrue();
        consent.AllowsReadPath(Path.GetFullPath(relativeDestination)).Should().BeTrue();
        consent.AllowsWritePath(Path.GetFullPath(relativeSource)).Should().BeFalse();
        consent.AllowsWritePath(Path.GetFullPath(relativeRoot)).Should().BeTrue();
        consent.AllowsWritePath(Path.Combine(Path.GetFullPath(relativeRoot), "child"))
            .Should().BeFalse();
    }

    private static async Task<(CommandLineApplication App, StringWriter Output, StringWriter Error)>
        CreateAppAsync(IDynamicCommandSource source)
    {
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(ReCliPlugin.PluginId, new ReCliPlugin(host), TrustLevel.Trusted);
        await host.BuildAsync();

        var output = new StringWriter();
        var error = new StringWriter();
        var app = ReCliApplication.Create(
            host,
            new ApplicationOptions
            {
                Name = "rl-test",
                StandardOutput = output,
                StandardError = error,
                Terminal = TerminalCapabilities.Plain,
            },
            dynamicSources: [source]);
        return (app, output, error);
    }

    private sealed class RecordingSource : IDynamicCommandSource
    {
        public string Id => SourceId;

        public string CommandRoot => SourceId;

        public DynamicCommandInvocation? LastInvocation { get; private set; }

        public GuestDispatchConsent? LastConsent { get; private set; }

        public ValueTask<IReadOnlyList<CommandDeclaration>> GetCommandsAsync(
            CancellationToken ct = default) =>
            ValueTask.FromResult<IReadOnlyList<CommandDeclaration>>([Declaration]);

        public ValueTask<object?> ExecuteAsync(
            DynamicCommandInvocation invocation, CancellationToken ct = default)
        {
            LastInvocation = invocation;
            LastConsent = GuestDispatchConsent.Derive(Declaration, invocation.Values);
            return ValueTask.FromResult<object?>(null);
        }

        public ValueTask<IReadOnlyList<CompletionCandidate>> CompleteAsync(
            DynamicCompletionRequest request, CancellationToken ct = default) =>
            ValueTask.FromResult<IReadOnlyList<CompletionCandidate>>([]);
    }
}
