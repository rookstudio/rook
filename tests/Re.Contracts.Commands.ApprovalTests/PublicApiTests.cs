using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using PublicApiGenerator;
using Re.Abi;

namespace Re.Contracts.Commands.ApprovalTests;

/// <summary>Locks the public API of the Re.Contracts.Commands contract package against accidental
/// drift, and locks the serializability invariant: every declaration type must round-trip through
/// System.Text.Json (the surface is data, not C# binding).</summary>
public class PublicApiTests
{
    private const string RegenerateEnvVar = "UPDATE_API_APPROVALS";
    private const string ApprovedFileName = "Re.Contracts.Commands.txt";

    [Fact]
    public void AssemblyPublicApiIsStable()
    {
        var assembly = Assembly.Load(new AssemblyName("Re.Contracts.Commands"));
        var api = assembly.GeneratePublicApi();

        if (Environment.GetEnvironmentVariable(RegenerateEnvVar) == "1")
        {
            var projectDir = FindProjectDir();
            Directory.CreateDirectory(Path.Combine(projectDir, "ApprovedApi"));
            File.WriteAllText(Path.Combine(projectDir, "ApprovedApi", ApprovedFileName), api);
            return;
        }

        var approvedPath = Path.Combine(AppContext.BaseDirectory, "ApprovedApi", ApprovedFileName);
        if (!File.Exists(approvedPath))
        {
            var receivedPath = Path.Combine(AppContext.BaseDirectory, "ApprovedApi",
                $"{Path.GetFileNameWithoutExtension(ApprovedFileName)}.received.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(receivedPath)!);
            File.WriteAllText(receivedPath, api);
            Assert.Fail(
                $"No approved API file '{ApprovedFileName}'. Generated '{Path.GetFullPath(receivedPath)}'. " +
                $"Review it, commit it as ApprovedApi/{ApprovedFileName}, or rerun with {RegenerateEnvVar}=1.");
        }

        var approved = File.ReadAllText(approvedPath);
        Assert.Equal(approved, api);
    }

    [Fact]
    public void DeclarationRoundTripsThroughJson()
    {
        var declaration = new CommandDeclaration(
            new CommandId("re.cli/game.select"),
            "Select the game context (persistent)",
            Stability.Stable,
            new[]
            {
                new ParamDeclaration(
                    "game-id", ParamKind.Argument, WireType.String, Required: true,
                    Position: 0, LongName: null, ShortName: null, Help: "the game id",
                    CompleterTypeName: null, Dependencies: null, IdTypeName: null),
                new ParamDeclaration(
                    "flavor", ParamKind.Option, WireType.Enum, Required: false,
                    Position: null, LongName: "--flavor", ShortName: "-f", Help: "flavor",
                    CompleterTypeName: "Acme.Sources.FlavorSource", Dependencies: new[] { "game-id" },
                    IdTypeName: null),
            });

        var json = JsonSerializer.Serialize(declaration);

        var roundTrip = JsonSerializer.Deserialize<CommandDeclaration>(json);
        roundTrip.Should().BeEquivalentTo(declaration);
    }

    private static string FindProjectDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Re.Contracts.Commands.ApprovalTests.csproj")))
            dir = dir.Parent;
        return dir!.FullName;
    }
}