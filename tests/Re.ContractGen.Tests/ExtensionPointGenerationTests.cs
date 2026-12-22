using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;

namespace Re.ContractGen.Tests;

public sealed class ExtensionPointGenerationTests
{
    private const string V2Schema = """
        {
          "schemaVersion": 2,
          "id": "org.example.test",
          "types": [
            {
              "kind": "record",
              "name": "Input",
              "fields": [
                { "name": "query", "type": { "kind": "string", "minLength": 1, "maxLength": 32 } }
              ]
            },
            {
              "kind": "record",
              "name": "Output",
              "fields": [
                { "name": "ok", "type": { "kind": "bool" } }
              ]
            }
          ],
          "operations": [
            {
              "id": "org.example/test.run@1",
              "input": "Input",
              "output": "Output",
              "effect": "pure",
              "access": "public",
              "limits": { "maxInputBytes": 1024, "maxOutputBytes": 2048, "maxCalls": 1 }
            }
          ],
          "extensionPoints": [
            {
              "point": "org.example/point@1",
              "contract": "org.example/contract@1",
              "version": 1,
              "digest": "sha256-test",
              "operations": { "run": "org.example/test.run@1" }
            }
          ]
        }
        """;

    private static string SamplePath => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory,
        "..", "..", "..", "..", "..",
        "tools", "Re.ContractGen", "samples", "catalog-extension-points.schema.json"));

    [Fact]
    public void SampleV2SchemaParsesAndGeneratesDeterministicTypedExtensionPoints()
    {
        var root = CreateTempRoot();
        try
        {
            var schema = ContractSchemaParser.Load(SamplePath);
            schema.SchemaVersion.Should().Be(2);
            schema.ExtensionPoints.Should().ContainSingle();
            var point = schema.ExtensionPoints[0];
            point.Point.Should().Be("org.example/catalog/preview@1");
            point.Contract.Should().Be("org.example/catalog.preview@1");
            point.Version.Should().Be(1);
            point.Digest.Should().Be("sha256-catalog-preview-v1");
            point.Operations.Should().ContainSingle();
            point.Operations[0].Name.Should().Be("preview");
            point.Operations[0].OperationId.Should().Be("org.example/catalog.preview@1");
            schema.Digest.Should().MatchRegex("^[0-9a-f]{64}$");
            Encoding.UTF8.GetString(schema.CanonicalBytes()).Should().Contain("\"extensionPoints\"");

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
                ExtensionPointContractGenerator.FileName,
                ContractCodeGenerator.HandlersFileName,
                ContractCodeGenerator.JsonContextFileName,
                ContractCodeGenerator.TestBrokerFileName,
                ContractCodeGenerator.TypesFileName);
            secondFiles.Should().Equal(firstFiles);
            foreach (var name in firstFiles)
            {
                File.ReadAllBytes(Path.Combine(first, name))
                    .Should().Equal(File.ReadAllBytes(Path.Combine(second, name)));
                var text = File.ReadAllText(Path.Combine(first, name), Encoding.UTF8);
                text.Should().Contain($"schema.digest: sha256:{schema.Digest}");
                text.Should().EndWith("\n");
            }

            var rendered = ContractCodeGenerator.Render(schema);
            rendered.Select(file => file.Name).Should().Equal(
                ContractCodeGenerator.TypesFileName,
                ContractCodeGenerator.JsonContextFileName,
                ContractCodeGenerator.HandlersFileName,
                ContractCodeGenerator.ClientsFileName,
                ContractCodeGenerator.TestBrokerFileName,
                ExtensionPointContractGenerator.FileName);
            rendered[^1].Should().Be(
                new GeneratedFile(
                    ExtensionPointContractGenerator.FileName,
                    File.ReadAllText(
                        Path.Combine(first, ExtensionPointContractGenerator.FileName),
                        Encoding.UTF8)));

            var content = rendered[^1].Content;
            content.Should().Contain("// <auto-generated />");
            content.Should().Contain("// schema.version: 2");
            content.Should().Contain("using Re.Abi;");
            content.Should().Contain("internal static class ContractExtensionPoints");
            content.Should().Contain("internal static class PointOrgExampleCatalogPreview1");
            content.Should().Contain("public const string Point = \"org.example/catalog/preview@1\";");
            content.Should().Contain("public const string Contract = \"org.example/catalog.preview@1\";");
            content.Should().Contain("public const int Version = 1;");
            content.Should().Contain("Digest = \"sha256-catalog-preview-v1\";");
            content.Should().Contain("internal static class OperationPreview");
            content.Should().Contain("public const string Name = \"preview\";");
            content.Should().Contain("public const string SchemaOperationId = \"org.example/catalog.preview@1\";");
            content.Should().Contain("public static ExtensionPointContractDeclaration CreateDeclaration()");
            content.Should().Contain("new ExtensionPointContractDeclaration(");
            content.Should().Contain("new ExtensionPointContract(");
            content.Should().Contain("new ExtensionPointId(Point)");
            content.Should().Contain("internal sealed class Handler");
            content.Should().Contain("private readonly IContractHandler _handler;");
            content.Should().Contain("public ExtensionOperationHandler CreateHandler() => HandleAsync;");
            content.Should().Contain("ValueTask<ExtensionOperationReply> HandleAsync(");
            content.Should().Contain("case OperationPreview.Name:");
            content.Should().Contain("\"extension.operation-unknown\"");
            content.Should().Contain("\"extension.request-too-large\"");
            content.Should().Contain("\"extension.request-invalid\"");
            content.Should().Contain("\"extension.reply-invalid\"");
            content.Should().Contain("\"extension.reply-too-large\"");
            content.Should().Contain("request.Length > 4096");
            content.Should().Contain("outputBytes.Length > 16384");
            content.Should().Contain("JsonSerializer.Deserialize<PublicCatalogQuery>(");
            content.Should().Contain("ContractJsonContext.Default.PublicCatalogQuery");
            content.Should().Contain("ContractValidator.ValidatePublicCatalogQuery(input)");
            content.Should().Contain("_handler.CatalogPreviewAsync(input, cancellationToken)");
            content.Should().Contain("ContractValidator.ValidateMetadataDraft(output)");
            content.Should().Contain("JsonSerializer.SerializeToUtf8Bytes<MetadataDraft>(");
            content.Should().Contain("ExtensionOperationReply.Success(outputBytes)");
            content.Should().Contain("internal sealed class Client");
            content.Should().Contain("private readonly IExtensionContractRuntime _runtime;");
            content.Should().Contain("ValueTask<MetadataDraft> InvokePreviewAsync(");
            content.Should().Contain("_runtime.InvokeAsync(");
            content.Should().Contain("new ExtensionPointId(Point)");
            content.Should().Contain("OperationPreview.Name");
            content.Should().Contain("internal sealed class ContractExtensionException : Exception");
            content.Should().Contain("public string ErrorCode { get; }");
            content.Should().Contain("ExtensionContractRules.IsValidName(errorCode)");
            content.Should().Contain("\"extension.handler-failed\"");
            foreach (var forbidden in new[]
                     {
                         "Type.GetType",
                         "System.Reflection",
                         "Activator",
                         "dynamic",
                         "DateTime",
                     })
            {
                content.Should().NotContain(forbidden);
            }
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void CanonicalBytesIgnoreExtensionPointOrderingAndNormalizeOptionalDigest()
    {
        var firstNode = JsonNode.Parse(V2Schema)!.AsObject();
        var firstOperation = firstNode["types"]![0]!.AsObject();
        firstOperation["fields"]![0]!.AsObject()["name"] = "query";
        var firstPoint = firstNode["extensionPoints"]![0]!.AsObject();
        firstPoint["digest"] = null;
        var secondPoint = firstPoint.DeepClone().AsObject();
        secondPoint["point"] = "org.example/alpha@1";
        secondPoint["contract"] = "org.example/alpha-contract@1";
        secondPoint["operations"] = new JsonObject { ["run"] = "org.example/test.run@1" };
        firstPoint["point"] = "org.example/zeta@1";
        firstNode["extensionPoints"]!.AsArray().Clear();
        firstNode["extensionPoints"]!.AsArray().Add(firstPoint);
        firstNode["extensionPoints"]!.AsArray().Add(secondPoint);

        var secondNode = JsonNode.Parse(V2Schema)!.AsObject();
        var secondOperations = secondNode["extensionPoints"]![0]!.AsObject()["operations"]!.AsObject();
        secondOperations.Clear();
        secondOperations["run"] = "org.example/test.run@1";
        var secondOriginal = secondNode["extensionPoints"]![0]!.AsObject();
        secondOriginal["point"] = "org.example/zeta@1";
        secondOriginal.Remove("digest");
        var secondAlpha = secondOriginal.DeepClone().AsObject();
        secondAlpha["point"] = "org.example/alpha@1";
        secondAlpha["contract"] = "org.example/alpha-contract@1";
        secondAlpha.Remove("digest");
        secondNode["extensionPoints"]!.AsArray().Clear();
        secondNode["extensionPoints"]!.AsArray().Add(secondAlpha);
        secondNode["extensionPoints"]!.AsArray().Add(secondOriginal);

        var first = Parse(firstNode.ToJsonString());
        var second = Parse(secondNode.ToJsonString());

        first.ExtensionPoints.Select(point => point.Point)
            .Should().Equal("org.example/alpha@1", "org.example/zeta@1");
        first.CanonicalBytes().Should().Equal(second.CanonicalBytes());
        first.Digest.Should().Be(second.Digest);
        ContractCodeGenerator.Render(first).Select(file => file.Content).ToArray()
            .Should().Equal(ContractCodeGenerator.Render(second).Select(file => file.Content).ToArray());
    }

    [Fact]
    public void ChangingExtensionPointFieldsChangesSchemaDigestAndOutput()
    {
        var baseline = Parse(V2Schema);
        var versions = new[]
        {
            V2Schema.Replace("\"version\": 1", "\"version\": 2", StringComparison.Ordinal),
            V2Schema.Replace("\"digest\": \"sha256-test\"", "\"digest\": \"sha256-other\"", StringComparison.Ordinal),
            V2Schema.Replace(
                "\"point\": \"org.example/point@1\"",
                "\"point\": \"org.example/other@1\"",
                StringComparison.Ordinal),
            V2Schema.Replace(
                "\"run\": \"org.example/test.run@1\"",
                "\"call\": \"org.example/test.run@1\"",
                StringComparison.Ordinal),
        };

        foreach (var json in versions)
        {
            var changed = Parse(json);
            changed.Digest.Should().NotBe(baseline.Digest);
            ContractCodeGenerator.Render(changed)[^1].Content
                .Should().NotBe(ContractCodeGenerator.Render(baseline)[^1].Content);
        }
    }

    [Fact]
    public void V2SchemaWithoutOrWithEmptyExtensionPointsPreservesFiveFileOutput()
    {
        var without = Parse("""
            {
              "schemaVersion": 2,
              "id": "org.example.test",
              "types": [
                { "kind": "record", "name": "Input", "fields": [] },
                { "kind": "record", "name": "Output", "fields": [] }
              ],
              "operations": []
            }
            """);
        var empty = Parse("""
            {
              "schemaVersion": 2,
              "id": "org.example.test",
              "types": [
                { "kind": "record", "name": "Input", "fields": [] },
                { "kind": "record", "name": "Output", "fields": [] }
              ],
              "operations": [],
              "extensionPoints": []
            }
            """);

        without.ExtensionPoints.Should().BeEmpty();
        empty.ExtensionPoints.Should().BeEmpty();
        without.Digest.Should().Be(empty.Digest);
        ContractCodeGenerator.Render(without).Select(file => file.Name).Should().Equal(
            ContractCodeGenerator.TypesFileName,
            ContractCodeGenerator.JsonContextFileName,
            ContractCodeGenerator.HandlersFileName,
            ContractCodeGenerator.ClientsFileName,
            ContractCodeGenerator.TestBrokerFileName);
    }

    [Fact]
    public void RendersMultipleExtensionPointsAndOperationsInCanonicalOrder()
    {
        const string json = """
            {
              "schemaVersion": 2,
              "id": "org.example.multi",
              "types": [
                { "kind": "record", "name": "Input", "fields": [] },
                { "kind": "record", "name": "Output", "fields": [] }
              ],
              "operations": [
                {
                  "id": "org.example/multi.run@1",
                  "input": "Input",
                  "output": "Output",
                  "effect": "pure",
                  "access": "public",
                  "limits": { "maxInputBytes": 500, "maxOutputBytes": 700, "maxCalls": 1 }
                },
                {
                  "id": "org.example/multi.ping@1",
                  "input": "Input",
                  "output": "Output",
                  "effect": "read",
                  "access": "public",
                  "limits": { "maxInputBytes": 600, "maxOutputBytes": 800, "maxCalls": 1 }
                }
              ],
              "extensionPoints": [
                {
                  "point": "org.example/zeta@1",
                  "contract": "org.example/zeta-contract@1",
                  "version": 3,
                  "operations": {
                    "ping-op": "org.example/multi.ping@1",
                    "run-op": "org.example/multi.run@1"
                  }
                },
                {
                  "point": "org.example/alpha@1",
                  "contract": "org.example/alpha-contract@1",
                  "version": 2,
                  "digest": "sha256-alpha",
                  "operations": { "run-op": "org.example/multi.run@1" }
                }
              ]
            }
            """;

        var schema = Parse(json);
        schema.ExtensionPoints.Select(point => point.Point)
            .Should().Equal("org.example/alpha@1", "org.example/zeta@1");
        schema.ExtensionPoints[1].Operations.Select(operation => operation.Name)
            .Should().Equal("ping-op", "run-op");
        schema.ExtensionPoints[1].Operations.Select(operation => operation.OperationId)
            .Should().Equal("org.example/multi.ping@1", "org.example/multi.run@1");

        var content = ContractCodeGenerator.Render(schema)[^1].Content;
        content.IndexOf("internal static class PointOrgExampleAlpha1", StringComparison.Ordinal)
            .Should().BeLessThan(
                content.IndexOf("internal static class PointOrgExampleZeta1", StringComparison.Ordinal));
        content.Should().Contain("public const int Version = 2;");
        content.Should().Contain("Digest = \"sha256-alpha\";");
        content.Should().Contain("public const int Version = 3;");
        content.Should().Contain("Digest = null;");
        content.Should().Contain("internal static class OperationPingOp");
        content.Should().Contain("internal static class OperationRunOp");
        content.Should().Contain("public const string Name = \"ping-op\";");
        content.Should().Contain("public const string Name = \"run-op\";");
        content.Should().Contain("case OperationPingOp.Name:");
        content.Should().Contain("case OperationRunOp.Name:");
        content.Should().Contain("DispatchPingOpAsync(");
        content.Should().Contain("DispatchRunOpAsync(");
        content.Should().Contain("request.Length > 600");
        content.Should().Contain("outputBytes.Length > 800");
        content.Should().Contain("ValueTask<Output> InvokePingOpAsync(");
        content.Should().Contain("ValueTask<Output> InvokeRunOpAsync(");
    }

    [Fact]
    public void V1SchemaStillRejectsExtensionPointsSection()
    {
        var node = JsonNode.Parse(V2Schema)!.AsObject();
        node["schemaVersion"] = 1;
        Rejects(node.ToJsonString(), "*unknown field 'extensionPoints'*");
    }

    [Fact]
    public void RejectsDuplicateOperationMappingKeys()
    {
        const string from = "\"operations\": { \"run\": \"org.example/test.run@1\" }";
        const string to = "\"operations\": { \"run\": \"org.example/test.run@1\", \"run\": \"org.example/test.run@1\" }";
        var json = V2Schema.Replace(from, to, StringComparison.Ordinal);
        json.Should().NotBe(V2Schema);
        Rejects(json, "*duplicate operation name 'run'*");
    }

    [Fact]
    public void RejectsInvalidExtensionPointShapesAndBounds()
    {
        Rejects(
            MutateRoot(node => node["extensionPoints"] = new JsonObject()),
            "*schema.extensionPoints: expected an array*");
        Rejects(
            MutateRoot(node =>
            {
                var points = new JsonArray();
                for (var index = 0; index <= ContractSchema.MaxExtensionPoints; index++)
                {
                    points.Add(new JsonObject
                    {
                        ["point"] = $"org.example/point{index}@1",
                        ["contract"] = $"org.example/contract{index}@1",
                        ["version"] = 1,
                        ["operations"] = new JsonObject { ["run"] = "org.example/test.run@1" },
                    });
                }
                node["extensionPoints"] = points;
            }),
            "*too many extension points*");
        Rejects(
            MutatePoint(point => point["extra"] = true),
            "*unknown field 'extra'*");
        Rejects(
            MutatePoint(point => point.Remove("point")),
            "*missing required field 'point'*");
        Rejects(
            MutatePoint(point => point.Remove("contract")),
            "*missing required field 'contract'*");
        Rejects(
            MutatePoint(point => point.Remove("version")),
            "*missing required field 'version'*");
        Rejects(
            MutatePoint(point => point.Remove("operations")),
            "*missing required field 'operations'*");
        Rejects(
            MutatePoint(point => point["operations"] = new JsonArray()),
            "*schema.extensionPoints[0].operations: expected an object*");
        Rejects(
            MutatePoint(point => point["operations"] = new JsonObject()),
            "*must declare at least one operation*");
        Rejects(
            MutatePoint(point =>
            {
                var operations = new JsonObject();
                for (var index = 0; index <= ContractSchema.MaxExtensionPointOperations; index++)
                    operations[$"op{index}"] = "org.example/test.run@1";
                point["operations"] = operations;
            }),
            "*too many operations*");
        Rejects(
            MutateRoot(node =>
            {
                var points = node["extensionPoints"]!.AsArray();
                points.Add(points[0]!.DeepClone());
            }),
            "*duplicate extension point 'org.example/point@1'*");
    }

    [Theory]
    [InlineData("\"point\": \"org.example/point@1\"", "\"point\": \"-bad\"", "*not a bounded stable id*")]
    [InlineData("\"point\": \"org.example/point@1\"", "\"point\": \"org.example/point!\"", "*not a bounded stable id*")]
    [InlineData("\"point\": \"org.example/point@1\"", "\"point\": \"\"", "*not a bounded stable id*")]
    [InlineData("\"contract\": \"org.example/contract@1\"", "\"contract\": \"-bad\"", "*not a bounded stable name*")]
    [InlineData("\"contract\": \"org.example/contract@1\"", "\"contract\": \"org.example/contract!\"", "*not a bounded stable name*")]
    [InlineData("\"version\": 1", "\"version\": 0", "*version*outside the allowed bounds*")]
    [InlineData("\"version\": 1", "\"version\": -1", "*version*outside the allowed bounds*")]
    [InlineData("\"version\": 1", "\"version\": \"1\"", "*version must be an integer*")]
    [InlineData("\"digest\": \"sha256-test\"", "\"digest\": \"bad digest\"", "*digest is not a bounded token*")]
    [InlineData("\"digest\": \"sha256-test\"", "\"digest\": \"\"", "*digest is not a bounded token*")]
    [InlineData("\"operations\": { \"run\": \"org.example/test.run@1\" }", "\"operations\": { \"run\": 1 }", "*expected a string*")]
    [InlineData("\"operations\": { \"run\": \"org.example/test.run@1\" }", "\"operations\": { \"run\": \"org.example/missing@1\" }", "*is not declared by this schema*")]
    [InlineData("\"operations\": { \"run\": \"org.example/test.run@1\" }", "\"operations\": { \"-bad\": \"org.example/test.run@1\" }", "*invalid operation name '-bad'*")]
    public void RejectsInvalidExtensionPointValues(string from, string to, string message)
    {
        var json = V2Schema.Replace(from, to, StringComparison.Ordinal);
        json.Should().NotBe(V2Schema);
        Rejects(json, message);
    }

    [Fact]
    public void RejectsOversizedExtensionPointNamesAndDigest()
    {
        var longPoint = new string('a', ContractSchema.MaxExtensionPointIdLength + 1);
        Rejects(
            MutatePoint(point => point["point"] = longPoint),
            "*string exceeds 256 characters*");
        var longContract = new string('a', ContractSchema.MaxExtensionPointNameLength + 1);
        Rejects(
            MutatePoint(point => point["contract"] = longContract),
            "*string exceeds 128 characters*");
        var longDigest = new string('a', ContractSchema.MaxExtensionPointNameLength + 1);
        Rejects(
            MutatePoint(point => point["digest"] = longDigest),
            "*string exceeds 128 characters*");
        var longOperationName = new string('a', ContractSchema.MaxExtensionPointNameLength + 1);
        Rejects(
            MutatePoint(point => point["operations"] = new JsonObject
            {
                [longOperationName] = "org.example/test.run@1",
            }),
            "*operation name exceeds 128 characters*");
    }

    [Fact]
    public void RejectsGeneratedIdentifierCollisionsAndTopLevelTypeCollisions()
    {
        Rejects(
            MutateRoot(node =>
            {
                var points = node["extensionPoints"]!.AsArray();
                var point = points[0]!.AsObject();
                point["point"] = "org.example/a.b@1";
                var second = point.DeepClone().AsObject();
                second["point"] = "org.example/a-b@1";
                second["contract"] = "org.example/contract2@1";
                points.Add(second);
            }),
            "*collide as generated identifier*");
        Rejects(
            MutatePoint(point => point["operations"] = new JsonObject
            {
                ["a.b"] = "org.example/test.run@1",
                ["a-b"] = "org.example/test.run@1",
            }),
            "*collide as generated identifier*");
        foreach (var typeName in new[] { "ContractExtensionPoints", "ContractExtensionException" })
        {
            Rejects(
                MutateRoot(node =>
                {
                    node["types"]!.AsArray().Add(new JsonObject
                    {
                        ["kind"] = "record",
                        ["name"] = typeName,
                        ["fields"] = new JsonArray(),
                    });
                }),
                $"*generated type '{typeName}' collides with schema type '{typeName}'*");
        }
    }

    [Fact]
    public void AcceptsOptionalDigestOmissionAndNull()
    {
        var omitted = Parse(V2Schema.Replace(
            ",\n      \"digest\": \"sha256-test\"",
            string.Empty,
            StringComparison.Ordinal));
        omitted.ExtensionPoints[0].Digest.Should().BeNull();
        var nullDigest = Parse(MutatePoint(point => point["digest"] = null));
        nullDigest.ExtensionPoints[0].Digest.Should().BeNull();
        omitted.Digest.Should().Be(nullDigest.Digest);
        var content = ContractCodeGenerator.Render(omitted)[^1].Content;
        content.Should().Contain("Digest = null;");
    }

    [Fact]
    public void ExtensionPointNamesAllowBoundedExtensionContractGrammar()
    {
        var schema = Parse(MutateRoot(node =>
        {
            var point = node["extensionPoints"]![0]!.AsObject();
            point["point"] = "1org.example/mixed_name:v1@2";
            point["contract"] = "0contract/name@3";
            point["operations"] = new JsonObject
            {
                ["1op.name"] = "org.example/test.run@1",
            };
        }));

        var pointSpec = schema.ExtensionPoints[0];
        pointSpec.Point.Should().Be("1org.example/mixed_name:v1@2");
        pointSpec.Contract.Should().Be("0contract/name@3");
        pointSpec.Operations[0].Name.Should().Be("1op.name");
        var content = ContractCodeGenerator.Render(schema)[^1].Content;
        content.Should().Contain("internal static class Point1OrgExampleMixedNameV12");
        content.Should().Contain("internal static class Operation1OpName");
        content.Should().Contain("public const string Name = \"1op.name\";");
    }

    [Fact]
    public void CliValidateAndGenerateV2ExtensionPoints()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "re-contractgen-v2-cli-tests",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var schema = ContractSchemaParser.Load(SamplePath);
            var validateOutput = new StringWriter();
            var validateError = new StringWriter();
            ContractCli.Run(["validate", SamplePath], validateOutput, validateError).Should().Be(0);
            validateError.ToString().Should().BeEmpty();
            validateOutput.ToString().Should().Contain("schema OK:");
            validateOutput.ToString().Should().Contain($"digest={schema.Digest}");
            validateOutput.ToString().Should().Contain("extensionPoints=1");

            var outputDirectory = Path.Combine(root, "csharp");
            var generateOutput = new StringWriter();
            var generateError = new StringWriter();
            ContractCli.Run(
                ["generate", "csharp", SamplePath, outputDirectory],
                generateOutput,
                generateError).Should().Be(0);
            generateError.ToString().Should().BeEmpty();
            generateOutput.ToString().Should().Contain("generated 6 files:");
            generateOutput.ToString().Should().Contain($"digest={schema.Digest}");
            File.Exists(Path.Combine(outputDirectory, ExtensionPointContractGenerator.FileName))
                .Should().BeTrue();
            File.ReadAllText(
                    Path.Combine(outputDirectory, ExtensionPointContractGenerator.FileName),
                    Encoding.UTF8)
                .Should().Contain("IExtensionContractRuntime")
                .And.Contain("PointOrgExampleCatalogPreview1");

            var invalidPath = Path.Combine(root, "invalid.schema.json");
            File.WriteAllText(
                invalidPath,
                MutatePoint(point => point["point"] = "-bad"),
                new UTF8Encoding(false));
            var invalidOutput = new StringWriter();
            var invalidError = new StringWriter();
            ContractCli.Run(["validate", invalidPath], invalidOutput, invalidError).Should().Be(1);
            invalidOutput.ToString().Should().BeEmpty();
            invalidError.ToString().Should().Contain("not a bounded stable id");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void CliGenerateV2WithoutExtensionPointsKeepsFiveFiles()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "re-contractgen-v2-cli-tests",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var schemaPath = Path.Combine(root, "v2.schema.json");
            var node = JsonNode.Parse(V2Schema)!.AsObject();
            node.Remove("extensionPoints");
            File.WriteAllText(schemaPath, node.ToJsonString(), new UTF8Encoding(false));
            var outputDirectory = Path.Combine(root, "out");
            var output = new StringWriter();
            var error = new StringWriter();
            ContractCli.Run(
                ["generate", "csharp", schemaPath, outputDirectory],
                output,
                error).Should().Be(0);
            error.ToString().Should().BeEmpty();
            output.ToString().Should().Contain("generated 5 files:");
            File.Exists(Path.Combine(outputDirectory, ExtensionPointContractGenerator.FileName))
                .Should().BeFalse();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    private static ContractSchema Parse(string json) =>
        ContractSchemaParser.Parse(Encoding.UTF8.GetBytes(json), "test");

    private static string MutatePoint(Action<JsonObject> mutate)
    {
        var node = JsonNode.Parse(V2Schema)!.AsObject();
        mutate(node["extensionPoints"]![0]!.AsObject());
        return node.ToJsonString();
    }

    private static string MutateRoot(Action<JsonObject> mutate)
    {
        var node = JsonNode.Parse(V2Schema)!.AsObject();
        mutate(node);
        return node.ToJsonString();
    }

    private static void Rejects(string json, string message)
    {
        Action parse = () => ContractSchemaParser.Parse(Encoding.UTF8.GetBytes(json), "test");
        parse.Should().Throw<ContractSchemaException>().WithMessage(message);
    }

    private static string CreateTempRoot()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "re-contractgen-extension-tests",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(path);
        return path;
    }
}
