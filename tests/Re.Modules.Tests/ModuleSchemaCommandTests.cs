using System.Globalization;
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

/// <summary>The manifest schema is a published contract: the command must hand over the exact
/// embedded document, write the same bytes when asked, and label the typed payload a client reads
/// instead of parsing prose.</summary>
public sealed class ModuleSchemaCommandTests
{
    [Fact]
    public async Task SchemaOperation_ReturnsTheDocumentAndTypedPayload()
    {
        using var tree = new TempTree();
        var operations = Operations(tree.Root);

        var result = await operations.ExecuteAsync(
            "module.schema", new ModuleSchemaInput(), new NoContext(), CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        var view = result.Payload.Should().BeOfType<ModuleSchemaView>().Subject;
        view.ManifestSchemaVersion.Should().Be(ModuleManifest.CurrentSchemaVersion);
        view.MinimumManifestSchemaVersion.Should().Be(ModuleManifest.MinimumSchemaVersion);
        view.Dialect.Should().Be(ModuleManifestSchema.Dialect);
        view.Path.Should().BeEmpty("nothing was written");
        view.Schema.Should().Be(ModuleManifestSchema.Text);

        var field = result.Fields.Should().ContainSingle().Subject;
        field.Label.Should().BeEmpty("the plain surface prints the document as prose, not a labelled value");
        field.Value.Should().Be(ModuleManifestSchema.Text);

        using var document = JsonDocument.Parse(field.Value!);
        var root = document.RootElement;
        root.GetProperty("$schema").GetString().Should().Be(ModuleManifestSchema.Dialect);
        root.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        var required = root.GetProperty("required").EnumerateArray()
            .Select(entry => entry.GetString()).ToArray();
        required.Should().BeEquivalentTo(["schemaVersion", "id", "assembly", "entry"]);
        var properties = root.GetProperty("properties").EnumerateObject()
            .Select(property => property.Name).ToArray();
        properties.Should().Contain(
        [
            "id", "assembly", "entry", "after", "afterOptional", "requires", "packageFormat", "schemaVersion", "kind",
            "distribution", "execution", "version", "minHostApi", "contractVersion",
            "permissions", "settings", "platforms", "capabilities", "contributes", "sha256",
            "signature", "signatureAlgorithm", "signatureVersion", "files",
        ]);
    }

    [Fact]
    public async Task SchemaOperation_WritesTheExactDocumentWhenOutputIsGiven()
    {
        using var tree = new TempTree();
        var path = tree.PathFor("out/module.schema.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var operations = Operations(tree.Root);

        var result = await operations.ExecuteAsync(
            "module.schema",
            new ModuleSchemaInput(path),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        var view = result.Payload.Should().BeOfType<ModuleSchemaView>().Subject;
        view.Path.Should().Be(Path.GetFullPath(path));
        File.ReadAllText(path).Should().Be(ModuleManifestSchema.Text);
        result.Fields.Should().Contain(field => field.Label == "Path" && field.Value == view.Path);
        result.Fields.Should().Contain(field =>
            field.Label == "Schema version"
            && field.Value == ModuleManifest.CurrentSchemaVersion.ToString(CultureInfo.InvariantCulture));
    }

    private static ModuleManagementOperations Operations(string root) =>
        new(new ModuleDeployment(root, ModuleTrustPolicy.Permissive), new ModuleServices());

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
