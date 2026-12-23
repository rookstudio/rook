using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Product;
using Re.Testing;

namespace Re.Modules.Tests;

public sealed class ModuleGrantsCommandTests
{
    [Fact]
    public async Task SchemaOperation_ReturnsTheExactDocumentAndTypedPayload()
    {
        using var tree = new TempTree();
        var operations = Operations(tree.Root);

        var result = await operations.ExecuteAsync(
            "module.grants",
            new ModuleGrantsInput(Schema: true),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        var view = result.Payload.Should().BeOfType<ModuleGrantsView>().Subject;
        view.Module.Should().BeNull();
        view.GrantCount.Should().Be(0);
        view.Summary.Should().BeEmpty();
        view.Path.Should().BeEmpty("nothing was written");
        view.Schema.Should().Be(ModuleSandboxGrantsSchema.Text);
        view.SchemaVersion.Should().Be(ModuleSandboxGrantsFile.SchemaVersion);

        var field = result.Fields.Should().ContainSingle().Subject;
        field.Label.Should().BeEmpty("the plain surface prints the document as prose");
        field.Value.Should().Be(ModuleSandboxGrantsSchema.Text);

        using var document = JsonDocument.Parse(field.Value!);
        var root = document.RootElement;
        root.GetProperty("$schema").GetString().Should().Be(ModuleSandboxGrantsSchema.Dialect);
        root.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        root.GetProperty("required").EnumerateArray().Select(item => item.GetString())
            .Should().Equal(["schemaVersion"]);
        root.GetProperty("properties").EnumerateObject().Select(property => property.Name)
            .Should().Contain(
            [
                "schemaVersion", "state", "cache", "roots", "origins",
                "credentials", "launchables", "endpoints", "exports",
            ]);
    }

    [Fact]
    public void SchemaDocument_RequiresSettingAndPlaceholderForLaunchAndToolBindings()
    {
        using var document = JsonDocument.Parse(ModuleSandboxGrantsSchema.Text);
        var definitions = document.RootElement.GetProperty("$defs");
        var grant = definitions.GetProperty("credentialGrant");
        grant.GetProperty("properties").TryGetProperty("placeholder", out var placeholder)
            .Should().BeTrue();
        placeholder.GetProperty("$ref").GetString().Should().Be("#/$defs/credentialPlaceholder");
        var placeholderDefinition = definitions.GetProperty("credentialPlaceholder");
        placeholderDefinition.GetProperty("maxLength").GetInt32().Should().Be(128);
        placeholderDefinition.GetProperty("minLength").GetInt32().Should().Be(1);

        var conditional = grant.GetProperty("allOf")[0];
        conditional.GetProperty("if").GetProperty("properties").GetProperty("usage")
            .GetProperty("const").GetString().Should().Be("http");
        conditional.GetProperty("then").GetProperty("required").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Contain(["header", "setting"]);
        conditional.GetProperty("then").GetProperty("not").GetProperty("required")
            .EnumerateArray().Select(item => item.GetString())
            .Should().Contain("placeholder");
        conditional.GetProperty("else").GetProperty("required").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Contain(["setting", "placeholder"]);
        conditional.GetProperty("else").GetProperty("not").GetProperty("anyOf")
            .EnumerateArray()
            .Select(item => item.GetProperty("required")[0].GetString())
            .Should().Contain(["header", "prefix"]);
    }

    [Fact]
    public async Task SchemaOperation_WritesTheExactDocumentWhenOutputIsGiven()
    {
        using var tree = new TempTree();
        var path = tree.PathFor("out/module-grants.schema.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var operations = Operations(tree.Root);

        var result = await operations.ExecuteAsync(
            "module.grants",
            new ModuleGrantsInput(Schema: true, Output: path),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        var view = result.Payload.Should().BeOfType<ModuleGrantsView>().Subject;
        view.Path.Should().Be(Path.GetFullPath(path));
        view.Schema.Should().Be(ModuleSandboxGrantsSchema.Text);
        Encoding.UTF8.GetString(File.ReadAllBytes(path))
            .Should().Be(ModuleSandboxGrantsSchema.Text);
        result.Fields.Should().Contain(field => field.Label == "Path" && field.Value == view.Path);
        result.Fields.Should().Contain(field =>
            field.Label == "Dialect" && field.Value == ModuleSandboxGrantsSchema.Dialect);
    }

    [Fact]
    public async Task GrantsOperation_ReportsDeclaredCountAndSummary()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "module.json"), ManifestJson());
        File.WriteAllText(
            Path.Combine(directory, "sandbox.grants.json"),
            """
            {
              "schemaVersion": 1,
              "state": [{"name": "settings", "maxBytes": 1048576}],
              "roots": [{"name": "game", "role": "game", "access": "read"}]
            }
            """);
        var operations = Operations(tree.Root);

        var result = await operations.ExecuteAsync(
            "module.grants",
            new ModuleGrantsInput(directory),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        var view = result.Payload.Should().BeOfType<ModuleGrantsView>().Subject;
        view.Module.Should().Be("external-sample");
        view.Path.Should().Be(directory);
        view.SchemaVersion.Should().Be(ModuleSandboxGrantsFile.SchemaVersion);
        view.GrantCount.Should().Be(2);
        view.Valid.Should().BeTrue();
        view.Schema.Should().BeNull();
        view.Summary.Should().Equal(
            "state settings (1048576 bytes)",
            "root game read -> game");
        result.Fields.Should().Contain(field => field.Label == "Module" && field.Value == "external-sample");
        result.Fields.Should().Contain(field => field.Label == "Version" && field.Value == "1.0.0");
        result.Fields.Should().Contain(field => field.Label == "Grants" && field.Value == "2");
        result.Fields.Where(field => field.Label == "Grant").Select(field => field.Value)
            .Should().Equal(view.Summary);
        result.Fields.Should().Contain(field => field.Label == "Path" && field.Value == directory);
    }

    [Fact]
    public async Task GrantsOperation_AcceptsACsprojPath()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        var project = Path.Combine(directory, "Module.csproj");
        File.WriteAllText(project, "<Project />");
        File.WriteAllText(Path.Combine(directory, "module.json"), ManifestJson());
        var operations = Operations(tree.Root);

        var result = await operations.ExecuteAsync(
            "module.grants",
            new ModuleGrantsInput(project),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        var view = result.Payload.Should().BeOfType<ModuleGrantsView>().Subject;
        view.Path.Should().Be(directory);
        view.GrantCount.Should().Be(0);
        view.Summary.Should().Equal("No sandbox grants declared.");
    }

    [Fact]
    public async Task GrantsOperation_AbsentFileReportsZeroAndNoGrantsMessage()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "module.json"), ManifestJson());
        var operations = Operations(tree.Root);

        var result = await operations.ExecuteAsync(
            "module.grants",
            new ModuleGrantsInput(directory),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        var view = result.Payload.Should().BeOfType<ModuleGrantsView>().Subject;
        view.GrantCount.Should().Be(0);
        view.Summary.Should().Equal("No sandbox grants declared.");
        result.Fields.Should().Contain(field =>
            field.Label == "Grant" && field.Value == "No sandbox grants declared.");
    }

    [Fact]
    public async Task GrantsOperation_InvalidGrantsReturnsAStructuredFailure()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "module.json"), ManifestJson());
        File.WriteAllText(
            Path.Combine(directory, "sandbox.grants.json"),
            """{"schemaVersion": 2}""");
        var operations = Operations(tree.Root);

        var result = await operations.ExecuteAsync(
            "module.grants",
            new ModuleGrantsInput(directory),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().NotBeNull();
        result.Error!.Message.Should().Contain("sandbox grants");
        result.Payload.Should().BeNull();
        result.Fields.Should().Contain(field =>
            field.Label == "Error" && field.Value!.Contains("sandbox grants"));
    }

    [Fact]
    public async Task GrantsOperation_PathWithoutManifestFails()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("empty");
        Directory.CreateDirectory(directory);
        var operations = Operations(tree.Root);

        var result = await operations.ExecuteAsync(
            "module.grants",
            new ModuleGrantsInput(directory),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().NotBeNull();
        result.Error!.Message.Should().Contain("module.json");
    }

    private static ModuleManagementOperations Operations(string root) =>
        new(new ModuleDeployment(root, ModuleTrustPolicy.Permissive), new ModuleServices());

    private static string ManifestJson() =>
        """
        {
          "schemaVersion": 5,
          "packageFormat": 2,
          "id": "external-sample",
          "version": "1.0.0",
          "assembly": "Re.Sample.ExternalModule.dll",
          "entry": "Re.Sample.ExternalModule.ExternalModule",
          "minHostApi": 5
        }
        """;

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.modules.tests");

        public ILogger Log => NullLogger.Instance;

        public IJobs Jobs { get; } = new InMemoryJobs();

        public IPrompt Prompt => throw new NotSupportedException();

        public IServiceProvider Services { get; } = new NoServices();

        private sealed class NoServices : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
