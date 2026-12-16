using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Re.Abi;
using Re.Cli.UiKit;
using Re.Product;
using Re.Vocab.Core;
using Re.Contracts.Commands;
using Re.Host;
using Respect.CommandLine;
using Spectre.Console;
using AbiCommandId = Re.Abi.CommandId;
using AbiVisibility = Re.Abi.CommandVisibility;
using AbiCompletionRequest = Re.Contracts.Commands.CompletionRequest;
using RespectCommandId = Respect.CommandLine.CommandId;

namespace Re.Cli;

/// <summary>Bridges the plugin model to Respect.CommandLine: declarations become
/// contributions, commands become handlers, completers become providers.</summary>
internal static class RespectAdapter
{
    /// <summary>Machine-readable shape: camelCase members and enum names as strings — the
    /// output contract since the first release; reflection-based because the result type is
    /// known only at run time.</summary>
    private static readonly JsonSerializerOptions MachineJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static IReadOnlyList<CommandContribution> ToContributions(
        PluginId pluginId, IReadOnlyList<CommandDeclaration> declarations)
    {
        var result = new List<CommandContribution>(declarations.Count);
        foreach (var decl in declarations)
        {
            // A malformed id or descriptor is a registration fault for that one declaration, not
            // for the plugin: it is dropped here so the registry never reports what the surface
            // already admitted a diagnostic for, and the rest of the plugin stays live.
            if (!TryRoute(decl.Id, out var route, out _))
                continue;

            var contribution = ToContribution(pluginId, decl, route);
            if (!DescriptorValidator.Validate(contribution.Descriptor).IsValid)
                continue;

            result.Add(contribution);
        }

        return result;
    }

    public static CommandContribution ToContribution(PluginId pluginId, CommandDeclaration decl)
        => ToContribution(pluginId, decl, Route(decl.Id));

    internal static CommandContribution ToContribution(
        PluginId pluginId, CommandDeclaration decl, CommandRoute route)
    {
        var arguments = new List<ArgumentDescriptor>();
        var options = new List<OptionDescriptor>();

        foreach (var p in decl.Params)
        {
            switch (p.Kind)
            {
                case ParamKind.Argument:
                    arguments.Add(ToArgument(pluginId, route.Id, p));
                    break;
                case ParamKind.Option:
                    options.Add(ToOption(pluginId, route.Id, p));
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
            Description = decl.Description,
            Examples = decl.Examples is null
                ? []
                : [.. decl.Examples.Select(example => new ExampleDescriptor { CommandLine = example })],
            Visibility = decl.Visibility switch
            {
                AbiVisibility.Hidden => Respect.CommandLine.CommandVisibility.Hidden,
                AbiVisibility.Deprecated => Respect.CommandLine.CommandVisibility.Deprecated,
                _ => Respect.CommandLine.CommandVisibility.Normal,
            },
            DeprecationMessage = decl.Visibility == AbiVisibility.Deprecated
                || decl.Stability == Stability.Deprecated
                ? "This command is deprecated." : null,
            PayloadType = string.IsNullOrWhiteSpace(decl.PayloadType) ? null : decl.PayloadType,
            Execution = decl.Execution == CommandExecution.ReadOnly
                ? CommandExecutionMode.ReadOnly
                : CommandExecutionMode.Standard,
            Effects = MapEffects(decl),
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

    /// <summary>Where an ABI command id lands in the Respect tree; derived once so the
    /// descriptor, the handler key and the completion provider key cannot drift apart.</summary>
    internal readonly record struct CommandRoute(
        RespectCommandId Id, string Prefix, ImmutableArray<string> Path)
    {
        /// <summary>The word the command answers to.</summary>
        public string Name => Path[^1];

        /// <summary>The route this command mounts under; empty for a root command.</summary>
        public ImmutableArray<string> ParentPath =>
            Path.Length > 1 ? Path.RemoveAt(Path.Length - 1) : [];

        /// <summary>The id of the group covering the first <paramref name="depth"/> path words;
        /// used to synthesize undeclared ancestors.</summary>
        public RespectCommandId Ancestor(int depth) => new(Compose(Prefix, Path.Take(depth)));
    }

    /// <summary>Splits an ABI command id into its namespace prefix and path words through
    /// <see cref="CommandPath.TryParse"/>: with a <c>/</c> the local part follows it, otherwise
    /// the first dotted segment is the namespace; dots in the local part are the command path
    /// (<c>re.cli/game.select</c> is <c>rl game select</c>).</summary>
    /// <param name="id">The ABI command id.</param>
    /// <param name="route">Where the command lands, on success.</param>
    /// <param name="error">Why the id cannot be routed, or <see langword="null"/> on success.</param>
    /// <returns><see langword="true"/> when the id translates to a Respect route.</returns>
    public static bool TryRoute(AbiCommandId id, out CommandRoute route, out string? error)
    {
        route = default;
        var value = id.Value ?? string.Empty;

        if (!CommandPath.TryParse(value, out var prefix, out var path, out error))
            return false;

        var composed = Compose(prefix, path);
        if (!RespectCommandId.TryCreate(composed, out var respectId, out var respectError))
        {
            error = $"command id '{value}' does not translate to a Respect command id: {respectError}";
            return false;
        }

        route = new CommandRoute(respectId, prefix, path);
        return true;
    }

    /// <summary>Where an ABI command id lands in the Respect tree.</summary>
    /// <exception cref="InvalidOperationException">The id is not a valid command id, or does not
    /// translate to a valid Respect command id. Thrown at registration, never during a run.</exception>
    public static CommandRoute Route(AbiCommandId id)
    {
        if (TryRoute(id, out var route, out var error))
            return route;

        throw new InvalidOperationException(error);
    }

    /// <summary>The Respect id for an ABI command id — the single place <c>/</c> becomes <c>.</c>.</summary>
    public static RespectCommandId ToRespectId(AbiCommandId id) => Route(id).Id;

    /// <summary>The completion provider key for one (plugin, command, parameter); the same string
    /// is written into the descriptor's hint and used to register the provider. The plugin is part
    /// of it because provider names are one flat namespace while command ids are per plugin.</summary>
    public static string ProviderName(PluginId pluginId, AbiCommandId id, string paramName)
        => ProviderName(pluginId, ToRespectId(id), paramName);

    private static string ProviderName(
        PluginId pluginId, RespectCommandId id, string paramName)
        => $"{pluginId.Value}:{id.Value}:{paramName}";

    private static string Compose(string prefix, IEnumerable<string> segments)
    {
        var tail = string.Join('.', segments);
        return prefix.Length == 0 ? tail : $"{prefix}.{tail}";
    }

    private static ArgumentDescriptor ToArgument(
        PluginId pluginId, RespectCommandId commandId, ParamDeclaration p) => new()
    {
        Name = p.Name,
        ValueType = MapWireType(p),
        Arity = p.Required ? Arity.ExactlyOne : Arity.ZeroOrOne,
        AllowedValues = AllowedValues(p),
        Summary = p.Help,
        Completion = MapCompletionHint(pluginId, commandId, p),
        Effects = MapEffect(p.Effect),
    };

    private static OptionDescriptor ToOption(
        PluginId pluginId, RespectCommandId commandId, ParamDeclaration p) => new()
    {
        Name = p.Name,
        Short = ShortName(p),
        ValueType = MapWireType(p),
        // Option arity is values-per-use, not presence; Required is a separate flag and must be
        // carried over or a mandatory option silently becomes optional.
        Arity = Arity.ExactlyOne,
        Required = p.Required,
        AllowedValues = AllowedValues(p),
        Summary = p.Help,
        Completion = MapCompletionHint(pluginId, commandId, p),
        DependsOn = Requirements(p),
        Effects = MapEffect(p.Effect),
    };

    private static ImmutableArray<string> Requirements(ParamDeclaration p) =>
        p.Requires is { Length: > 0 } values
            ? [.. values
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.TrimStart('-'))]
            : [];

    private static OptionDescriptor ToFlag(ParamDeclaration p) => new()
    {
        Name = p.Name,
        Short = ShortName(p),
        ValueType = ValueTypeRef.Boolean,
        Arity = Arity.Zero,
        Summary = p.Help,
        DependsOn = Requirements(p),
        Effects = MapEffect(p.Effect),
    };

    private static CommandEffect MapEffects(CommandDeclaration declaration)
    {
        var effects = CommandEffect.None;
        foreach (var parameter in declaration.Params)
            effects |= MapEffect(parameter.Effect);
        return effects;
    }

    private static CommandEffect MapEffect(ParamEffect effect)
    {
        var mapped = CommandEffect.None;
        if ((effect & ParamEffect.Network) != 0)
            mapped |= CommandEffect.Network;
        if ((effect & ParamEffect.Process) != 0)
            mapped |= CommandEffect.Process;
        if ((effect & ParamEffect.Write) != 0)
            mapped |= CommandEffect.FileWrite;
        if ((effect & ParamEffect.Delete) != 0)
            mapped |= CommandEffect.FileDelete;
        return mapped;
    }

    /// <summary>The short alias as a bare character; the ABI documents it with its dash, which is
    /// trimmed here.</summary>
    private static char? ShortName(ParamDeclaration p)
        => p.ShortName?.TrimStart('-') is { Length: 1 } s ? s[0] : null;

    /// <summary>The closed set a parameter accepts, as Respect's completion and help consume it: an
    /// enum's tokens become <see cref="ArgumentDescriptor.AllowedValues"/>, which the completion
    /// engine offers directly — no provider, no network — before it consults any hint. Empty for
    /// everything else, so an open value stays open.</summary>
    private static ImmutableArray<string> AllowedValues(ParamDeclaration p)
        => p.EnumValues is { Length: > 0 } values ? [.. values] : [];

    private static ValueTypeRef MapWireType(ParamDeclaration p) => p.WireType switch
    {
        WireType.String => ValueTypeRef.String,
        WireType.Int32 => ValueTypeRef.Int32,
        WireType.Boolean => ValueTypeRef.Boolean,
        WireType.Guid => new ValueTypeRef(ValueTypeNames.Guid),
        // Respect has no enum value type by design: a closed set is a string plus AllowedValues
        // (populated from the declaration's EnumValues above), and a bad value is caught when the
        // input record is built.
        WireType.Enum => ValueTypeRef.String,
        WireType.Id => ValueTypeRef.String,
        _ => ValueTypeRef.String,
    };

    /// <summary>The Respect completion hint for a parameter: an explicit completer first, then
    /// the host's file/directory control so shell completion offers paths without a provider.</summary>
    private static CompletionHint? MapCompletionHint(
        PluginId pluginId, RespectCommandId commandId, ParamDeclaration p)
    {
        if (!string.IsNullOrEmpty(p.CompleterTypeName))
        {
            return new CompletionHint
            {
                Kind = CompletionKind.Custom,
                Provider = ProviderName(pluginId, commandId, p.Name),
            };
        }

        return p.Control switch
        {
            ParamControl.File => new CompletionHint { Kind = CompletionKind.File },
            ParamControl.Directory => new CompletionHint { Kind = CompletionKind.Directory },
            _ => null,
        };
    }

    /// <summary>Machine-readable stdout is the envelope: the result is handed over as data and
    /// nothing is drawn there. The declaration's payload type is part of that data, so a surface
    /// never has to infer which shape it received from the command it happened to run.</summary>
    private static CommandResult RenderMachineResult(
        CommandContext context, ApplicationOptions options, CommandDeclaration declaration, object result)
    {
        var node = JsonSerializer.SerializeToNode(result, result.GetType(), MachineJson);
        if (node is JsonObject obj && declaration.PayloadType is { Length: > 0 } payloadType)
        {
            obj["payloadType"] = payloadType;
            if (!obj.ContainsKey("schemaVersion"))
                obj["schemaVersion"] = LauncherContract.Version;
        }
        WriteMachineFailure(result, context.Output);
        return CompleteResult(result, options.Name).WithData(node);
    }

    private static async Task<CommandResult> RenderResultAsync(CommandContext context, ApplicationOptions options,
        CommandDeclaration declaration, object result, CancellationToken ct)
    {
        if (context.Output.IsMachineReadable)
            return RenderMachineResult(context, options, declaration, result);

        using var writer = new StringWriter();
        var console = PageChrome.ConsoleFor(writer, context.Output.Width, context.Output.SupportsColor);
        var path = string.Join(' ', new[] { options.Name }.Concat(context.CommandPath));
        var succeeded = result is not ICommandOutcome { Succeeded: false };
        ResultLayout.Write(console, new Rows(PageChrome.Route(console, path, failed: !succeeded), Text.Empty));
        switch (result)
        {
            case IFetchPresentable fetch:
                FetchRenderer.Render(console, fetch.Fetch());
                break;
            case ProductCommandResult { Succeeded: true, Payload: LauncherCommandCatalog catalog }:
                CommandManual.Catalog(console, catalog, options.Name);
                break;
            case IRichlyPresentable rich:
                RichRenderer.Render(console, rich.Present());
                break;
            case IPresentableResult presentable:
                var fields = presentable.Describe().Select(f => (f.Label, f.Value)).ToArray();
                var title = fields.Any(f => f.Label == "Consent") ? "Preview" : declaration.Summary;
                Fallback.RenderFields(console, fields, succeeded, title);
                if (!succeeded && !fields.Any(f => f.Label is "Next" or "Advice"))
                {
                    var next = (result as ProductCommandResult)?.Error?.Next;
                    if (string.IsNullOrWhiteSpace(next) && !fields.Any(f => f.Value?.Contains("rl ", StringComparison.Ordinal) == true))
                        next = path + " --help";
                    if (!string.IsNullOrWhiteSpace(next))
                        ResultLayout.Write(console, new Rows(Text.Empty, PageChrome.Next(next, console.Profile.Width)));
                }
                break;
            default:
                await Fallback.RenderAsync(console, result, ct);
                break;
        }

        // The renderer writes one complete page; sending it through IOutput keeps a worker
        // process independent of the host's stdout and preserves --json/redirection semantics.
        context.Output.Write(writer.ToString());
        return CompleteResult(result, options.Name);
    }

    /// <summary>Renders one already-computed product result for a passive host-owned command
    /// without building a Respect application or querying a live plugin host. Machine output is
    /// the same envelope (payloadType/schemaVersion over the result JSON); text uses the same
    /// ResultLayout/RichRenderer/Fallback writers as active commands.</summary>
    internal static async Task<int> RenderPassiveResultAsync(
        object result,
        string commandPath,
        string? payloadType,
        string title,
        ApplicationOptions options,
        bool machineReadable,
        bool supportsColor,
        int width,
        TextWriter output,
        CancellationToken ct,
        string? commandId = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        if (machineReadable)
        {
            var node = JsonSerializer.SerializeToNode(result, result.GetType(), MachineJson);
            if (node is JsonObject obj && payloadType is { Length: > 0 })
            {
                obj["payloadType"] = payloadType;
                if (!obj.ContainsKey("schemaVersion"))
                    obj["schemaVersion"] = LauncherContract.Version;
            }

            var exitCode = result is ICommandOutcome { Succeeded: false }
                ? ExitCodes.Failure
                : ExitCodes.Success;
            var command = commandPath.StartsWith("rl ", StringComparison.Ordinal)
                ? commandPath[3..]
                : commandPath;
            var envelope = new OutputEnvelope
            {
                ContractVersion = OutputEnvelope.CurrentVersion,
                Command = command,
                CommandId = commandId is { Length: > 0 } ? new RespectCommandId(commandId) : null,
                Status = OutputEnvelope.StatusFor(exitCode),
                ExitCode = exitCode,
                Data = node,
                NextCommands = [],
                Diagnostics = [],
            };
            output.WriteLine(envelope.ToJsonString());
            return exitCode;
        }

        using var writer = new StringWriter();
        var console = PageChrome.ConsoleFor(writer, width, supportsColor);
        var succeeded = result is not ICommandOutcome { Succeeded: false };
        ResultLayout.Write(console, new Rows(PageChrome.Route(console, commandPath, failed: !succeeded), Text.Empty));
        switch (result)
        {
            case IFetchPresentable fetch:
                FetchRenderer.Render(console, fetch.Fetch());
                break;
            case IRichlyPresentable rich:
                RichRenderer.Render(console, rich.Present());
                break;
            case IPresentableResult presentable:
                var fields = presentable.Describe().Select(f => (f.Label, f.Value)).ToArray();
                Fallback.RenderFields(console, fields, succeeded, title);
                break;
            default:
                await Fallback.RenderAsync(console, result, ct).ConfigureAwait(false);
                break;
        }

        output.Write(writer.ToString());
        return succeeded ? ExitCodes.Success : ExitCodes.Failure;
    }

    private static CommandResult CompleteResult(object result, string applicationName)
    {
        var outcome = result is ICommandOutcome { Succeeded: false }
            ? CommandResult.FromExitCode(ExitCodes.Failure)
            : CommandResult.Success;
        if (result is ProductCommandResult { Error.Next: { Length: > 0 } next }
            && TryNextCommand(next, applicationName, out var continuation))
            outcome = outcome.WithNext(continuation);
        return outcome;
    }

    /// <summary>Turns a product error's <c>Next</c> command line into Respect's structured
    /// continuation hint only when it is an invocation of this program; prose advice stays in the
    /// result fields instead of being guessed into argv.</summary>
    private static bool TryNextCommand(string text, string applicationName, out NextCommand command)
    {
        command = null!;
        var trimmed = text.Trim();
        if (!trimmed.StartsWith(applicationName + " ", StringComparison.Ordinal)
            && !trimmed.StartsWith("rl ", StringComparison.Ordinal))
            return false;
        var tokenized = CommandLineTokenizer.Tokenize(trimmed);
        if (tokenized.HasErrors)
            return false;
        var tokens = tokenized.Tokens;
        if (tokens.Length < 2
            || (!string.Equals(tokens[0], applicationName, StringComparison.Ordinal)
                && !string.Equals(tokens[0], "rl", StringComparison.Ordinal)))
            return false;
        command = new NextCommand
        {
            Command = tokens[1],
            Arguments = [.. tokens.Skip(2)],
        };
        return true;
    }

    /// <summary>Machine-readable stdout is the envelope; a failed outcome still needs one
    /// actionable line on stderr so a script that ignores the envelope is not silent. The message
    /// comes from the result's own fields, never from a second source that could disagree with
    /// the JSON.</summary>
    private static void WriteMachineFailure(object result, IOutput output)
    {
        if (result is not ICommandOutcome { Succeeded: false })
            return;

        var message = result is IPresentableResult presentable
            ? presentable.Describe()
                .FirstOrDefault(field => field.Label is "Error" or "Finding" or "Refusal"
                    or "Reason")
                .Value
            : null;
        output.WriteErrorLine(
            "rl: error: "
            + (string.IsNullOrWhiteSpace(message)
                ? "command reported failure; inspect the JSON envelope."
                : message.Trim()));
    }

    /// <summary>Executes a command owned by a live <see cref="IDynamicCommandSource"/>. The
    /// declaration was admitted through the static route and descriptor checks, so the handler
    /// only builds an invocation and renders the same way a plugin command does.</summary>
    internal sealed class DynamicCommandHandler : ICommandHandler
    {
        private readonly IDynamicCommandSource _source;
        private readonly CommandDeclaration _declaration;
        private readonly ApplicationOptions _options;

        public DynamicCommandHandler(
            IDynamicCommandSource source, CommandDeclaration declaration, ApplicationOptions options)
        {
            _source = source;
            _declaration = declaration;
            _options = options;
        }

        public async ValueTask<CommandResult> ExecuteAsync(
            CommandContext context, CancellationToken cancellationToken)
        {
            DynamicCommandInvocation invocation;
            try
            {
                invocation = BuildInvocation(context.Values, context.Output.IsMachineReadable);
            }
            catch (InvalidValueException ex)
            {
                // Something the user typed, not a fault inside the source: exit 2, not exit 1.
                return CommandResult.Failure(
                    Diagnostic.Error(DiagnosticCodes.InvalidValue, ex.Message), ExitCodes.UsageError);
            }

            var result = await _source.ExecuteAsync(invocation, cancellationToken);

            if (result is not null)
                return await RenderResultAsync(context, _options, _declaration, result, cancellationToken);

            return CommandResult.Success;
        }

        /// <summary>Collects every declared parameter, keeping the parsed wire value where one is
        /// bound. A flag that was not given is false rather than absent; an absent optional value
        /// stays absent, as the invocation contract states.</summary>
        private DynamicCommandInvocation BuildInvocation(
            IParsedValues values, bool machineReadable)
        {
            var declared = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var param in _declaration.Params)
            {
                if (values.TryGetRawValue(param.Name, out var raw) && raw is not null)
                {
                    declared[param.Name] = raw is bool boolValue && param.Kind == ParamKind.Flag
                        ? boolValue
                        : raw;
                    continue;
                }

                if (param.Kind == ParamKind.Flag)
                    declared[param.Name] = false;
            }

            return new DynamicCommandInvocation(
                _declaration.Id.Value,
                declared,
                values.UnparsedTokens,
                machineReadable);
        }
    }

    internal sealed class PluginHandler : ICommandHandler
    {
        private readonly PluginHost _host;
        private readonly PluginId _pluginId;
        private readonly AbiCommandId _commandId;
        private readonly CommandDeclaration _declaration;
        private readonly Type _tIn;
        private readonly ApplicationOptions _options;

        public PluginHandler(
            PluginHost host, PluginId pluginId, AbiCommandId commandId,
            CommandDeclaration declaration, Type tIn, ApplicationOptions options)
        {
            _host = host;
            _pluginId = pluginId;
            _commandId = commandId;
            _declaration = declaration;
            _tIn = tIn;
            _options = options;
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

            // No catch here: InProcessInvoker already maps interrupt to exit 130 and throws to
            // RCL3002, and honours RethrowHandlerExceptions; a catch would take that away.
            var result = await _host.DispatchObjectAsync(
                _pluginId, _commandId, input, cancellationToken);

            if (result is not null)
                return await RenderResultAsync(context, _options, _declaration, result, cancellationToken);

            // A result that does not claim an outcome succeeded: read-only commands cannot fail
            // without throwing, and nothing should have to opt in to being fine.
            return CommandResult.Success;
        }

        /// <summary>Builds <c>TIn</c> from parsed values: each constructor parameter pairs with
        /// the same-named property, whose binding attribute supplies the wire name.</summary>
        /// <exception cref="InvalidValueException">A command-line value cannot become the
        /// parameter's type.</exception>
        /// <exception cref="InvalidOperationException">The input record is malformed — a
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

                args[i] = property.GetCustomAttribute<PassthroughAttribute>() is not null
                    ? values.UnparsedTokens.ToArray()
                    : Resolve(values, parameter, WireName(property));
            }

            return ctor.Invoke(args);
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

        private object? Resolve(IParsedValues values, ParameterInfo parameter, string wireName)
        {
            if (!values.TryGetRawValue(wireName, out var raw) || raw is null)
            {
                return parameter.HasDefaultValue
                    ? parameter.DefaultValue
                    : parameter.ParameterType.IsValueType
                        ? Activator.CreateInstance(parameter.ParameterType) : null;
            }

            // Respect already converted the token to the descriptor's value type; enums and
            // id-types were declared as plain strings, so they are built here.
            var declared = _declaration.Params.FirstOrDefault(p => p.Name == wireName);
            return declared?.WireType switch
            {
                WireType.Enum => ToEnum(parameter.ParameterType, raw, wireName),
                WireType.Id => ToId(declared, raw, wireName),
                _ => raw,
            };
        }

        /// <summary>Case-insensitive; a numeric string outside the enum is refused, not cast. An
        /// optional enum is spelled <c>Loader?</c>, so the nullable wrapper is unwrapped to the
        /// underlying enum before parsing.</summary>
        private static object ToEnum(Type target, object raw, string wireName)
        {
            target = Nullable.GetUnderlyingType(target) ?? target;
            var text = raw as string ?? raw.ToString()!;
            if (Enum.TryParse(target, text, ignoreCase: true, out var value)
                && value is not null && Enum.IsDefined(target, value))
            {
                return value;
            }

            throw new InvalidValueException(
                $"'{text}' is not a valid value for '{wireName}'. " +
                $"Expected one of: {string.Join(", ", Enum.GetNames(target).Select(n => n.ToLowerInvariant()))}.");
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
    }

    /// <summary>A command-line value that cannot become its bound type; answers exit 2, not 1.</summary>
    private sealed class InvalidValueException(string message) : Exception(message);

    /// <summary>Serves one parameter's completions by asking the host; the host stays the one
    /// place a plugin's code is resolved and run.</summary>
    internal sealed class CompletionProviderAdapter : ICompletionProvider
    {
        private readonly PluginHost _host;
        private readonly PluginId _pluginId;
        private readonly AbiCommandId _commandId;
        private readonly string _paramName;

        public CompletionProviderAdapter(
            PluginHost host,
            PluginId pluginId,
            AbiCommandId commandId,
            string paramName,
            RespectCommandId respectId)
        {
            _host = host;
            _pluginId = pluginId;
            _commandId = commandId;
            _paramName = paramName;
            Name = ProviderName(pluginId, respectId, paramName);
        }

        public string Name { get; }

        public async ValueTask<ImmutableArray<CompletionItem>> GetItemsAsync(
            CompletionContext context, CancellationToken cancellationToken)
        {
            var results = await _host.CompleteAsync(
                _pluginId, _commandId, _paramName, context.Word, CompletionValues(context), cancellationToken);
            return
            [
                .. results.Select(r => string.IsNullOrEmpty(r.Description)
                    ? CompletionItem.For(r.Value)
                    : CompletionItem.For(r.Value, r.Description)),
            ];
        }
    }

    /// <summary>Serves one dynamic parameter's completions by asking its source. The key is the
    /// same string the derived descriptor wrote into that parameter's completion hint.</summary>
    internal sealed class DynamicCompletionProvider : ICompletionProvider
    {
        private readonly IDynamicCommandSource _source;
        private readonly AbiCommandId _commandId;
        private readonly ParamDeclaration _parameter;

        public DynamicCompletionProvider(
            IDynamicCommandSource source,
            AbiCommandId commandId,
            ParamDeclaration parameter,
            RespectCommandId respectId)
        {
            _source = source;
            _commandId = commandId;
            _parameter = parameter;
            Name = ProviderName(new PluginId(source.Id), respectId, parameter.Name);
        }

        public string Name { get; }

        public async ValueTask<ImmutableArray<CompletionItem>> GetItemsAsync(
            CompletionContext context, CancellationToken cancellationToken)
        {
            var request = new DynamicCompletionRequest(
                _commandId.Value,
                _parameter.Name,
                new AbiCompletionRequest(context.Word, Siblings(context), Config: null));
            IReadOnlyList<CompletionCandidate> results;
            try
            {
                results = await ReCliApplication.QueryDynamicSourceAsync(
                    ct => _source.CompleteAsync(request, ct), cancellationToken);
            }
            catch (TimeoutException)
            {
                return [];
            }
            return
            [
                .. results.Select(r => string.IsNullOrEmpty(r.Description)
                    ? CompletionItem.For(r.Value)
                    : CompletionItem.For(r.Value, r.Description)),
            ];
        }

        /// <summary>The typed text of this parameter's declared dependencies, with a dependency
        /// nothing was typed for present as null — the same shape the host hands a static
        /// completer. Undeclared values are dropped so a source sees only what it asked for.</summary>
        private Dictionary<string, object?> Siblings(CompletionContext context)
        {
            var dependencies = _parameter.Dependencies;
            if (dependencies is null || dependencies.Length == 0)
                return new Dictionary<string, object?>(StringComparer.Ordinal);

            var typed = CompletionValues(context);
            var siblings = new Dictionary<string, object?>(dependencies.Length, StringComparer.Ordinal);
            foreach (var dependency in dependencies)
                siblings[dependency] = typed.TryGetValue(dependency, out var value) ? value : null;
            return siblings;
        }
    }

    /// <summary>The parsed values as text (the line is half-typed, so a conversion could fail
    /// with no channel to report it), keyed by wire name.</summary>
    private static Dictionary<string, object?> CompletionValues(CompletionContext context)
    {
        var values = new Dictionary<string, object?>(context.Values.Length, StringComparer.Ordinal);

        foreach (var value in context.Values)
        {
            values[value.Name] = value.Values.IsEmpty && value.IsOption
                ? value.Negated ? "false" : "true"
                : value.Value;
        }

        return values;
    }
}
