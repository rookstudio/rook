using System.Text;
using FluentAssertions;

namespace Re.ContractGen.Tests;

public sealed class ContractValidationTests
{
    private const string MinimalSchema = """
        {
          "schemaVersion": 1,
          "id": "org.example.test",
          "types": [
            {
              "kind": "enum",
              "name": "Mode",
              "values": ["fast", "safe"]
            },
            {
              "kind": "record",
              "name": "Input",
              "fields": [
                { "name": "mode", "type": { "kind": "ref", "name": "Mode" } },
                { "name": "query", "type": { "kind": "string", "minLength": 1, "maxLength": 32 } },
                { "name": "limit", "type": { "kind": "int", "min": 1, "max": 100 } },
                { "name": "tags", "type": { "kind": "list", "items": { "kind": "string", "minLength": 0, "maxLength": 8 }, "minItems": 0, "maxItems": 4 } },
                { "name": "cursor", "type": { "kind": "optional", "value": { "kind": "bytes", "minBytes": 0, "maxBytes": 16 } } }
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
          ]
        }
        """;

    [Fact]
    public void AcceptsMinimalSchema()
    {
        var schema = ContractSchemaParser.Parse(Encoding.UTF8.GetBytes(MinimalSchema), "test");

        schema.Id.Should().Be("org.example.test");
        schema.Types.Should().HaveCount(3);
        schema.Operations.Should().ContainSingle();
        schema.Digest.Should().MatchRegex("^[0-9a-f]{64}$");
    }

    [Theory]
    [InlineData("\"id\": \"org.example.test\",", "\"id\": \"org.example.test\", \"extra\": true,", "*unknown field 'extra'*")]
    [InlineData("\"kind\": \"enum\",", "\"kind\": \"enum\", \"extra\": true,", "*unknown field 'extra'*")]
    [InlineData("{ \"name\": \"ok\", \"type\": { \"kind\": \"bool\" } }", "{ \"name\": \"ok\", \"type\": { \"kind\": \"bool\" }, \"extra\": true }", "*unknown field 'extra'*")]
    [InlineData("\"effect\": \"pure\",", "\"effect\": \"pure\", \"extra\": true,", "*unknown field 'extra'*")]
    [InlineData("\"maxCalls\": 1 }", "\"maxCalls\": 1, \"extra\": 2 }", "*unknown field 'extra'*")]
    [InlineData("\"type\": { \"kind\": \"bool\" }", "\"type\": { \"kind\": \"bool\", \"extra\": true }", "*unknown field 'extra'*")]
    [InlineData("{ \"kind\": \"string\", \"minLength\": 1, \"maxLength\": 32 }", "{ \"kind\": \"string\", \"minLength\": 1, \"maxLength\": 32, \"minItems\": 0 }", "*field 'minItems' is not valid here*")]
    public void RejectsUnknownFields(string from, string to, string message)
    {
        Rejects(Replace(from, to), message);
    }

    [Fact]
    public void RejectsDuplicateJsonKeys()
    {
        Rejects(
            Replace("\"schemaVersion\": 1,", "\"schemaVersion\": 1, \"schemaVersion\": 1,"),
            "*duplicate key 'schemaVersion'*");
    }

    [Fact]
    public void RejectsDuplicateTypeNames()
    {
        Rejects(
            Replace("\"name\": \"Output\"", "\"name\": \"Input\""),
            "*duplicate type name 'Input'*");
    }

    [Fact]
    public void RejectsDuplicateFieldNames()
    {
        const string original = "{ \"name\": \"ok\", \"type\": { \"kind\": \"bool\" } }";
        const string duplicate = "{ \"name\": \"ok\", \"type\": { \"kind\": \"bool\" } }, { \"name\": \"ok\", \"type\": { \"kind\": \"bool\" } }";
        Rejects(Replace(original, duplicate), "*duplicate field name 'ok'*");
    }

    [Fact]
    public void RejectsDuplicateEnumValues()
    {
        Rejects(
            Replace("\"values\": [\"fast\", \"safe\"]", "\"values\": [\"fast\", \"fast\"]"),
            "*duplicate enum value 'fast'*");
    }

    [Fact]
    public void RejectsDuplicateOperationIds()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "id": "org.example.test",
          "types": [
            { "kind": "record", "name": "Input", "fields": [] },
            { "kind": "record", "name": "Output", "fields": [] }
          ],
          "operations": [
            { "id": "org.example/test.run@1", "input": "Input", "output": "Output", "effect": "pure", "access": "public", "limits": { "maxInputBytes": 10, "maxOutputBytes": 10, "maxCalls": 1 } },
            { "id": "org.example/test.run@1", "input": "Input", "output": "Output", "effect": "pure", "access": "public", "limits": { "maxInputBytes": 10, "maxOutputBytes": 10, "maxCalls": 1 } }
          ]
        }
        """;

        Rejects(json, "*duplicate operation id 'org.example/test.run@1'*");
    }

    [Theory]
    [InlineData("\"maxInputBytes\": 1024", "\"maxInputBytes\": 0", "maxInputBytes")]
    [InlineData("\"maxInputBytes\": 1024", "\"maxInputBytes\": 1048577", "maxInputBytes")]
    [InlineData("\"maxOutputBytes\": 2048", "\"maxOutputBytes\": 0", "maxOutputBytes")]
    [InlineData("\"maxOutputBytes\": 2048", "\"maxOutputBytes\": 1048577", "maxOutputBytes")]
    [InlineData("\"maxCalls\": 1", "\"maxCalls\": 0", "maxCalls")]
    [InlineData("\"maxCalls\": 1", "\"maxCalls\": 65", "maxCalls")]
    public void RejectsOutOfBoundsOperationLimits(string from, string to, string field)
    {
        Rejects(Replace(from, to), $"*{field}*bounds*");
    }

    [Theory]
    [InlineData("{ \"kind\": \"string\", \"minLength\": 1, \"maxLength\": 32 }", "{ \"kind\": \"string\", \"minLength\": 33, \"maxLength\": 32 }", "*invalid bounds*")]
    [InlineData("{ \"kind\": \"string\", \"minLength\": 1, \"maxLength\": 32 }", "{ \"kind\": \"string\", \"minLength\": 0, \"maxLength\": 0 }", "*maxLength*bounds*")]
    [InlineData("{ \"kind\": \"int\", \"min\": 1, \"max\": 100 }", "{ \"kind\": \"int\", \"min\": 101, \"max\": 100 }", "*invalid bounds*")]
    [InlineData("\"max\": 100", "\"max\": 9007199254740992", "*max*bounds*")]
    [InlineData("\"minItems\": 0, \"maxItems\": 4", "\"minItems\": 5, \"maxItems\": 4", "*invalid bounds*")]
    [InlineData("\"maxItems\": 4", "\"maxItems\": 4097", "*maxItems*bounds*")]
    [InlineData("\"minBytes\": 0, \"maxBytes\": 16", "\"minBytes\": 17, \"maxBytes\": 16", "*invalid bounds*")]
    [InlineData("\"maxBytes\": 16", "\"maxBytes\": 1048577", "*maxBytes*bounds*")]
    [InlineData("\"minLength\": 1", "\"minLength\": -1", "*minLength*bounds*")]
    public void RejectsInvalidTypeBounds(string from, string to, string message)
    {
        Rejects(Replace(from, to), message);
    }

    [Fact]
    public void RejectsUnknownFieldReference()
    {
        Rejects(
            Replace(
                "{ \"kind\": \"ref\", \"name\": \"Mode\" }",
                "{ \"kind\": \"ref\", \"name\": \"Missing\" }"),
            "*unknown type reference 'Missing'*");
    }

    [Fact]
    public void RejectsUnknownOperationInputReference()
    {
        Rejects(
            Replace("\"input\": \"Input\"", "\"input\": \"Missing\""),
            "*unknown type 'Missing'*");
    }

    [Fact]
    public void RejectsOperationOutputThatIsAnEnum()
    {
        Rejects(
            Replace("\"output\": \"Output\"", "\"output\": \"Mode\""),
            "*must reference a record*");
    }

    [Fact]
    public void RejectsDirectTypeCycle()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "id": "org.example.test",
          "types": [
            {
              "kind": "record",
              "name": "Node",
              "fields": [
                { "name": "next", "type": { "kind": "ref", "name": "Node" } }
              ]
            }
          ],
          "operations": []
        }
        """;

        Rejects(json, "*cycle detected*");
    }

    [Fact]
    public void RejectsIndirectTypeCycleThroughListAndOptional()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "id": "org.example.test",
          "types": [
            {
              "kind": "record",
              "name": "Alpha",
              "fields": [
                {
                  "name": "betas",
                  "type": {
                    "kind": "list",
                    "items": { "kind": "ref", "name": "Beta" },
                    "minItems": 0,
                    "maxItems": 2
                  }
                }
              ]
            },
            {
              "kind": "record",
              "name": "Beta",
              "fields": [
                {
                  "name": "alpha",
                  "type": {
                    "kind": "optional",
                    "value": { "kind": "ref", "name": "Alpha" }
                  }
                }
              ]
            }
          ],
          "operations": []
        }
        """;

        Rejects(json, "*cycle detected*");
    }

    [Theory]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 2", "*unsupported schemaVersion*")]
    [InlineData("\"kind\": \"enum\"", "\"kind\": \"map\"", "*unsupported named type kind 'map'*")]
    [InlineData("\"type\": { \"kind\": \"bool\" }", "\"type\": { \"kind\": \"any\" }", "*unsupported type expression kind 'any'*")]
    [InlineData("\"effect\": \"pure\"", "\"effect\": \"magic\"", "*unsupported effect label*")]
    [InlineData("\"access\": \"public\"", "\"access\": \"admin\"", "*unsupported access label*")]
    [InlineData("\"values\": [\"fast\", \"safe\"]", "\"values\": [\"Fast\", \"safe\"]", "*noncanonical enum value 'Fast'*")]
    [InlineData("\"id\": \"org.example/test.run@1\"", "\"id\": \"org.example/test.run\"", "*noncanonical operation id*")]
    public void RejectsUnsupportedConstructs(string from, string to, string message)
    {
        Rejects(Replace(from, to), message);
    }

    [Fact]
    public void RejectsEmptyEnum()
    {
        Rejects(
            Replace("\"values\": [\"fast\", \"safe\"]", "\"values\": []"),
            "*at least one value*");
    }

    [Fact]
    public void RejectsNestedOptional()
    {
        Rejects(
            Replace(
                "{ \"kind\": \"optional\", \"value\": { \"kind\": \"bytes\", \"minBytes\": 0, \"maxBytes\": 16 } }",
                "{ \"kind\": \"optional\", \"value\": { \"kind\": \"optional\", \"value\": { \"kind\": \"bool\" } } }"),
            "*nested optional*");
    }

    [Fact]
    public void RejectsOversizedSchemaBytes()
    {
        var oversized = new byte[ContractSchema.MaxSchemaBytes + 1];
        Action parse = () => ContractSchemaParser.Parse(oversized, "test");

        parse.Should().Throw<ContractSchemaException>().WithMessage("*exceeds*");
    }

    [Fact]
    public void RejectsTooManyTypes()
    {
        var builder = new StringBuilder();
        builder.Append("{\"schemaVersion\":1,\"id\":\"org.example.test\",\"types\":[");
        for (var index = 0; index <= ContractSchema.MaxTypes; index++)
        {
            if (index > 0)
                builder.Append(',');
            builder.Append("{\"kind\":\"record\",\"name\":\"T")
                .Append(index)
                .Append("\",\"fields\":[]}");
        }

        builder.Append("],\"operations\":[]}");
        Rejects(builder.ToString(), "*too many types*");
    }

    private static string Replace(string from, string to)
    {
        var json = MinimalSchema.Replace(from, to, StringComparison.Ordinal);
        json.Should().NotBe(MinimalSchema);
        return json;
    }

    private static void Rejects(string json, string message)
    {
        Action parse = () => ContractSchemaParser.Parse(Encoding.UTF8.GetBytes(json), "test");
        parse.Should().Throw<ContractSchemaException>().WithMessage(message);
    }
}
