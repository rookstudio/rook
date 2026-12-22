using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Re.Abi;

namespace Re.ContractGen;

internal sealed class ContractSchemaException : Exception
{
    internal ContractSchemaException(string message)
        : base(message)
    {
    }

    internal ContractSchemaException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

internal abstract record NamedType;

internal sealed record RecordType(string Name, IReadOnlyList<RecordField> Fields) : NamedType;

internal sealed record EnumType(string Name, IReadOnlyList<string> Values) : NamedType;

internal sealed record RecordField(string Name, TypeExpr Type);

internal abstract record TypeExpr;

internal sealed record BoolType : TypeExpr;

internal sealed record IntType(long Min, long Max) : TypeExpr;

internal sealed record StringType(int MinLength, int MaxLength) : TypeExpr;

internal sealed record BytesType(int MinBytes, int MaxBytes) : TypeExpr;

internal sealed record ListType(TypeExpr Items, int MinItems, int MaxItems) : TypeExpr;

internal sealed record OptionalType(TypeExpr Value) : TypeExpr;

internal sealed record RefType(string Name) : TypeExpr;

internal sealed record Operation(
    string Id,
    string Input,
    string Output,
    string Effect,
    string Access,
    OperationLimits Limits);

internal sealed record OperationLimits(int MaxInputBytes, int MaxOutputBytes, int MaxCalls);

internal sealed record ExtensionPointOperation(string Name, string OperationId);

internal sealed record ExtensionPointSpec(
    string Point,
    string Contract,
    int Version,
    string? Digest,
    IReadOnlyList<ExtensionPointOperation> Operations);

internal sealed record ContractSchema(
    int SchemaVersion,
    string Id,
    IReadOnlyList<NamedType> Types,
    IReadOnlyList<Operation> Operations)
{
    /// <summary>Optional closed module descriptor declaration parsed from the same schema IR.
    /// It is not part of the operation-schema digest; the generated descriptor references this
    /// schema's digest separately.</summary>
    internal ContractDescriptorSpec? Descriptor { get; init; }

    /// <summary>Optional v2 extension-point declaration. It is omitted from v1 canonical bytes so
    /// existing v1 digests are unchanged; when present it contributes to the schema digest.</summary>
    internal IReadOnlyList<ExtensionPointSpec> ExtensionPoints { get; init; } = [];

    internal const int CurrentSchemaVersion = 1;
    internal const int ExtensionPointSchemaVersion = 2;
    internal const int MaxSupportedSchemaVersion = 2;
    internal const int MaxExtensionPoints = ExtensionContractRules.MaxPointsPerPlugin;
    internal const int MaxExtensionPointOperations = ExtensionContractRules.MaxOperations;
    internal const int MaxExtensionPointIdLength = ExtensionContractRules.MaxPointIdLength;
    internal const int MaxExtensionPointNameLength = ExtensionContractRules.MaxNameLength;
    internal const int MaxSchemaBytes = 1_048_576;
    internal const int MaxTypes = 128;
    internal const int MaxOperations = 64;
    internal const int MaxFieldsPerRecord = 64;
    internal const int MaxEnumValues = 64;
    internal const int MaxSchemaIdLength = 128;
    internal const int MaxTypeNameLength = 64;
    internal const int MaxFieldNameLength = 64;
    internal const int MaxEnumValueLength = 64;
    internal const int MaxOperationIdLength = 192;
    internal const int MaxStringLength = 1_048_576;
    internal const int MaxBytesLength = 1_048_576;
    internal const int MaxListItems = 4096;
    internal const long MinInt = -9_007_199_254_740_991;
    internal const long MaxInt = 9_007_199_254_740_991;
    internal const int MaxPayloadBytes = 1_048_576;
    internal const int MaxCallsLimit = 64;

    internal static readonly string[] Effects =
        ["pure", "read", "write", "network", "process", "secret", "prompt"];

    internal static readonly string[] AccessLabels = ["public", "private", "draft"];

    internal byte[] CanonicalBytes()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WriteString("id", Id);
            writer.WritePropertyName("types");
            writer.WriteStartArray();
            foreach (var type in Types)
                WriteNamedType(writer, type);
            writer.WriteEndArray();
            writer.WritePropertyName("operations");
            writer.WriteStartArray();
            foreach (var operation in Operations)
                WriteOperation(writer, operation);
            writer.WriteEndArray();
            if (ExtensionPoints.Count > 0)
            {
                writer.WritePropertyName("extensionPoints");
                writer.WriteStartArray();
                foreach (var point in ExtensionPoints)
                    WriteExtensionPoint(writer, point);
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteExtensionPoint(Utf8JsonWriter writer, ExtensionPointSpec point)
    {
        writer.WriteStartObject();
        writer.WriteString("point", point.Point);
        writer.WriteString("contract", point.Contract);
        writer.WriteNumber("version", point.Version);
        if (point.Digest is not null)
            writer.WriteString("digest", point.Digest);
        writer.WritePropertyName("operations");
        writer.WriteStartObject();
        foreach (var operation in point.Operations)
            writer.WriteString(operation.Name, operation.OperationId);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    internal string Digest => Convert.ToHexStringLower(SHA256.HashData(CanonicalBytes()));

    private static void WriteNamedType(Utf8JsonWriter writer, NamedType type)
    {
        switch (type)
        {
            case RecordType record:
                writer.WriteStartObject();
                writer.WriteString("kind", "record");
                writer.WriteString("name", record.Name);
                writer.WritePropertyName("fields");
                writer.WriteStartArray();
                foreach (var field in record.Fields)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", field.Name);
                    writer.WritePropertyName("type");
                    WriteTypeExpr(writer, field.Type);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
                break;
            case EnumType enumType:
                writer.WriteStartObject();
                writer.WriteString("kind", "enum");
                writer.WriteString("name", enumType.Name);
                writer.WritePropertyName("values");
                writer.WriteStartArray();
                foreach (var value in enumType.Values)
                    writer.WriteStringValue(value);
                writer.WriteEndArray();
                writer.WriteEndObject();
                break;
            default:
                throw new ContractSchemaException("unsupported named type");
        }
    }

    private static void WriteOperation(Utf8JsonWriter writer, Operation operation)
    {
        writer.WriteStartObject();
        writer.WriteString("id", operation.Id);
        writer.WriteString("input", operation.Input);
        writer.WriteString("output", operation.Output);
        writer.WriteString("effect", operation.Effect);
        writer.WriteString("access", operation.Access);
        writer.WritePropertyName("limits");
        writer.WriteStartObject();
        writer.WriteNumber("maxInputBytes", operation.Limits.MaxInputBytes);
        writer.WriteNumber("maxOutputBytes", operation.Limits.MaxOutputBytes);
        writer.WriteNumber("maxCalls", operation.Limits.MaxCalls);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteTypeExpr(Utf8JsonWriter writer, TypeExpr type)
    {
        writer.WriteStartObject();
        switch (type)
        {
            case BoolType:
                writer.WriteString("kind", "bool");
                break;
            case IntType intType:
                writer.WriteString("kind", "int");
                writer.WriteNumber("min", intType.Min);
                writer.WriteNumber("max", intType.Max);
                break;
            case StringType stringType:
                writer.WriteString("kind", "string");
                writer.WriteNumber("minLength", stringType.MinLength);
                writer.WriteNumber("maxLength", stringType.MaxLength);
                break;
            case BytesType bytesType:
                writer.WriteString("kind", "bytes");
                writer.WriteNumber("minBytes", bytesType.MinBytes);
                writer.WriteNumber("maxBytes", bytesType.MaxBytes);
                break;
            case ListType listType:
                writer.WriteString("kind", "list");
                writer.WritePropertyName("items");
                WriteTypeExpr(writer, listType.Items);
                writer.WriteNumber("minItems", listType.MinItems);
                writer.WriteNumber("maxItems", listType.MaxItems);
                break;
            case OptionalType optionalType:
                writer.WriteString("kind", "optional");
                writer.WritePropertyName("value");
                WriteTypeExpr(writer, optionalType.Value);
                break;
            case RefType referenceType:
                writer.WriteString("kind", "ref");
                writer.WriteString("name", referenceType.Name);
                break;
            default:
                throw new ContractSchemaException("unsupported type expression");
        }

        writer.WriteEndObject();
    }
}
