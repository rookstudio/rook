using System.Globalization;
using System.Reflection;
using Re.Abi;
using Re.Cli;
using Re.Cli.Commands;
using Re.Contracts.Commands;
using Re.Host;
using Re.Modules;
using Re.Modules.Management;
using Re.Platform.Local;
using Re.Product;
using Re.Vocab.Core;
using Respect.CommandLine;
using Microsoft.Extensions.Logging.Abstractions;

namespace Re.LauncherHost;

/// <summary>The single passive router and data-only command host. It serves help from the stored
/// command-surface snapshot, direct completion queries from the completion snapshot, and passive
/// <c>status</c>, <c>library list|show</c>, <c>module list|show|audit|schema</c>, <c>cache status</c>
/// and shell completion scripts from host-owned read models. It never opens product.db, starts
/// jobs, touches the vault, constructs a PluginHost or loads module code. A miss or a valid but
/// incompatible snapshot falls through to the active composition.</summary>
internal static class PassiveHost
{
    internal static bool Matches(IReadOnlyList<string> remaining)
    {
        if (remaining.Count == 0 || PassiveArguments.HasEarlyHelpOrVersion(remaining))
            return false;
        if (remaining.Contains("--refresh", StringComparer.Ordinal))
            return false;
        var positional = PassiveArguments.Positionals(remaining);
        if (IsStatus(positional))
            return true;
        if (positional.Count < 2)
            return false;
        if (string.Equals(positional[0], "module", StringComparison.Ordinal))
        {
            return positional[1] is "show" or "audit"
                || (positional[1] == "list" && positional.Count == 2)
                || (positional[1] == "schema" && positional.Count == 2);
        }
        return IsCacheStatus(positional) || IsCompletionScript(positional);
    }

    /// <summary>Cheap prefilter for an explicit help spelling before the argument terminator.
    /// Whether a short <c>-h</c> is help or a command's own option is decided against the stored
    /// surface in <see cref="TryRunHelpAsync"/>.</summary>
    internal static bool MayRequestHelp(IReadOnlyList<string> remaining)
    {
        ArgumentNullException.ThrowIfNull(remaining);
        foreach (var value in remaining)
        {
            if (string.Equals(value, "--", StringComparison.Ordinal))
                return false;
            if (value is "--help" or "-h")
                return true;
        }
        return false;
    }

    /// <summary>Serves an explicit help request from the stored static command surface without
    /// opening product.db, jobs, vault, a plugin host or any module. A compatible profile snapshot
    /// is used directly. A valid profile snapshot that is incompatible with the current build,
    /// scope, trust, catalog generation or catalog revision returns <see langword="null"/> so the
    /// active composition rebuilds the surface and republishes it; only a missing, corrupt or
    /// structurally invalid profile snapshot renders minimal built-in root help. The packaged seed
    /// is consulted only when the profile has no catalog state. A root carrying admitted dynamic
    /// commands also returns <see langword="null"/> so the active composition answers with its live
    /// sources. A command's shadowed short <c>-h</c> returns <see langword="null"/> so the active
    /// command keeps its option.</summary>
    internal static async Task<int?> TryRunHelpAsync(
        string[] args,
        IReadOnlyList<string> remaining,
        ProductPaths paths,
        string version,
        string? bundleRoot = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(remaining);
        ArgumentNullException.ThrowIfNull(paths);
        if (!MayRequestHelp(remaining))
            return null;

        var store = StaticReadModelStore.ForPaths(paths);
        var expected = ReadModelCompatibilityContext.ForCommandSurface(
            paths,
            ReadModelCompatibilityContext.CurrentCatalogGeneration(paths));
        CommandSurfaceSnapshot? snapshot = null;
        if (!store.TryReadCommandSurface(expected, out snapshot, out _, out var status)
            || snapshot is null)
        {
            if (status == SnapshotReadStatus.Incompatible)
            {
                return null;
            }
            if (store.HasCatalogState)
            {
                return await CommandSurfaceReadModel.RunFallbackHelpAsync(remaining, version)
                    .ConfigureAwait(false);
            }
            var root = bundleRoot ?? AppContext.BaseDirectory;
            var bundle = StaticReadModelStore.ForBundle(root);
            var bundleExpected = ReadModelCompatibilityContext.ForBundle(
                paths,
                ReadModelCompatibilityContext.BundleCatalogGeneration(root));
            if (!bundle.TryReadCommandSurface(bundleExpected, out snapshot, out _)
                || snapshot is null)
            {
                return await CommandSurfaceReadModel.RunFallbackHelpAsync(remaining, version)
                    .ConfigureAwait(false);
            }
        }
        if (CommandSurfaceReadModel.RequiresActiveFallback(remaining, snapshot))
            return null;
        if (!CommandSurfaceReadModel.IsHelpRequest(remaining, snapshot))
            return null;
        return await CommandSurfaceReadModel.RunHelpAsync(args, snapshot, version)
            .ConfigureAwait(false);
    }

    internal static bool MatchesStatus(IReadOnlyList<string> remaining) =>
        !PassiveArguments.HasEarlyHelpOrVersion(remaining)
        && !remaining.Contains("--refresh", StringComparer.Ordinal)
        && IsStatus(PassiveArguments.Positionals(remaining));

    /// <summary>Recognizes the explicit live refresh for status. The launcher strips the flag
    /// before active parsing so the existing status command composes live providers and publishes
    /// a new snapshot; the default status command remains a passive snapshot read.</summary>
    internal static bool IsStatusRefresh(IReadOnlyList<string> args)
    {
        var remaining = CliArguments.Scan(args.ToArray()).Remaining
            .Select(token => token.Text)
            .ToArray();
        return remaining.Contains("--refresh", StringComparer.Ordinal)
            && !PassiveArguments.HasEarlyHelpOrVersion(remaining)
            && IsStatus(PassiveArguments.Positionals(remaining));
    }

    internal static string[] StripStatusRefresh(string[] args) =>
        args.Where(token => !string.Equals(token, "--refresh", StringComparison.Ordinal)).ToArray();

    internal static bool MatchesCacheStatus(IReadOnlyList<string> remaining) =>
        !PassiveArguments.HasEarlyHelpOrVersion(remaining) && IsCacheStatus(PassiveArguments.Positionals(remaining));

    internal static bool MatchesModuleSchema(IReadOnlyList<string> remaining) =>
        !PassiveArguments.HasEarlyHelpOrVersion(remaining)
        && IsModuleSchema(PassiveArguments.Positionals(remaining));

    internal static bool MatchesCompletionScript(IReadOnlyList<string> remaining) =>
        !PassiveArguments.HasEarlyHelpOrVersion(remaining)
        && IsCompletionScript(PassiveArguments.Positionals(remaining));

    internal static bool CanReadWithoutStore(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return !File.Exists(paths.Store) || StaticReadModelStore.TryReadTrustMode(paths, out _);
    }

    /// <summary>Routes one passive request when the profile is eligible; returns
    /// <see langword="null"/> when the request belongs to the active composition.</summary>
    internal static async Task<int?> TryRunAsync(
        string[] args,
        ProductPaths paths,
        string version,
        bool refreshStatus = false,
        string? bundleRoot = null,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(paths);

        if (CompletionReadModel.TryWriteQuery(args, paths, Console.Out))
            return ExitCodes.Success;

        var remaining = CliArguments.Scan(args).Remaining
            .Select(token => token.Text)
            .ToArray();
        if (MayRequestHelp(remaining))
            return await TryRunHelpAsync(args, remaining, paths, version, bundleRoot)
                .ConfigureAwait(false);

        if (!refreshStatus && PassiveLibraryRead.Matches(remaining))
            return await RunPassiveCommandAsync(args, paths, version, remaining, bundleRoot, now)
                .ConfigureAwait(false);

        if (!refreshStatus
            && Matches(remaining)
            && (MatchesCacheStatus(remaining)
                || MatchesModuleSchema(remaining)
                || MatchesCompletionScript(remaining)
                || MatchesStatus(remaining)
                || CanReadWithoutStore(paths)))
        {
            return await RunPassiveCommandAsync(args, paths, version, remaining, bundleRoot, now)
                .ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>Executes one passive command from read models only. Used by tests and by
    /// <see cref="TryRunAsync"/> after routing.</summary>
    internal static async Task<int> RunAsync(
        string[] args,
        ProductPaths paths,
        string version,
        DateTimeOffset? now = null)
    {
        var remaining = CliArguments.Scan(args).Remaining
            .Select(token => token.Text)
            .ToArray();
        return await RunPassiveCommandAsync(args, paths, version, remaining, null, now)
            .ConfigureAwait(false);
    }

    private static async Task<int> RunPassiveCommandAsync(
        string[] args,
        ProductPaths paths,
        string version,
        IReadOnlyList<string> remaining,
        string? bundleRoot,
        DateTimeOffset? now)
    {
        var positional = PassiveArguments.Positionals(remaining);
        if (IsStatus(positional))
            return await RunAppAsync(args, version, StatusCommand(paths, now)).ConfigureAwait(false);
        if (IsCompletionScript(positional))
            return await RunCompletionScriptAsync(args, version).ConfigureAwait(false);
        if (TryReadModuleRoute(positional, out var moduleOperation))
            return await RunModuleAsync(
                args, paths, version, moduleOperation, positional, bundleRoot).ConfigureAwait(false);
        if (IsCacheStatus(positional))
        {
            var cache = new CompletionReadModel(
                paths,
                ModuleRoot(paths),
                Path.Combine(bundleRoot ?? AppContext.BaseDirectory, "modules"),
                PassiveTrustPolicy(paths),
                Path.Combine(paths.Cache, ModuleRevocationFeed.CacheFileName));
            return await RunAppAsync(
                args,
                version,
                new PassiveCommand(
                    Declaration<CompletionStatusCommand, CompletionStatusInput>(),
                    string.Empty,
                    (_, ct) => new CompletionStatusCommand(cache).HandleAsync(
                        new CompletionStatusInput(), PassiveExecutionContext.Instance, ct)))
                .ConfigureAwait(false);
        }
        if (PassiveLibraryRead.MatchesLibraryList(remaining))
        {
            return await RunAppAsync(
                args,
                version,
                new PassiveCommand(
                    LibraryDeclaration(paths, "re.product/library.list", LibraryListDeclaration),
                    "library",
                    (context, _) => Task.FromResult(PassiveLibraryRead.ExecuteList(
                        BindLibraryList(context),
                        PassiveLibraryRead.ReadSource(paths, now ?? DateTimeOffset.UtcNow).State))))
                .ConfigureAwait(false);
        }
        if (PassiveLibraryRead.MatchesLibraryShow(remaining))
        {
            return await RunAppAsync(
                args,
                version,
                new PassiveCommand(
                    LibraryDeclaration(paths, "re.product/library.show", LibraryShowDeclaration),
                    "library",
                    (context, _) => Task.FromResult(PassiveLibraryRead.ExecuteShow(
                        new LibraryShowInput(RequiredString(context, "id")),
                        PassiveLibraryRead.ReadSource(paths, now ?? DateTimeOffset.UtcNow).State))))
                .ConfigureAwait(false);
        }

        throw new InvalidOperationException(
            $"'{string.Join(' ', args)}' is not a passive command.");
    }

    private static PassiveCommand StatusCommand(ProductPaths paths, DateTimeOffset? now) =>
        new(
            Declaration<PlatformStatusCommand, PlatformStatusInput>(),
            string.Empty,
            async (_, ct) =>
            {
                var expected = ReadModelCompatibilityContext.ForProfile(
                    paths,
                    ReadModelCompatibilityContext.CurrentCatalogGeneration(paths),
                    requireCatalogGeneration: false);
                PlatformStatusSnapshot? snapshot = null;
                string? readError = null;
                if (!StaticReadModelStore.ForPaths(paths)
                    .TryReadPlatformStatus(expected, out var loaded, out var error))
                {
                    readError = error;
                }
                else
                {
                    snapshot = loaded;
                }
                var source = PlatformStatusReadModelSource.Create(
                    snapshot, readError, now ?? DateTimeOffset.UtcNow, expected);
                if (source.State.Kind == PlatformStatusSnapshotKind.Unknown)
                    return UnknownStatus(source.State);
                var rendered = await new PlatformStatusCommand(source.Source)
                    .HandleAsync(new PlatformStatusInput(), PassiveExecutionContext.Instance, ct)
                    .ConfigureAwait(false);
                return source.State.Kind == PlatformStatusSnapshotKind.Fresh
                    ? rendered
                    : StaleStatus(rendered, source.State);
            });

    private static async Task<int> RunModuleAsync(
        string[] args,
        ProductPaths paths,
        string version,
        string operation,
        IReadOnlyList<string> positional,
        string? bundleRoot)
    {
        switch (operation)
        {
            case "list":
            {
                var command = new PassiveCommand(
                    Declaration<ModuleListCommand, ModuleListInput>(),
                    "module",
                    (context, _) =>
                    {
                        var details = Flag(context, "details");
                        var health = Flag(context, "health");
                        if (!TryReadModuleInventory(paths, bundleRoot, out var snapshot, out var error)
                            || snapshot is null)
                        {
                            var message = error
                                ?? "No module catalog observation is available for this profile.";
                            return Task.FromResult(ProductCommandResult.Refusal(
                                "module.catalog-unavailable",
                                message
                                + " Run an active command such as `rl status --refresh` to publish one."));
                        }
                        return Task.FromResult(
                            ModuleInventoryPresentation.List(snapshot, details, health));
                    });
                return await RunAppAsync(args, version, command).ConfigureAwait(false);
            }
            case "show":
            {
                var command = new PassiveCommand(
                    Declaration<ModuleShowCommand, ModuleShowInput>(),
                    "module",
                    (context, _) =>
                    {
                        if (!TryReadModuleInventory(paths, bundleRoot, out var snapshot, out var error)
                            || snapshot is null)
                        {
                            var message = error
                                ?? "No module catalog observation is available for this profile.";
                            return Task.FromResult(ProductCommandResult.Refusal(
                                "module.catalog-unavailable",
                                message
                                + " Run an active command such as `rl status --refresh` to publish one."));
                        }
                        return Task.FromResult(
                            ModuleInventoryPresentation.Show(snapshot, RequiredString(context, "id")));
                    });
                return await RunAppAsync(args, version, command).ConfigureAwait(false);
            }
            case "audit":
            {
                var command = new PassiveCommand(
                    Declaration<ModuleAuditCommand, ModuleAuditInput>(),
                    "module",
                    (_, _) =>
                    {
                        if (!TryReadModuleInventory(paths, bundleRoot, out var snapshot, out var error)
                            || snapshot is null)
                        {
                            var message = error
                                ?? "No module catalog observation is available for this profile.";
                            return Task.FromResult(ProductCommandResult.Refusal(
                                "module.catalog-unavailable",
                                message
                                + " Run an active command such as `rl status --refresh` to publish one."));
                        }
                        return Task.FromResult(ModuleInventoryPresentation.Audit(snapshot));
                    });
                return await RunAppAsync(args, version, command).ConfigureAwait(false);
            }
            default:
            {
                var command = new PassiveCommand(
                    Declaration<ModuleSchemaCommand, ModuleSchemaInput>(),
                    "module",
                    (context, _) => Task.FromResult(
                        ModuleManagementOperations.ExecuteSchema(OptionalString(context, "output"))));
                return await RunAppAsync(args, version, command).ConfigureAwait(false);
            }
        }
    }

    private static ProductCommandResult UnknownStatus(PlatformStatusSnapshotState state)
    {
        var reason = string.IsNullOrWhiteSpace(state.Reason)
            ? "No status snapshot has been published."
            : state.Reason!;
        var fields = new List<ResultField>
        {
            new("Status", "unknown"),
            new("Reason", reason),
        };
        var presented = new List<PresentedField>
        {
            PresentedField.Of("Status", "unknown", Emphasis.Warning),
            PresentedField.Of("Reason", reason, Emphasis.Muted),
        };
        return new RichProductResult(
            true,
            fields,
            new PresentationView([
                new FieldsSection(presented) { Title = "Game library" },
            ]),
            new LauncherGameList([]));
    }

    private static ProductCommandResult StaleStatus(
        ProductCommandResult rendered,
        PlatformStatusSnapshotState state)
    {
        var snapshot = state.Snapshot
            ?? throw new InvalidOperationException("A stale status state needs a snapshot.");
        var age = StaticReadModelStore.FormatAge(
            StaticReadModelStore.PlatformStatusAge(snapshot, state.Now));
        var observed = snapshot.ObservedAt
            .ToLocalTime()
            .ToString("u", CultureInfo.InvariantCulture);
        var fields = new List<ResultField>(rendered.Fields.Count + 3)
        {
            new("Status", "stale"),
            new("Age", age),
            new("Observed", observed),
        };
        fields.AddRange(rendered.Fields);
        var presented = new List<PresentedField>
        {
            PresentedField.Of("Status", "stale", Emphasis.Warning),
            PresentedField.Of("Age", age, Emphasis.Warning),
            PresentedField.Of("Observed", observed, Emphasis.Muted),
        };

        if (rendered is RichProductResult rich)
        {
            var sections = new List<PresentationSection>(rich.Present().Sections.Count + 1)
            {
                new FieldsSection(presented) { Title = "Status snapshot" },
            };
            sections.AddRange(rich.Present().Sections);
            return new RichProductResult(
                rendered.Succeeded,
                fields,
                new PresentationView(sections),
                rendered.Payload)
            {
                SchemaVersion = rendered.SchemaVersion,
                Error = rendered.Error,
            };
        }

        return rendered with { Fields = fields };
    }

    private static bool TryReadModuleInventory(
        ProductPaths paths,
        string? bundleRoot,
        out ModuleInventorySnapshot? snapshot,
        out string? error)
    {
        var store = ModuleInventoryReadModelStore.ForPaths(paths);
        var expected = ReadModelCompatibilityContext.ForProfile(
            paths,
            catalogGeneration: null,
            requireCatalogGeneration: false);
        if (store.TryRead(expected, out snapshot, out error))
            return true;
        if (store.HasCatalogState)
            return false;
        var root = bundleRoot ?? AppContext.BaseDirectory;
        var bundle = ModuleInventoryReadModelStore.ForBundle(root);
        var bundleExpected = ReadModelCompatibilityContext.ForBundle(
            paths, ReadModelCompatibilityContext.BundleCatalogGeneration(root));
        if (bundle.TryReadForBundle(paths, bundleExpected, out snapshot, out var bundleError))
            return true;
        error = bundleError ?? error;
        return false;
    }

    /// <summary>Prefers the active composition's stored declaration for a module-declared library
    /// command so parsing, payload type and metadata cannot drift; a fresh profile with no stored
    /// surface falls back to the host's binding-only declaration.</summary>
    private static CommandDeclaration LibraryDeclaration(
        ProductPaths paths,
        string commandId,
        Func<CommandDeclaration> fallback)
    {
        var expected = ReadModelCompatibilityContext.ForCommandSurface(
            paths, ReadModelCompatibilityContext.CurrentCatalogGeneration(paths));
        if (StaticReadModelStore.ForPaths(paths).TryReadCommandSurface(
                expected, out var snapshot, out _)
            && snapshot is not null)
        {
            foreach (var command in snapshot.Commands)
            {
                if (string.Equals(
                        command.Declaration.Id.Value, commandId, StringComparison.Ordinal))
                {
                    return command.Declaration;
                }
            }
        }
        return fallback();
    }

    private static CommandDeclaration LibraryListDeclaration() =>
        CommandDeclarationBuilder.Build<LibraryListInput>(
            new CommandAttribute("re.product/library.list")
            {
                Summary = "List the game library",
                Execution = CommandExecution.ReadOnly,
            },
            typeof(PassiveLibraryListContract));

    private static CommandDeclaration LibraryShowDeclaration() =>
        CommandDeclarationBuilder.Build<LibraryShowInput>(
            new CommandAttribute("re.product/library.show")
            {
                Summary = "Show a library entry",
                Execution = CommandExecution.ReadOnly,
            },
            typeof(PassiveLibraryShowContract));

    [PayloadName("LibraryEntryList")]
    private sealed class PassiveLibraryListContract;

    [PayloadName("LibraryEntryDetail")]
    private sealed class PassiveLibraryShowContract;

    private static CommandDeclaration Declaration<TCommand, TInput>() where TInput : notnull =>
        CommandDeclarationBuilder.Build<TInput>(
            typeof(TCommand).GetCustomAttribute<CommandAttribute>()
                ?? throw new InvalidOperationException(
                    $"command '{typeof(TCommand).Name}' has no [Command] attribute."),
            typeof(TCommand));

    private static LibraryListInput BindLibraryList(CommandContext context) =>
        new(
            OptionalString(context, "query"),
            OptionalString(context, "category"),
            OptionalString(context, "tag"),
            OptionalString(context, "genre"),
            OptionalString(context, "platform"),
            OptionalString(context, "runner"),
            OptionalString(context, "runner-kind"),
            Flag(context, "favorite"),
            Flag(context, "hidden"),
            Flag(context, "include-hidden"),
            OptionalString(context, "sort"),
            Flag(context, "descending"),
            Flag(context, "refresh"),
            OptionalInt(context, "limit"));

    private static string? OptionalString(CommandContext context, string name) =>
        context.Values.TryGetRawValue(name, out var raw) && raw is not null
            ? Convert.ToString(raw, CultureInfo.InvariantCulture)
            : null;

    private static string RequiredString(CommandContext context, string name) =>
        OptionalString(context, name)
        ?? throw new InvalidOperationException($"missing required value '{name}'.");

    private static bool Flag(CommandContext context, string name) =>
        context.Values.TryGetRawValue(name, out var raw) && raw is bool value && value;

    private static int? OptionalInt(CommandContext context, string name)
    {
        if (!context.Values.TryGetRawValue(name, out var raw) || raw is null)
            return null;
        return raw switch
        {
            int value => value,
            long value => checked((int)value),
            _ => int.TryParse(
                Convert.ToString(raw, CultureInfo.InvariantCulture),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed)
                ? parsed
                : null,
        };
    }

    private static bool TryReadModuleRoute(IReadOnlyList<string> positional, out string operation)
    {
        operation = string.Empty;
        if (positional.Count < 2
            || !string.Equals(positional[0], "module", StringComparison.Ordinal))
        {
            return false;
        }
        switch (positional[1])
        {
            case "list":
                operation = "list";
                return true;
            case "audit":
                operation = "audit";
                return true;
            case "show":
                operation = "show";
                return true;
            case "schema":
                operation = "schema";
                return true;
            default:
                return false;
        }
    }

    private static async Task<int> RunAppAsync(
        string[] args,
        string version,
        PassiveCommand command)
    {
        var options = LauncherApplicationOptions.Create(version);
        if (!RespectAdapter.TryRoute(command.Declaration.Id, out var route, out var routeError))
            throw new InvalidOperationException(routeError);
        var app = new CommandLineApplication(new CommandRegistry(), options);
        var contribution = RespectAdapter.ToContribution(
            new PluginId("re.cli.passive"), command.Declaration, route);
        app.Registry.Register(contribution);
        var declaredGroups = PlatformSurfaceMetadata.Groups()
            .GroupBy(group => group.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var group in ReCliApplication.SynthesizeGroups(
                     [route], new HashSet<Respect.CommandLine.CommandId> { route.Id }, declaredGroups))
        {
            app.Registry.Register(group);
        }
        app.Handlers.Add(
            route.Id,
            new PassiveCommandHandler(command, options));
        return await app.RunAsync(args).AsTask().ConfigureAwait(false);
    }

    private static async Task<int> RunCompletionScriptAsync(string[] args, string version)
    {
        var app = new CommandLineApplication(
            new CommandRegistry(),
            LauncherApplicationOptions.Create(version)).AddCompletion();
        return await app.RunAsync(args).AsTask().ConfigureAwait(false);
    }

    private static string ModuleRoot(ProductPaths paths) =>
        Environment.GetEnvironmentVariable("RL_MODULES") is { Length: > 0 } configured
            ? Path.GetFullPath(configured)
            : paths.UserModules;

    private static ModuleTrustPolicy PassiveTrustPolicy(ProductPaths paths)
    {
        var trust = ReadModelCompatibilityContext.ApplyStoredTrustMode(
            ModuleTrustPolicy.FromEnvironment(), paths);
        if (trust.PublicKeyPath is null)
            trust = trust with { PublicKeyPem = OfficialTrust.ModulePublicKeyPem };
        if (trust.RevocationPublicKeyPath is null)
            trust = trust with { RevocationPublicKeyPem = OfficialTrust.RevocationPublicKeyPem };
        var revocationCache = Path.Combine(paths.Cache, ModuleRevocationFeed.CacheFileName);
        if (File.Exists(revocationCache) || trust.Mode == ModuleTrustMode.Pinned)
            trust = trust with { RequireRevocation = true };
        return trust;
    }

    private static bool IsStatus(IReadOnlyList<string> positional) =>
        positional.Count == 1
        && string.Equals(positional[0], "status", StringComparison.Ordinal);

    private static bool IsCacheStatus(IReadOnlyList<string> positional) =>
        positional.Count == 2
        && string.Equals(positional[0], "cache", StringComparison.Ordinal)
        && positional[1] == "status";

    private static bool IsModuleSchema(IReadOnlyList<string> positional) =>
        positional.Count == 2
        && string.Equals(positional[0], "module", StringComparison.Ordinal)
        && positional[1] == "schema";

    private static bool IsCompletionScript(IReadOnlyList<string> positional)
    {
        if (positional.Count != 2
            || !string.Equals(positional[0], "completion", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var shell in CompletionScripts.ShellNames)
        {
            if (string.Equals(shell, positional[1], StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private sealed record PassiveCommand(
        CommandDeclaration Declaration,
        string ParentRoot,
        Func<CommandContext, CancellationToken, Task<ProductCommandResult>> Execute);

    private sealed class PassiveCommandHandler(
        PassiveCommand command,
        ApplicationOptions options) : ICommandHandler
    {
        public async ValueTask<CommandResult> ExecuteAsync(
            CommandContext context, CancellationToken cancellationToken)
        {
            var result = await command.Execute(context, cancellationToken).ConfigureAwait(false);
            return await RespectAdapter.RenderResultAsync(
                context, options, command.Declaration, result, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>The passive path has no plugin, prompt or job host; the few existing product
    /// commands reused for formatting never touch these members.</summary>
    private sealed class PassiveExecutionContext : IExecutionContext
    {
        internal static readonly PassiveExecutionContext Instance = new();

        public PluginId Caller => new("re.cli.passive");

        public Microsoft.Extensions.Logging.ILogger Log => NullLogger.Instance;

        public IJobs Jobs => throw new NotSupportedException("The passive path has no job runner.");

        public IPrompt Prompt => throw new NotSupportedException("The passive path has no prompt.");

        public IServiceProvider Services =>
            throw new NotSupportedException("The passive path has no service container.");
    }
}
