using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Abi;
using Re.Cli;
using Re.Cli.Commands;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Platform.Local;
using Respect.CommandLine;
using RespectCommandId = Respect.CommandLine.CommandId;
using RespectDescriptor = Respect.CommandLine.CommandDescriptor;

namespace Re.Cli.App;

/// <summary>Which build and catalog generation published a command-surface observation. A reader
/// can tell an incompatible snapshot from a current one without loading a module.</summary>
internal sealed record CommandSurfaceValidationContext(
    string ProductVersion,
    string ModuleContractVersion,
    string? CatalogGeneration,
    string? TrustMode);

/// <summary>The non-command roots the launcher renders with the manual: game roots for home help
/// grouping and the module count shown on the landing page.</summary>
internal sealed record CommandSurfaceRoots(
    IReadOnlyList<string> GameCommandRoots,
    int LoadedModuleCount);

/// <summary>One root group summary and rank declared by the composition.</summary>
internal sealed record CommandSurfaceGroup(
    string Name,
    string Summary,
    int Rank);

/// <summary>One admitted static command: its source identity and its data-only declaration. No
/// handler, CLR type or load context is part of it.</summary>
internal sealed record CommandSurfaceCommand(
    string SourceId,
    CommandDeclaration Declaration);

/// <summary>A host-owned observation of the static command surface. It carries origin, scope,
/// generation, observation time and validation context beside the declarations and group/root
/// metadata the launcher manual renders. It is never authority for invocation or routing a live
/// command.</summary>
internal sealed record CommandSurfaceSnapshot(
    int SchemaVersion,
    string Origin,
    string Scope,
    long Generation,
    DateTimeOffset ObservedAt,
    CommandSurfaceValidationContext ValidationContext,
    CommandSurfaceRoots Roots,
    IReadOnlyList<CommandSurfaceGroup> Groups,
    IReadOnlyList<CommandSurfaceCommand> Commands);

/// <summary>The bounded, atomically written host store for the command-surface read model. It
/// lives under the profile's catalog read-model root beside the status snapshot, outside product.db
/// and every module/install root, so passive help reads one file and nothing else.</summary>
internal sealed class CommandSurfaceReadModelStore
{
    internal const int CurrentSchemaVersion = 1;
    internal const string SnapshotFileName = "command-surface.json";
    internal const int MaximumSnapshotBytes = 8 * 1024 * 1024;
    internal const int MaximumCommands = 8192;
    internal const int MaximumGroups = 2048;
    internal const int MaximumGameRoots = 2048;
    internal const int MaximumParamsPerCommand = 512;
    internal const int MaximumExamplesPerCommand = 256;
    internal const int MaximumListItems = 512;
    internal const int MaximumShortStringLength = 512;
    internal const int MaximumTextLength = 64 * 1024;
    internal const int MaximumLoadedModuleCount = 1_000_000;
    private const int MaximumJsonDepth = 16;

    private static readonly JsonSerializerOptions Json = CreateJsonOptions();

    private readonly string _root;

    internal CommandSurfaceReadModelStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
    }

    internal static CommandSurfaceReadModelStore ForPaths(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new CommandSurfaceReadModelStore(
            Path.Combine(paths.Data, "catalog", "v1", "read-models"));
    }

    /// <summary>The release artifact's seed command-surface snapshot, used before a profile has
    /// completed its first active startup. It carries only static command declarations.</summary>
    internal static CommandSurfaceReadModelStore ForBundle(string releaseRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(releaseRoot);
        return new CommandSurfaceReadModelStore(
            Path.Combine(releaseRoot, "catalog", "v1", "read-models"));
    }

    internal static string ScopeFor(ProductPaths paths) =>
        PlatformStatusReadModelStore.ScopeFor(paths);

    internal string Root => _root;
    internal string SnapshotPath => Path.Combine(_root, SnapshotFileName);

    /// <summary>Reads the current snapshot when it exists, is within the byte bound, validates and
    /// is compatible with the build. A missing, corrupt, oversized or invalid document is an
    /// explicit miss; nothing is created or modified on this path.</summary>
    internal bool TryRead(out CommandSurfaceSnapshot? snapshot, out string? error)
    {
        snapshot = null;
        error = null;
        if (!File.Exists(SnapshotPath))
        {
            error = "No command surface snapshot has been published.";
            return false;
        }

        try
        {
            var bytes = RegularFile.ReadAllBytes(SnapshotPath, MaximumSnapshotBytes);
            CommandSurfaceSnapshot? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<CommandSurfaceSnapshot>(bytes, Json);
            }
            catch (JsonException exception)
            {
                error = $"Command surface snapshot is corrupt: {exception.Message}";
                return false;
            }
            catch (NotSupportedException exception)
            {
                error = $"Command surface snapshot is not supported: {exception.Message}";
                return false;
            }

            if (parsed is null)
            {
                error = "Command surface snapshot is empty.";
                return false;
            }
            if (!Validate(parsed, out var validationError))
            {
                error = validationError;
                return false;
            }
            snapshot = parsed;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or NotSupportedException)
        {
            error = $"Command surface snapshot could not be read: {exception.Message}";
            return false;
        }
    }

    /// <summary>Atomically replaces the snapshot. Bounded envelope, sibling temporary file and one
    /// rename: a reader never sees a partial document, and a writer that exceeds the bound fails
    /// before touching the destination.</summary>
    internal void Write(CommandSurfaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!Validate(snapshot, out var validationError))
            throw new ArgumentException(validationError, nameof(snapshot));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, Json);
        if (bytes.Length > MaximumSnapshotBytes)
        {
            throw new InvalidOperationException(
                $"Command surface snapshot is {bytes.Length} bytes, above the {MaximumSnapshotBytes}-byte limit.");
        }
        var directory = Path.GetDirectoryName(SnapshotPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        AtomicFile.Write(SnapshotPath, bytes);
    }

    internal static bool Validate(CommandSurfaceSnapshot snapshot, out string error)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.SchemaVersion != CurrentSchemaVersion)
        {
            error = $"Command surface snapshot schema {snapshot.SchemaVersion} is unsupported.";
            return false;
        }
        if (!IsBoundedText(snapshot.Origin, MaximumShortStringLength))
        {
            error = "Command surface snapshot has no valid origin.";
            return false;
        }
        if (!IsBoundedText(snapshot.Scope, MaximumShortStringLength))
        {
            error = "Command surface snapshot has no valid scope.";
            return false;
        }
        if (snapshot.Generation < 1)
        {
            error = "Command surface snapshot has no valid generation.";
            return false;
        }
        if (snapshot.ObservedAt == default)
        {
            error = "Command surface snapshot has no observation time.";
            return false;
        }
        if (snapshot.ValidationContext is not { } validation
            || !IsBoundedText(validation.ProductVersion, MaximumShortStringLength)
            || !IsBoundedText(validation.ModuleContractVersion, MaximumShortStringLength))
        {
            error = "Command surface snapshot has no validation context.";
            return false;
        }
        if (!IsOptionalBoundedText(validation.CatalogGeneration, MaximumShortStringLength)
            || !IsOptionalBoundedText(validation.TrustMode, MaximumShortStringLength))
        {
            error = "Command surface snapshot validation context is too large.";
            return false;
        }
        if (snapshot.Roots is not { } roots
            || roots.LoadedModuleCount < 0
            || roots.LoadedModuleCount > MaximumLoadedModuleCount)
        {
            error = "Command surface snapshot roots metadata is missing or invalid.";
            return false;
        }
        if (roots.GameCommandRoots is null || roots.GameCommandRoots.Count > MaximumGameRoots)
        {
            error = "Command surface snapshot game roots list is missing or too large.";
            return false;
        }
        var seenRoots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in roots.GameCommandRoots)
        {
            if (!IsBoundedText(root, MaximumShortStringLength)
                || root.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)))
            {
                error = "Command surface snapshot contains an invalid game root.";
                return false;
            }
            if (!seenRoots.Add(root))
            {
                error = $"Command surface snapshot contains duplicate game root '{root}'.";
                return false;
            }
        }
        if (snapshot.Groups is null || snapshot.Groups.Count > MaximumGroups)
        {
            error = "Command surface snapshot group list is missing or too large.";
            return false;
        }
        foreach (var group in snapshot.Groups)
        {
            if (group is null
                || !IsBoundedText(group.Name, MaximumShortStringLength)
                || group.Name.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)))
            {
                error = "Command surface snapshot contains an invalid group name.";
                return false;
            }
            if (group.Summary is null || group.Summary.Length > MaximumTextLength)
            {
                error = $"Command surface snapshot group '{group.Name}' has an invalid summary.";
                return false;
            }
        }
        if (snapshot.Commands is null || snapshot.Commands.Count > MaximumCommands)
        {
            error = "Command surface snapshot command list is missing or too large.";
            return false;
        }
        var seenRoutes = new HashSet<RespectCommandId>();
        foreach (var command in snapshot.Commands)
        {
            if (command is null || !IsBoundedText(command.SourceId, MaximumShortStringLength))
            {
                error = "Command surface snapshot contains a command without a valid source id.";
                return false;
            }
            if (command.Declaration is null)
            {
                error = "Command surface snapshot contains a command without a declaration.";
                return false;
            }
            if (!TryValidateDeclaration(command.Declaration, out var route, out var declarationError))
            {
                error = $"Command surface snapshot command is invalid: {declarationError}";
                return false;
            }
            if (!seenRoutes.Add(route.Id))
            {
                error = $"Command surface snapshot has duplicate command route '{route.Id.Value}'.";
                return false;
            }
        }
        error = string.Empty;
        return true;
    }

    internal static TimeSpan Age(CommandSurfaceSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var age = now.ToUniversalTime() - snapshot.ObservedAt.ToUniversalTime();
        return age < TimeSpan.Zero ? TimeSpan.Zero : age;
    }

    private static bool TryValidateDeclaration(
        CommandDeclaration declaration,
        out RespectAdapter.CommandRoute route,
        out string? error)
    {
        route = default;
        if (declaration.Summary is { Length: > MaximumTextLength }
            || declaration.Description is { Length: > MaximumTextLength }
            || declaration.Preflight is { Length: > MaximumShortStringLength }
            || declaration.PayloadType is { Length: > MaximumShortStringLength })
        {
            error = "a text field exceeds the bound.";
            return false;
        }
        if (declaration.Examples is { } examples
            && (examples.Count > MaximumExamplesPerCommand
                || examples.Any(example =>
                    string.IsNullOrEmpty(example) || example.Length > MaximumTextLength)))
        {
            error = "the examples list is too large or contains an invalid entry.";
            return false;
        }
        if (declaration.Params is null || declaration.Params.Count > MaximumParamsPerCommand)
        {
            error = "the parameter list is missing or too large.";
            return false;
        }
        foreach (var param in declaration.Params)
        {
            if (param is null
                || !IsBoundedText(param.Name, MaximumShortStringLength)
                || !IsOptionalBoundedText(param.LongName, MaximumShortStringLength)
                || !IsOptionalBoundedText(param.ShortName, MaximumShortStringLength)
                || !IsOptionalBoundedText(param.Help, MaximumTextLength)
                || !IsOptionalBoundedText(param.CompleterTypeName, MaximumTextLength)
                || !IsOptionalBoundedText(param.IdTypeName, MaximumTextLength)
                || !IsBoundedList(param.EnumValues)
                || !IsBoundedList(param.Dependencies)
                || !IsBoundedList(param.Requires))
            {
                error = "a parameter has a missing or oversized field.";
                return false;
            }
        }

        if (!RespectAdapter.TryRoute(declaration.Id, out route, out var routeError))
        {
            error = routeError ?? "the command id cannot be routed.";
            return false;
        }
        try
        {
            var contribution = RespectAdapter.ToContribution(
                new PluginId("command-surface.snapshot"), declaration, route);
            if (!DescriptorValidator.Validate(contribution.Descriptor).IsValid)
            {
                error = "the descriptor failed surface validation.";
                return false;
            }
        }
        catch (Exception exception) when (exception is ArgumentException
            or InvalidOperationException
            or NotSupportedException)
        {
            error = exception.Message;
            return false;
        }
        error = null;
        return true;
    }

    private static bool IsBoundedText(string? value, int maximumLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximumLength;

    private static bool IsOptionalBoundedText(string? value, int maximumLength) =>
        value is null || value.Length <= maximumLength;

    private static bool IsBoundedList(string[]? values) =>
        values is null || (values.Length <= MaximumListItems
            && values.All(value =>
                !string.IsNullOrWhiteSpace(value) && value.Length <= MaximumShortStringLength));

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = false,
            MaxDepth = MaximumJsonDepth,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            NumberHandling = JsonNumberHandling.Strict,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
        };
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        options.Converters.Add(new CommandIdJsonConverter());
        return options;
    }

    private sealed class CommandIdJsonConverter : JsonConverter<Re.Abi.CommandId>
    {
        public override Re.Abi.CommandId Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
                throw new JsonException("A command id must be a string.");
            var value = reader.GetString();
            if (string.IsNullOrEmpty(value))
                throw new JsonException("A command id must not be empty.");
            return new Re.Abi.CommandId(value);
        }

        public override void Write(
            Utf8JsonWriter writer, Re.Abi.CommandId value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Value);
    }
}

/// <summary>Reconstructs a minimal help application from stored declarations and groups and
/// renders it through the same manual, guide and JSON help paths the active launcher uses. It
/// registers no handlers, providers, host or module code.</summary>
internal static class CommandSurfaceReadModel
{
    internal const string GroupSourceId = "re.cli.groups";
    private const char PathKeySeparator = '\u001f';

    /// <summary>Whether the request asks for help rather than running a command. A command's own
    /// short <c>-h</c> spelling shadows the global help alias; tokens after <c>--</c> are always
    /// literal input.</summary>
    internal static bool IsHelpRequest(
        IReadOnlyList<string> remaining, CommandSurfaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(remaining);
        ArgumentNullException.ThrowIfNull(snapshot);
        var positionals = new List<string>(4);
        foreach (var token in remaining)
        {
            if (string.Equals(token, "--", StringComparison.Ordinal))
                return false;
            if (string.Equals(token, "--help", StringComparison.Ordinal))
                return true;
            if (string.Equals(token, "-h", StringComparison.Ordinal))
            {
                if (!ShortHelpShadowed(positionals, snapshot))
                    return true;
                continue;
            }
            if (token.Length == 0 || token[0] == '-')
                continue;
            positionals.Add(token);
        }
        return false;
    }

    /// <summary>Builds the passive help application from stored data alone. Declarations become
    /// the same Respect contributions and synthesized groups the active composition would create;
    /// the framework completion surface is registered by the same extension the active app uses.</summary>
    internal static CommandLineApplication CreateApplication(
        CommandSurfaceSnapshot snapshot, string version)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var gameRoots = snapshot.Roots.GameCommandRoots.ToHashSet(StringComparer.Ordinal);
        var app = new CommandLineApplication(
            new CommandRegistry(),
            ApplicationOptionsFor(version, gameRoots, snapshot.Roots.LoadedModuleCount));
        var routes = new List<RespectAdapter.CommandRoute>(snapshot.Commands.Count);
        var occupied = new HashSet<string>(StringComparer.Ordinal);
        var claimedIds = new HashSet<RespectCommandId>();
        foreach (var command in snapshot.Commands)
        {
            if (!RespectAdapter.TryRoute(command.Declaration.Id, out var route, out _))
                continue;
            var contribution = RespectAdapter.ToContribution(
                new PluginId(command.SourceId), command.Declaration, route);
            app.Registry.Register(contribution);
            routes.Add(route);
            occupied.Add(PathKey(route.Path));
            claimedIds.Add(route.Id);
        }

        var declaredGroups = new Dictionary<string, ReCliGroup>(StringComparer.Ordinal);
        foreach (var group in snapshot.Groups)
            declaredGroups.TryAdd(group.Name, new ReCliGroup(group.Name, group.Summary, group.Rank));
        foreach (var group in Groups(routes, occupied, claimedIds, declaredGroups))
            app.Registry.Register(group);

        app.AddCompletion();
        return app;
    }

    internal static Task<int> RunHelpAsync(
        string[] args, CommandSurfaceSnapshot snapshot, string version)
    {
        ArgumentNullException.ThrowIfNull(args);
        var app = CreateApplication(snapshot, version);
        return app.RunAsync(args).AsTask();
    }

    /// <summary>Without a snapshot no route can be trusted: render the built-in root help (keeping
    /// the machine-readable and colour switches the parser accepts) instead of composing a host.</summary>
    internal static Task<int> RunFallbackHelpAsync(
        IReadOnlyList<string> remaining, string version)
    {
        ArgumentNullException.ThrowIfNull(remaining);
        var app = new CommandLineApplication(
            new CommandRegistry(),
            ApplicationOptionsFor(
                version,
                new HashSet<string>(StringComparer.Ordinal),
                loadedModules: null));
        var args = new List<string>(3);
        if (ContainsBeforeTerminator(remaining, "--json"))
            args.Add("--json");
        if (ContainsBeforeTerminator(remaining, "--no-color"))
            args.Add("--no-color");
        args.Add("--help");
        return app.RunAsync(args).AsTask();
    }

    private static ApplicationOptions ApplicationOptionsFor(
        string version, IReadOnlySet<string> gameRoots, int? loadedModules) =>
        new()
        {
            Name = "rl",
            Version = version,
            Summary = PlatformStatusCommand.ApplicationSummary,
            Description = PlatformStatusCommand.ApplicationDescription,
            Parser = CliArguments.ApplicationParser,
            Help = HelpOptions.Compact with
            {
                Theme = new HelpTheme
                {
                    Heading = "\u001b[1m",
                    Term = "\u001b[1;34m",
                    ShortForm = "\u001b[34m",
                },
                Renderer = LauncherGuide.CreateRenderer(gameRoots, loadedModules),
            },
        };

    private static bool ShortHelpShadowed(
        IReadOnlyList<string> positionals, CommandSurfaceSnapshot snapshot)
    {
        if (positionals.Count == 0)
            return false;
        foreach (var command in snapshot.Commands)
        {
            if (!RespectAdapter.TryRoute(command.Declaration.Id, out var route, out _))
                continue;
            if (route.Path.Length > positionals.Count)
                continue;
            var matches = true;
            for (var index = 0; index < route.Path.Length; index++)
            {
                if (!string.Equals(route.Path[index], positionals[index], StringComparison.Ordinal))
                {
                    matches = false;
                    break;
                }
            }
            if (!matches)
                continue;
            foreach (var param in command.Declaration.Params)
            {
                if (param.ShortName is { } shortName
                    && string.Equals(shortName.TrimStart('-'), "h", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool ContainsBeforeTerminator(IReadOnlyList<string> args, string flag)
    {
        foreach (var arg in args)
        {
            if (string.Equals(arg, "--", StringComparison.Ordinal))
                return false;
            if (string.Equals(arg, flag, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static IEnumerable<CommandContribution> Groups(
        IReadOnlyList<RespectAdapter.CommandRoute> routes,
        HashSet<string> occupied,
        IReadOnlySet<RespectCommandId> claimedIds,
        IReadOnlyDictionary<string, ReCliGroup> declaredGroups)
    {
        var synthesized = new HashSet<string>(StringComparer.Ordinal);
        var reservedIds = new HashSet<RespectCommandId>(claimedIds);
        var groups = new List<CommandContribution>();

        foreach (var route in routes)
        {
            for (var depth = 1; depth < route.Path.Length; depth++)
            {
                var path = route.Path.Take(depth).ToArray();
                var key = PathKey(path);
                if (occupied.Contains(key) || !synthesized.Add(key))
                    continue;

                var name = path[^1];
                var summary = depth == 1 && declaredGroups.TryGetValue(name, out var declared)
                    ? declared.Summary
                    : ReCliApplication.GroupSummary(name);
                var id = route.Ancestor(depth);
                while (!reservedIds.Add(id))
                    id = new RespectCommandId($"{GroupSourceId}.{id.Value}");

                groups.Add(new CommandContribution
                {
                    Descriptor = new RespectDescriptor
                    {
                        Id = id,
                        Name = name,
                        Summary = summary,
                    },
                    SourceId = GroupSourceId,
                    ParentPath = [.. path[..^1]],
                    Priority = CommandContribution.BuiltInPriority,
                });
            }
        }

        return groups
            .Select((group, index) => (group, index))
            .OrderBy(item => Rank(item.group, declaredGroups))
            .ThenBy(item => item.index)
            .Select(item => item.group);
    }

    private static int Rank(
        CommandContribution group,
        IReadOnlyDictionary<string, ReCliGroup> declaredGroups)
    {
        var root = group.ParentPath.Length > 0 ? group.ParentPath[0] : group.Descriptor.Name;
        return declaredGroups.TryGetValue(root, out var declared)
            ? declared.Rank
            : int.MaxValue;
    }

    private static string PathKey(IEnumerable<string> path) =>
        string.Join(PathKeySeparator, path);
}
