using System.Globalization;
using System.Text;
using Re.Abi;

namespace Re.ContractGen;

/// <summary>Renders the v2 typed extension-point handlers and clients over
/// <see cref="IExtensionContractRuntime"/>. The output is deterministic and bounded by the same
/// request/reply limits and stable error codes the host broker enforces.</summary>
internal static class ExtensionPointContractGenerator
{
    internal const string FileName = "ContractExtensionPoints.g.cs";
    internal const string PointsClassName = "ContractExtensionPoints";
    internal const string ExceptionClassName = "ContractExtensionException";

    internal static GeneratedFile Render(ContractSchema schema, string digest)
    {
        if (schema.ExtensionPoints.Count == 0)
            throw new ContractSchemaException("schema has no extensionPoints section");
        var operations = schema.Operations.ToDictionary(operation => operation.Id, StringComparer.Ordinal);
        var builder = new StringBuilder();
        WriteHeader(builder, schema, digest);
        Line(builder, "using System;");
        Line(builder, "using System.Text.Json;");
        Line(builder, "using System.Threading;");
        Line(builder, "using System.Threading.Tasks;");
        Line(builder, "using Re.Abi;");
        Line(builder, string.Empty);
        Line(builder, $"namespace {ContractCodeGenerator.GeneratedNamespace(schema)};");
        Line(builder, string.Empty);
        Line(builder, $"internal static class {PointsClassName}");
        Line(builder, "{");
        Line(builder, "    internal static string BoundError(string? message)");
        Line(builder, "    {");
        Line(builder, "        if (string.IsNullOrEmpty(message))");
        Line(builder, "            return \"The extension operation failed.\";");
        Line(builder, "        return message.Length <= 512 ? message : message[..512];");
        Line(builder, "    }");
        foreach (var point in schema.ExtensionPoints)
        {
            Line(builder, string.Empty);
            RenderPoint(builder, point, operations);
        }

        Line(builder, "}");
        Line(builder, string.Empty);
        RenderException(builder);
        return new GeneratedFile(FileName, builder.ToString());
    }

    private static void RenderPoint(
        StringBuilder builder,
        ExtensionPointSpec point,
        IReadOnlyDictionary<string, Operation> operations)
    {
        var className = "Point" + ContractIdentifiers.ToIdentifier(point.Point);
        Line(builder, $"    internal static class {className}");
        Line(builder, "    {");
        Line(builder, $"        public const string Point = \"{Escape(point.Point)}\";");
        Line(builder, $"        public const string Contract = \"{Escape(point.Contract)}\";");
        Line(builder, $"        public const int Version = {point.Version.ToString(CultureInfo.InvariantCulture)};");
        if (point.Digest is null)
            Line(builder, "        public static readonly string? Digest = null;");
        else
            Line(builder, $"        public static readonly string? Digest = \"{Escape(point.Digest)}\";");
        foreach (var binding in point.Operations)
        {
            Line(builder, string.Empty);
            var operationClass = OperationClassName(binding.Name);
            Line(builder, $"        internal static class {operationClass}");
            Line(builder, "        {");
            Line(builder, $"            public const string Name = \"{Escape(binding.Name)}\";");
            Line(builder, $"            public const string SchemaOperationId = \"{Escape(binding.OperationId)}\";");
            Line(builder, "        }");
        }

        Line(builder, string.Empty);
        Line(builder, "        public static ExtensionPointContractDeclaration CreateDeclaration()");
        Line(builder, "        {");
        Line(builder, "            return new ExtensionPointContractDeclaration(");
        Line(builder, "                new ExtensionPointContract(");
        Line(builder, "                    new ExtensionPointId(Point),");
        Line(builder, "                    Contract,");
        Line(builder, "                    Version,");
        Line(builder, "                    Digest),");
        Line(builder, "                new[]");
        Line(builder, "                {");
        foreach (var binding in point.Operations)
            Line(builder, $"                    {OperationClassName(binding.Name)}.Name,");
        Line(builder, "                });");
        Line(builder, "        }");

        Line(builder, string.Empty);
        RenderHandler(builder, point, operations);

        Line(builder, string.Empty);
        RenderClient(builder, point, operations);

        Line(builder, "    }");
    }

    private static void RenderHandler(
        StringBuilder builder,
        ExtensionPointSpec point,
        IReadOnlyDictionary<string, Operation> operations)
    {
        Line(builder, "        internal sealed class Handler");
        Line(builder, "        {");
        Line(builder, "            private readonly IContractHandler _handler;");
        Line(builder, string.Empty);
        Line(builder, "            public Handler(IContractHandler handler)");
        Line(builder, "            {");
        Line(builder, "                ArgumentNullException.ThrowIfNull(handler);");
        Line(builder, "                _handler = handler;");
        Line(builder, "            }");
        Line(builder, string.Empty);
        Line(builder, "            public ExtensionOperationHandler CreateHandler() => HandleAsync;");
        Line(builder, string.Empty);
        Line(builder, "            public async ValueTask<ExtensionOperationReply> HandleAsync(");
        Line(builder, "                string operation,");
        Line(builder, "                ReadOnlyMemory<byte> request,");
        Line(builder, "                CancellationToken cancellationToken)");
        Line(builder, "            {");
        Line(builder, "                switch (operation)");
        Line(builder, "                {");
        foreach (var binding in point.Operations)
        {
            Line(builder, $"                    case {OperationClassName(binding.Name)}.Name:");
            Line(builder, $"                        return await {DispatchMethodName(binding.Name)}(");
            Line(builder, "                            request, cancellationToken).ConfigureAwait(false);");
        }

        Line(builder, "                    default:");
        Line(builder, "                        return ExtensionOperationReply.Failure(");
        Line(builder, "                            \"extension.operation-unknown\",");
        Line(builder, $"                            \"Extension point '{Escape(point.Point)}' does not declare this operation.\");");
        Line(builder, "                }");
        Line(builder, "            }");
        foreach (var binding in point.Operations)
        {
            if (!operations.TryGetValue(binding.OperationId, out var operation))
            {
                throw new ContractSchemaException(
                    $"extension point '{point.Point}' maps operation '{binding.Name}' to unknown "
                    + $"schema operation '{binding.OperationId}'");
            }

            Line(builder, string.Empty);
            RenderDispatchMethod(builder, binding, operation);
        }

        Line(builder, "        }");
    }

    private static void RenderDispatchMethod(
        StringBuilder builder,
        ExtensionPointOperation binding,
        Operation operation)
    {
        var inputLimit = Math.Min(operation.Limits.MaxInputBytes, ExtensionContractRules.MaxRequestBytes);
        var outputLimit = Math.Min(operation.Limits.MaxOutputBytes, ExtensionContractRules.MaxReplyBytes);
        var schemaOperationClass = ContractCodeGenerator.OperationClassName(operation.Id);
        Line(builder, $"            private async ValueTask<ExtensionOperationReply> {DispatchMethodName(binding.Name)}(");
        Line(builder, "                ReadOnlyMemory<byte> request,");
        Line(builder, "                CancellationToken cancellationToken)");
        Line(builder, "            {");
        Line(builder, $"                if (request.Length > {inputLimit.ToString(CultureInfo.InvariantCulture)})");
        Line(builder, "                {");
        Line(builder, "                    return ExtensionOperationReply.Failure(");
        Line(builder, "                        \"extension.request-too-large\",");
        Line(builder, "                        \"The operation request exceeds the schema input bound.\");");
        Line(builder, "                }");
        Line(builder, string.Empty);
        Line(builder, $"                {operation.Input}? input;");
        Line(builder, "                try");
        Line(builder, "                {");
        Line(builder, $"                    input = JsonSerializer.Deserialize<{operation.Input}>(");
        Line(builder, "                        request.Span,");
        Line(builder, $"                        ContractJsonContext.Default.{operation.Input});");
        Line(builder, "                }");
        Line(builder, "                catch (JsonException)");
        Line(builder, "                {");
        Line(builder, "                    return ExtensionOperationReply.Failure(");
        Line(builder, "                        \"extension.request-invalid\",");
        Line(builder, "                        \"The operation request is not valid JSON.\");");
        Line(builder, "                }");
        Line(builder, "                if (input is null)");
        Line(builder, "                {");
        Line(builder, "                    return ExtensionOperationReply.Failure(");
        Line(builder, "                        \"extension.request-invalid\",");
        Line(builder, "                        \"The operation request is null.\");");
        Line(builder, "                }");
        Line(builder, $"                var inputError = ContractValidator.Validate{operation.Input}(input);");
        Line(builder, "                if (inputError is not null)");
        Line(builder, "                {");
        Line(builder, "                    return ExtensionOperationReply.Failure(");
        Line(builder, "                        \"extension.request-invalid\",");
        Line(builder, $"                        {PointsClassName}.BoundError(\"The operation request is invalid: \" + inputError));");
        Line(builder, "                }");
        Line(builder, string.Empty);
        Line(builder, $"                var output = await _handler.{schemaOperationClass}Async(input, cancellationToken)");
        Line(builder, "                    .ConfigureAwait(false);");
        Line(builder, $"                var outputError = ContractValidator.Validate{operation.Output}(output);");
        Line(builder, "                if (outputError is not null)");
        Line(builder, "                {");
        Line(builder, "                    return ExtensionOperationReply.Failure(");
        Line(builder, "                        \"extension.reply-invalid\",");
        Line(builder, $"                        {PointsClassName}.BoundError(\"The operation output is invalid: \" + outputError));");
        Line(builder, "                }");
        Line(builder, "                byte[] outputBytes;");
        Line(builder, "                try");
        Line(builder, "                {");
        Line(builder, $"                    outputBytes = JsonSerializer.SerializeToUtf8Bytes<{operation.Output}>(");
        Line(builder, "                        output,");
        Line(builder, $"                        ContractJsonContext.Default.{operation.Output});");
        Line(builder, "                }");
        Line(builder, "                catch (JsonException)");
        Line(builder, "                {");
        Line(builder, "                    return ExtensionOperationReply.Failure(");
        Line(builder, "                        \"extension.reply-invalid\",");
        Line(builder, "                        \"The operation output cannot be serialized.\");");
        Line(builder, "                }");
        Line(builder, "                catch (NotSupportedException)");
        Line(builder, "                {");
        Line(builder, "                    return ExtensionOperationReply.Failure(");
        Line(builder, "                        \"extension.reply-invalid\",");
        Line(builder, "                        \"The operation output cannot be serialized.\");");
        Line(builder, "                }");
        Line(builder, $"                if (outputBytes.Length > {outputLimit.ToString(CultureInfo.InvariantCulture)})");
        Line(builder, "                {");
        Line(builder, "                    return ExtensionOperationReply.Failure(");
        Line(builder, "                        \"extension.reply-too-large\",");
        Line(builder, "                        \"The operation reply exceeds the schema output bound.\");");
        Line(builder, "                }");
        Line(builder, string.Empty);
        Line(builder, "                return ExtensionOperationReply.Success(outputBytes);");
        Line(builder, "            }");
    }

    private static void RenderClient(
        StringBuilder builder,
        ExtensionPointSpec point,
        IReadOnlyDictionary<string, Operation> operations)
    {
        Line(builder, "        internal sealed class Client");
        Line(builder, "        {");
        Line(builder, "            private readonly IExtensionContractRuntime _runtime;");
        Line(builder, string.Empty);
        Line(builder, "            public Client(IExtensionContractRuntime runtime)");
        Line(builder, "            {");
        Line(builder, "                ArgumentNullException.ThrowIfNull(runtime);");
        Line(builder, "                _runtime = runtime;");
        Line(builder, "            }");
        foreach (var binding in point.Operations)
        {
            if (!operations.TryGetValue(binding.OperationId, out var operation))
            {
                throw new ContractSchemaException(
                    $"extension point '{point.Point}' maps operation '{binding.Name}' to unknown "
                    + $"schema operation '{binding.OperationId}'");
            }

            Line(builder, string.Empty);
            RenderClientMethod(builder, binding, operation);
        }

        Line(builder, "        }");
    }

    private static void RenderClientMethod(
        StringBuilder builder,
        ExtensionPointOperation binding,
        Operation operation)
    {
        var inputLimit = Math.Min(operation.Limits.MaxInputBytes, ExtensionContractRules.MaxRequestBytes);
        var outputLimit = Math.Min(operation.Limits.MaxOutputBytes, ExtensionContractRules.MaxReplyBytes);
        Line(builder, $"            public async ValueTask<{operation.Output}> {ClientMethodName(binding.Name)}(");
        Line(builder, "                string contributionId,");
        Line(builder, $"                {operation.Input} input,");
        Line(builder, "                CancellationToken cancellationToken = default)");
        Line(builder, "            {");
        Line(builder, "                ArgumentNullException.ThrowIfNull(contributionId);");
        Line(builder, "                ArgumentNullException.ThrowIfNull(input);");
        Line(builder, $"                var inputError = ContractValidator.Validate{operation.Input}(input);");
        Line(builder, "                if (inputError is not null)");
        Line(builder, "                {");
        Line(builder, "                    throw new ContractExtensionException(");
        Line(builder, "                        \"extension.request-invalid\",");
        Line(builder, "                        \"The operation input is invalid: \" + inputError);");
        Line(builder, "                }");
        Line(builder, "                byte[] inputBytes;");
        Line(builder, "                try");
        Line(builder, "                {");
        Line(builder, $"                    inputBytes = JsonSerializer.SerializeToUtf8Bytes<{operation.Input}>(");
        Line(builder, "                        input,");
        Line(builder, $"                        ContractJsonContext.Default.{operation.Input});");
        Line(builder, "                }");
        Line(builder, "                catch (Exception exception) when (exception is JsonException or NotSupportedException)");
        Line(builder, "                {");
        Line(builder, "                    throw new ContractExtensionException(");
        Line(builder, "                        \"extension.request-invalid\",");
        Line(builder, "                        \"The operation input cannot be serialized.\",");
        Line(builder, "                        exception);");
        Line(builder, "                }");
        Line(builder, $"                if (inputBytes.Length > {inputLimit.ToString(CultureInfo.InvariantCulture)})");
        Line(builder, "                {");
        Line(builder, "                    throw new ContractExtensionException(");
        Line(builder, "                        \"extension.request-too-large\",");
        Line(builder, "                        \"The operation input exceeds the schema input bound.\");");
        Line(builder, "                }");
        Line(builder, string.Empty);
        Line(builder, "                var reply = await _runtime.InvokeAsync(");
        Line(builder, "                    new ExtensionPointId(Point),");
        Line(builder, "                    contributionId,");
        Line(builder, $"                    {OperationClassName(binding.Name)}.Name,");
        Line(builder, "                    inputBytes,");
        Line(builder, "                    cancellationToken).ConfigureAwait(false);");
        Line(builder, "                if (reply is null)");
        Line(builder, "                {");
        Line(builder, "                    throw new ContractExtensionException(");
        Line(builder, "                        \"extension.reply-invalid\",");
        Line(builder, "                        \"The runtime returned no operation reply.\");");
        Line(builder, "                }");
        Line(builder, "                if (!reply.Ok)");
        Line(builder, "                {");
        Line(builder, "                    var errorCode = ExtensionContractRules.IsValidName(reply.ErrorCode)");
        Line(builder, "                        ? reply.ErrorCode!");
        Line(builder, "                        : \"extension.handler-failed\";");
        Line(builder, "                    throw new ContractExtensionException(errorCode, reply.ErrorMessage);");
        Line(builder, "                }");
        Line(builder, $"                if (reply.Value.Length > {outputLimit.ToString(CultureInfo.InvariantCulture)})");
        Line(builder, "                {");
        Line(builder, "                    throw new ContractExtensionException(");
        Line(builder, "                        \"extension.reply-too-large\",");
        Line(builder, "                        \"The operation reply exceeds the schema output bound.\");");
        Line(builder, "                }");
        Line(builder, $"                {operation.Output}? output;");
        Line(builder, "                try");
        Line(builder, "                {");
        Line(builder, $"                    output = JsonSerializer.Deserialize<{operation.Output}>(");
        Line(builder, "                        reply.Value.Span,");
        Line(builder, $"                        ContractJsonContext.Default.{operation.Output});");
        Line(builder, "                }");
        Line(builder, "                catch (JsonException exception)");
        Line(builder, "                {");
        Line(builder, "                    throw new ContractExtensionException(");
        Line(builder, "                        \"extension.reply-invalid\",");
        Line(builder, "                        \"The operation reply is not valid JSON.\",");
        Line(builder, "                        exception);");
        Line(builder, "                }");
        Line(builder, "                if (output is null)");
        Line(builder, "                {");
        Line(builder, "                    throw new ContractExtensionException(");
        Line(builder, "                        \"extension.reply-invalid\",");
        Line(builder, "                        \"The operation reply is null.\");");
        Line(builder, "                }");
        Line(builder, $"                var outputError = ContractValidator.Validate{operation.Output}(output);");
        Line(builder, "                if (outputError is not null)");
        Line(builder, "                {");
        Line(builder, "                    throw new ContractExtensionException(");
        Line(builder, "                        \"extension.reply-invalid\",");
        Line(builder, "                        \"The operation output is invalid: \" + outputError);");
        Line(builder, "                }");
        Line(builder, "                return output;");
        Line(builder, "            }");
    }

    private static void RenderException(StringBuilder builder)
    {
        Line(builder, $"internal sealed class {ExceptionClassName} : Exception");
        Line(builder, "{");
        Line(builder, "    public string ErrorCode { get; }");
        Line(builder, string.Empty);
        Line(builder, $"    public {ExceptionClassName}(string errorCode, string? message)");
        Line(builder, "        : base(Bound(message))");
        Line(builder, "    {");
        Line(builder, "        ErrorCode = ExtensionContractRules.IsValidName(errorCode)");
        Line(builder, "            ? errorCode");
        Line(builder, "            : \"extension.handler-failed\";");
        Line(builder, "    }");
        Line(builder, string.Empty);
        Line(builder, $"    public {ExceptionClassName}(string errorCode, string? message, Exception innerException)");
        Line(builder, "        : base(Bound(message), innerException)");
        Line(builder, "    {");
        Line(builder, "        ErrorCode = ExtensionContractRules.IsValidName(errorCode)");
        Line(builder, "            ? errorCode");
        Line(builder, "            : \"extension.handler-failed\";");
        Line(builder, "    }");
        Line(builder, string.Empty);
        Line(builder, "    private static string Bound(string? message)");
        Line(builder, "    {");
        Line(builder, "        if (string.IsNullOrEmpty(message))");
        Line(builder, "            return \"The extension operation failed.\";");
        Line(builder, "        return message.Length <= 512 ? message : message[..512];");
        Line(builder, "    }");
        Line(builder, "}");
    }

    private static string OperationClassName(string name) =>
        "Operation" + ContractIdentifiers.ToIdentifier(name);

    private static string DispatchMethodName(string name) =>
        "Dispatch" + ContractIdentifiers.ToIdentifier(name) + "Async";

    private static string ClientMethodName(string name) =>
        "Invoke" + ContractIdentifiers.ToIdentifier(name) + "Async";

    private static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);

    private static void WriteHeader(StringBuilder builder, ContractSchema schema, string digest)
    {
        Line(builder, "// <auto-generated />");
        Line(builder, "// Generated by Re.ContractGen. Do not edit.");
        Line(builder, $"// schema.id: {schema.Id}");
        Line(builder, "// schema.version: " + schema.SchemaVersion.ToString(CultureInfo.InvariantCulture));
        Line(builder, $"// schema.digest: sha256:{digest}");
        Line(builder, "#nullable enable");
        Line(builder, "#pragma warning disable CS1591");
    }

    private static void Line(StringBuilder builder, string text) => builder.Append(text).Append('\n');
}
