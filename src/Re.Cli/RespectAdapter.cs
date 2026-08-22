#pragma warning disable CS1591 // Bridge adapter — public members documented at class level
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Immutable;
using System.Reflection;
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
public static class RespectAdapter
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
        };
    }

    // ───────────────── ABI id → Respect id, mount path and provider key ───────────

    /// <summary>Where an ABI command id lands in the Respect tree: the translated id, the
    /// namespace prefix it starts with, and the path words the user actually types. Derived once
    /// so the descriptor, the handler key and the completion provider key cannot drift apart —
    /// a mismatch between any two of them is silent, not a startup failure.</summary>
    public readonly record struct CommandRoute(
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
        Short = p.ShortName is { Length: 1 } s ? s[0] : null,
        ValueType = MapWireType(p),
        Arity = Arity.ExactlyOne,
        Summary = p.Help,
        Completion = MapCompletionHint(p),
    };

    private static OptionDescriptor ToFlag(ParamDeclaration p) => new()
    {
        Name = p.Name,
        Short = p.ShortName is { Length: 1 } s ? s[0] : null,
        ValueType = ValueTypeRef.Boolean,
        Arity = Arity.Zero,
        Summary = p.Help,
        SupportsNegation = true,
    };

    private static ValueTypeRef MapWireType(ParamDeclaration p) => p.WireType switch
    {
        WireType.String => ValueTypeRef.String,
        WireType.Int32 => ValueTypeRef.Int32,
        WireType.Boolean => ValueTypeRef.Boolean,
        WireType.Guid => new ValueTypeRef(ValueTypeNames.Guid),
        WireType.Enum => new ValueTypeRef(ValueTypeNames.String), // closed set via AllowedValues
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

    public sealed class PluginHandler : ICommandHandler
    {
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
            try
            {
                var input = BuildInput(context.Values);
                var result = await _host.DispatchObjectAsync(
                    _pluginId, _commandId, input, cancellationToken);

                // Render through the shared UiKit registry (typed renderer or fallback).
                if (result is not null)
                {
                    var resultType = result.GetType();
                    if (RendererRegistry.Default.TryGet(resultType) is { } renderer)
                        await renderer(result, cancellationToken);
                    else
                        await Fallback.RenderAsync(result, cancellationToken);
                }

                return CommandResult.Success;
            }
            catch (Exception ex)
            {
                return CommandResult.Failure(
                    Diagnostic.Error("command.failed", ex.Message), ExitCodes.Failure);
            }
        }

        private object BuildInput(IParsedValues values)
        {
            var ctor = _tIn.GetConstructors(BindingFlags.Public | BindingFlags.Instance).Single();
            var args = new object?[ctor.GetParameters().Length];
            var props = _tIn.GetProperties(BindingFlags.Public | BindingFlags.Instance);

            for (var i = 0; i < args.Length; i++)
            {
                var param = ctor.GetParameters()[i];
                var wireName = Kebab(param.Name!);
                args[i] = ResolveValue(values, props, param, wireName);
            }

            return ctor.Invoke(args);
        }

        private object? ResolveValue(
            IParsedValues values, PropertyInfo[] props,
            ParameterInfo param, string wireName)
        {
            // Game context injection: if the command declares "game" and --game was
            // parsed as a global option, inject it when the param wasn't supplied.
            if (wireName == "game" && !values.WasSpecified(wireName))
            {
                if (values.TryGetRawValue("game", out var g) && g is string gs)
                    return gs;
            }

            if (!values.TryGetRawValue(wireName, out var raw))
            {
                return param.HasDefaultValue
                    ? param.DefaultValue
                    : param.ParameterType.IsValueType
                        ? Activator.CreateInstance(param.ParameterType) : null;
            }

            // Resolve enum and id-type conversions from the declaration.
            var paramDecl = _declaration.Params
                .FirstOrDefault(p => p.Name == wireName);
            if (paramDecl is null) return raw;

            var targetType = props
                .FirstOrDefault(p => Kebab(p.Name) == wireName)?.PropertyType
                ?? param.ParameterType;

            return paramDecl.WireType switch
            {
                WireType.Enum => Enum.Parse(targetType, (string)raw!),
                WireType.Id when !string.IsNullOrEmpty(paramDecl.IdTypeName)
                    => Activator.CreateInstance(
                        Type.GetType(paramDecl.IdTypeName!, throwOnError: false) ?? throw new InvalidOperationException($"Unknown id type '{paramDecl.IdTypeName}'"),
                        (string)raw!)!,
                _ => raw!,
            };
        }

        private static string Kebab(string name)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var ch in name)
            {
                if (char.IsUpper(ch) && sb.Length > 0) sb.Append('-');
                sb.Append(char.ToLowerInvariant(ch));
            }
            return sb.ToString();
        }
    }

    // ──────────────────── ICompletionSource → ICompletionProvider ─────────────────

    public sealed class CompletionProviderAdapter : ICompletionProvider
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

    public sealed class PluginCommandProvider : ICommandProvider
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
