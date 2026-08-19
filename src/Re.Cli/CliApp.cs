using System.Reflection;
using Re.Abi;
using Re.Cli.UiKit;
using Re.Contracts.Commands;
using Re.Host;

namespace Re.Cli;

/// <summary>The command-line entry point: strips global flags, parses argv against the
/// declarations aggregated from every installed plugin, builds the command's <c>TIn</c> from the
/// parsed values, dispatches through the host, and renders the result. Rendering is a format
/// choice, not a seam: <c>--json</c> switches from the Spectre terminal renderer to JSON, both of
/// which live here as concrete collaborators. The host must be built (plugins resolved and
/// activated) before the first run — plugin commands and the built-in ReCli commands are found
/// the same way, from the same registries.</summary>
public sealed class CliApp
{
    private readonly PluginHost _host;
    private readonly CommandLineParser _parser = new();
    private readonly SpectreRenderer _spectre = new();
    private readonly JsonRenderer _json = new();

    /// <summary>Creates the CLI over a live, built host.</summary>
    public CliApp(PluginHost host) => _host = host;

    /// <summary>Registers a typed renderer for one output type in the shared UiKit registry. A
    /// renderer decorates the fallback property table for a specific <c>TOut</c>; the CLI consults
    /// the registry before the reflective fallback. Equivalent to
    /// <see cref="RendererRegistry.Default"/>.Register — plugins register directly against the
    /// shared registry; this is the composition-root convenience.</summary>
    public void RegisterRenderer<TOut>(Action<TOut, CancellationToken> renderer)
        => _spectre.Register(renderer);

    /// <summary>Runs one command-line invocation, returning the process exit code: 0 on success
    /// (including <c>--help</c>), 1 on parse, resolution or command failure.</summary>
    public async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        var (positional, flags) = ExtractGlobalFlags(args);

        var declarations = new List<CommandDeclaration>();
        var sources = new Dictionary<CommandId, PluginId>();
        foreach (var plugin in _host.InstalledPlugins)
            foreach (var declaration in _host.Declarations(plugin.Id))
            {
                declarations.Add(declaration);
                sources.TryAdd(declaration.Id, plugin.Id);
            }

        if (flags.Help)
        {
            if (flags.Json)
                await _json.RenderHelpAsync(declarations, ct);
            else
                await _spectre.RenderHelpAsync(declarations, ct);
            return 0;
        }

        try
        {
            var parse = await _parser.ParseAsync(positional, declarations, ct);
            if (parse is not ParseResult.Ok ok)
            {
                var error = new CommandParseException(((ParseResult.Error)parse).Message);
                if (flags.Json)
                    await _json.RenderErrorAsync(error, ct);
                else
                    await _spectre.RenderErrorAsync(error, ct);
                return 1;
            }

            if (!sources.TryGetValue(ok.Id, out var source))
            {
                var error = new CommandParseException($"unknown command '{ok.Id.Value}'");
                if (flags.Json)
                    await _json.RenderErrorAsync(error, ct);
                else
                    await _spectre.RenderErrorAsync(error, ct);
                return 1;
            }

            var descriptor = _host.CommandDescriptor(source, ok.Id);
            var values = InjectContextFlag(ok.Values, descriptor.Declaration, flags.Game);
            var input = BuildInput(descriptor, values);
            var result = await _host.DispatchObjectAsync(source, ok.Id, input, ct);
            if (flags.Json)
                await _json.RenderResultAsync(result, descriptor.TOut, ct);
            else
                await _spectre.RenderResultAsync(result, descriptor.TOut, ct);
            return 0;
        }
        catch (Exception error)
        {
            if (flags.Json)
                await _json.RenderErrorAsync(error, ct);
            else
                await _spectre.RenderErrorAsync(error, ct);
            return 1;
        }
    }

    /// <summary>The global <c>--game</c> flag overrides the command's own context input (the
    /// <c>game</c> wire parameter) so a flag placed anywhere before or after the verb still wins
    /// over the persistent selection.</summary>
    private static IReadOnlyDictionary<string, object?> InjectContextFlag(
        IReadOnlyDictionary<string, object?> values, CommandDeclaration declaration, string? flagGame)
    {
        if (flagGame is null)
            return values;

        var parameter = declaration.Params.FirstOrDefault(p => p.Name == "game");
        if (parameter is null || values.ContainsKey(parameter.Name))
            return values;

        var copy = new Dictionary<string, object?>(values) { [parameter.Name] = flagGame };
        return copy;
    }

    /// <summary>Constructs the command's <c>TIn</c> positional record: constructor parameters are
    /// matched to declaration parameters by kebab-name, values are converted to wire types
    /// (enums parse from their member-name strings, id-types construct from a string), and
    /// parameters absent from the command line take their record defaults.</summary>
    private static object BuildInput(CommandDescriptor descriptor, IReadOnlyDictionary<string, object?> values)
    {
        var constructor = descriptor.TIn.GetConstructors(BindingFlags.Public | BindingFlags.Instance).Single();
        var arguments = new object?[constructor.GetParameters().Length];
        var properties = descriptor.TIn.GetProperties(BindingFlags.Public | BindingFlags.Instance);

        for (var i = 0; i < arguments.Length; i++)
        {
            var parameter = constructor.GetParameters()[i];
            arguments[i] = ResolveArgument(descriptor, properties, parameter, values);
        }

        return constructor.Invoke(arguments);
    }

    private static object? ResolveArgument(
        CommandDescriptor descriptor, PropertyInfo[] properties, ParameterInfo parameter,
        IReadOnlyDictionary<string, object?> values)
    {
        var wireName = Kebab(parameter.Name!);
        var declaration = descriptor.Declaration.Params.FirstOrDefault(p => p.Name == wireName);

        if (declaration is null || !values.TryGetValue(wireName, out var raw) || raw is null)
        {
            if (parameter.HasDefaultValue)
                return parameter.DefaultValue;
            return parameter.ParameterType.IsValueType
                ? Activator.CreateInstance(parameter.ParameterType)
                : null;
        }

        return ConvertValue(raw, declaration,
            properties.FirstOrDefault(p => Kebab(p.Name) == wireName)?.PropertyType ?? parameter.ParameterType);
    }

    private static object ConvertValue(object raw, ParamDeclaration declaration, Type propertyType)
        => declaration.WireType switch
        {
            WireType.String => raw,
            WireType.Int32 => raw,
            WireType.Boolean => raw,
            WireType.Guid => raw,
            WireType.Enum => Enum.Parse(propertyType, (string)raw),
            WireType.Id => Activator.CreateInstance(Type.GetType(declaration.IdTypeName!, throwOnError: false)!, (string)raw)!,
            _ => throw new ArgumentOutOfRangeException(),
        };

    private static string Kebab(string name)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var ch in name)
        {
            if (char.IsUpper(ch) && builder.Length > 0)
                builder.Append('-');
            builder.Append(char.ToLowerInvariant(ch));
        }

        return builder.ToString();
    }

    /// <summary>Strips the CLI-global flags — <c>--json</c>, <c>--game &lt;id&gt;</c>,
    /// <c>--help</c>/<c>-h</c> — from anywhere in argv, returning the command tail.</summary>
    private static (string[] Positional, GlobalFlags Flags) ExtractGlobalFlags(string[] args)
    {
        var json = false;
        string? game = null;
        var help = false;
        var positional = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--json":
                    json = true;
                    break;
                case "--help" or "-h":
                    help = true;
                    break;
                case "--game":
                    if (i + 1 < args.Length)
                        game = args[++i];
                    break;
                default:
                    positional.Add(args[i]);
                    break;
            }
        }

        return (positional.ToArray(), new GlobalFlags(json, game, help));
    }

    private sealed record GlobalFlags(bool Json, string? Game, bool Help);
}