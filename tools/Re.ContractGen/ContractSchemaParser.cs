using System.Text.Json;
using Re.Abi;

namespace Re.ContractGen;

internal static class ContractSchemaParser
{
    private static readonly string[] SchemaFields =
        ["schemaVersion", "id", "types", "operations", "descriptor", "extensionPoints"];
    private static readonly string[] NamedTypeFields = ["kind", "name", "fields", "values"];
    private static readonly string[] RecordFieldFields = ["name", "type"];
    private static readonly string[] OperationFields = ["id", "input", "output", "effect", "access", "limits"];
    private static readonly string[] LimitFields = ["maxInputBytes", "maxOutputBytes", "maxCalls"];
    private static readonly string[] ExtensionPointFields =
        ["point", "contract", "version", "digest", "operations"];
    private static readonly string[] GeneratedExtensionTypeNames =
        [ExtensionPointContractGenerator.PointsClassName, ExtensionPointContractGenerator.ExceptionClassName];
    private static readonly string[] TypeExprFields =
    [
        "kind",
        "name",
        "min",
        "max",
        "minLength",
        "maxLength",
        "minBytes",
        "maxBytes",
        "items",
        "minItems",
        "maxItems",
        "value",
    ];

    internal static ContractSchema Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ContractSchemaException("schema path must not be empty");
        if (path.Length > 1024)
            throw new ContractSchemaException("schema path exceeds 1024 characters");
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ContractSchemaException($"invalid schema path '{path}': {exception.Message}");
        }

        if (!File.Exists(fullPath))
            throw new ContractSchemaException($"schema file not found: {fullPath}");

        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > ContractSchema.MaxSchemaBytes)
                throw new ContractSchemaException(
                    $"{fullPath}: schema exceeds {ContractSchema.MaxSchemaBytes} bytes");
            using var memory = new MemoryStream();
            var chunk = new byte[8192];
            while (true)
            {
                var read = stream.Read(chunk, 0, chunk.Length);
                if (read == 0)
                    break;
                if (memory.Length + read > ContractSchema.MaxSchemaBytes)
                    throw new ContractSchemaException(
                        $"{fullPath}: schema exceeds {ContractSchema.MaxSchemaBytes} bytes");
                memory.Write(chunk, 0, read);
            }

            return Parse(memory.ToArray(), fullPath);
        }
        catch (ContractSchemaException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ContractSchemaException($"{fullPath}: cannot read schema: {exception.Message}");
        }
    }

    internal static ContractSchema Parse(ReadOnlyMemory<byte> utf8, string source = "schema")
    {
        if (utf8.Length > ContractSchema.MaxSchemaBytes)
            throw new ContractSchemaException($"{source}: schema exceeds {ContractSchema.MaxSchemaBytes} bytes");
        if (utf8.IsEmpty)
            throw new ContractSchemaException($"{source}: schema is empty");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 64,
            });
        }
        catch (JsonException exception)
        {
            throw new ContractSchemaException($"{source}: invalid JSON: {exception.Message}");
        }

        using (document)
        {
            try
            {
                return ParseRoot(document.RootElement);
            }
            catch (ContractSchemaException exception)
            {
                throw new ContractSchemaException($"{source}: {exception.Message}", exception);
            }
        }
    }

    private static ContractSchema ParseRoot(JsonElement rootElement)
    {
        var root = ReadObject(rootElement, "schema", SchemaFields);
        var version = Int32Value(
            Required(root, "schema", "schemaVersion"),
            "schema.schemaVersion",
            int.MinValue,
            int.MaxValue,
            "schemaVersion");
        if (version < ContractSchema.CurrentSchemaVersion
            || version > ContractSchema.MaxSupportedSchemaVersion)
            throw Error(
                "schema.schemaVersion",
                $"unsupported schemaVersion {version}; expected {ContractSchema.CurrentSchemaVersion} "
                + $"or {ContractSchema.ExtensionPointSchemaVersion}");
        if (version == ContractSchema.CurrentSchemaVersion && root.ContainsKey("extensionPoints"))
            throw Error("schema", "unknown field 'extensionPoints'");
        var id = StringValue(Required(root, "schema", "id"), "schema.id", ContractSchema.MaxSchemaIdLength);
        if (!ContractIdentifiers.IsSchemaId(id))
            throw Error("schema.id", $"noncanonical schema id '{id}'");

        var typesElement = Required(root, "schema", "types");
        var types = ParseNamedTypes(typesElement);

        var operationsElement = Required(root, "schema", "operations");
        var operations = ParseOperations(operationsElement);
        var extensionPoints = root.TryGetValue("extensionPoints", out var extensionPointsElement)
            ? ParseExtensionPoints(extensionPointsElement, operations, types)
            : [];
        var descriptor = root.TryGetValue("descriptor", out var descriptorElement)
            ? ContractDescriptorParser.Parse(descriptorElement, operations)
            : null;

        var byName = new Dictionary<string, NamedType>(StringComparer.Ordinal);
        foreach (var type in types)
            byName.Add(NameOf(type), type);

        ValidateReferences(types, byName);
        ValidateCycles(types, byName);
        ValidateOperations(operations, byName);

        var orderedTypes = types
            .Select(type => type switch
            {
                RecordType record => (NamedType)new RecordType(
                    record.Name,
                    record.Fields.OrderBy(field => field.Name, StringComparer.Ordinal).ToArray()),
                EnumType enumType => new EnumType(
                    enumType.Name,
                    enumType.Values.OrderBy(value => value, StringComparer.Ordinal).ToArray()),
                _ => throw new ContractSchemaException("unsupported named type"),
            })
            .OrderBy(NameOf, StringComparer.Ordinal)
            .ToArray();
        var orderedOperations = operations
            .OrderBy(operation => operation.Id, StringComparer.Ordinal)
            .ToArray();
        return new ContractSchema(version, id, orderedTypes, orderedOperations)
        {
            Descriptor = descriptor,
            ExtensionPoints = extensionPoints,
        };
    }

    private static List<ExtensionPointSpec> ParseExtensionPoints(
        JsonElement element,
        IReadOnlyList<Operation> operations,
        IReadOnlyList<NamedType> types)
    {
        const string basePath = "schema.extensionPoints";
        if (element.ValueKind != JsonValueKind.Array)
            throw Error(basePath, "expected an array");
        var count = element.GetArrayLength();
        if (count > ContractSchema.MaxExtensionPoints)
            throw Error(
                basePath,
                $"too many extension points ({count} > {ContractSchema.MaxExtensionPoints})");
        var operationIds = operations.Select(operation => operation.Id)
            .ToHashSet(StringComparer.Ordinal);
        var typeNames = types.Select(NameOf).ToHashSet(StringComparer.Ordinal);
        var points = new List<ExtensionPointSpec>(count);
        var seenPoints = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            var path = $"{basePath}[{index}]";
            var properties = ReadObject(item, path, ExtensionPointFields);
            var point = StringValue(
                Required(properties, path, "point"),
                path + ".point",
                ContractSchema.MaxExtensionPointIdLength);
            if (!ExtensionContractRules.IsValidPointId(new ExtensionPointId(point)))
                throw Error(path + ".point", $"extension point id '{point}' is not a bounded stable id");
            if (!seenPoints.Add(point))
                throw Error(path + ".point", $"duplicate extension point '{point}'");
            var contract = StringValue(
                Required(properties, path, "contract"),
                path + ".contract",
                ContractSchema.MaxExtensionPointNameLength);
            if (!ExtensionContractRules.IsValidName(contract))
                throw Error(path + ".contract", $"contract id '{contract}' is not a bounded stable name");
            var contractVersion = Int32Value(
                Required(properties, path, "version"),
                path + ".version",
                1,
                int.MaxValue,
                "version");
            string? digest = null;
            if (properties.TryGetValue("digest", out var digestElement)
                && digestElement.ValueKind != JsonValueKind.Null)
            {
                digest = StringValue(
                    digestElement,
                    path + ".digest",
                    ContractSchema.MaxExtensionPointNameLength);
                if (!ExtensionContractRules.IsValidDigest(digest))
                    throw Error(path + ".digest", "digest is not a bounded token");
            }
            var pointOperations = ParseExtensionPointOperations(
                Required(properties, path, "operations"),
                path + ".operations",
                operationIds);
            points.Add(new ExtensionPointSpec(point, contract, contractVersion, digest, pointOperations));
            index++;
        }

        if (points.Count > 0)
        {
            foreach (var generatedName in GeneratedExtensionTypeNames)
            {
                if (typeNames.Contains(generatedName))
                {
                    throw Error(
                        basePath,
                        $"generated type '{generatedName}' collides with schema type '{generatedName}'");
                }
            }
        }

        var generatedPoints = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var point in points)
        {
            var generatedName = "Point" + ContractIdentifiers.ToIdentifier(point.Point);
            if (generatedPoints.TryGetValue(generatedName, out var existing))
            {
                throw Error(
                    basePath,
                    $"extension points '{existing}' and '{point.Point}' collide as generated "
                    + $"identifier '{generatedName}'");
            }
            generatedPoints.Add(generatedName, point.Point);
        }

        return points
            .OrderBy(point => point.Point, StringComparer.Ordinal)
            .Select(point => point with
            {
                Operations = point.Operations
                    .OrderBy(operation => operation.Name, StringComparer.Ordinal)
                    .ToArray(),
            })
            .ToList();
    }

    private static List<ExtensionPointOperation> ParseExtensionPointOperations(
        JsonElement element,
        string path,
        IReadOnlySet<string> operationIds)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw Error(path, "expected an object");
        var bindings = new List<ExtensionPointOperation>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var generatedNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (bindings.Count >= ContractSchema.MaxExtensionPointOperations)
            {
                throw Error(
                    path,
                    $"too many operations (> {ContractSchema.MaxExtensionPointOperations})");
            }
            if (property.Name.Length > ContractSchema.MaxExtensionPointNameLength)
            {
                throw Error(
                    path,
                    $"operation name exceeds {ContractSchema.MaxExtensionPointNameLength} characters");
            }
            if (!ExtensionContractRules.IsValidName(property.Name))
                throw Error(path, $"invalid operation name '{property.Name}'");
            if (!names.Add(property.Name))
                throw Error(path, $"duplicate operation name '{property.Name}'");
            var operationPath = path + "." + property.Name;
            var operationId = StringValue(
                property.Value,
                operationPath,
                ContractSchema.MaxOperationIdLength);
            if (!operationIds.Contains(operationId))
                throw Error(operationPath, $"operation '{operationId}' is not declared by this schema");
            var generatedName = "Operation" + ContractIdentifiers.ToIdentifier(property.Name);
            if (generatedNames.TryGetValue(generatedName, out var existing))
            {
                throw Error(
                    path,
                    $"operations '{existing}' and '{property.Name}' collide as generated "
                    + $"identifier '{generatedName}'");
            }
            generatedNames.Add(generatedName, property.Name);
            bindings.Add(new ExtensionPointOperation(property.Name, operationId));
        }

        if (bindings.Count == 0)
            throw Error(path, "must declare at least one operation");
        return bindings;
    }

    private static List<NamedType> ParseNamedTypes(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
            throw Error("schema.types", "expected an array");
        var count = element.GetArrayLength();
        if (count > ContractSchema.MaxTypes)
            throw Error("schema.types", $"too many types ({count} > {ContractSchema.MaxTypes})");
        var types = new List<NamedType>(count);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            var path = $"schema.types[{index}]";
            var type = ParseNamedType(item, path);
            var name = NameOf(type);
            if (!names.Add(name))
                throw Error(path + ".name", $"duplicate type name '{name}'");
            types.Add(type);
            index++;
        }

        return types;
    }

    private static NamedType ParseNamedType(JsonElement element, string path)
    {
        var properties = ReadObject(element, path, NamedTypeFields);
        var kind = StringValue(Required(properties, path, "kind"), path + ".kind", 16);
        switch (kind)
        {
            case "record":
            {
                RequireOnly(properties, path, "kind", "name", "fields");
                var name = ParseTypeName(Required(properties, path, "name"), path + ".name");
                var fieldsElement = Required(properties, path, "fields");
                if (fieldsElement.ValueKind != JsonValueKind.Array)
                    throw Error(path + ".fields", "expected an array");
                var fieldCount = fieldsElement.GetArrayLength();
                if (fieldCount > ContractSchema.MaxFieldsPerRecord)
                    throw Error(
                        path + ".fields",
                        $"too many fields ({fieldCount} > {ContractSchema.MaxFieldsPerRecord})");
                var fields = new List<RecordField>(fieldCount);
                var fieldNames = new HashSet<string>(StringComparer.Ordinal);
                var fieldIndex = 0;
                foreach (var fieldElement in fieldsElement.EnumerateArray())
                {
                    var fieldPath = $"{path}.fields[{fieldIndex}]";
                    var fieldProperties = ReadObject(fieldElement, fieldPath, RecordFieldFields);
                    var fieldName = StringValue(
                        Required(fieldProperties, fieldPath, "name"),
                        fieldPath + ".name",
                        ContractSchema.MaxFieldNameLength);
                    if (!ContractIdentifiers.IsFieldName(fieldName))
                        throw Error(fieldPath + ".name", $"noncanonical or reserved field name '{fieldName}'");
                    if (!fieldNames.Add(fieldName))
                        throw Error(fieldPath + ".name", $"duplicate field name '{fieldName}'");
                    var fieldType = ParseType(
                        Required(fieldProperties, fieldPath, "type"),
                        fieldPath + ".type");
                    fields.Add(new RecordField(fieldName, fieldType));
                    fieldIndex++;
                }

                return new RecordType(name, fields);
            }
            case "enum":
            {
                RequireOnly(properties, path, "kind", "name", "values");
                var name = ParseTypeName(Required(properties, path, "name"), path + ".name");
                var valuesElement = Required(properties, path, "values");
                if (valuesElement.ValueKind != JsonValueKind.Array)
                    throw Error(path + ".values", "expected an array");
                var valueCount = valuesElement.GetArrayLength();
                if (valueCount == 0)
                    throw Error(path + ".values", "enum must declare at least one value");
                if (valueCount > ContractSchema.MaxEnumValues)
                    throw Error(
                        path + ".values",
                        $"too many enum values ({valueCount} > {ContractSchema.MaxEnumValues})");
                var values = new List<string>(valueCount);
                var seenValues = new HashSet<string>(StringComparer.Ordinal);
                var generatedNames = new HashSet<string>(StringComparer.Ordinal);
                var valueIndex = 0;
                foreach (var valueElement in valuesElement.EnumerateArray())
                {
                    var valuePath = $"{path}.values[{valueIndex}]";
                    var value = StringValue(valueElement, valuePath, ContractSchema.MaxEnumValueLength);
                    if (!ContractIdentifiers.IsEnumValue(value))
                        throw Error(valuePath, $"noncanonical enum value '{value}'");
                    if (!seenValues.Add(value))
                        throw Error(valuePath, $"duplicate enum value '{value}'");
                    var memberName = ContractIdentifiers.ToPascal(value);
                    if (!generatedNames.Add(memberName))
                        throw Error(
                            valuePath,
                            $"enum value '{value}' collides as generated identifier '{memberName}'");
                    values.Add(value);
                    valueIndex++;
                }

                return new EnumType(name, values);
            }
            default:
                throw Error(path + ".kind", $"unsupported named type kind '{kind}'");
        }
    }

    private static TypeExpr ParseType(JsonElement element, string path)
    {
        var properties = ReadObject(element, path, TypeExprFields);
        var kind = StringValue(Required(properties, path, "kind"), path + ".kind", 16);
        switch (kind)
        {
            case "bool":
                RequireOnly(properties, path, "kind");
                return new BoolType();
            case "int":
            {
                RequireOnly(properties, path, "kind", "min", "max");
                var min = Int64Value(
                    Required(properties, path, "min"),
                    path + ".min",
                    ContractSchema.MinInt,
                    ContractSchema.MaxInt,
                    "min");
                var max = Int64Value(
                    Required(properties, path, "max"),
                    path + ".max",
                    ContractSchema.MinInt,
                    ContractSchema.MaxInt,
                    "max");
                if (min > max)
                    throw Error(path, $"invalid bounds: min {min} exceeds max {max}");
                return new IntType(min, max);
            }
            case "string":
            {
                RequireOnly(properties, path, "kind", "minLength", "maxLength");
                var minLength = Int32Value(
                    Required(properties, path, "minLength"),
                    path + ".minLength",
                    0,
                    ContractSchema.MaxStringLength,
                    "minLength");
                var maxLength = Int32Value(
                    Required(properties, path, "maxLength"),
                    path + ".maxLength",
                    1,
                    ContractSchema.MaxStringLength,
                    "maxLength");
                if (minLength > maxLength)
                    throw Error(path, $"invalid bounds: minLength {minLength} exceeds maxLength {maxLength}");
                return new StringType(minLength, maxLength);
            }
            case "bytes":
            {
                RequireOnly(properties, path, "kind", "minBytes", "maxBytes");
                var minBytes = Int32Value(
                    Required(properties, path, "minBytes"),
                    path + ".minBytes",
                    0,
                    ContractSchema.MaxBytesLength,
                    "minBytes");
                var maxBytes = Int32Value(
                    Required(properties, path, "maxBytes"),
                    path + ".maxBytes",
                    1,
                    ContractSchema.MaxBytesLength,
                    "maxBytes");
                if (minBytes > maxBytes)
                    throw Error(path, $"invalid bounds: minBytes {minBytes} exceeds maxBytes {maxBytes}");
                return new BytesType(minBytes, maxBytes);
            }
            case "list":
            {
                RequireOnly(properties, path, "kind", "items", "minItems", "maxItems");
                var items = ParseType(Required(properties, path, "items"), path + ".items");
                var minItems = Int32Value(
                    Required(properties, path, "minItems"),
                    path + ".minItems",
                    0,
                    ContractSchema.MaxListItems,
                    "minItems");
                var maxItems = Int32Value(
                    Required(properties, path, "maxItems"),
                    path + ".maxItems",
                    1,
                    ContractSchema.MaxListItems,
                    "maxItems");
                if (minItems > maxItems)
                    throw Error(path, $"invalid bounds: minItems {minItems} exceeds maxItems {maxItems}");
                return new ListType(items, minItems, maxItems);
            }
            case "optional":
            {
                RequireOnly(properties, path, "kind", "value");
                var inner = ParseType(Required(properties, path, "value"), path + ".value");
                if (inner is OptionalType)
                    throw Error(path, "nested optional is not supported");
                return new OptionalType(inner);
            }
            case "ref":
            {
                RequireOnly(properties, path, "kind", "name");
                var name = StringValue(
                    Required(properties, path, "name"),
                    path + ".name",
                    ContractSchema.MaxTypeNameLength);
                if (!ContractIdentifiers.IsTypeName(name))
                    throw Error(path + ".name", $"noncanonical or reserved type reference name '{name}'");
                return new RefType(name);
            }
            default:
                throw Error(path + ".kind", $"unsupported type expression kind '{kind}'");
        }
    }

    private static List<Operation> ParseOperations(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
            throw Error("schema.operations", "expected an array");
        var count = element.GetArrayLength();
        if (count > ContractSchema.MaxOperations)
            throw Error("schema.operations", $"too many operations ({count} > {ContractSchema.MaxOperations})");
        var operations = new List<Operation>(count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var generatedNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            var path = $"schema.operations[{index}]";
            var properties = ReadObject(item, path, OperationFields);
            var id = StringValue(
                Required(properties, path, "id"),
                path + ".id",
                ContractSchema.MaxOperationIdLength);
            if (!ContractIdentifiers.TryParseOperationId(id, out var operationName))
                throw Error(path + ".id", $"noncanonical operation id '{id}'");
            if (!ids.Add(id))
                throw Error(path + ".id", $"duplicate operation id '{id}'");
            var input = ParseTypeName(Required(properties, path, "input"), path + ".input");
            var output = ParseTypeName(Required(properties, path, "output"), path + ".output");
            var effect = StringValue(
                Required(properties, path, "effect"),
                path + ".effect",
                32);
            if (Array.IndexOf(ContractSchema.Effects, effect) < 0)
                throw Error(path + ".effect", $"unsupported effect label '{effect}'");
            var access = StringValue(
                Required(properties, path, "access"),
                path + ".access",
                32);
            if (Array.IndexOf(ContractSchema.AccessLabels, access) < 0)
                throw Error(path + ".access", $"unsupported access label '{access}'");
            var limits = ParseLimits(Required(properties, path, "limits"), path + ".limits");

            var memberName = ContractIdentifiers.ToPascal(operationName);
            if (!ContractIdentifiers.IsTypeName(memberName))
                throw Error(path + ".id", $"operation id '{id}' cannot be converted to a generated identifier");
            if (generatedNames.TryGetValue(memberName, out var existing))
                throw Error(
                    path + ".id",
                    $"operation generated member name '{memberName}' collides with operation '{existing}'");
            generatedNames.Add(memberName, id);

            operations.Add(new Operation(id, input, output, effect, access, limits));
            index++;
        }

        return operations;
    }

    private static OperationLimits ParseLimits(JsonElement element, string path)
    {
        var properties = ReadObject(element, path, LimitFields);
        var maxInputBytes = Int32Value(
            Required(properties, path, "maxInputBytes"),
            path + ".maxInputBytes",
            1,
            ContractSchema.MaxPayloadBytes,
            "maxInputBytes");
        var maxOutputBytes = Int32Value(
            Required(properties, path, "maxOutputBytes"),
            path + ".maxOutputBytes",
            1,
            ContractSchema.MaxPayloadBytes,
            "maxOutputBytes");
        var maxCalls = Int32Value(
            Required(properties, path, "maxCalls"),
            path + ".maxCalls",
            1,
            ContractSchema.MaxCallsLimit,
            "maxCalls");
        return new OperationLimits(maxInputBytes, maxOutputBytes, maxCalls);
    }

    private static void ValidateReferences(
        IReadOnlyList<NamedType> types,
        IReadOnlyDictionary<string, NamedType> byName)
    {
        foreach (var type in types)
        {
            if (type is not RecordType record)
                continue;
            foreach (var field in record.Fields)
                ValidateTypeReferences(field.Type, $"schema.types.{record.Name}.fields.{field.Name}", byName);
        }
    }

    private static void ValidateTypeReferences(
        TypeExpr type,
        string path,
        IReadOnlyDictionary<string, NamedType> byName)
    {
        switch (type)
        {
            case RefType reference:
                if (!byName.ContainsKey(reference.Name))
                    throw Error(path, $"unknown type reference '{reference.Name}'");
                break;
            case ListType list:
                ValidateTypeReferences(list.Items, path + ".items", byName);
                break;
            case OptionalType optional:
                ValidateTypeReferences(optional.Value, path + ".value", byName);
                break;
            case BoolType or IntType or StringType or BytesType:
                break;
            default:
                throw Error(path, "unsupported type expression");
        }
    }

    private static void ValidateCycles(
        IReadOnlyList<NamedType> types,
        IReadOnlyDictionary<string, NamedType> byName)
    {
        var states = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new List<string>();
        foreach (var type in types)
        {
            if (states.ContainsKey(NameOf(type)))
                continue;
            Visit(type, byName, states, stack);
        }
    }

    private static void Visit(
        NamedType type,
        IReadOnlyDictionary<string, NamedType> byName,
        Dictionary<string, int> states,
        List<string> stack)
    {
        var name = NameOf(type);
        if (states.TryGetValue(name, out var state))
        {
            if (state == 1)
            {
                var start = stack.IndexOf(name);
                var cycle = start >= 0 ? stack.Skip(start).Append(name) : stack.Append(name);
                throw Error("schema.types", $"cycle detected in type references: {string.Join(" -> ", cycle)}");
            }

            return;
        }

        states[name] = 1;
        stack.Add(name);
        if (type is RecordType record)
        {
            foreach (var field in record.Fields)
            {
                foreach (var reference in CollectReferences(field.Type))
                    Visit(byName[reference.Name], byName, states, stack);
            }
        }

        stack.RemoveAt(stack.Count - 1);
        states[name] = 2;
    }

    private static IEnumerable<RefType> CollectReferences(TypeExpr type)
    {
        switch (type)
        {
            case RefType reference:
                yield return reference;
                break;
            case ListType list:
                foreach (var item in CollectReferences(list.Items))
                    yield return item;
                break;
            case OptionalType optional:
                foreach (var item in CollectReferences(optional.Value))
                    yield return item;
                break;
        }
    }

    private static void ValidateOperations(
        IReadOnlyList<Operation> operations,
        IReadOnlyDictionary<string, NamedType> byName)
    {
        foreach (var operation in operations)
        {
            ResolveOperationRecord(operation.Id, "input", operation.Input, byName);
            ResolveOperationRecord(operation.Id, "output", operation.Output, byName);
        }
    }

    private static RecordType ResolveOperationRecord(
        string operationId,
        string role,
        string typeName,
        IReadOnlyDictionary<string, NamedType> byName)
    {
        if (!byName.TryGetValue(typeName, out var type))
            throw new ContractSchemaException(
                $"operation '{operationId}' {role} references unknown type '{typeName}'");
        if (type is not RecordType record)
            throw new ContractSchemaException(
                $"operation '{operationId}' {role} must reference a record, not enum '{typeName}'");
        return record;
    }

    private static string ParseTypeName(JsonElement element, string path)
    {
        var name = StringValue(element, path, ContractSchema.MaxTypeNameLength);
        if (!ContractIdentifiers.IsTypeName(name))
            throw Error(path, $"noncanonical or reserved type name '{name}'");
        return name;
    }

    private static Dictionary<string, JsonElement> ReadObject(
        JsonElement element,
        string path,
        params string[] allowedFields)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw Error(path, "expected an object");
        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (Array.IndexOf(allowedFields, property.Name) < 0)
                throw Error(path, $"unknown field '{property.Name}'");
            if (!properties.TryAdd(property.Name, property.Value))
                throw Error(path, $"duplicate key '{property.Name}'");
        }

        return properties;
    }

    private static void RequireOnly(Dictionary<string, JsonElement> properties, string path, params string[] allowed)
    {
        foreach (var name in properties.Keys)
        {
            if (Array.IndexOf(allowed, name) < 0)
                throw Error(path, $"field '{name}' is not valid here");
        }
    }

    private static JsonElement Required(Dictionary<string, JsonElement> properties, string path, string name)
    {
        if (!properties.TryGetValue(name, out var value))
            throw Error(path, $"missing required field '{name}'");
        return value;
    }

    private static string StringValue(JsonElement element, string path, int maxLength)
    {
        if (element.ValueKind != JsonValueKind.String)
            throw Error(path, "expected a string");
        var value = element.GetString();
        if (value is null)
            throw Error(path, "expected a string");
        if (value.Length > maxLength)
            throw Error(path, $"string exceeds {maxLength} characters");
        return value;
    }

    private static int Int32Value(JsonElement element, string path, int min, int max, string name)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
            throw Error(path, $"{name} must be an integer");
        if (value < min || value > max)
            throw Error(path, $"{name} {value} is outside the allowed bounds {min}..{max}");
        return value;
    }

    private static long Int64Value(JsonElement element, string path, long min, long max, string name)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out var value))
            throw Error(path, $"{name} must be an integer");
        if (value < min || value > max)
            throw Error(path, $"{name} {value} is outside the allowed bounds {min}..{max}");
        return value;
    }

    private static string NameOf(NamedType type) => type switch
    {
        RecordType record => record.Name,
        EnumType enumType => enumType.Name,
        _ => throw new ContractSchemaException("unsupported named type"),
    };

    private static ContractSchemaException Error(string path, string message) =>
        new($"{path}: {message}");
}
