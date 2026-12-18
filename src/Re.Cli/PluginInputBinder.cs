using System.Linq.Expressions;
using System.Reflection;
using Re.Abi;
using Re.Contracts.Commands;
using Respect.CommandLine;
using AbiCommandId = Re.Abi.CommandId;

namespace Re.Cli;

/// <summary>A command-line value that cannot become its bound input member; answers exit 2.
/// Internal to the input binder and the adapter's usage-error mapping.</summary>
internal sealed class CliInvalidValueException(string message) : Exception(message);

/// <summary>Builds a plugin command's typed input record from Respect's parsed values. The
/// per-command metadata and factory are built once when the surface is created; invocation only
/// resolves values through the cached delegates. Respect 1.1's structured binder maps JSON input
/// to <see cref="IParsedValues"/>, not to an arbitrary CLR record, so the record construction is
/// isolated here as the single reflection boundary until commands migrate to generated typed
/// binders.</summary>
internal sealed class PluginInputBinder
{
    private readonly AbiCommandId _commandId;
    private readonly Type _inputType;
    private readonly Func<IParsedValues, object?>[] _parameters;
    private readonly Func<object?[], object> _create;

    private PluginInputBinder(
        AbiCommandId commandId,
        Type inputType,
        Func<IParsedValues, object?>[] parameters,
        Func<object?[], object> create)
    {
        _commandId = commandId;
        _inputType = inputType;
        _parameters = parameters;
        _create = create;
    }

    /// <summary>Binds one invocation's parsed values into the command's input record.</summary>
    /// <exception cref="CliInvalidValueException">A command-line value cannot become the
    /// parameter's type.</exception>
    public object Bind(IParsedValues values)
    {
        var args = new object?[_parameters.Length];
        for (var index = 0; index < _parameters.Length; index++)
            args[index] = _parameters[index](values);
        return _create(args);
    }

    /// <summary>Attempts to build one command's binder; a malformed input record is isolated to
    /// that one command as an admission diagnostic rather than taking down the whole CLI surface.</summary>
    public static bool TryCreate(
        AbiCommandId commandId,
        CommandDeclaration declaration,
        Type inputType,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PluginInputBinder? binder,
        out string? error)
    {
        try
        {
            binder = Create(commandId, declaration, inputType);
            error = null;
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or ArgumentException
            or AmbiguousMatchException
            or TypeLoadException)
        {
            binder = null;
            error = exception.Message;
            return false;
        }
    }

    /// <summary>Precomputes the constructor mapping and parameter resolvers for one input record.
    /// Called once at surface admission.</summary>
    /// <exception cref="InvalidOperationException">The input record is malformed — a
    /// registration-time fault that reached the runtime.</exception>
    public static PluginInputBinder Create(
        AbiCommandId commandId, CommandDeclaration declaration, Type inputType)
    {
        var ctor = inputType.GetConstructors(BindingFlags.Public | BindingFlags.Instance).Single();
        var constructorParameters = ctor.GetParameters();
        var resolvers = new Func<IParsedValues, object?>[constructorParameters.Length];

        for (var index = 0; index < constructorParameters.Length; index++)
        {
            var parameter = constructorParameters[index];
            var property = inputType.GetProperty(
                parameter.Name!, BindingFlags.Public | BindingFlags.Instance)
                ?? throw new InvalidOperationException(
                    $"command '{commandId.Value}': constructor parameter '{parameter.Name}' "
                    + $"of {inputType.Name} has no matching property, so its wire name is unknown.");

            if (property.GetCustomAttribute<PassthroughAttribute>() is not null)
            {
                resolvers[index] = values => values.UnparsedTokens.ToArray();
                continue;
            }

            var wireName = WireName(property);
            var declared = declaration.Params.FirstOrDefault(p => p.Name == wireName);
            resolvers[index] = BuildResolver(parameter, wireName, declared);
        }

        var argsParameter = Expression.Parameter(typeof(object?[]), "args");
        var arguments = constructorParameters
            .Select((parameter, index) => (Expression)Expression.Convert(
                Expression.ArrayIndex(argsParameter, Expression.Constant(index)),
                parameter.ParameterType))
            .ToArray();
        var create = Expression.Lambda<Func<object?[], object>>(
            Expression.Convert(Expression.New(ctor, arguments), typeof(object)),
            argsParameter).Compile();

        return new PluginInputBinder(commandId, inputType, resolvers, create);
    }

    /// <summary>The wire name of one input property: an argument's name verbatim, an option's
    /// or flag's long name without its dashes.</summary>
    private static string WireName(PropertyInfo property)
    {
        if (property.GetCustomAttribute<ArgumentAttribute>() is { } argument)
            return argument.Name;
        if (property.GetCustomAttribute<OptionAttribute>() is { } option)
            return option.LongName.TrimStart('-');
        if (property.GetCustomAttribute<FlagAttribute>() is { } flag)
            return flag.LongName.TrimStart('-');

        throw new InvalidOperationException(
            $"command input property '{property.Name}' carries no binding attribute.");
    }

    private static Func<IParsedValues, object?> BuildResolver(
        ParameterInfo parameter,
        string wireName,
        ParamDeclaration? declared)
    {
        var fallback = DefaultValue(parameter);
        switch (declared?.WireType)
        {
            case WireType.Enum:
                return BuildEnumResolver(parameter, wireName, fallback);
            case WireType.Id:
                return BuildIdResolver(parameter, wireName, declared, fallback);
            default:
                return values => values.TryGetRawValue(wireName, out var raw) && raw is not null
                    ? raw
                    : fallback();
        }
    }

    private static Func<IParsedValues, object?> BuildEnumResolver(
        ParameterInfo parameter, string wireName, Func<object?> fallback)
    {
        var target = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
        var allowed = string.Join(", ", Enum.GetNames(target).Select(name => name.ToLowerInvariant()));
        return values =>
        {
            if (!values.TryGetRawValue(wireName, out var raw) || raw is null)
                return fallback();
            var text = raw as string ?? raw.ToString()!;
            if (Enum.TryParse(target, text, ignoreCase: true, out var value)
                && value is not null && Enum.IsDefined(target, value))
            {
                return value;
            }

            throw new CliInvalidValueException(
                $"'{text}' is not a valid value for '{wireName}'. Expected one of: {allowed}.");
        };
    }

    private static Func<IParsedValues, object?> BuildIdResolver(
        ParameterInfo parameter,
        string wireName,
        ParamDeclaration declared,
        Func<object?> fallback)
    {
        var idType = declared.IdTypeName is { Length: > 0 } name
            ? Type.GetType(name, throwOnError: false)
            : null;
        if (idType is null)
        {
            throw new InvalidOperationException(
                $"parameter '{wireName}' declares id type '{declared.IdTypeName}', which this "
                + "process cannot load.");
        }

        var ctor = idType.GetConstructor(BindingFlags.Public | BindingFlags.Instance, [typeof(string)])
            ?? throw new InvalidOperationException(
                $"parameter '{wireName}' declares id type '{idType.Name}', which has no public "
                + "single-string constructor.");
        var textParameter = Expression.Parameter(typeof(string), "text");
        var factory = Expression.Lambda<Func<string, object>>(
            Expression.Convert(Expression.New(ctor, textParameter), typeof(object)),
            textParameter).Compile();

        return values =>
        {
            if (!values.TryGetRawValue(wireName, out var raw) || raw is null)
                return fallback();
            var text = raw as string ?? raw.ToString()!;
            try
            {
                return factory(text);
            }
            catch (ArgumentException internalError)
            {
                // An id type that validates its own text makes a bad value a usage error.
                throw new CliInvalidValueException(
                    $"'{text}' is not a valid {idType.Name}: {internalError.Message}");
            }
        };
    }

    private static Func<object?> DefaultValue(ParameterInfo parameter)
    {
        if (parameter.HasDefaultValue)
        {
            var value = parameter.DefaultValue;
            return () => value;
        }

        if (!parameter.ParameterType.IsValueType)
            return static () => null;

        var created = Expression.Lambda<Func<object?>>(
            Expression.Convert(
                Expression.Default(parameter.ParameterType), typeof(object))).Compile();
        return () => created();
    }
}
