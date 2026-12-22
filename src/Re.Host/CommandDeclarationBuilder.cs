using System.Reflection;
using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Host;

/// <summary>Names a machine payload for host-owned commands whose response shape matches an
/// existing module payload without introducing a second payload model into the generated GUI
/// contract. The name is carried into the command declaration only; no type is loaded.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
internal sealed class PayloadNameAttribute(string name) : Attribute
{
    internal string Name { get; } = string.IsNullOrWhiteSpace(name)
        ? throw new ArgumentException("Payload name is required.", nameof(name))
        : name;
}

/// <summary>Builds a <see cref="CommandDeclaration"/> from a command's <c>TIn</c> record by
/// reflecting over its public properties and their
/// <see cref="ArgumentAttribute"/>/<see cref="OptionAttribute"/>/<see cref="FlagAttribute"/>
/// attributes. Fail-fast: a malformed <c>TIn</c> throws at registration, never in the runtime;
/// deliberately the single source of truth for the derived declaration.</summary>
internal static class CommandDeclarationBuilder
{
    /// <summary>Reflects <typeparamref name="TIn"/> into a declaration, validating every
    /// property: exactly one binding attribute, a supported wire type, no wire-name or position
    /// collisions; identity, summary and stability come from <paramref name="command"/>.</summary>
    public static CommandDeclaration Build<TIn>(CommandAttribute command, Type? commandType = null)
        => Build<TIn>(command, commandType, out _);

    /// <summary>Builds the declaration and returns the first completer config from the same
    /// property walk, so registration does not reflect over every input property twice.</summary>
    public static CommandDeclaration Build<TIn>(
        CommandAttribute command,
        Type? commandType,
        out object? completerConfig)
    {
        // The id is the command's address, so a malformed one is a registration fault for this
        // module, raised before the command can ever be routed — the surface still lets the
        // module's other commands load.
        if (!CommandIdRules.TryValidate(command.Id, out var idError))
            throw new InvalidOperationException(
                $"command type '{typeof(TIn).Name}' declares id '{command.Id}': {idError}");

        var properties = typeof(TIn).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        var declarations = new List<ParamDeclaration>(properties.Length);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var passthrough = 0;
        object? detectedCompleterConfig = null;

        foreach (var property in properties)
        {
            var completer = property.GetCustomAttribute<CompleterAttribute>();
            if (detectedCompleterConfig is null && completer?.Config is not null)
                detectedCompleterConfig = completer.Config;

            if (property.GetCustomAttribute<PassthroughAttribute>() is not null)
            {
                ValidatePassthrough(property, ref passthrough);
                continue;
            }

            declarations.Add(BuildParam(property, seenNames));
        }

        completerConfig = detectedCompleterConfig;

        AssignArgumentPositions(declarations);
        return new CommandDeclaration(
            new CommandId(command.Id), command.Summary, command.Stability, declarations,
            command.Description, command.Examples, command.Execution, command.Preflight,
            PayloadName(commandType ?? typeof(TIn)), command.Visibility);
    }

    private static string? PayloadName(Type commandType)
    {
        var payload = commandType.GetCustomAttribute<PayloadAttribute>();
        if (payload is null)
            return commandType.GetCustomAttribute<PayloadNameAttribute>()?.Name;

        var type = payload.PayloadType;
        if (type == typeof(void)
            || type.IsGenericType
            || type.IsGenericTypeDefinition
            || type.ContainsGenericParameters
            || type.IsAbstract
            || type.IsInterface
            || type.IsByRefLike)
        {
            throw new InvalidOperationException(
                $"{commandType.FullName} declares payload type {type.FullName}, which cannot be a "
                + "concrete machine payload record.");
        }

        return type.Name;
    }

    /// <summary>The per-command completion config from the first <see cref="CompleterAttribute"/>
    /// carrying one; not serializable, so it is stored on the registration, not the
    /// declaration.</summary>
    public static object? CompleterConfig<TIn>()
        => typeof(TIn).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.GetCustomAttribute<CompleterAttribute>())
            .FirstOrDefault(a => a?.Config is not null)?.Config;

    private static void ValidatePassthrough(PropertyInfo property, ref int count)
    {
        if (++count > 1)
            throw new InvalidOperationException(
                $"command input '{property.DeclaringType?.Name}' declares more than one " +
                $"[Passthrough] property; the tail after '--' has exactly one owner.");
        if (property.PropertyType != typeof(string[]))
            throw new InvalidOperationException(
                $"passthrough property '{property.Name}' must be string[], not " +
                $"{property.PropertyType.Name}.");
        if (property.GetCustomAttribute<ArgumentAttribute>() is not null
            || property.GetCustomAttribute<OptionAttribute>() is not null
            || property.GetCustomAttribute<FlagAttribute>() is not null)
        {
            throw new InvalidOperationException(
                $"passthrough property '{property.Name}' cannot also be an argument, option or flag.");
        }
    }

    private static ParamDeclaration BuildParam(PropertyInfo property, HashSet<string> seenNames)
    {
        var argument = property.GetCustomAttribute<ArgumentAttribute>();
        var option = property.GetCustomAttribute<OptionAttribute>();
        var flag = property.GetCustomAttribute<FlagAttribute>();
        var bindings = (argument is not null ? 1 : 0) + (option is not null ? 1 : 0) + (flag is not null ? 1 : 0);

        if (bindings == 0)
            throw new InvalidOperationException(
                $"command input property '{property.Name}' lacks an [Argument], [Option] or [Flag] attribute.");
        if (bindings > 1)
            throw new InvalidOperationException(
                $"command input property '{property.Name}' carries more than one binding attribute.");

        var completer = property.GetCustomAttribute<CompleterAttribute>();
        var completerTypeName = ValidateCompleter(property, completer);

        if (argument is not null)
            return BindArgument(property, argument, completerTypeName, completer?.Dependencies, seenNames);

        var wireType = ResolveWireType(property, out var idTypeName, out var enumValues);
        if (option is not null)
        {
            var name = TrimDashes(option.LongName);
            CheckUniqueName(name, property, seenNames);
            return new ParamDeclaration(
                name, ParamKind.Option, wireType, option.Required, Position: null,
                option.LongName, option.ShortName, option.Help, completerTypeName,
                completer?.Dependencies, idTypeName, enumValues, option.Effect,
                option.Requires, option.Control);
        }

        if (property.PropertyType != typeof(bool))
            throw new InvalidOperationException(
                $"command input property '{property.Name}' is a [Flag] but its type is " +
                $"{property.PropertyType.Name}, not bool.");
        var flagName = TrimDashes(flag!.LongName);
        CheckUniqueName(flagName, property, seenNames);
        return new ParamDeclaration(
            flagName, ParamKind.Flag, WireType.Boolean, Required: false, Position: null,
            flag.LongName, flag.ShortName, flag.Help, completerTypeName,
            completer?.Dependencies, IdTypeName: null, Effect: flag.Effect,
            Requires: flag.Requires);
    }

    private static ParamDeclaration BindArgument(
        PropertyInfo property, ArgumentAttribute argument, string? completerTypeName,
        string[]? dependencies, HashSet<string> seenNames)
    {
        var wireType = ResolveWireType(property, out var idTypeName, out var enumValues);
        CheckUniqueName(argument.Name, property, seenNames);
        return new ParamDeclaration(
            argument.Name, ParamKind.Argument, wireType, argument.Required,
            argument.Position, LongName: null, ShortName: null, argument.Help,
            completerTypeName, dependencies, idTypeName, enumValues,
            argument.Effect, Control: argument.Control);
    }

    /// <summary>Assigns <see cref="ParamDeclaration.Position"/> for arguments: explicit positions
    /// when any argument states one (duplicates rejected), otherwise order of declaration.</summary>
    private static void AssignArgumentPositions(List<ParamDeclaration> declarations)
    {
        var indices = declarations
            .Select((declaration, index) => (declaration, index))
            .Where(x => x.declaration.Kind == ParamKind.Argument)
            .ToList();
        if (indices.Count == 0)
            return;

        if (indices.Any(x => x.declaration.Position != 0))
        {
            var seen = new HashSet<int>();
            foreach (var (declaration, _) in indices)
                if (!seen.Add(declaration.Position!.Value))
                    throw new InvalidOperationException(
                        $"more than one [Argument] uses position {declaration.Position.Value} on the same command.");
            return;
        }

        for (var i = 0; i < indices.Count; i++)
        {
            var (declaration, index) = indices[i];
            declarations[index] = declaration with { Position = i };
        }
    }

    private static void CheckUniqueName(string name, PropertyInfo property, HashSet<string> seenNames)
    {
        if (!seenNames.Add(name))
            throw new InvalidOperationException(
                $"duplicate wire name '{name}' on command input property '{property.Name}'; " +
                "parameter wire names must be unique.");
    }

    private static string? ValidateCompleter(PropertyInfo property, CompleterAttribute? completer)
    {
        if (completer is null)
            return null;

        if (!typeof(ICompletionSource).IsAssignableFrom(completer.CompleterType))
            throw new InvalidOperationException(
                $"command input property '{property.Name}' declares a completer type " +
                $"{completer.CompleterType.Name} that does not implement ICompletionSource.");
        return completer.CompleterType.AssemblyQualifiedName;
    }

    private static WireType ResolveWireType(
        PropertyInfo property, out string? idTypeName, out string[]? enumValues)
    {
        enumValues = null;
        // An optional value-typed option is spelled int?/Guid? — the wire type is the underlying
        // one and absence is carried by the null, not a sentinel: a plain int cannot distinguish
        // "not given" from "given as zero".
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (type == typeof(string))
        {
            idTypeName = null;
            return WireType.String;
        }

        if (type == typeof(int))
        {
            idTypeName = null;
            return WireType.Int32;
        }

        if (type == typeof(bool))
        {
            idTypeName = null;
            return WireType.Boolean;
        }

        if (type == typeof(Guid))
        {
            idTypeName = null;
            return WireType.Guid;
        }

        if (type.IsEnum)
        {
            idTypeName = null;
            // The surface spells a closed set in lowercase (--loader fabric, --format mrpack), and
            // the binder parses it back case-insensitively, so the member name lowercased is exactly
            // the accepted token. Carry it so completion and help can offer the set without the type.
            enumValues = Enum.GetNames(type)
                .Select(name => name.ToLowerInvariant())
                .ToArray();
            return WireType.Enum;
        }

        if (IsStringIdType(type))
        {
            idTypeName = type.AssemblyQualifiedName;
            return WireType.Id;
        }

        throw new InvalidOperationException(
            $"command input property '{property.Name}' has unsupported type {type.Name}; " +
            "supported wire types are string, int, bool, Guid, an enum, or a domain id-type " +
            "with a single public string constructor.");
    }

    /// <summary>An id-type is a type whose single public constructor takes one string (§4.1
    /// pattern: PluginId, GameId, EntityRef, ModRef, InstanceId, AccountId).</summary>
    private static bool IsStringIdType(Type type)
    {
        var constructors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        return constructors.Length == 1
            && constructors[0].GetParameters() is { Length: 1 } parameters
            && parameters[0].ParameterType == typeof(string);
    }

    private static string TrimDashes(string name) => name.TrimStart('-');
}