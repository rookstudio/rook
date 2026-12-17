using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Modules;

namespace Re.ContractGen.Tests;

/// <summary>The schema IR and module signing share one canonical descriptor emitter. These tests
/// pin the generated fixture, deterministic canonicalization, field coverage and descriptor
/// validation bounds before the coordinated Stage 3 cut.</summary>
public sealed class ContractDescriptorTests
{
    private static string FixtureSchemaPath => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory,
        "..", "..", "..", "..", "..",
        "tools", "Re.ContractGen", "samples", "fixture-module.schema.json"));

    private static string FixtureDescriptorPath => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory,
        "..", "..", "..", "..", "..",
        "tools", "Re.ContractGen", "samples", "fixture-module.descriptor.json"));

    [Fact]
    public void FixtureSchemaGeneratesTheCheckedInCanonicalDescriptor()
    {
        var schema = ContractSchemaParser.Load(FixtureSchemaPath);
        schema.Descriptor.Should().NotBeNull();
        var generated = ContractDescriptorGenerator.Render(schema)
            .Should().ContainSingle().Subject;
        generated.Name.Should().Be(ContractDescriptorGenerator.FileName);
        generated.Content.Should().Be(File.ReadAllText(FixtureDescriptorPath, Encoding.UTF8));
        schema.Digest.Should().Be(
            "878a65c2738240d606403e10a4dce868b7c6d2831c5e78ce898927161bc3a0ea");
        ContractDescriptorGenerator.Digest(schema)
            .Should().Be("4eb2578676488af3b1786e3770c6b226eabde3e46f1a307440fc79fc352d0aa8");

        var document = ContractDescriptorGenerator.BuildDocument(schema);
        ModuleDescriptorCanonical.Validate(document).Should().BeNull();
        Encoding.UTF8.GetString(ModuleDescriptorCanonical.EmitBytes(document))
            .Should().Be(generated.Content);
    }

    [Fact]
    public void GeneratedDescriptorCoversSandboxDescriptorFields()
    {
        var schema = ContractSchemaParser.Load(FixtureSchemaPath);
        var bytes = ModuleDescriptorCanonical.EmitBytes(
            ContractDescriptorGenerator.BuildDocument(schema));
        using var parsed = JsonDocument.Parse(bytes);
        var root = parsed.RootElement;

        root.GetProperty("descriptorVersion").GetInt32().Should().Be(1);
        root.GetProperty("publisher").GetString().Should().Be("org.example");
        root.GetProperty("id").GetString().Should().Be("fixture-catalog");
        root.GetProperty("version").GetString().Should().Be("1.2.3");
        root.GetProperty("minHostApi").GetInt32().Should().Be(4);
        root.GetProperty("packageFormat").GetInt32().Should().Be(2);
        root.GetProperty("signatureVersion").GetInt32().Should().Be(6);
        root.GetProperty("permissions").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("filesystem", "network");
        root.GetProperty("entrySha256").GetString().Should().Be(
            "9a4a8d8621b98d9675e5b5b805fc5673ae0fbbc2b71452b93ea19be3bb36570d");

        var declarations = root.GetProperty("declarations");
        declarations.GetProperty("schemaVersion").GetInt32().Should().Be(4);
        declarations.GetProperty("assembly").GetString().Should().Be("Fixture.Module.dll");
        declarations.GetProperty("entry").GetString().Should().Be("Fixture.Module.Entry");
        declarations.GetProperty("after").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("legacy");
        declarations.GetProperty("afterOptional").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal("extra");
        declarations.GetProperty("requires").EnumerateArray()
            .Select(item => item.GetProperty("id").GetString())
            .Should().Equal("base", "extra", "legacy");
        declarations.GetProperty("games").EnumerateArray().Single()
            .GetProperty("id").GetString().Should().Be("eco:fixture");
        declarations.GetProperty("commandRoots").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal("catalog");

        var target = root.GetProperty("targets").EnumerateArray().Single();
        target.GetProperty("runtime").GetString().Should().Be("managed");
        target.GetProperty("entry").GetString().Should().Be("Fixture.Module.dll");

        var schemaRef = root.GetProperty("schemas").EnumerateArray().Single();
        schemaRef.GetProperty("id").GetString().Should().Be("org.example.catalog");
        schemaRef.GetProperty("schemaVersion").GetInt32().Should().Be(1);
        schemaRef.GetProperty("digest").GetString().Should().Be(schema.Digest);

        var route = root.GetProperty("routes").EnumerateArray().Single();
        route.GetProperty("route").GetString().Should().Be("catalog preview");
        route.GetProperty("operation").GetString().Should().Be("org.example/catalog.preview@1");
        route.GetProperty("group").GetString().Should().Be("catalog");
        route.GetProperty("summary").GetString().Should().Be("Preview catalog metadata");

        var export = root.GetProperty("exports").EnumerateArray().Single();
        export.GetProperty("operation").GetString().Should().Be("org.example/catalog.preview@1");
        export.GetProperty("input").GetString().Should().Be("PublicCatalogQuery");
        export.GetProperty("output").GetString().Should().Be("MetadataDraft");
        export.GetProperty("effect").GetString().Should().Be("read");
        export.GetProperty("access").GetString().Should().Be("public");
        export.GetProperty("limits").GetProperty("maxCalls").GetInt32().Should().Be(1);
        export.GetProperty("limits").GetProperty("maxInputBytes").GetInt32().Should().Be(4096);
        export.GetProperty("limits").GetProperty("maxOutputBytes").GetInt32().Should().Be(16384);
        var import = export.GetProperty("imports").EnumerateArray().Single();
        import.GetProperty("operation").GetString().Should().Be("rook/catalog.lookup@1");
        import.GetProperty("required").GetBoolean().Should().BeFalse();
        import.GetProperty("maxCalls").GetInt32().Should().Be(1);
        var scope = import.GetProperty("scopes").EnumerateArray().Single();
        scope.GetProperty("source").GetString().Should().Be("public-index");
        scope.GetProperty("id").GetString().Should().Be("selected-public-id");

        var limits = root.GetProperty("limits");
        limits.GetProperty("maxFiles").GetInt32().Should().Be(16);
        limits.GetProperty("maxTotalBytes").GetInt64().Should().Be(1_048_576);
        limits.GetProperty("maxSchemaBytes").GetInt32().Should().Be(65_536);

        var files = root.GetProperty("files").EnumerateArray().ToArray();
        files.Select(file => file.GetProperty("path").GetString())
            .Should().Equal("Fixture.Module.dll", "notes.txt");
        files.Select(file => file.GetProperty("bytes").GetInt64()).Should().Equal(21, 14);
        files[0].GetProperty("sha256").GetString().Should().Be(root.GetProperty("entrySha256").GetString());
    }

    [Fact]
    public void CanonicalDescriptorIgnoresInputOrderingAndObjectMemberOrder()
    {
        var original = ContractSchemaParser.Load(FixtureSchemaPath);
        var node = JsonNode.Parse(
            File.ReadAllText(FixtureSchemaPath, Encoding.UTF8))!.AsObject();
        var descriptor = node["descriptor"]!.AsObject();
        ReverseArray(descriptor, "permissions");
        ReverseArray(descriptor, "files");
        ReverseArray(descriptor["declarations"]!.AsObject(), "requires");
        ReverseArray(descriptor["declarations"]!.AsObject(), "platforms");
        var reordered = ContractSchemaParser.Parse(
            Encoding.UTF8.GetBytes(node.ToJsonString()),
            "reordered fixture");

        ModuleDescriptorCanonical.EmitBytes(
                ContractDescriptorGenerator.BuildDocument(reordered))
            .Should().Equal(
                ModuleDescriptorCanonical.EmitBytes(
                    ContractDescriptorGenerator.BuildDocument(original)));
        ContractDescriptorGenerator.Digest(reordered)
            .Should().Be(ContractDescriptorGenerator.Digest(original));
    }

    [Fact]
    public void GenerateDescriptorCliWritesTheFixtureBytes()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "re-contractgen-descriptor-tests",
            Guid.NewGuid().ToString("n"));
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();
            ContractCli.Run(
                ["generate", "descriptor", FixtureSchemaPath, root],
                output,
                error).Should().Be(0);
            error.ToString().Should().BeEmpty();
            output.ToString().Should().Contain("generated 1 files:");
            output.ToString().Should().Contain("id=org.example.catalog");
            output.ToString().Should().Contain("digest=");
            File.ReadAllBytes(Path.Combine(root, ContractDescriptorGenerator.FileName))
                .Should().Equal(File.ReadAllBytes(FixtureDescriptorPath));
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Theory]
    [InlineData("descriptor.descriptorVersion", "unsupported descriptorVersion")]
    [InlineData("descriptor.packageFormat", "unsupported packageFormat")]
    [InlineData("descriptor.signatureVersion", "unsupported signatureVersion")]
    [InlineData("descriptor.limits.maxFiles", "outside the allowed bounds")]
    [InlineData("descriptor.limits.maxTotalBytes", "outside the allowed bounds")]
    [InlineData("descriptor.files[0].bytes", "outside the allowed bounds")]
    [InlineData("operations[0].limits.maxCalls", "outside the allowed bounds")]
    [InlineData("operations[0].limits.maxInputBytes", "outside the allowed bounds")]
    [InlineData("descriptor.routes[0].operation", "is not declared by this schema")]
    [InlineData("descriptor.exports[0].operation", "is not declared by this schema")]
    [InlineData("descriptor.extra", "unknown field 'extra'")]
    [InlineData("descriptor.declarations.entry", "missing required field 'entry'")]
    public void DescriptorParserRejectsInvalidBoundsAndClosedShape(string path, string message)
    {
        var node = JsonNode.Parse(File.ReadAllText(FixtureSchemaPath, Encoding.UTF8))!.AsObject();
        Mutate(node, path);
        Action parse = () => ContractSchemaParser.Parse(
            Encoding.UTF8.GetBytes(node.ToJsonString()), "mutated fixture");
        parse.Should().Throw<ContractSchemaException>().WithMessage($"*{message}*");
    }

    [Fact]
    public void DescriptorParserRejectsDuplicateStoreIdsKeys()
    {
        var raw = File.ReadAllText(FixtureSchemaPath, Encoding.UTF8).Replace(
            "\"storeIds\": { \"steam\": \"42\" }",
            "\"storeIds\": { \"steam\": \"42\", \"steam\": \"43\" }");
        Action parse = () => ContractSchemaParser.Parse(
            Encoding.UTF8.GetBytes(raw), "duplicate store ids");
        parse.Should().Throw<ContractSchemaException>()
            .WithMessage("*duplicate key 'steam'*");

        var root = Path.Combine(
            Path.GetTempPath(),
            "re-contractgen-descriptor-tests",
            Guid.NewGuid().ToString("n"));
        try
        {
            Directory.CreateDirectory(root);
            var path = Path.Combine(root, "duplicate-store.schema.json");
            File.WriteAllText(path, raw, new UTF8Encoding(false));
            var output = new StringWriter();
            var error = new StringWriter();
            ContractCli.Run(["validate", path], output, error).Should().Be(1);
            output.ToString().Should().BeEmpty();
            error.ToString().Should().Contain("duplicate key 'steam'");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void DescriptorDocumentValidationRejectsOutOfBoundsAndInconsistentDescriptors()
    {
        var document = ContractDescriptorGenerator.BuildDocument(
            ContractSchemaParser.Load(FixtureSchemaPath));
        var cases = new (ModuleDescriptorDocument Document, string Message)[]
        {
            (document with { SignatureVersion = 5 }, "signature version 5"),
            (document with { PackageFormat = 3 }, "package format 3"),
            (document with { EntrySha256 = new string('0', 64) }, "entrySha256 does not match"),
            (document with { Limits = document.Limits with { MaxFiles = 0 } }, "maxFiles 0"),
            (document with
            {
                Limits = document.Limits with { MaxTotalBytes = 1 },
            }, "maxTotalBytes 1"),
            (document with { Files = [] }, "files list is empty"),
            (document with
            {
                Files = [document.Files[0] with { Bytes = -1 }, document.Files[1]],
            }, "size -1"),
            (document with
            {
                Files = [document.Files[0], document.Files[1], document.Files[1]],
            }, "duplicated"),
            (document with
            {
                Schemas = [document.Schemas[0] with { Digest = "not-a-digest" }],
            }, "digest"),
            (document with
            {
                Routes = [document.Routes[0], document.Routes[0]],
            }, "duplicated"),
            (document with
            {
                Exports =
                [
                    document.Exports[0] with
                    {
                        Limits = document.Exports[0].Limits with { MaxCalls = 0 },
                    },
                ],
            }, "maxCalls 0"),
            (document with
            {
                Exports =
                [
                    document.Exports[0] with
                    {
                        Imports =
                        [
                            document.Exports[0].Imports[0] with
                            {
                                Scopes =
                                [
                                    document.Exports[0].Imports[0].Scopes[0],
                                    document.Exports[0].Imports[0].Scopes[0],
                                ],
                            },
                        ],
                    },
                ],
            }, "scope is duplicated"),
            (document with
            {
                Targets = [new ModuleDescriptorTarget("Managed", "Fixture.Module.dll")],
            }, "runtime 'Managed'"),
            (document with
            {
                Permissions = ["filesystem", "filesystem"],
            }, "duplicated"),
            (document with
            {
                Declarations = document.Declarations with { SchemaVersion = 6 },
            }, "schemaVersion 6"),
        };

        foreach (var (invalid, message) in cases)
        {
            var error = ModuleDescriptorCanonical.Validate(invalid);
            error.Should().NotBeNull(message);
            error.Should().Contain(message);
            Action emit = () => ModuleDescriptorCanonical.EmitBytes(invalid);
            emit.Should().Throw<InvalidOperationException>().WithMessage($"*{message}*");
        }
    }

    [Fact]
    public void DescriptorValidationRejectsMissingTargetsAndUnsafeFilePaths()
    {
        var document = ContractDescriptorGenerator.BuildDocument(
            ContractSchemaParser.Load(FixtureSchemaPath));
        ModuleDescriptorCanonical.Validate(document with { Targets = [] })
            .Should().BeNull("zero targets is within the closed target list bound");
        ModuleDescriptorCanonical.Validate(
                document with
                {
                    Files = [document.Files[0], document.Files[1] with { Path = "../notes.txt" }],
                })
            .Should().Contain("not a safe relative path");
        ModuleDescriptorCanonical.Validate(document with { Publisher = new string('a', 161) })
            .Should().Contain("publisher");
        ModuleDescriptorCanonical.Validate(document with { Id = "bad id" })
            .Should().Contain("not a module token");
    }

    private static void Mutate(JsonObject root, string path)
    {
        var segments = path.Split('.');
        JsonNode node = root;
        for (var index = 0; index < segments.Length - 1; index++)
            node = Step(node, segments[index]);
        var parent = node.AsObject();
        var last = segments[^1];
        if (last == "extra")
        {
            parent[last] = true;
            return;
        }
        if (last == "entry")
        {
            parent.Remove(last);
            return;
        }
        switch (last)
        {
            case "descriptorVersion":
                parent[last] = 2;
                break;
            case "packageFormat":
                parent[last] = 3;
                break;
            case "signatureVersion":
                parent[last] = 5;
                break;
            case "maxFiles":
            case "maxTotalBytes":
            case "maxCalls":
            case "maxInputBytes":
                parent[last] = 0;
                break;
            case "bytes":
                parent[last] = -1;
                break;
            case "operation":
                parent[last] = "org.example/missing.operation@1";
                break;
            default:
                throw new InvalidOperationException($"unhandled mutation field '{last}' in {path}");
        }
    }

    private static JsonNode Step(JsonNode node, string segment)
    {
        var open = segment.IndexOf('[');
        if (open < 0)
            return node.AsObject()[segment]!;
        var name = segment[..open];
        var close = segment.IndexOf(']');
        var index = int.Parse(segment[(open + 1)..close]);
        return node.AsObject()[name]!.AsArray()[index]!;
    }

    private static void ReverseArray(JsonObject parent, string property)
    {
        var array = parent[property]!.AsArray();
        var items = array.Reverse().Select(item => item!.DeepClone()).ToArray();
        parent[property] = new JsonArray(items);
    }
}
