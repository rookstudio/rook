using Microsoft.Extensions.DependencyInjection;
using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Abi;
using Re.Cli.UiKit;
using Re.Contracts.Commands;
using Re.Host;
using Respect.CommandLine;
using AbiCommandId = Re.Abi.CommandId;
using RespectCommandId = Respect.CommandLine.CommandId;

namespace Re.Cli;

/// <summary>Bridges the ReLauncherEx plugin model to Respect.CommandLine: declarations →
/// contributions, ICommand → ICommandHandler, ICompletionSource → ICompletionProvider.</summary>
internal static class RespectAdapter
{
    // ───────────────────── Declaration → CommandContribution ──────────────────────

    public static IReadOnlyList<CommandContribution> ToContributions(
        PluginId pluginId, IReadOnlyList<CommandDeclaration> declarations)
    {
        var result = new List<CommandContribution>(declarations.Count);
        foreach (var decl in declarations)
            result.Add(ToContribution(pluginId, decl));
        return result;
    }

    public static CommandContribution ToContribution(PluginId pluginId, CommandDeclaration decl)
    {
        var route = Route(decl.Id);
        var arguments = new List<ArgumentDescriptor>();
        var options = new List<OptionDescriptor>();

        foreach (var p in decl.Params)
        {
            switch (p.Kind)
            {
                case ParamKind.Argument:
                    arguments.Add(ToArgument(p));
                    break;
                case ParamKind.Option:
                    options.Add(ToOption(p));
                    break;
                case ParamKind.Flag:
                    options.Add(ToFlag(p));
                    break;
            }
        }


        var descriptor = new Respect.CommandLine.CommandDescriptor
        {
            Id = route.Id,
            Name = route.Name,
            Summary = decl.Summary,
            Visibility = decl.Stability == Stability.Deprecated
                ? CommandVisibility.Deprecated : CommandVisibility.Normal,
            DeprecationMessage = decl.Stability == Stability.Deprecated
                ? "This command is deprecated." : null,
            Arguments = [.. arguments],
            Options = [.. options],
        };

        return new CommandContribution
        {
            Descriptor = descriptor,
            SourceId = pluginId.Value,
            ParentPath = route.ParentPath,
        };
    }

    // ───────────────── ABI id → Respect id, mount path and provider key ───────────

    /// <summary>Where an ABI command id lands in the Respect tree: the translated id, the
    /// namespace prefix it starts with, and the path words the user actually types. Derived once
    /// so the descriptor, the handler key and the completion provider key cannot drift apart —
    /// a mismatch between any two of them is silent, not a startup failure.</summary>
    internal readonly record struct CommandRoute(
        RespectCommandId Id, string Prefix, ImmutableArray<string> Path)
    {
        /// <summary>The word the command answers to.</summary>
        public string Name => Path[^1];

        /// <summary>The route this command mounts under; empty for a root command.</summary>
        public ImmutableArray<string> ParentPath =>
            Path.Length > 1 ? Path.RemoveAt(Path.Length - 1) : [];

        /// <summary>The id a group covering the first <paramref name="depth"/> path words carries.
        /// Used to synthesize the ancestors no plugin declared a command for.</summary>
        public RespectCommandId Ancestor(int depth) => new(Compose(Prefix, Path.Take(depth)));
    }

    /// <summary>Splits an ABI command id into its namespace prefix and its path words. The
    /// convention is the one the surface has always used: with a <c>/</c> the local part follows
    /// it, without one the first dotted segment is the namespace. Dots inside the local part are
    /// the command path — <c>re.cli/game.select</c> is <c>rl game select</c>.</summary>
    /// <exception cref="InvalidOperationException">The id does not translate to a valid Respect
    /// command id (upper case, an empty segment, a character outside the allowed set) or carries
    /// no path words at all. Thrown at registration, never during a run.</exception>
    public static CommandRoute Route(AbiCommandId id)
    {
        var value = id.Value ?? string.Empty;
        var slash = value.LastIndexOf('/');
        string prefix, local;
        if (slash >= 0)
        {
            prefix = value[..slash];
            local = value[(slash + 1)..];
        }
        else
        {
            var dot = value.IndexOf('.');
            prefix = dot >= 0 ? value[..dot] : string.Empty;
            local = dot >= 0 ? value[(dot + 1)..] : value;
        }

        var path = local.Split('.');
        var composed = Compose(prefix, path);
        if (!RespectCommandId.TryCreate(composed, out var respectId, out var error))
            throw new InvalidOperationException(
                $"command id '{value}' does not translate to a Respect command id: {error}");
        if (path.Length == 0 || path[^1].Length == 0)
            throw new InvalidOperationException(
                $"command id '{value}' carries no command name after its namespace.");

        return new CommandRoute(respectId, prefix, [.. path]);
    }

    /// <summary>The Respect id for an ABI command id — the single place <c>/</c> becomes <c>.</c>,
    /// so a descriptor and its handler are always filed under the same key.</summary>
    public static RespectCommandId ToRespectId(AbiCommandId id) => Route(id).Id;

    /// <summary>The completion provider key for one parameter. One provider per (command,
    /// parameter) pair: the same string is written into the descriptor's hint and used to register
    /// the provider, because a key that only one side knows completes to nothing and says
    /// nothing.</summary>
    public static string ProviderName(AbiCommandId id, string paramName)
        => $"{ToRespectId(id).Value}:{paramName}";

    private static string Compose(string prefix, IEnumerable<string> segments)
    {
        var tail = string.Join('.', segments);
        return prefix.Length == 0 ? tail : $"{prefix}.{tail}";
    }

    private static ArgumentDescriptor ToArgument(ParamDeclaration p) => new()
    {
        Name = p.Name,
        ValueType = MapWireType(p),
        Arity = p.Required ? Arity.ExactlyOne : Arity.ZeroOrOne,
        Summary = p.Help,
        Completion = MapCompletionHint(p),
    };

    private static OptionDescriptor ToOption(ParamDeclaration p) => new()
    {
        Name = p.Name,
        Short = ShortName(p),
        ValueType = MapWireType(p),
        // Arity on an option is how many values it takes when present, not whether it has to be
        // there at all; requiredness is its own flag, so it has to be carried over separately or
        // a mandatory option silently becomes optional.
        Arity = Arity.ExactlyOne,
        Required = p.Required,
        Summary = p.Help,
        Completion = MapCompletionHint(p),
    };

    private static OptionDescriptor ToFlag(ParamDeclaration p) => new()
    {
        Name = p.Name,
        Short = ShortName(p),
        ValueType = ValueTypeRef.Boolean,
        Arity = Arity.Zero,
        Summary = p.Help,
    };

    /// <summary>The short alias as a bare character. The ABI attribute documents it with its dash
    /// (<c>-v</c>) and the declaration keeps that text verbatim, so the dash is trimmed here: a
    /// two-character <c>"-v"</c> would otherwise fail the "exactly one character" shape and the
    /// alias would disappear without a word from anyone.</summary>
    private static char? ShortName(ParamDeclaration p)
        => p.ShortName?.TrimStart('-') is { Length: 1 } s ? s[0] : null;

    private static ValueTypeRef MapWireType(ParamDeclaration p) => p.WireType switch
    {
        WireType.String => ValueTypeRef.String,
        WireType.Int32 => ValueTypeRef.Int32,
        WireType.Boolean => ValueTypeRef.Boolean,
        WireType.Guid => new ValueTypeRef(ValueTypeNames.Guid),
        // Respect has no enum value type by design: a closed set is a string plus AllowedValues.
        // The declaration carries no member list, so the set stays invisible to the parser and to
        // help, and a bad value is caught when the input record is built instead.
        WireType.Enum => ValueTypeRef.String,
        WireType.Id => ValueTypeRef.String,
        _ => ValueTypeRef.String,
    };

    private static CompletionHint? MapCompletionHint(ParamDeclaration p)
    {
        if (string.IsNullOrEmpty(p.CompleterTypeName))
            return null;

        var key = p.CompleterTypeName.Contains(',')
            ? p.CompleterTypeName[..p.CompleterTypeName.IndexOf(',')].Split('.').Last()
            : p.CompleterTypeName;

        return new CompletionHint { Kind = CompletionKind.Custom, Provider = key };
    }

    // ──────────────────── ICommand<TIn,TOut> → ICommandHandler ────────────────────

    internal sealed class PluginHandler : ICommandHandler
    {
        /// <summary>How a result becomes the envelope's <c>data</c>: camelCase members and enum
        /// names as strings — the shape <c>--json</c> has emitted since the first release.
        /// Reflection-based on purpose: the result type is only known at run time, which is also
        /// why the payload goes in as a <see cref="System.Text.Json.Nodes.JsonNode"/> rather than
        /// through the source-generated overload.</summary>
        private static readonly JsonSerializerOptions MachineJson = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() },
        };

        private readonly PluginHost _host;
        private readonly PluginId _pluginId;
        private readonly AbiCommandId _commandId;
        private readonly CommandDeclaration _declaration;
        private readonly Type _tIn;

        public PluginHandler(
            PluginHost host, PluginId pluginId, AbiCommandId commandId,
            CommandDeclaration declaration, Type tIn)
        {
            _host = host;
            _pluginId = pluginId;
            _commandId = commandId;
            _declaration = declaration;
            _tIn = tIn;
        }

        public async ValueTask<CommandResult> ExecuteAsync(
            CommandContext context, CancellationToken cancellationToken)
        {
            object input;
            try
            {
                input = BuildInput(context.Values);
            }
            catch (InvalidValueException ex)
            {
                // Something the user typed, not a fault inside the command: exit 2, not exit 1.
                return CommandResult.Failure(
                    Diagnostic.Error(DiagnosticCodes.InvalidValue, ex.Message), ExitCodes.UsageError);
            }

            // Nothing is caught around the command itself. InProcessInvoker already maps an
            // interrupt to exit 130 and any other throw to RCL3002 with the exception type in the
            // message, and it honours RethrowHandlerExceptions so a debugger can see the throw. A
            // catch here would turn an interrupt into a plain failure and take that switch away.
            var result = await _host.DispatchObjectAsync(
                _pluginId, _commandId, input, cancellationToken);

            if (result is not null)
            {
                if (context.Output.IsMachineReadable)
                {
                    // In machine mode the envelope owns standard output, and the UiKit renderers
                    // write to the process console instead of going through IOutput — a table
                    // drawn here would tear the JSON in half. So the result is handed over as
                    // data and nothing is drawn at all.
                    context.Output.SetData(
                        JsonSerializer.SerializeToNode(result, result.GetType(), MachineJson));
                }
                else if (RendererRegistry.Default.TryGet(result.GetType()) is { } renderer)
                {
                    // The shared UiKit registry: a typed renderer when the plugin registered one.
                    await renderer(result, cancellationToken);
                }
                else
                {
                    await Fallback.RenderAsync(result, cancellationToken);
                }
            }

            return CommandResult.Success;
        }

        /// <summary>Builds the command's <c>TIn</c> out of the parsed values: each constructor
        /// parameter is paired with the property of the same name, and the wire name is read from
        /// that property's own binding attribute — the same text <c>CommandDeclarationBuilder</c>
        /// built the declaration from. Deriving the name from the CLR name instead agrees with the
        /// declaration only by luck and disagrees in silence: the lookup misses and the command
        /// receives a default value it never asked for.</summary>
        /// <exception cref="InvalidValueException">A value on the command line cannot become the
        /// type the parameter declares.</exception>
        /// <exception cref="InvalidOperationException">The input record itself is malformed — a
        /// registration-time fault that reached the runtime.</exception>
        private object BuildInput(IParsedValues values)
        {
            var ctor = _tIn.GetConstructors(BindingFlags.Public | BindingFlags.Instance).Single();
            var parameters = ctor.GetParameters();
            var args = new object?[parameters.Length];

            for (var i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                var property = _tIn.GetProperty(
                    parameter.Name!, BindingFlags.Public | BindingFlags.Instance)
                    ?? throw new InvalidOperationException(
                        $"command '{_commandId.Value}': constructor parameter '{parameter.Name}' " +
                        $"of {_tIn.Name} has no matching property, so its wire name is unknown.");

                args[i] = Resolve(values, parameter, WireName(property));
            }

            return ctor.Invoke(args);
        }

        /// <summary>The wire name of one input property, by the same rules the declaration used:
        /// an argument's name verbatim, an option's or flag's long name without its dashes.</summary>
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

        private object? Resolve(IParsedValues values, ParameterInfo parameter, string wireName)
        {
            if (!values.TryGetRawValue(wireName, out var raw) || raw is null)
            {
                return parameter.HasDefaultValue
                    ? parameter.DefaultValue
                    : parameter.ParameterType.IsValueType
                        ? Activator.CreateInstance(parameter.ParameterType) : null;
            }

            // Respect already converted the token to the value type the descriptor named. Enums
            // and id-types were declared as plain strings there, so they are the two left to build.
            var declared = _declaration.Params.FirstOrDefault(p => p.Name == wireName);
            return declared?.WireType switch
            {
                WireType.Enum => ToEnum(parameter.ParameterType, raw, wireName),
                WireType.Id => ToId(declared, raw, wireName),
                _ => raw,
            };
        }

        /// <summary>Case-insensitive by design — <c>--mode careful</c> is how a shell user writes
        /// it. A numeric string that lands outside the enum is refused rather than cast.</summary>
        private static object ToEnum(Type target, object raw, string wireName)
        {
            var text = raw as string ?? raw.ToString()!;
            if (Enum.TryParse(target, text, ignoreCase: true, out var value)
                && value is not null && Enum.IsDefined(target, value))
            {
                return value;
            }

            throw new InvalidValueException(
                $"'{text}' is not a valid value for '{wireName}'. " +
                $"Expected one of: {string.Join(", ", Enum.GetNames(target))}.");
        }

        private static object ToId(ParamDeclaration declared, object raw, string wireName)
        {
            var idType = declared.IdTypeName is { Length: > 0 } name
                ? Type.GetType(name, throwOnError: false)
                : null;
            if (idType is null)
                throw new InvalidOperationException(
                    $"parameter '{wireName}' declares id type '{declared.IdTypeName}', which this " +
                    "process cannot load.");

            var text = raw as string ?? raw.ToString()!;
            try
            {
                return Activator.CreateInstance(idType, text)!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException inner)
            {
                // An id type that validates its own text makes a bad value a usage error.
                throw new InvalidValueException($"'{text}' is not a valid {idType.Name}: {inner.Message}");
            }
        }

        /// <summary>A value on the command line that cannot become the type it is bound to. Held
        /// apart from every other fault so that it can answer with exit 2 instead of exit 1.</summary>
        private sealed class InvalidValueException(string message) : Exception(message);
    }

    // ──────────────────── ICompletionSource → ICompletionProvider ─────────────────

    internal sealed class CompletionProviderAdapter : ICompletionProvider
    {
        private readonly PluginHost _host;
        private readonly Type _sourceType;
        private readonly PluginId _pluginId;

        public CompletionProviderAdapter(
            PluginHost host, Type sourceType, PluginId pluginId, string name)
        {
            _host = host;
            _sourceType = sourceType;
            _pluginId = pluginId;
            Name = name;
        }

        public string Name { get; }

        public async ValueTask<ImmutableArray<CompletionItem>> GetItemsAsync(
            CompletionContext context, CancellationToken cancellationToken)
        {
            var source = (ICompletionSource)ActivatorUtilities.CreateInstance(
                _host.Services(_pluginId), _sourceType);

            var siblingValues = new Dictionary<string, object?>();
            foreach (var v in context.Values)
                siblingValues[v.Name] = v.Value;

            var request = new Re.Contracts.Commands.CompletionRequest(context.Word, siblingValues, null);

            var results = await source.CompleteAsync(request, cancellationToken);
            return results.Select(r => CompletionItem.For(r)).ToImmutableArray();
        }
    }

    // ──────────────────── ICommandProvider from PluginHost ────────────────────────

    internal sealed class PluginCommandProvider : ICommandProvider
    {
        private readonly PluginHost _host;
        private readonly PluginId _pluginId;

        public PluginCommandProvider(PluginHost host, PluginId pluginId)
        {
            _host = host;
            _pluginId = pluginId;
            SourceId = pluginId.Value;
        }

        public string SourceId { get; }

        public ValueTask<IReadOnlyList<CommandContribution>> GetCommandsAsync(
            CancellationToken cancellationToken)
        {
            var declarations = _host.Declarations(_pluginId);
            return ValueTask.FromResult(ToContributions(_pluginId, declarations));
        }
    }
}
