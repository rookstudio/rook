using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Host;

namespace Re.Cli.Tests;

/// <summary>Locks the declaration builder: correct declarations from attributes, id-type
/// detection, and the fail-fast registration errors (malformed TIn throws at registration,
/// never at runtime).</summary>
public class CommandDeclarationBuilderTests
{
    public enum Flavor
    {
        Vanilla,
        Fabric,
    }

    [Command("test.sample", Summary = "sample")]
    public sealed record SampleInput(
        [property: Argument("name", Effect = ParamEffect.Write)] string Name,
        [property: Option("--flavor", "-f")] Flavor Flavor,
        [property: Flag("--force", "-x", Effect = ParamEffect.Write)] bool Force,
        [property: Argument("mod")] ModRef Mod,
        [property: Option("--id")] Guid Id,
        [property: Argument("count")] int Count);

    [Fact]
    public void BuildsDeclaration_FromAttributes()
    {
        var declaration = CommandDeclarationBuilder.Build<SampleInput>(new CommandAttribute("test.sample") { Summary = "sample" });

        declaration.Id.Value.Should().Be("test.sample");
        declaration.Summary.Should().Be("sample");
        declaration.Stability.Should().Be(Stability.Stable);
        declaration.Execution.Should().Be(CommandExecution.Standard);

        declaration.Params.Should().HaveCount(6);

        var name = declaration.Params.Single(p => p.Name == "name");
        name.Kind.Should().Be(ParamKind.Argument);
        name.WireType.Should().Be(WireType.String);
        name.Required.Should().BeTrue();
        name.Position.Should().Be(0);
        name.Effect.Should().Be(ParamEffect.Write);

        var flavor = declaration.Params.Single(p => p.Name == "flavor");
        flavor.Kind.Should().Be(ParamKind.Option);
        flavor.WireType.Should().Be(WireType.Enum);
        flavor.LongName.Should().Be("--flavor");
        flavor.ShortName.Should().Be("-f");
        flavor.Position.Should().BeNull();
        // The closed set travels as the surface spells it: member names lowercased, so completion
        // and help can offer them and the binder parses them back case-insensitively.
        flavor.EnumValues.Should().Equal("vanilla", "fabric");
        name.EnumValues.Should().BeNull("only an enum parameter carries a closed set");

        var force = declaration.Params.Single(p => p.Name == "force");
        force.Kind.Should().Be(ParamKind.Flag);
        force.WireType.Should().Be(WireType.Boolean);
        force.LongName.Should().Be("--force");
        force.Required.Should().BeFalse();
        force.Effect.Should().Be(ParamEffect.Write);

        var id = declaration.Params.Single(p => p.Name == "id");
        id.WireType.Should().Be(WireType.Guid);

        var count = declaration.Params.Single(p => p.Name == "count");
        count.WireType.Should().Be(WireType.Int32);
        count.Position.Should().Be(2);
    }

    [Fact]
    public void Execution_ComesFromTheCommandAttribute()
    {
        var declaration = CommandDeclarationBuilder.Build<SampleInput>(
            new CommandAttribute("test.sample")
            {
                Summary = "sample",
                Execution = CommandExecution.LongRunning,
                Preflight = "test.sample.plan",
            });

        declaration.Execution.Should().Be(CommandExecution.LongRunning);
        declaration.Preflight.Should().Be("test.sample.plan");
    }

    [Fact]
    public void PayloadName_ComesFromTheTypedAttribute()
    {
        var declared = CommandDeclarationBuilder.Build<SampleInput>(
            new CommandAttribute("test.sample"), typeof(TypedSampleCommand));
        var absent = CommandDeclarationBuilder.Build<SampleInput>(
            new CommandAttribute("test.sample"));

        declared.PayloadType.Should().Be(nameof(SampleView));
        absent.PayloadType.Should().BeNull();
    }

    [Fact]
    public void OpenGenericPayload_CannotBeDeclared()
    {
        var act = () => CommandDeclarationBuilder.Build<SampleInput>(
            new CommandAttribute("test.sample"), typeof(GenericPayloadCommand));

        act.Should().Throw<InvalidOperationException>().WithMessage("*cannot be a concrete*");
    }

    [Fact]
    public void IdType_DetectedAsWireId()
    {
        var declaration = CommandDeclarationBuilder.Build<SampleInput>(new CommandAttribute("test.sample") { Summary = "sample" });

        var mod = declaration.Params.Single(p => p.Name == "mod");
        mod.Kind.Should().Be(ParamKind.Argument);
        mod.WireType.Should().Be(WireType.Id);
        mod.IdTypeName.Should().Be(typeof(ModRef).AssemblyQualifiedName);
        mod.Position.Should().Be(1);
    }

    [Command("test.completing", Summary = "completing")]
    public sealed record CompletingInput(
        [property: Argument("mod-id"),
         Completer(typeof(SurfaceFixture.DisabledModsSource), Config = SurfaceFixture.EnabledFilter.Disabled, Dependencies = new[] { "mods" })]
        string ModId);

    [Fact]
    public void Completer_LandsOnDeclaration_ConfigOnRegistration()
    {
        var declaration = CommandDeclarationBuilder.Build<CompletingInput>(new CommandAttribute("test.completing"));

        var parameter = declaration.Params.Single();
        parameter.CompleterTypeName.Should().Be(typeof(SurfaceFixture.DisabledModsSource).AssemblyQualifiedName);
        parameter.Dependencies.Should().BeEquivalentTo(new[] { "mods" });

        CommandDeclarationBuilder.CompleterConfig<CompletingInput>().Should().Be(SurfaceFixture.EnabledFilter.Disabled);
    }

    [Payload(typeof(SampleView))]
    private sealed class TypedSampleCommand
    {
    }

    private sealed record SampleView(string Name);

    [Payload(typeof(GenericPayload<>))]
    private sealed class GenericPayloadCommand
    {
    }

    private sealed record GenericPayload<T>(T Value);

    [Command("test.bad", Summary = "bad")]
    public sealed record MissingAttributeInput(string Name);

    [Command("test.bad", Summary = "bad")]
    public sealed record UnsupportedTypeInput([property: Argument("when")] DateTime When);

    [Command("test.bad", Summary = "bad")]
    public sealed record FlagOnStringInput([property: Flag("--force")] string Force);

    [Command("test.bad", Summary = "bad")]
    public sealed record DuplicatePositionInput(
        [property: Argument("a", Position = 1)] string A,
        [property: Argument("b", Position = 1)] string B);

    [Fact]
    public void PropertyWithoutAttribute_Throws()
    {
        var act = () => CommandDeclarationBuilder.Build<MissingAttributeInput>(new CommandAttribute("test.bad"));
        act.Should().Throw<InvalidOperationException>().WithMessage("*Name*");
    }

    [Fact]
    public void UnsupportedPropertyType_Throws()
    {
        var act = () => CommandDeclarationBuilder.Build<UnsupportedTypeInput>(new CommandAttribute("test.bad"));
        act.Should().Throw<InvalidOperationException>().WithMessage("*When*");
    }

    [Fact]
    public void FlagOnNonBool_Throws()
    {
        var act = () => CommandDeclarationBuilder.Build<FlagOnStringInput>(new CommandAttribute("test.bad"));
        act.Should().Throw<InvalidOperationException>().WithMessage("*Force*");
    }

    [Fact]
    public void DuplicateArgumentPosition_Throws()
    {
        var act = () => CommandDeclarationBuilder.Build<DuplicatePositionInput>(new CommandAttribute("test.bad"));
        act.Should().Throw<InvalidOperationException>().WithMessage("*position 1*");
    }
}