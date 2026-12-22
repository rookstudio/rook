using System.Text;

namespace Re.ContractGen;

internal static class ContractIdentifiers
{
    private static readonly string[] ReservedTypeNames =
    [
        "ArgumentNullException",
        "Array",
        "Boolean",
        "Byte",
        "CancellationToken",
        "ContractDescriptor",
        "ContractDispatchException",
        "ContractDispatcher",
        "ContractJsonContext",
        "ContractOperations",
        "ContractTypes",
        "Decimal",
        "Dictionary",
        "Double",
        "Exception",
        "IContractHandler",
        "Int32",
        "Int64",
        "IReadOnlyList",
        "JsonConverter",
        "JsonConverterAttribute",
        "JsonIgnoreCondition",
        "JsonKnownNamingPolicy",
        "JsonRequired",
        "JsonSerializable",
        "JsonSerializableAttribute",
        "JsonSerializer",
        "JsonSerializerContext",
        "JsonSerializerOptions",
        "JsonSourceGenerationMode",
        "JsonSourceGenerationOptions",
        "JsonSourceGenerationOptionsAttribute",
        "JsonStringEnumConverter",
        "JsonStringEnumMemberName",
        "JsonPropertyName",
        "JsonUnmappedMemberHandling",
        "List",
        "Object",
        "ReadOnlyMemory",
        "Re",
        "String",
        "Task",
        "UInt64",
        "ValueTask",
    ];

    private static readonly string[] ReservedFieldNames =
    [
        "Clone",
        "Deconstruct",
        "EqualityContract",
        "Equals",
        "GetHashCode",
        "GetType",
        "PrintMembers",
        "ToString",
    ];

    internal static string ToPascal(string value)
    {
        var builder = new StringBuilder(value.Length);
        var start = true;
        foreach (var character in value)
        {
            if (character is '.' or '-')
            {
                start = true;
                continue;
            }

            builder.Append(start ? char.ToUpperInvariant(character) : character);
            start = false;
        }

        return builder.ToString();
    }

    /// <summary>Converts a bounded extension-contract name (letters, digits and any of
    /// <c>._:@/-</c>) into a C# identifier fragment, treating every non-alphanumeric character
    /// as a word separator. Callers prefix the result to guarantee a valid leading character.</summary>
    internal static string ToIdentifier(string value)
    {
        var builder = new StringBuilder(value.Length);
        var start = true;
        foreach (var character in value)
        {
            if (character is (>= 'A' and <= 'Z')
                or (>= 'a' and <= 'z')
                or (>= '0' and <= '9'))
            {
                var digit = character is >= '0' and <= '9';
                builder.Append(start && !digit ? char.ToUpperInvariant(character) : character);
                if (!digit)
                    start = false;
                continue;
            }

            start = true;
        }

        return builder.ToString();
    }

    internal static bool IsSchemaId(string value) =>
        value.Length is > 0 and <= ContractSchema.MaxSchemaIdLength && IsSegmentList(value);

    internal static bool IsTypeName(string value)
    {
        if (value.Length is 0 or > ContractSchema.MaxTypeNameLength)
            return false;
        if (value[0] is < 'A' or > 'Z')
            return false;
        for (var index = 1; index < value.Length; index++)
        {
            var character = value[index];
            if (character is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9'))
                continue;
            return false;
        }

        return !IsReservedTypeName(value);
    }

    internal static bool IsFieldName(string value)
    {
        if (value.Length is 0 or > ContractSchema.MaxFieldNameLength)
            return false;
        if (value[0] is < 'a' or > 'z')
            return false;
        for (var index = 1; index < value.Length; index++)
        {
            var character = value[index];
            if (character is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9'))
                continue;
            return false;
        }

        return !IsReservedFieldName(ToPascal(value));
    }

    internal static bool IsEnumValue(string value)
    {
        if (value.Length is 0 or > ContractSchema.MaxEnumValueLength)
            return false;
        if (value[0] is < 'a' or > 'z')
            return false;
        var previousSeparator = false;
        for (var index = 1; index < value.Length; index++)
        {
            var character = value[index];
            if (character is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                previousSeparator = false;
                continue;
            }

            if (character == '-' && !previousSeparator)
            {
                previousSeparator = true;
                continue;
            }

            return false;
        }

        return !previousSeparator;
    }

    internal static bool TryParseOperationId(string value, out string operationName)
    {
        operationName = string.Empty;
        if (value.Length is 0 or > ContractSchema.MaxOperationIdLength)
            return false;
        var slash = value.IndexOf('/');
        if (slash <= 0 || slash != value.LastIndexOf('/'))
            return false;
        var at = value.IndexOf('@', slash + 1);
        if (at <= slash + 1 || at != value.LastIndexOf('@'))
            return false;
        var owner = value[..slash];
        var name = value[(slash + 1)..at];
        var major = value[(at + 1)..];
        if (!IsSegmentList(owner) || !IsSegmentList(name))
            return false;
        if (major.Length is 0 or > 6 || major[0] is < '1' or > '9')
            return false;
        foreach (var character in major)
        {
            if (character is < '0' or > '9')
                return false;
        }

        operationName = name;
        return true;
    }

    internal static bool IsReservedTypeName(string value) =>
        Array.IndexOf(ReservedTypeNames, value) >= 0;

    internal static bool IsReservedFieldName(string value) =>
        Array.IndexOf(ReservedFieldNames, value) >= 0;

    private static bool IsSegmentList(string value)
    {
        if (value.Length == 0 || value[0] is < 'a' or > 'z')
            return false;
        var previousSeparator = false;
        foreach (var character in value)
        {
            if (character is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                previousSeparator = false;
                continue;
            }

            if ((character is '.' or '-') && !previousSeparator)
            {
                previousSeparator = true;
                continue;
            }

            return false;
        }

        return !previousSeparator;
    }
}
