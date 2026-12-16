namespace Re.ContractGen;

internal static class ContractGeneratorCommon
{
    internal static IReadOnlyDictionary<string, NamedType> IndexTypes(ContractSchema schema)
    {
        var byName = new Dictionary<string, NamedType>(StringComparer.Ordinal);
        foreach (var type in schema.Types)
        {
            var name = NameOf(type);
            if (!byName.TryAdd(name, type))
                throw new ContractSchemaException($"duplicate type name '{name}'");
        }

        return byName;
    }

    internal static string NameOf(NamedType type) => type switch
    {
        RecordType record => record.Name,
        EnumType enumType => enumType.Name,
        _ => throw new ContractSchemaException("unsupported named type"),
    };

    internal static RecordType ResolveOperationRecord(
        Operation operation,
        string role,
        string typeName,
        IReadOnlyDictionary<string, NamedType> byName)
    {
        if (!byName.TryGetValue(typeName, out var type))
            throw new ContractSchemaException(
                $"operation '{operation.Id}' {role} references unknown type '{typeName}'");
        if (type is not RecordType record)
            throw new ContractSchemaException(
                $"operation '{operation.Id}' {role} must reference a record, not enum '{typeName}'");
        return record;
    }
}
