using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Host;
using Re.Surface;
using Re.Surface.Commands;

namespace Re.Surface.Spectre.Tests;

/// <summary>An id-type for parser tests: a record struct with a single public string ctor.</summary>
public readonly record struct TaskRef(string Value)
{
    public override string ToString() => Value;
}

/// <summary>Locks the declarative tokenizer: verb resolution (family words, exact verbs),
/// options/flags, positional binding, value typing and the failure modes.</summary>
public class SpectreCommandLineParserTests
{
    [Command("test.types", Summary = "typed")]
    public sealed record TypesInput(
        [property: Argument("count")] int Count,
        [property: Argument("task-ref")] TaskRef TaskRef,
        [property: Option("--id")] Guid Id,
        [property: Flag("--force")] bool Force);

    private static IReadOnlyList<CommandDeclaration> Declarations() => new[]
    {
        CommandDeclarationBuilder.Build<GameShowInput>(new CommandAttribute("re.cli/game.show") { Summary = "Show the selected game context" }),
        CommandDeclarationBuilder.Build<GameSelectInput>(new CommandAttribute("re.cli/game.select") { Summary = "Select the game context (persistent)" }),
        CommandDeclarationBuilder.Build<PluginListInput>(new CommandAttribute("re.cli/plugin.list") { Summary = "List installed plugins" }),
        CommandDeclarationBuilder.Build<TypesInput>(new CommandAttribute("test.types")),
    };

    private static Task<ParseResult> Parse(params string[] args)
        => new SpectreCommandLineParser().ParseAsync(args, Declarations(), CancellationToken.None);

    [Fact]
    public async Task BareGameWord_ResolvesGameShow()
    {
        var result = await Parse("game");

        var ok = result.Should().BeOfType<ParseResult.Ok>().Subject;
        ok.Id.Value.Should().Be("re.cli/game.show");
        ok.Values.Should().BeEmpty();
    }

    [Fact]
    public async Task JsonFlag_BeforeCommand_IsTolerated()
    {
        var result = await Parse("--json", "game");

        var ok = result.Should().BeOfType<ParseResult.Ok>().Subject;
        ok.Id.Value.Should().Be("re.cli/game.show");
    }

    [Fact]
    public async Task GameSelect_BindsPositionalArgument()
    {
        var result = await Parse("game", "select", "minecraft");

        var ok = result.Should().BeOfType<ParseResult.Ok>().Subject;
        ok.Id.Value.Should().Be("re.cli/game.select");
        ok.Values["game-id"].Should().Be("minecraft");
    }

    [Fact]
    public async Task UnknownOption_IsError()
    {
        var result = await Parse("game", "--bogus");

        var error = result.Should().BeOfType<ParseResult.Error>().Subject;
        error.Message.Should().Contain("unknown option 'bogus'").And.Contain("re.cli/game.show");
    }

    [Fact]
    public async Task UnknownCommand_IsError()
    {
        var result = await Parse("nope");

        var error = result.Should().BeOfType<ParseResult.Error>().Subject;
        error.Message.Should().Contain("unknown command 'nope'");
    }

    [Fact]
    public async Task MissingRequiredArgument_IsError()
    {
        var result = await Parse("game", "select");

        var error = result.Should().BeOfType<ParseResult.Error>().Subject;
        error.Message.Should().Contain("missing required argument 'game-id'");
    }

    [Fact]
    public async Task Int_Guid_AndIdType_ParseToTypedValues()
    {
        var id = Guid.NewGuid();
        var result = await Parse("types", "7", "minecraft", "--id", id.ToString());

        var ok = result.Should().BeOfType<ParseResult.Ok>().Subject;
        ok.Values["count"].Should().Be(7);
        ok.Values["task-ref"].Should().Be("minecraft"); // id-type travels as its string
        ok.Values["id"].Should().Be(id);
    }

    [Fact]
    public async Task Flag_SetsTrue_WithoutValue()
    {
        var result = await Parse("types", "7", "minecraft", "--id", Guid.NewGuid().ToString(), "--force");

        var ok = result.Should().BeOfType<ParseResult.Ok>().Subject;
        ok.Values["force"].Should().Be(true);
    }

    [Fact]
    public async Task DoubleDash_EndsOptionParsing()
    {
        var result = await Parse("types", "7", "--", "--force");

        var ok = result.Should().BeOfType<ParseResult.Ok>().Subject;
        ok.Values["task-ref"].Should().Be("--force"); // bound as a positional after '--'
        ok.Values.ContainsKey("force").Should().BeFalse();
    }

    [Fact]
    public async Task InvalidInteger_IsError()
    {
        var result = await Parse("types", "not-a-number");

        var error = result.Should().BeOfType<ParseResult.Error>().Subject;
        error.Message.Should().Contain("not a valid integer");
    }
}