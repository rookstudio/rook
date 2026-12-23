using System.Collections.Immutable;
using System.Text.Json;
using Re.Abi;
using Re.Cli.UiKit;
using Re.Contracts.Commands;
using Re.Product.Api;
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

    /// <summary>Resolves a file or directory parameter value to an absolute path against the
    /// host's current directory before a dynamic invocation is built. Guest dispatch consent is
    /// derived from the invocation values and only accepts fully qualified selected paths, so a
    /// relative CLI path would otherwise not authorize its own input or output. Values that are
    /// already absolute, absent, empty, invalid or not file/directory controls are returned
    /// unchanged, preserving existing display, echo and refusal behavior.</summary>
    internal static object? NormalizeSelectedPathValue(ParamDeclaration parameter, object? value)
    {
        if (parameter.Control is not (ParamControl.File or ParamControl.Directory)
            || value is null)
        {
            return value;
        }

        return value switch
        {
            string text => NormalizePathText(text),
            JsonElement element => NormalizeJsonPathElement(element),
            IEnumerable<string> texts => NormalizePathStrings(texts),
            IEnumerable<object?> items => NormalizePathObjects(items),
            _ => value,
        };
    }

    private const int MaxSelectedPathLength = 4096;

    private static string NormalizePathText(string path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || path.Length > MaxSelectedPathLength
            || HasControlCharacter(path)
            || Path.IsPathFullyQualified(path))
        {
            return path;
        }

        try
        {
            var resolved = Path.GetFullPath(path);
            return Path.IsPathFullyQualified(resolved) ? resolved : path;
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    private static bool HasControlCharacter(string value)
    {
        foreach (var character in value)
        {
            if (character < ' ' || character == '\x7f')
                return true;
        }

        return false;
    }

    private static object NormalizeJsonPathElement(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            if (element.GetString() is not { } text)
                return element;

            var normalized = NormalizePathText(text);
            return ReferenceEquals(normalized, text)
                ? element
                : JsonSerializer.SerializeToElement(normalized);
        }

        if (element.ValueKind != JsonValueKind.Array)
            return element;

        var length = element.GetArrayLength();
        List<JsonElement>? normalizedItems = null;
        for (var index = 0; index < length; index++)
        {
            var item = element[index];
            var changed = false;
            if (item.ValueKind == JsonValueKind.String
                && item.GetString() is { } text)
            {
                var normalized = NormalizePathText(text);
                if (!ReferenceEquals(normalized, text))
                {
                    item = JsonSerializer.SerializeToElement(normalized);
                    changed = true;
                }
            }

            if (normalizedItems is not null)
            {
                normalizedItems.Add(item);
            }
            else if (changed)
            {
                normalizedItems = new List<JsonElement>(length);
                for (var previous = 0; previous < index; previous++)
                    normalizedItems.Add(element[previous]);
                normalizedItems.Add(item);
            }
        }

        return normalizedItems is null
            ? element
            : JsonSerializer.SerializeToElement(normalizedItems);
    }

    private static object NormalizePathStrings(IEnumerable<string> values)
    {
        var normalized = new List<string>();
        var changed = false;
        foreach (var text in values)
        {
            var resolved = NormalizePathText(text);
            changed |= !ReferenceEquals(resolved, text);
            normalized.Add(resolved);
        }

        return changed ? normalized.ToArray() : values;
    }

    private static object NormalizePathObjects(IEnumerable<object?> values)
    {
        var normalized = new List<object?>();
        var changed = false;
        foreach (var item in values)
        {
            var resolved = item is string text ? NormalizePathText(text) : item;
            changed |= !ReferenceEquals(resolved, item);
            normalized.Add(resolved);
        }

        return changed ? normalized.ToArray() : values;
    }

    /// <summary>The single result output path: resolve the presenter for the handler's result,
    /// turn it into the typed CLI boundary, and either write the machine envelope or draw one
    /// terminal page. There is no separate machine renderer and no field-label inspection.</summary>
    internal static Task<CommandResult> RenderResultAsync(
        CommandContext context,
        ApplicationOptions options,
        CommandDeclaration declaration,
        object result,
        CliPresenterRegistry presenters,
        NextActionResolver nextActions,
        CancellationToken ct)
    {
        // Dispatch lookup by result type only: the presenter owns payload serialization and
        // terminal drawing, so this runtime type check is neither reflection binding nor scraping.
        var presenter = presenters.Resolve(result.GetType());
        var presented = presenter.ToResult(result);
        var exitCode = CliExitCodes.Map(presented);
        var resolvedNext = nextActions.ResolveAll(presented.NextActions);

        if (context.Output.IsMachineReadable)
        {
            var outcome = new CommandResult
            {
                ExitCode = exitCode,
                NextCommands = [.. resolvedNext],
                Diagnostics = BuildDiagnostics(presented, nextActions),
            };
            if (presented.Data is not null)
                outcome = outcome.WithData(CliJson.ToNode(presented));
            WriteMachineFailure(presented, context.Output);
            return Task.FromResult(outcome);
        }

        using var writer = new StringWriter();
        var console = PageChrome.ConsoleFor(writer, context.Output.Width, context.Output.SupportsColor);
        var path = string.Join(' ', new[] { options.Name }.Concat(context.CommandPath));
        var succeeded = presented.Outcome == CliOutcome.Success;
        ResultLayout.Write(console, new Rows(PageChrome.Route(console, path, failed: !succeeded), Text.Empty));
        presenter.Render(
            console,
            result,
            presented,
            new CliRenderContext(options.Name, path, declaration.Summary, resolvedNext));

        // The renderer writes one complete page; sending it through IOutput keeps a worker
        // process independent of the host's stdout and preserves --json/redirection semantics.
        context.Output.Write(writer.ToString());
        return Task.FromResult(CommandResult.FromExitCode(exitCode));
    }

    /// <summary>Maps the typed boundary to Respect diagnostics: a structured refusal is one
    /// diagnostic with its evidence in <see cref="Diagnostic.Details"/>, and its typed actions
    /// resolve to structured continuations through the admitted command declarations.</summary>
    private static ImmutableArray<Diagnostic> BuildDiagnostics(
        ICliResult presented, NextActionResolver nextActions)
    {
        if (presented.Error is { } error)
        {
            var primary = new ApiDiagnostic(
                error.Code,
                ApiSeverity.Error,
                error.Message,
                Details: error.Details);
            var all = new List<ApiDiagnostic> { primary };
            if (error.Diagnostics is { Count: > 0 } nested)
            {
                foreach (var diagnostic in nested)
                {
                    if (string.Equals(diagnostic.Code, primary.Code, StringComparison.Ordinal)
                        && string.Equals(diagnostic.Message, primary.Message, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    all.Add(diagnostic);
                }
            }
            return [.. all.Select(diagnostic => ToDiagnostic(diagnostic, nextActions))];
        }

        if (presented.Diagnostics.Count > 0)
            return [.. presented.Diagnostics.Select(diagnostic => ToDiagnostic(diagnostic, nextActions))];

        return presented.Outcome == CliOutcome.Failure
            ? [Diagnostic.Error("command.failed", "The command did not succeed.")]
            : [];
    }

    private static Diagnostic ToDiagnostic(ApiDiagnostic diagnostic, NextActionResolver nextActions)
    {
        NextCommand? next = null;
        if (diagnostic.Actions is { Count: > 0 } actions)
        {
            foreach (var action in actions)
            {
                if (nextActions.Resolve(action) is { } resolved)
                {
                    next = resolved;
                    break;
                }
            }
        }

        return new Diagnostic
        {
            Code = diagnostic.Code,
            Severity = diagnostic.Severity switch
            {
                ApiSeverity.Error => DiagnosticSeverity.Error,
                ApiSeverity.Warning => DiagnosticSeverity.Warning,
                _ => DiagnosticSeverity.Info,
            },
            Message = diagnostic.Message,
            Target = diagnostic.Path,
            Remedy = diagnostic.Hint,
            NextCommand = next,
            Details = CliJson.ToElement(diagnostic.Details),
        };
    }

    /// <summary>Machine-readable stdout is the envelope; a failed outcome still needs one
    /// actionable line on stderr so a script that ignores the envelope is not silent. The message
    /// comes from the typed refusal or first error diagnostic, never from a label bag.</summary>
    private static void WriteMachineFailure(ICliResult presented, IOutput output)
    {
        if (presented.Outcome != CliOutcome.Failure)
            return;

        var message = presented.Error?.Message;
        if (string.IsNullOrWhiteSpace(message) && presented.Diagnostics.Count > 0)
        {
            message = presented.Diagnostics
                .FirstOrDefault(diagnostic => diagnostic.Severity == ApiSeverity.Error)?.Message
                ?? presented.Diagnostics[0].Message;
        }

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
        private readonly CliPresenterRegistry _presenters;
        private readonly NextActionResolver _nextActions;

        public DynamicCommandHandler(
            IDynamicCommandSource source,
            CommandDeclaration declaration,
            ApplicationOptions options,
            CliPresenterRegistry presenters,
            NextActionResolver nextActions)
        {
            _source = source;
            _declaration = declaration;
            _options = options;
            _presenters = presenters;
            _nextActions = nextActions;
        }

        public async ValueTask<CommandResult> ExecuteAsync(
            CommandContext context, CancellationToken cancellationToken)
        {
            var invocation = BuildInvocation(context.Values, context.Output.IsMachineReadable);

            var result = await _source.ExecuteAsync(invocation, cancellationToken);

            if (result is not null)
            {
                return await RenderResultAsync(
                    context, _options, _declaration, result, _presenters, _nextActions, cancellationToken);
            }

            return CommandResult.Success;
        }

        /// <summary>Collects every declared parameter, keeping the parsed wire value where one is
        /// bound. A flag that was not given is false rather than absent; an absent optional value
        /// stays absent, as the invocation contract states. Selected file and directory controls
        /// are resolved to absolute paths for guest dispatch consent.</summary>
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
                        : NormalizeSelectedPathValue(param, raw);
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
        private readonly PluginInputBinder _inputBinder;
        private readonly ApplicationOptions _options;
        private readonly CliPresenterRegistry _presenters;
        private readonly NextActionResolver _nextActions;

        public PluginHandler(
            PluginHost host,
            PluginId pluginId,
            AbiCommandId commandId,
            CommandDeclaration declaration,
            PluginInputBinder inputBinder,
            ApplicationOptions options,
            CliPresenterRegistry presenters,
            NextActionResolver nextActions)
        {
            _host = host;
            _pluginId = pluginId;
            _commandId = commandId;
            _declaration = declaration;
            _inputBinder = inputBinder;
            _options = options;
            _presenters = presenters;
            _nextActions = nextActions;
        }

        public async ValueTask<CommandResult> ExecuteAsync(
            CommandContext context, CancellationToken cancellationToken)
        {
            object input;
            try
            {
                input = _inputBinder.Bind(context.Values);
            }
            catch (CliInvalidValueException ex)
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
            {
                return await RenderResultAsync(
                    context, _options, _declaration, result, _presenters, _nextActions, cancellationToken);
            }

            // A result that does not claim an outcome succeeded: read-only commands cannot fail
            // without throwing, and nothing should have to opt in to being fine.
            return CommandResult.Success;
        }
    }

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
