using System.Text;
using FluentAssertions;

namespace Re.ContractGen.Tests;

public sealed class ContractGenerationTests
{
    private static string SamplePath => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory,
        "..", "..", "..", "..", "..",
        "tools", "Re.ContractGen", "samples", "catalog-preview.schema.json"));

    [Fact]
    public void SampleSchemaGeneratesIdenticalBytesAndStableDigest()
    {
        var root = CreateTempRoot();
        try
        {
            var schema = ContractSchemaParser.Load(SamplePath);
            schema.SchemaVersion.Should().Be(ContractSchema.CurrentSchemaVersion);
            schema.Id.Should().Be("org.example.catalog");
            schema.Operations.Should().ContainSingle();
            schema.Operations[0].Id.Should().Be("org.example/catalog.preview@1");
            schema.Digest.Should().MatchRegex("^[0-9a-f]{64}$");

            var first = Path.Combine(root, "first");
            var second = Path.Combine(root, "second");
            ContractCodeGenerator.Write(schema, first);
            ContractCodeGenerator.Write(schema, second);

            var firstFiles = Directory.GetFiles(first)
                .Select(file => Path.GetRelativePath(first, file))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            var secondFiles = Directory.GetFiles(second)
                .Select(file => Path.GetRelativePath(second, file))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            firstFiles.Should().Equal(
                ContractCodeGenerator.ClientsFileName,
                ContractCodeGenerator.HandlersFileName,
                ContractCodeGenerator.JsonContextFileName,
                ContractCodeGenerator.TestBrokerFileName,
                ContractCodeGenerator.TypesFileName);
            secondFiles.Should().Equal(firstFiles);

            foreach (var name in firstFiles)
            {
                var firstBytes = File.ReadAllBytes(Path.Combine(first, name));
                var secondBytes = File.ReadAllBytes(Path.Combine(second, name));
                firstBytes.Should().Equal(secondBytes);
                var text = Encoding.UTF8.GetString(firstBytes);
                text.Should().Contain($"schema.digest: sha256:{schema.Digest}");
                text.Should().NotContain("DateTime");
                text.Should().NotContain("timestamp");
                text.Should().EndWith("\n");
            }

            var rendered = ContractCodeGenerator.Render(ContractSchemaParser.Load(SamplePath));
            rendered.Should().Equal(
                new GeneratedFile(
                    ContractCodeGenerator.TypesFileName,
                    File.ReadAllText(Path.Combine(first, ContractCodeGenerator.TypesFileName))),
                new GeneratedFile(
                    ContractCodeGenerator.JsonContextFileName,
                    File.ReadAllText(Path.Combine(first, ContractCodeGenerator.JsonContextFileName))),
                new GeneratedFile(
                    ContractCodeGenerator.HandlersFileName,
                    File.ReadAllText(Path.Combine(first, ContractCodeGenerator.HandlersFileName))),
                new GeneratedFile(
                    ContractCodeGenerator.ClientsFileName,
                    File.ReadAllText(Path.Combine(first, ContractCodeGenerator.ClientsFileName))),
                new GeneratedFile(
                    ContractCodeGenerator.TestBrokerFileName,
                    File.ReadAllText(Path.Combine(first, ContractCodeGenerator.TestBrokerFileName))));
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void CanonicalDigestIgnoresInputOrdering()
    {
        const string firstJson = """
        {
          "schemaVersion": 1,
          "id": "org.example.ordering",
          "types": [
            {
              "kind": "record",
              "name": "Zed",
              "fields": [
                { "name": "beta", "type": { "kind": "ref", "name": "Mode" } },
                { "name": "alpha", "type": { "kind": "string", "minLength": 0, "maxLength": 8 } }
              ]
            },
            {
              "kind": "enum",
              "name": "Mode",
              "values": ["slow", "fast"]
            }
          ],
          "operations": [
            {
              "id": "org.example/b.run@1",
              "input": "Zed",
              "output": "Zed",
              "effect": "pure",
              "access": "public",
              "limits": { "maxInputBytes": 10, "maxOutputBytes": 20, "maxCalls": 1 }
            },
            {
              "id": "org.example/a.run@1",
              "input": "Zed",
              "output": "Zed",
              "effect": "read",
              "access": "draft",
              "limits": { "maxInputBytes": 11, "maxOutputBytes": 21, "maxCalls": 2 }
            }
          ]
        }
        """;
        const string secondJson = """
        {
          "id": "org.example.ordering",
          "schemaVersion": 1,
          "operations": [
            {
              "limits": { "maxCalls": 2, "maxOutputBytes": 21, "maxInputBytes": 11 },
              "access": "draft",
              "effect": "read",
              "output": "Zed",
              "input": "Zed",
              "id": "org.example/a.run@1"
            },
            {
              "id": "org.example/b.run@1",
              "input": "Zed",
              "output": "Zed",
              "effect": "pure",
              "access": "public",
              "limits": { "maxOutputBytes": 20, "maxCalls": 1, "maxInputBytes": 10 }
            }
          ],
          "types": [
            { "values": ["fast", "slow"], "name": "Mode", "kind": "enum" },
            {
              "name": "Zed",
              "kind": "record",
              "fields": [
                { "type": { "maxLength": 8, "minLength": 0, "kind": "string" }, "name": "alpha" },
                { "type": { "name": "Mode", "kind": "ref" }, "name": "beta" }
              ]
            }
          ]
        }
        """;

        var first = Parse(firstJson);
        var second = Parse(secondJson);

        first.CanonicalBytes().Should().Equal(second.CanonicalBytes());
        first.Digest.Should().Be(second.Digest);
        first.Types.Select(NameOf).Should().Equal("Mode", "Zed");
        first.Types.OfType<EnumType>().Single().Values.Should().Equal("fast", "slow");
        first.Types.OfType<RecordType>().Single().Fields.Select(field => field.Name)
            .Should().Equal("alpha", "beta");
        first.Operations.Select(operation => operation.Id)
            .Should().Equal("org.example/a.run@1", "org.example/b.run@1");
        ContractCodeGenerator.Render(first).Select(file => file.Content).ToArray()
            .Should().Equal(ContractCodeGenerator.Render(second).Select(file => file.Content).ToArray());
    }

    [Fact]
    public void GeneratedCodeUsesClosedVocabularyAndSourceGeneratedContext()
    {
        var schema = ContractSchemaParser.Load(SamplePath);
        var files = ContractCodeGenerator.Render(schema);
        files.Select(file => file.Name).Should().Equal(
            ContractCodeGenerator.TypesFileName,
            ContractCodeGenerator.JsonContextFileName,
            ContractCodeGenerator.HandlersFileName,
            ContractCodeGenerator.ClientsFileName,
            ContractCodeGenerator.TestBrokerFileName);

        var types = files[0].Content;
        types.Should().Contain("// <auto-generated />");
        types.Should().Contain("internal enum MetadataField");
        types.Should().Contain("[JsonStringEnumMemberName(\"cover-art\")]");
        types.Should().Contain("internal sealed record PublicCatalogQuery");
        types.Should().Contain("internal sealed record MetadataDraft");
        types.Should().Contain("public string CatalogId { get; init; } = default!;");
        types.Should().Contain(
            "public global::System.Collections.Generic.IReadOnlyList<MetadataField> Fields { get; init; } = default!;");
        types.Should().Contain("public long PageSize { get; init; }");
        types.Should().Contain("public string? Cursor { get; init; }");
        types.Should().Contain("public byte[]? Artwork { get; init; }");
        types.Should().Contain("[JsonRequired]");
        types.Should().Contain("[JsonPropertyName(\"catalogId\")]");
        types.Should().NotContain("object");

        var context = files[1].Content;
        context.Should().Contain(
            "internal sealed partial class ContractJsonContext : JsonSerializerContext");
        context.Should().Contain("GenerationMode = JsonSourceGenerationMode.Default");
        context.Should().Contain("PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase");
        context.Should().Contain("UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow");
        context.Should().Contain("[JsonSerializable(typeof(MetadataDraft))]");
        context.Should().Contain("[JsonSerializable(typeof(MetadataField))]");
        context.Should().Contain("[JsonSerializable(typeof(PublicCatalogQuery))]");

        var handlers = files[2].Content;
        handlers.Should().Contain("internal interface IContractHandler");
        handlers.Should().Contain("ValueTask<MetadataDraft> CatalogPreviewAsync(");
        handlers.Should().Contain("internal static class ContractDispatcher");
        handlers.Should().Contain("ContractJsonContext.Default.PublicCatalogQuery");
        handlers.Should().Contain("ContractJsonContext.Default.MetadataDraft");
        handlers.Should().Contain("ContractOperations.CatalogPreview.Id");
        handlers.Should().Contain("public const string Effect = \"read\";");
        handlers.Should().Contain("public const string Access = \"public\";");
        handlers.Should().Contain("public const int MaxInputBytes = 4096;");
        handlers.Should().Contain("internal sealed class ContractDispatchException : Exception");
        handlers.Should().Contain("internal static class ContractValidator");
        handlers.Should().Contain("internal static string? ValidatePublicCatalogQuery(PublicCatalogQuery value)");
        handlers.Should().Contain("internal static string? ValidateMetadataDraft(MetadataDraft value)");
        handlers.Should().Contain("value.PageSize < 1L || value.PageSize > 100L");
        handlers.Should().Contain("value.Fields.Count < 1 || value.Fields.Count > 8");
        handlers.Should().Contain("value.Source.Length < 1 || value.Source.Length > 128");
        handlers.Should().Contain("ContractValidator.ValidatePublicCatalogQuery(request)");
        handlers.Should().Contain("ContractValidator.ValidateMetadataDraft(response)");

        var clients = files[3].Content;
        clients.Should().Contain("internal interface IContractTransport");
        clients.Should().Contain("internal sealed class ContractClient");
        clients.Should().Contain("ValueTask<MetadataDraft> CatalogPreviewAsync(");
        clients.Should().Contain("ContractValidator.ValidatePublicCatalogQuery(input)");
        clients.Should().Contain("ContractJsonContext.Default.PublicCatalogQuery");
        clients.Should().Contain("ContractJsonContext.Default.MetadataDraft");
        clients.Should().Contain("ContractOperations.CatalogPreview.Id");
        clients.Should().Contain("ContractValidator.ValidateMetadataDraft(output)");

        var broker = files[4].Content;
        broker.Should().Contain("internal sealed class ContractTestBroker : IContractTransport");
        broker.Should().Contain("internal sealed record ContractBrokerCall");
        broker.Should().Contain("ContractDispatcher.DispatchAsync(");
        broker.Should().Contain("Calls.Add(new ContractBrokerCall(operationId, input.ToArray()))");

        foreach (var content in files.Select(file => file.Content))
        {
            content.Should().NotContain("JsonSerializerOptions");
            content.Should().NotContain("Type.GetType");
            content.Should().NotContain("System.Reflection");
            content.Should().NotContain("Activator");
            content.Should().NotContain("GetProperties");
            content.Should().NotContain("MakeGeneric");
            content.Should().NotContain("dynamic");
            content.Should().NotContain("DateTime");
            content.Should().NotContain("JsonSerializer.Serialize(");
            content.Should().NotContain("JsonSerializer.Deserialize(");
        }
    }

    [Fact]
    public void RejectsOutputDirectoryTraversal()
    {
        var root = CreateTempRoot();
        try
        {
            var schema = ContractSchemaParser.Load(SamplePath);
            var escaped = Path.Combine(root, "nested", "..", "escaped");
            Action write = () => ContractCodeGenerator.Write(schema, escaped);

            write.Should().Throw<ContractSchemaException>().WithMessage("*..*");
            Directory.Exists(Path.Combine(root, "escaped")).Should().BeFalse();
            Directory.Exists(Path.Combine(root, "nested")).Should().BeFalse();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void RejectsOutputPathThatIsAnExistingFile()
    {
        var root = CreateTempRoot();
        try
        {
            var schema = ContractSchemaParser.Load(SamplePath);
            var file = Path.Combine(root, "output");
            File.WriteAllText(file, "not a directory");
            Action write = () => ContractCodeGenerator.Write(schema, file);

            write.Should().Throw<ContractSchemaException>().WithMessage("*existing file*");
            File.ReadAllText(file).Should().Be("not a directory");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void RejectsSymbolicLinkOutputTarget()
    {
        if (OperatingSystem.IsWindows())
            return;

        var root = CreateTempRoot();
        try
        {
            var schema = ContractSchemaParser.Load(SamplePath);
            var output = Path.Combine(root, "out");
            Directory.CreateDirectory(output);
            var outside = Path.Combine(root, "outside.txt");
            File.WriteAllText(outside, "outside");
            File.CreateSymbolicLink(
                Path.Combine(output, ContractCodeGenerator.TypesFileName),
                outside);
            Action write = () => ContractCodeGenerator.Write(schema, output);

            write.Should().Throw<ContractSchemaException>().WithMessage("*symbolic link*");
            File.ReadAllText(outside).Should().Be("outside");
            Directory.GetFiles(output).Should().ContainSingle();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    private static ContractSchema Parse(string json) =>
        ContractSchemaParser.Parse(Encoding.UTF8.GetBytes(json), "test");

    private static string NameOf(NamedType type) => type switch
    {
        RecordType record => record.Name,
        EnumType enumType => enumType.Name,
        _ => string.Empty,
    };

    private static string CreateTempRoot()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "re-contractgen-tests",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(path);
        return path;
    }
}
