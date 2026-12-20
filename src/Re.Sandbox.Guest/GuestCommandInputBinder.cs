using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Sandbox.Guest;

/// <summary>Binds host <c>DynamicCommandInvocation.Values</c> (keyed by wire parameter name) and
/// <c>RawTokens</c> to a command's typed <c>TIn</c> record. The reflection walk mirrors the host's
/// CLI input binder: one public constructor, matching properties, binding attributes, optional
/// defaults, enum/id/primitive wire coercion and passthrough tokens.</summary>
internal static class GuestCommandInputBinder
{
    internal const int MaxRawTokens = 256;
    internal const int MaxRawTokenChars = 8192;
    internal const int MaxRawTokenBytes = 48 * 1024;

    public static bool TryBind(
        JsonElement values,
        IReadOnlyList<string>? rawTokens,
        Type inputType,
        CommandDeclaration declaration,
        out object? input,
        out string? error)
    {
        input = null;
        error = null;
        if (inputType is null)
        {
            error = "The command has no input type.";
            return false;
        }

        if (values.ValueKind != JsonValueKind.Object)
        {
            error = "Command values must be a JSON object.";
            return false;
        }

        if (!ValidateRawTokens(rawTokens, out var tokens, out error))
            return false;

        ConstructorInfo[] constructors;
        try
        {
            constructors = inputType.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        }
        catch (Exception exception) when (exception is TypeLoadException or MemberAccessException)
        {
            error = $"Command input type '{inputType.Name}' could not be reflected: {exception.Message}";
            return false;
        }

        if (constructors.Length != 1)
        {
            error = $"Command input type '{inputType.Name}' must have exactly one public constructor.";
            return false;
        }

        var constructor = constructors[0];
        var parameters = constructor.GetParameters();
        var entries = new List<ParameterBinding>(parameters.Length);
        var wireNames = new Dictionary<string, ParameterBinding>(StringComparer.Ordinal);
        var hasPassthrough = false;

        for (var index = 0; index < parameters.Length; index++)
        {
            var parameter = parameters[index];
            if (string.IsNullOrEmpty(parameter.Name))
            {
                error = $"Command input constructor parameter {index} has no name.";
                return false;
            }

            var property = inputType.GetProperty(
                parameter.Name, BindingFlags.Public | BindingFlags.Instance);
            if (property is null)
            {
                error = $"Command input constructor parameter '{parameter.Name}' of {inputType.Name} has no matching property.";
                return false;
            }

            var passthrough = property.GetCustomAttribute<PassthroughAttribute>();
            if (passthrough is not null)
            {
                if (property.GetCustomAttribute<ArgumentAttribute>() is not null
                    || property.GetCustomAttribute<OptionAttribute>() is not null
                    || property.GetCustomAttribute<FlagAttribute>() is not null)
                {
                    error = $"Passthrough property '{property.Name}' cannot also carry an argument, option or flag attribute.";
                    return false;
                }

                if (parameter.ParameterType != typeof(string[]))
                {
                    error = $"Passthrough property '{property.Name}' must be string[], not {parameter.ParameterType.Name}.";
                    return false;
                }

                hasPassthrough = true;
                entries.Add(new ParameterBinding(
                    index, parameter, WireName: null, Declared: null, IsPassthrough: true));
                continue;
            }

            var argument = property.GetCustomAttribute<ArgumentAttribute>();
            var option = property.GetCustomAttribute<OptionAttribute>();
            var flag = property.GetCustomAttribute<FlagAttribute>();
            var bindings = (argument is not null ? 1 : 0)
                + (option is not null ? 1 : 0)
                + (flag is not null ? 1 : 0);
            if (bindings != 1)
            {
                error = $"Command input property '{property.Name}' must carry exactly one argument, option or flag attribute.";
                return false;
            }

            var wireName = argument?.Name
                ?? option?.LongName.TrimStart('-')
                ?? flag!.LongName.TrimStart('-');
            if (string.IsNullOrEmpty(wireName))
            {
                error = $"Command input property '{property.Name}' has an empty wire name.";
                return false;
            }

            var declared = declaration.Params.FirstOrDefault(
                candidate => string.Equals(candidate.Name, wireName, StringComparison.Ordinal));
            var binding = new ParameterBinding(
                index, parameter, wireName, declared, IsPassthrough: false);
            if (!wireNames.TryAdd(wireName, binding))
            {
                error = $"Command input declares duplicate wire name '{wireName}'.";
                return false;
            }

            entries.Add(binding);
        }

        foreach (var property in values.EnumerateObject())
        {
            if (!wireNames.ContainsKey(property.Name))
            {
                error = $"Command values contains unknown parameter '{property.Name}'.";
                return false;
            }
        }

        if (!hasPassthrough && tokens.Count > 0)
        {
            error = "Command does not accept raw tokens after '--'.";
            return false;
        }

        var arguments = new object?[parameters.Length];
        foreach (var entry in entries)
        {
            if (entry.IsPassthrough)
            {
                arguments[entry.Index] = tokens.ToArray();
                continue;
            }

            if (values.TryGetProperty(entry.WireName!, out var element)
                && element.ValueKind != JsonValueKind.Null)
            {
                if (!TryCoerce(
                        element,
                        entry.Parameter.ParameterType,
                        entry.Declared,
                        entry.WireName!,
                        out var coerced,
                        out error))
                {
                    return false;
                }

                arguments[entry.Index] = coerced;
            }
            else
            {
                arguments[entry.Index] = DefaultValue(entry.Parameter);
            }
        }

        try
        {
            input = constructor.Invoke(arguments);
        }
        catch (Exception exception) when (exception is TargetInvocationException
            or ArgumentException or MemberAccessException or InvalidOperationException)
        {
            var detail = exception is TargetInvocationException { InnerException: { } inner }
                ? inner.Message
                : exception.Message;
            error = $"Command input could not be constructed: {detail}";
            return false;
        }

        if (input is null)
        {
            error = $"Command input type '{inputType.Name}' produced no instance.";
            return false;
        }

        return true;
    }

    private static bool ValidateRawTokens(
        IReadOnlyList<string>? rawTokens,
        out IReadOnlyList<string> tokens,
        out string? error)
    {
        error = null;
        if (rawTokens is null)
        {
            tokens = [];
            return true;
        }

        if (rawTokens.Count > MaxRawTokens)
        {
            tokens = [];
            error = $"Command request has too many raw tokens (maximum {MaxRawTokens}).";
            return false;
        }

        var total = 0;
        for (var index = 0; index < rawTokens.Count; index++)
        {
            var token = rawTokens[index];
            if (token is null)
            {
                tokens = [];
                error = "Command request raw tokens must be strings.";
                return false;
            }

            if (token.Length > MaxRawTokenChars)
            {
                tokens = [];
                error = $"Command request raw token exceeds {MaxRawTokenChars} characters.";
                return false;
            }

            if (token.Contains('\0', StringComparison.Ordinal))
            {
                tokens = [];
                error = "Command request raw token contains a NUL character.";
                return false;
            }

            if (!GuestJson.TryGetUtf8ByteCount(token, out var bytes) || total + bytes > MaxRawTokenBytes)
            {
                tokens = [];
                error = $"Command request raw tokens exceed {MaxRawTokenBytes} bytes.";
                return false;
            }

            total += bytes;
        }

        tokens = rawTokens;
        return true;
    }

    private static bool TryCoerce(
        JsonElement element,
        Type parameterType,
        ParamDeclaration? declared,
        string wireName,
        out object? value,
        out string? error)
    {
        value = null;
        error = null;
        var target = Nullable.GetUnderlyingType(parameterType) ?? parameterType;

        if (target.IsEnum)
        {
            var text = element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.Number => element.GetRawText(),
                _ => null,
            };
            if (string.IsNullOrEmpty(text))
            {
                error = $"Value for '{wireName}' must be a string naming a {target.Name} value.";
                return false;
            }

            if (Enum.TryParse(target, text, ignoreCase: true, out var parsed)
                && parsed is not null
                && Enum.IsDefined(target, parsed))
            {
                value = parsed;
                return true;
            }

            var allowed = string.Join(", ", Enum.GetNames(target).Select(name => name.ToLowerInvariant()));
            error = $"'{text}' is not a valid value for '{wireName}'. Expected one of: {allowed}.";
            return false;
        }

        if (target == typeof(string))
        {
            if (element.ValueKind != JsonValueKind.String)
            {
                error = $"Value for '{wireName}' must be a string.";
                return false;
            }

            value = element.GetString();
            return true;
        }

        if (target == typeof(bool))
        {
            if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                value = element.GetBoolean();
                return true;
            }

            if (element.ValueKind == JsonValueKind.String
                && bool.TryParse(element.GetString(), out var parsedBool))
            {
                value = parsedBool;
                return true;
            }

            error = $"Value for '{wireName}' must be a boolean.";
            return false;
        }

        if (target == typeof(int))
        {
            if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var parsedInt))
            {
                value = parsedInt;
                return true;
            }

            if (element.ValueKind == JsonValueKind.String
                && int.TryParse(
                    element.GetString(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out parsedInt))
            {
                value = parsedInt;
                return true;
            }

            error = $"Value for '{wireName}' must be a 32-bit integer.";
            return false;
        }

        if (target == typeof(Guid))
        {
            if (element.ValueKind == JsonValueKind.String
                && Guid.TryParse(element.GetString(), out var parsedGuid))
            {
                value = parsedGuid;
                return true;
            }

            error = $"Value for '{wireName}' must be a GUID string.";
            return false;
        }

        if (declared?.WireType == WireType.Id || IsStringIdType(target))
        {
            if (element.ValueKind != JsonValueKind.String)
            {
                error = $"Value for '{wireName}' must be a string identifier.";
                return false;
            }

            var text = element.GetString()!;
            var constructor = target.GetConstructor(
                BindingFlags.Public | BindingFlags.Instance, [typeof(string)]);
            if (constructor is null)
            {
                error = $"Command input type '{target.Name}' has no public single-string constructor.";
                return false;
            }

            try
            {
                value = constructor.Invoke([text]);
                return true;
            }
            catch (Exception exception) when (exception is TargetInvocationException
                or ArgumentException or MemberAccessException or InvalidOperationException)
            {
                var detail = exception is TargetInvocationException { InnerException: { } inner }
                    ? inner.Message
                    : exception.Message;
                error = $"'{text}' is not a valid {target.Name} for '{wireName}': {detail}";
                return false;
            }
        }

        error = $"Command input parameter '{wireName}' has an unsupported type '{parameterType.Name}'.";
        return false;
    }

    private static bool IsStringIdType(Type type)
    {
        if (type.IsPrimitive || type == typeof(string) || type == typeof(Guid) || type.IsEnum || type.IsArray)
            return false;
        var constructors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        return constructors.Length == 1
            && constructors[0].GetParameters() is [{ ParameterType: var parameterType }]
            && parameterType == typeof(string);
    }

    private static object? DefaultValue(ParameterInfo parameter)
    {
        if (!parameter.HasDefaultValue)
            return DefaultOf(parameter.ParameterType);

        var value = parameter.DefaultValue;
        if (value is DBNull or Missing)
            return DefaultOf(parameter.ParameterType);
        if (value is null)
            return DefaultOf(parameter.ParameterType);
        if (parameter.ParameterType.IsInstanceOfType(value))
            return value;

        var nullable = Nullable.GetUnderlyingType(parameter.ParameterType);
        if (nullable is not null && nullable.IsInstanceOfType(value))
            return value;

        var enumType = parameter.ParameterType.IsEnum
            ? parameter.ParameterType
            : nullable is { IsEnum: true } ? nullable : null;
        if (enumType is not null && value is not string)
        {
            try
            {
                var underlying = Enum.GetUnderlyingType(enumType);
                var converted = Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
                return Enum.ToObject(enumType, converted!);
            }
            catch (Exception exception) when (exception is InvalidCastException or FormatException or OverflowException)
            {
            }
        }

        return value;
    }

    private static object? DefaultOf(Type type) =>
        type.IsValueType && Nullable.GetUnderlyingType(type) is null
            ? Activator.CreateInstance(type)
            : null;

    private sealed record ParameterBinding(
        int Index,
        ParameterInfo Parameter,
        string? WireName,
        ParamDeclaration? Declared,
        bool IsPassthrough);
}
