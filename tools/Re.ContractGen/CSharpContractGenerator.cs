using System.Globalization;
using System.Text;

namespace Re.ContractGen;

internal sealed record GeneratedFile(string Name, string Content);

internal static class ContractCodeGenerator
{
    internal const string TypesFileName = "ContractTypes.g.cs";
    internal const string JsonContextFileName = "ContractJsonContext.g.cs";
    internal const string HandlersFileName = "ContractHandlers.g.cs";
    internal const string ClientsFileName = "ContractClients.g.cs";
    internal const string TestBrokerFileName = "ContractTestBroker.g.cs";

    internal static IReadOnlyList<GeneratedFile> Render(ContractSchema schema)
    {
        var digest = schema.Digest;
        var files = new List<GeneratedFile>
        {
            new(TypesFileName, RenderTypes(schema, digest)),
            new(JsonContextFileName, RenderJsonContext(schema, digest)),
            new(HandlersFileName, RenderHandlers(schema, digest)),
            new(ClientsFileName, RenderClients(schema, digest)),
            new(TestBrokerFileName, RenderTestBroker(schema, digest)),
        };
        if (schema.ExtensionPoints.Count > 0)
            files.Add(ExtensionPointContractGenerator.Render(schema, digest));
        return files;
    }

    internal static void Write(ContractSchema schema, string outputDirectory)
    {
        var files = Render(schema);
        ContractOutput.Write(outputDirectory, files);
    }

    private static string RenderTypes(ContractSchema schema, string digest)
    {
        var builder = new StringBuilder();
        var ns = GeneratedNamespace(schema);
        WriteHeader(builder, schema, digest);
        if (schema.Types.Count > 0)
            Line(builder, "using System.Text.Json.Serialization;");
        Line(builder, string.Empty);
        Line(builder, $"namespace {ns};");
        Line(builder, string.Empty);

        foreach (var type in schema.Types)
        {
            switch (type)
            {
                case EnumType enumType:
                    RenderEnum(builder, enumType);
                    break;
                case RecordType record:
                    RenderRecord(builder, record, schema);
                    break;
                default:
                    throw new ContractSchemaException("unsupported named type");
            }

            Line(builder, string.Empty);
        }

        return builder.ToString();
    }

    private static void RenderEnum(StringBuilder builder, EnumType enumType)
    {
        Line(builder, $"[JsonConverter(typeof(JsonStringEnumConverter<{enumType.Name}>))]");
        Line(builder, $"internal enum {enumType.Name}");
        Line(builder, "{");
        foreach (var value in enumType.Values)
        {
            Line(builder, $"    [JsonStringEnumMemberName(\"{value}\")]");
            Line(builder, $"    {ContractIdentifiers.ToPascal(value)},");
        }

        Line(builder, "}");
    }

    private static void RenderRecord(StringBuilder builder, RecordType record, ContractSchema schema)
    {
        Line(builder, $"internal sealed record {record.Name}");
        Line(builder, "{");
        foreach (var field in record.Fields)
        {
            var propertyName = ContractIdentifiers.ToPascal(field.Name);
            Line(builder, $"    [JsonPropertyName(\"{field.Name}\")]");
            if (field.Type is not OptionalType)
                Line(builder, "    [JsonRequired]");
            var propertyType = CSharpType(field.Type, schema);
            var initializer = NeedsInitializer(field.Type, schema) ? " = default!;" : string.Empty;
            Line(builder, $"    public {propertyType} {propertyName} {{ get; init; }}{initializer}");
            Line(builder, string.Empty);
        }

        if (record.Fields.Count > 0)
            builder.Length -= 1;
        Line(builder, "}");
    }

    private static string RenderJsonContext(ContractSchema schema, string digest)
    {
        var builder = new StringBuilder();
        WriteHeader(builder, schema, digest);
        Line(builder, "using System.Text.Json.Serialization;");
        Line(builder, string.Empty);
        Line(builder, $"namespace {GeneratedNamespace(schema)};");
        Line(builder, string.Empty);
        Line(builder, "[JsonSourceGenerationOptions(");
        Line(builder, "    GenerationMode = JsonSourceGenerationMode.Default,");
        Line(builder, "    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,");
        Line(builder, "    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,");
        Line(builder, "    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,");
        Line(builder, "    WriteIndented = false)]");
        foreach (var type in schema.Types)
            Line(builder, $"[JsonSerializable(typeof({NameOf(type)}))]");
        Line(builder, "internal sealed partial class ContractJsonContext : JsonSerializerContext");
        Line(builder, "{");
        Line(builder, "}");
        return builder.ToString();
    }

    private static string RenderHandlers(ContractSchema schema, string digest)
    {
        var builder = new StringBuilder();
        WriteHeader(builder, schema, digest);
        Line(builder, "using System;");
        Line(builder, "using System.Text.Json;");
        Line(builder, "using System.Threading;");
        Line(builder, "using System.Threading.Tasks;");
        Line(builder, string.Empty);
        Line(builder, $"namespace {GeneratedNamespace(schema)};");
        Line(builder, string.Empty);
        Line(builder, "internal static class ContractDescriptor");
        Line(builder, "{");
        Line(builder, $"    public const int SchemaVersion = {schema.SchemaVersion};");
        Line(builder, $"    public const string SchemaId = \"{schema.Id}\";");
        Line(builder, $"    public const string SchemaDigest = \"{digest}\";");
        Line(builder, "}");
        Line(builder, string.Empty);

        if (schema.Operations.Count > 0)
        {
            Line(builder, "internal static class ContractOperations");
            Line(builder, "{");
            foreach (var operation in schema.Operations)
            {
                var operationClass = OperationClassName(operation.Id);
                Line(builder, $"    internal static class {operationClass}");
                Line(builder, "    {");
                Line(builder, $"        public const string Id = \"{operation.Id}\";");
                Line(builder, $"        public const string Input = \"{operation.Input}\";");
                Line(builder, $"        public const string Output = \"{operation.Output}\";");
                Line(builder, $"        public const string Effect = \"{operation.Effect}\";");
                Line(builder, $"        public const string Access = \"{operation.Access}\";");
                Line(builder, $"        public const int MaxInputBytes = {operation.Limits.MaxInputBytes};");
                Line(builder, $"        public const int MaxOutputBytes = {operation.Limits.MaxOutputBytes};");
                Line(builder, $"        public const int MaxCalls = {operation.Limits.MaxCalls};");
                Line(builder, "    }");
                Line(builder, string.Empty);
            }

            builder.Length -= 1;
            Line(builder, "}");
            Line(builder, string.Empty);
        }

        Line(builder, "internal interface IContractHandler");
        Line(builder, "{");
        foreach (var operation in schema.Operations)
        {
            var methodName = OperationClassName(operation.Id) + "Async";
            Line(builder, $"    ValueTask<{operation.Output}> {methodName}(");
            Line(builder, $"        {operation.Input} input,");
            Line(builder, "        CancellationToken cancellationToken);");
            Line(builder, string.Empty);
        }

        if (schema.Operations.Count > 0)
            builder.Length -= 1;
        Line(builder, "}");
        Line(builder, string.Empty);
        RenderValidator(builder, schema);
        Line(builder, string.Empty);
        Line(builder, "internal sealed class ContractDispatchException : Exception");
        Line(builder, "{");
        Line(builder, "    public ContractDispatchException(string message)");
        Line(builder, "        : base(message)");
        Line(builder, "    {");
        Line(builder, "    }");
        Line(builder, string.Empty);
        Line(builder, "    public ContractDispatchException(string message, Exception innerException)");
        Line(builder, "        : base(message, innerException)");
        Line(builder, "    {");
        Line(builder, "    }");
        Line(builder, "}");
        Line(builder, string.Empty);
        Line(builder, "internal static class ContractDispatcher");
        Line(builder, "{");
        Line(builder, "    public static async ValueTask<byte[]> DispatchAsync(");
        Line(builder, "        IContractHandler handler,");
        Line(builder, "        string operationId,");
        Line(builder, "        ReadOnlyMemory<byte> input,");
        Line(builder, "        CancellationToken cancellationToken)");
        Line(builder, "    {");
        Line(builder, "        ArgumentNullException.ThrowIfNull(handler);");
        Line(builder, "        ArgumentNullException.ThrowIfNull(operationId);");
        Line(builder, "        switch (operationId)");
        Line(builder, "        {");
        foreach (var operation in schema.Operations)
        {
            var operationClass = OperationClassName(operation.Id);
            Line(builder, $"            case ContractOperations.{operationClass}.Id:");
            Line(builder, "            {");
            Line(builder, $"                if (input.Length > ContractOperations.{operationClass}.MaxInputBytes)");
            Line(builder, "                {");
            Line(builder, "                    throw new ContractDispatchException(");
            Line(builder, $"                        \"operation input exceeds maxInputBytes: \" + ContractOperations.{operationClass}.Id);");
            Line(builder, "                }");
            Line(builder, string.Empty);
            Line(builder, $"                var request = JsonSerializer.Deserialize<{operation.Input}>(");
            Line(builder, "                    input.Span,");
            Line(builder, $"                    ContractJsonContext.Default.{operation.Input})");
            Line(builder, "                    ?? throw new ContractDispatchException(");
            Line(builder, $"                        \"operation input is null: \" + ContractOperations.{operationClass}.Id);");
            Line(builder, $"                var inputError = ContractValidator.Validate{operation.Input}(request);");
            Line(builder, "                if (inputError is not null)");
            Line(builder, "                {");
            Line(builder, "                    throw new ContractDispatchException(");
            Line(builder, $"                        \"operation input is invalid: \" + ContractOperations.{operationClass}.Id + \": \" + inputError);");
            Line(builder, "                }");
            Line(builder, $"                var response = await handler.{operationClass}Async(request, cancellationToken)");
            Line(builder, "                    .ConfigureAwait(false);");
            Line(builder, $"                var responseError = ContractValidator.Validate{operation.Output}(response);");
            Line(builder, "                if (responseError is not null)");
            Line(builder, "                {");
            Line(builder, "                    throw new ContractDispatchException(");
            Line(builder, $"                        \"operation output is invalid: \" + ContractOperations.{operationClass}.Id + \": \" + responseError);");
            Line(builder, "                }");
            Line(builder, $"                var output = JsonSerializer.SerializeToUtf8Bytes<{operation.Output}>(");
            Line(builder, "                    response,");
            Line(builder, $"                    ContractJsonContext.Default.{operation.Output});");
            Line(builder, $"                if (output.Length > ContractOperations.{operationClass}.MaxOutputBytes)");
            Line(builder, "                {");
            Line(builder, "                    throw new ContractDispatchException(");
            Line(builder, $"                        \"operation output exceeds maxOutputBytes: \" + ContractOperations.{operationClass}.Id);");
            Line(builder, "                }");
            Line(builder, string.Empty);
            Line(builder, "                return output;");
            Line(builder, "            }");
        }

        Line(builder, "            default:");
        Line(builder, "                throw new ContractDispatchException(\"unknown operation: \" + operationId);");
        Line(builder, "        }");
        Line(builder, "    }");
        Line(builder, "}");
        return builder.ToString();
    }

    private static string RenderClients(ContractSchema schema, string digest)
    {
        var builder = new StringBuilder();
        WriteHeader(builder, schema, digest);
        Line(builder, "using System;");
        Line(builder, "using System.Text.Json;");
        Line(builder, "using System.Threading;");
        Line(builder, "using System.Threading.Tasks;");
        Line(builder, string.Empty);
        Line(builder, $"namespace {GeneratedNamespace(schema)};");
        Line(builder, string.Empty);
        Line(builder, "internal interface IContractTransport");
        Line(builder, "{");
        Line(builder, "    ValueTask<byte[]> InvokeAsync(");
        Line(builder, "        string operationId,");
        Line(builder, "        ReadOnlyMemory<byte> input,");
        Line(builder, "        CancellationToken cancellationToken);");
        Line(builder, "}");
        Line(builder, string.Empty);
        Line(builder, "internal sealed class ContractClient(IContractTransport transport)");
        Line(builder, "{");
        Line(builder, "    public async ValueTask<byte[]> InvokeAsync(");
        Line(builder, "        string operationId,");
        Line(builder, "        ReadOnlyMemory<byte> input,");
        Line(builder, "        CancellationToken cancellationToken = default)");
        Line(builder, "    {");
        Line(builder, "        ArgumentNullException.ThrowIfNull(transport);");
        Line(builder, "        ArgumentNullException.ThrowIfNull(operationId);");
        Line(builder, "        return await transport.InvokeAsync(operationId, input, cancellationToken)");
        Line(builder, "            .ConfigureAwait(false);");
        Line(builder, "    }");
        foreach (var operation in schema.Operations)
        {
            var operationClass = OperationClassName(operation.Id);
            Line(builder, string.Empty);
            Line(builder, $"    public async ValueTask<{operation.Output}> {operationClass}Async(");
            Line(builder, $"        {operation.Input} input,");
            Line(builder, "        CancellationToken cancellationToken = default)");
            Line(builder, "    {");
            Line(builder, $"        ArgumentNullException.ThrowIfNull(input);");
            Line(builder, $"        var inputError = ContractValidator.Validate{operation.Input}(input);");
            Line(builder, "        if (inputError is not null)");
            Line(builder, "        {");
            Line(builder, "            throw new ContractDispatchException(");
            Line(builder, $"                \"operation input is invalid: \" + ContractOperations.{operationClass}.Id + \": \" + inputError);");
            Line(builder, "        }");
            Line(builder, string.Empty);
            Line(builder, $"        var inputBytes = JsonSerializer.SerializeToUtf8Bytes<{operation.Input}>(");
            Line(builder, "            input,");
            Line(builder, $"            ContractJsonContext.Default.{operation.Input});");
            Line(builder, $"        if (inputBytes.Length > ContractOperations.{operationClass}.MaxInputBytes)");
            Line(builder, "        {");
            Line(builder, "            throw new ContractDispatchException(");
            Line(builder, $"                \"operation input exceeds maxInputBytes: \" + ContractOperations.{operationClass}.Id);");
            Line(builder, "        }");
            Line(builder, string.Empty);
            Line(builder, $"        var outputBytes = await InvokeAsync(");
            Line(builder, $"            ContractOperations.{operationClass}.Id,");
            Line(builder, "            inputBytes,");
            Line(builder, "            cancellationToken).ConfigureAwait(false);");
            Line(builder, $"        if (outputBytes.Length > ContractOperations.{operationClass}.MaxOutputBytes)");
            Line(builder, "        {");
            Line(builder, "            throw new ContractDispatchException(");
            Line(builder, $"                \"operation output exceeds maxOutputBytes: \" + ContractOperations.{operationClass}.Id);");
            Line(builder, "        }");
            Line(builder, $"        var output = JsonSerializer.Deserialize<{operation.Output}>(");
            Line(builder, "            outputBytes,");
            Line(builder, $"            ContractJsonContext.Default.{operation.Output})");
            Line(builder, "            ?? throw new ContractDispatchException(");
            Line(builder, $"                \"operation output is null: \" + ContractOperations.{operationClass}.Id);");
            Line(builder, $"        var outputError = ContractValidator.Validate{operation.Output}(output);");
            Line(builder, "        if (outputError is not null)");
            Line(builder, "        {");
            Line(builder, "            throw new ContractDispatchException(");
            Line(builder, $"                \"operation output is invalid: \" + ContractOperations.{operationClass}.Id + \": \" + outputError);");
            Line(builder, "        }");
            Line(builder, "        return output;");
            Line(builder, "    }");
        }

        Line(builder, "}");
        return builder.ToString();
    }

    private static string RenderTestBroker(ContractSchema schema, string digest)
    {
        var builder = new StringBuilder();
        WriteHeader(builder, schema, digest);
        Line(builder, "using System;");
        Line(builder, "using System.Collections.Generic;");
        Line(builder, "using System.Threading;");
        Line(builder, "using System.Threading.Tasks;");
        Line(builder, string.Empty);
        Line(builder, $"namespace {GeneratedNamespace(schema)};");
        Line(builder, string.Empty);
        Line(builder, "internal sealed record ContractBrokerCall(string OperationId, byte[] Input);");
        Line(builder, string.Empty);
        Line(builder, "internal sealed class ContractTestBroker : IContractTransport");
        Line(builder, "{");
        Line(builder, "    private readonly IContractHandler _handler;");
        Line(builder, string.Empty);
        Line(builder, "    public ContractTestBroker(IContractHandler handler)");
        Line(builder, "    {");
        Line(builder, "        ArgumentNullException.ThrowIfNull(handler);");
        Line(builder, "        _handler = handler;");
        Line(builder, "    }");
        Line(builder, string.Empty);
        Line(builder, "    public List<ContractBrokerCall> Calls { get; } = [];");
        Line(builder, string.Empty);
        Line(builder, "    public async ValueTask<byte[]> InvokeAsync(");
        Line(builder, "        string operationId,");
        Line(builder, "        ReadOnlyMemory<byte> input,");
        Line(builder, "        CancellationToken cancellationToken)");
        Line(builder, "    {");
        Line(builder, "        ArgumentNullException.ThrowIfNull(operationId);");
        Line(builder, "        Calls.Add(new ContractBrokerCall(operationId, input.ToArray()));");
        Line(builder, "        return await ContractDispatcher.DispatchAsync(");
        Line(builder, "            _handler, operationId, input, cancellationToken).ConfigureAwait(false);");
        Line(builder, "    }");
        Line(builder, "}");
        return builder.ToString();
    }

    private static void RenderValidator(StringBuilder builder, ContractSchema schema)
    {
        Line(builder, "internal static class ContractValidator");
        Line(builder, "{");
        var first = true;
        foreach (var type in schema.Types)
        {
            if (!first)
                Line(builder, string.Empty);
            first = false;
            switch (type)
            {
                case EnumType enumType:
                    Line(builder, $"    internal static string? Validate{enumType.Name}({enumType.Name} value)");
                    Line(builder, "    {");
                    Line(builder, "        return null;");
                    Line(builder, "    }");
                    break;
                case RecordType record:
                    RenderRecordValidator(builder, record, schema);
                    break;
                default:
                    throw new ContractSchemaException("unsupported named type");
            }
        }

        Line(builder, "}");
    }

    private static void RenderRecordValidator(
        StringBuilder builder,
        RecordType record,
        ContractSchema schema)
    {
        Line(builder, $"    internal static string? Validate{record.Name}({record.Name} value)");
        Line(builder, "    {");
        Line(builder, "        if (value is null)");
        Line(builder, "        {");
        Line(builder, $"            return \"{record.Name} is null.\";");
        Line(builder, "        }");
        var counter = 0;
        foreach (var field in record.Fields)
        {
            var property = ContractIdentifiers.ToPascal(field.Name);
            RenderTypeCheck(
                builder,
                field.Type,
                $"value.{property}",
                $"\"{field.Name}\"",
                schema,
                ref counter,
                "        ");
        }

        Line(builder, "        return null;");
        Line(builder, "    }");
    }

    private static void RenderTypeCheck(
        StringBuilder builder,
        TypeExpr type,
        string target,
        string path,
        ContractSchema schema,
        ref int counter,
        string indent)
    {
        switch (type)
        {
            case BoolType:
                return;
            case IntType integer:
                Line(builder, $"{indent}if ({target} < {FormatLong(integer.Min)} || {target} > {FormatLong(integer.Max)})");
                Line(builder, indent + "{");
                Line(builder, $"{indent}    return {path} + \" is outside [\" + {integer.Min.ToString(CultureInfo.InvariantCulture)} + \", \" + {integer.Max.ToString(CultureInfo.InvariantCulture)} + \"].\";");
                Line(builder, indent + "}");
                return;
            case StringType text:
                Line(builder, $"{indent}if ({target} is null)");
                Line(builder, indent + "{");
                Line(builder, $"{indent}    return {path} + \" is null.\";");
                Line(builder, indent + "}");
                Line(builder, $"{indent}if ({target}.Length < {text.MinLength} || {target}.Length > {text.MaxLength})");
                Line(builder, indent + "{");
                Line(builder, $"{indent}    return {path} + \" has an invalid length.\";");
                Line(builder, indent + "}");
                return;
            case BytesType bytes:
                Line(builder, $"{indent}if ({target} is null)");
                Line(builder, indent + "{");
                Line(builder, $"{indent}    return {path} + \" is null.\";");
                Line(builder, indent + "}");
                Line(builder, $"{indent}if ({target}.Length < {bytes.MinBytes} || {target}.Length > {bytes.MaxBytes})");
                Line(builder, indent + "{");
                Line(builder, $"{indent}    return {path} + \" has an invalid byte length.\";");
                Line(builder, indent + "}");
                return;
            case ListType list:
                Line(builder, $"{indent}if ({target} is null)");
                Line(builder, indent + "{");
                Line(builder, $"{indent}    return {path} + \" is null.\";");
                Line(builder, indent + "}");
                Line(builder, $"{indent}if ({target}.Count < {list.MinItems} || {target}.Count > {list.MaxItems})");
                Line(builder, indent + "{");
                Line(builder, $"{indent}    return {path} + \" has an invalid item count.\";");
                Line(builder, indent + "}");
                var item = $"item{counter++}";
                Line(builder, $"{indent}foreach (var {item} in {target})");
                Line(builder, indent + "{");
                if (list.Items is OptionalType optionalItem)
                {
                    Line(builder, $"{indent}    if ({item} is not null)");
                    Line(builder, indent + "    {");
                    RenderTypeCheck(
                        builder,
                        optionalItem.Value,
                        item,
                        path,
                        schema,
                        ref counter,
                        indent + "        ");
                    Line(builder, indent + "    }");
                }
                else
                {
                    RenderTypeCheck(
                        builder,
                        list.Items,
                        item,
                        path,
                        schema,
                        ref counter,
                        indent + "    ");
                }

                Line(builder, indent + "}");
                return;
            case OptionalType optionalType:
                Line(builder, $"{indent}if ({target} is not null)");
                Line(builder, indent + "{");
                RenderTypeCheck(
                    builder,
                    optionalType.Value,
                    target,
                    path,
                    schema,
                    ref counter,
                    indent + "    ");
                Line(builder, indent + "}");
                return;
            case RefType reference:
                var named = FindType(schema, reference.Name);
                if (named is RecordType)
                {
                    var error = $"error{counter++}";
                    Line(builder, $"{indent}var {error} = ContractValidator.Validate{reference.Name}({target});");
                    Line(builder, $"{indent}if ({error} is not null)");
                    Line(builder, indent + "{");
                    Line(builder, $"{indent}    return {path} + \": \" + {error};");
                    Line(builder, indent + "}");
                }

                return;
            default:
                throw new ContractSchemaException("unsupported type expression");
        }
    }

    private static string FormatLong(long value) =>
        value.ToString(CultureInfo.InvariantCulture) + "L";

    private static string CSharpType(TypeExpr type, ContractSchema schema) => type switch
    {
        BoolType => "bool",
        IntType => "long",
        StringType => "string",
        BytesType => "byte[]",
        ListType list => $"global::System.Collections.Generic.IReadOnlyList<{CSharpType(list.Items, schema)}>",
        OptionalType optional => CSharpType(optional.Value, schema) + "?",
        RefType reference => reference.Name,
        _ => throw new ContractSchemaException("unsupported type expression"),
    };

    private static bool NeedsInitializer(TypeExpr type, ContractSchema schema) => type switch
    {
        BoolType or IntType => false,
        StringType or BytesType or ListType => true,
        OptionalType => false,
        RefType reference => FindType(schema, reference.Name) is RecordType,
        _ => throw new ContractSchemaException("unsupported type expression"),
    };

    private static NamedType FindType(ContractSchema schema, string name) =>
        schema.Types.FirstOrDefault(type => NameOf(type) == name)
        ?? throw new ContractSchemaException($"unknown type reference '{name}'");

    private static string NameOf(NamedType type) => type switch
    {
        RecordType record => record.Name,
        EnumType enumType => enumType.Name,
        _ => throw new ContractSchemaException("unsupported named type"),
    };

    internal static string OperationClassName(string operationId)
    {
        if (!ContractIdentifiers.TryParseOperationId(operationId, out var operationName))
            throw new ContractSchemaException($"noncanonical operation id '{operationId}'");
        return ContractIdentifiers.ToPascal(operationName);
    }

    internal static string GeneratedNamespace(ContractSchema schema)
    {
        var builder = new StringBuilder("Re.Generated");
        foreach (var segment in schema.Id.Split('.', StringSplitOptions.RemoveEmptyEntries))
            builder.Append('.').Append(ContractIdentifiers.ToPascal(segment));
        return builder.ToString();
    }

    private static void WriteHeader(StringBuilder builder, ContractSchema schema, string digest)
    {
        Line(builder, "// <auto-generated />");
        Line(builder, "// Generated by Re.ContractGen. Do not edit.");
        Line(builder, $"// schema.id: {schema.Id}");
        Line(builder, $"// schema.version: {schema.SchemaVersion}");
        Line(builder, $"// schema.digest: sha256:{digest}");
        Line(builder, "#nullable enable");
        Line(builder, "#pragma warning disable CS1591");
    }

    private static void Line(StringBuilder builder, string text) => builder.Append(text).Append('\n');
}
