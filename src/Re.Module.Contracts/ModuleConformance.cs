using System.Text.Json.Nodes;
using System.Reflection;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Module.Sdk;

/// <summary>One actionable conformance finding. A surface or CI gate can print these without
/// understanding a game's domain.</summary>
public sealed record ModuleConformanceIssue(string Code, string Message);

/// <summary>The result of registering a module and each of its plugins without activating them.</summary>
public sealed record ModuleConformanceReport(
    string ModuleId,
    IReadOnlyList<Type> Commands,
    IReadOnlyList<ModuleConformanceIssue> Issues)
{
    /// <summary>Account provider ids registered through <see cref="IModuleConfiguration"/>.</summary>
    public IReadOnlyList<string> AccountProviders { get; init; } = [];

    /// <summary>Shared-profile game ids registered through <see cref="IModuleConfiguration"/>.</summary>
    public IReadOnlyList<string> ShareGames { get; init; } = [];

    /// <summary>Content-sort provider game ids registered through <see cref="IModuleConfiguration"/>.</summary>
    public IReadOnlyList<string> ContentSortProviders { get; init; } = [];

    /// <summary>Launch extension ids registered through <see cref="IModuleConfiguration"/>.</summary>
    public IReadOnlyList<string> LaunchExtensions { get; init; } = [];

    /// <summary>Store integration kinds registered through <see cref="IModuleConfiguration"/>.</summary>
    public IReadOnlyList<string> StoreIntegrations { get; init; } = [];

    /// <summary>True when registration, plugin configuration and declaration checks all passed.</summary>
    public bool IsValid => Issues.Count == 0;
}

/// <summary>The one-reference SDK entry point. It checks the shape every module must have before
/// the platform will load it: a non-empty id, unique groups/plugins/game-status/account/share/
/// daemon ids, game owners and lifecycle attachments that name a plugin the same module declared,
/// and declarative commands whose attribute id resolves to a declared group root and whose
/// optional payload type name is non-empty. It does not sandbox code, activate plugins or
/// execute commands; those remain separate trust and acceptance concerns.</summary>
public static class ModuleConformance
{
    /// <summary>Registers <paramref name="module"/> with an empty capture builder and checks the
    /// declarations it contributes. <paramref name="services"/> may carry the real shared services
    /// when a module's registration needs them.</summary>
    public static ModuleConformanceReport Inspect(
        ILauncherModule module,
        ModuleServices? services = null,
        ModuleKind kind = ModuleKind.Extension)
    {
        ArgumentNullException.ThrowIfNull(module);
        var issues = new List<ModuleConformanceIssue>();
        var moduleBuilder = new CapturingModuleBuilder(services ?? new ModuleServices());
        try
        {
            module.Configure(moduleBuilder);
        }
        catch (Exception exception)
        {
            issues.Add(new ModuleConformanceIssue(
                "module.register-failed",
                $"Module '{SafeId(module)}' Register threw {exception.GetType().Name}: "
                + exception.Message));
            return new ModuleConformanceReport(SafeId(module), [], issues);
        }

        var groupNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in module.Groups)
        {
            if (string.IsNullOrWhiteSpace(group.Name))
                issues.Add(new ModuleConformanceIssue(
                    "module.group-empty", "A module group name is empty."));
            else if (!groupNames.Add(group.Name))
                issues.Add(new ModuleConformanceIssue(
                    "module.group-duplicate",
                    $"Module group '{group.Name}' is declared twice."));
        }

        CheckUnique(moduleBuilder.PluginIds, "plugin.duplicate",
            value => $"Plugin '{value}' is added twice.", issues);
        var declaredPluginIds = new HashSet<string>(
            moduleBuilder.PluginIds, StringComparer.Ordinal);
        foreach (var (game, owner) in moduleBuilder.GameOwners)
        {
            if (!declaredPluginIds.Contains(owner.Value))
            {
                issues.Add(new ModuleConformanceIssue(
                    "game.owner-undeclared",
                    $"Game status '{game.Id}' names owner plugin '{owner.Value}', which module "
                    + $"'{SafeId(module)}' does not declare."));
            }
        }
        foreach (var (plugin, _) in moduleBuilder.Attachments)
        {
            if (!declaredPluginIds.Contains(plugin.Value))
            {
                issues.Add(new ModuleConformanceIssue(
                    "attachment.plugin-undeclared",
                    $"An attachment names plugin '{plugin.Value}', which module "
                    + $"'{SafeId(module)}' does not declare."));
            }
        }
        CheckUnique(moduleBuilder.GameIds, "game.duplicate",
            value => $"Game status '{value}' is added twice.", issues);
        CheckUnique(moduleBuilder.AccountProviderIds, "account-provider.duplicate",
            value => $"Account provider '{value}' is added twice.", issues);
        CheckUnique(moduleBuilder.ShareGameIds, "share-game.duplicate",
            value => $"Share adapter for game '{value}' is added twice.", issues);
        CheckUnique(moduleBuilder.DaemonKinds, "daemon-kind.duplicate",
            value => $"Daemon operation kind '{value}' is declared twice.", issues);
        CheckRequired(moduleBuilder.AccountProviderIds, "account-provider.id-empty",
            "An account provider has an empty id.", issues);
        CheckRequired(moduleBuilder.ShareGameIds, "share-game.id-empty",
            "A share adapter has an empty game id.", issues);
        if (kind == ModuleKind.Game && moduleBuilder.GameIds.Count == 0)
        {
            issues.Add(new ModuleConformanceIssue(
                "game.no-presence",
                $"Game module '{SafeId(module)}' contributes no game status; the GUI will not "
                + "list it. Add AddGame(...)."));
        }

        CheckUnique(moduleBuilder.ContentSortProviderIds, "content-sort-provider.duplicate",
            value => $"Content sort provider for game '{value}' is added twice.", issues);
        CheckRequired(moduleBuilder.ContentSortProviderIds, "content-sort-provider.id-empty",
            "A content sort provider has an empty game id.", issues);
        CheckUnique(moduleBuilder.LaunchExtensionIds, "launch-extension.duplicate",
            value => $"Launch extension '{value}' is added twice.", issues);
        CheckRequired(moduleBuilder.LaunchExtensionIds, "launch-extension.id-empty",
            "A launch extension has an empty id.", issues);
        CheckUnique(moduleBuilder.StoreIntegrationKinds, "store-integration.duplicate",
            value => $"Store integration '{value}' is added twice.", issues);
        CheckRequired(moduleBuilder.StoreIntegrationKinds, "store-integration.kind-empty",
            "A store integration has an empty kind.", issues);
        var contentSortProviderIds = new HashSet<string>(
            moduleBuilder.ContentSortProviderIds, StringComparer.Ordinal);
        foreach (var game in moduleBuilder.Games)
        {
            if (game is IContentEdit edit
                && edit.Edits.Sort
                && !contentSortProviderIds.Contains(game.Id))
            {
                issues.Add(new ModuleConformanceIssue(
                    "content-sort-provider.missing",
                    $"Game '{game.Id}' declares content sort but registers no content sort "
                    + "provider."));
            }

            if (game is IContentGame
                && (game is not IContentConflictKindSource source || source.ConflictKindMap is null))
            {
                issues.Add(new ModuleConformanceIssue(
                    "content.conflict-kind-map-missing",
                    $"Game '{game.Id}' implements IContentGame but does not publish a conflict "
                    + "kind map."));
            }
        }
        foreach (var shareGame in moduleBuilder.ShareGames)
        {
            if (shareGame is not IShareGamePayloadContract)
            {
                issues.Add(new ModuleConformanceIssue(
                    "share.payload-contract-missing",
                    $"Share adapter for game '{shareGame.GameId}' does not declare a payload "
                    + "contract."));
            }
        }

        var commands = new List<Type>();
        var commandIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (pluginId, plugin) in moduleBuilder.Plugins)
        {
            var pluginBuilder = new CapturingPluginBuilder(pluginId);
            try
            {
                plugin.Configure(pluginBuilder);
            }
            catch (Exception exception)
            {
                issues.Add(new ModuleConformanceIssue(
                    "plugin.configure-failed",
                    $"Plugin '{pluginId.Value}' Configure threw {exception.GetType().Name}: "
                    + exception.Message));
                continue;
            }

            foreach (var commandType in pluginBuilder.Commands)
            {
                commands.Add(commandType);
                var attribute = commandType.GetCustomAttribute<CommandAttribute>();
                if (attribute is null)
                {
                    issues.Add(new ModuleConformanceIssue(
                        "command.attribute-missing",
                        $"Command type '{commandType.FullName}' lacks [Command]."));
                    continue;
                }

                if (string.IsNullOrWhiteSpace(attribute.Id))
                {
                    issues.Add(new ModuleConformanceIssue(
                        "command.id-empty",
                        $"Command type '{commandType.FullName}' has an empty id."));
                    continue;
                }

                if (!commandIds.Add(attribute.Id))
                {
                    issues.Add(new ModuleConformanceIssue(
                        "command.id-duplicate",
                        $"Command id '{attribute.Id}' is declared twice."));
                }

                var payload = commandType.GetCustomAttribute<PayloadAttribute>();
                if (payload is not null
                    && (payload.PayloadType == typeof(void)
                        || payload.PayloadType.IsGenericType
                        || payload.PayloadType.IsGenericTypeDefinition
                        || payload.PayloadType.ContainsGenericParameters
                        || payload.PayloadType.IsAbstract
                        || payload.PayloadType.IsInterface
                        || payload.PayloadType.IsByRefLike))
                {
                    issues.Add(new ModuleConformanceIssue(
                        "command.payload-type-invalid",
                        $"Command '{attribute.Id}' declares payload type "
                        + $"'{payload.PayloadType.FullName}', which cannot be a concrete machine "
                        + "payload record."));
                }

                var root = RouteRoot(attribute.Id);
                if (root is not null && groupNames.Count > 0 && !groupNames.Contains(root))
                {
                    issues.Add(new ModuleConformanceIssue(
                        "command.root-undeclared",
                        $"Command '{attribute.Id}' routes through root '{root}', which no module "
                        + "group declares."));
                }
            }
        }

        return new ModuleConformanceReport(SafeId(module), commands, issues)
        {
            AccountProviders = moduleBuilder.AccountProviderIds,
            ShareGames = moduleBuilder.ShareGameIds,
            ContentSortProviders = moduleBuilder.ContentSortProviderIds,
            LaunchExtensions = moduleBuilder.LaunchExtensionIds,
            StoreIntegrations = moduleBuilder.StoreIntegrationKinds,
        };
    }

    private static string SafeId(ILauncherModule module)
    {
        try
        {
            return module.Id ?? string.Empty;
        }
        catch (Exception exception)
        {
            return $"unreadable-id: {exception.GetType().Name}";
        }
    }

    private static void CheckUnique(
        IReadOnlyList<string> values,
        string code,
        Func<string, string> message,
        List<ModuleConformanceIssue> issues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            if (!seen.Add(value))
                issues.Add(new ModuleConformanceIssue(code, message(value)));
        }
    }

    private static void CheckRequired(
        IReadOnlyList<string> values,
        string code,
        string message,
        List<ModuleConformanceIssue> issues)
    {
        if (values.Any(string.IsNullOrWhiteSpace))
            issues.Add(new ModuleConformanceIssue(code, message));
    }

    /// <summary>Uses the same id-to-path split as routing: the first path word is the command root.</summary>
    private static string? RouteRoot(string id) =>
        CommandPath.TryParse(id, out _, out var path, out _) && path.Length > 0
            ? path[0]
            : null;

    private sealed class CapturingModuleBuilder(ModuleServices services) : IModuleConfiguration
    {
        public ModuleServices Services { get; } = services;
        public List<(PluginId Id, IPlugin Plugin)> Plugins { get; } = [];
        public List<string> PluginIds { get; } = [];
        public List<string> GameIds { get; } = [];
        public List<IGameStatus> Games { get; } = [];
        public List<string> AccountProviderIds { get; } = [];
        public List<string> ShareGameIds { get; } = [];
        public List<IShareGame> ShareGames { get; } = [];
        public List<string> ContentSortProviderIds { get; } = [];
        public List<IContentSortProvider> ContentSortProviders { get; } = [];
        public List<string> LaunchExtensionIds { get; } = [];
        public List<ILaunchExtension> LaunchExtensions { get; } = [];
        public List<string> StoreIntegrationKinds { get; } = [];
        public List<IStoreIntegration> StoreIntegrations { get; } = [];
        public List<string> DaemonKinds { get; } = [];
        public Dictionary<IGameStatus, PluginId> GameOwners { get; } =
            new(ReferenceEqualityComparer.Instance);
        public List<(PluginId Plugin, IPluginAttachment Attachment)> Attachments { get; } = [];

        public void AddPlugin(PluginId id, IPlugin plugin)
        {
            PluginIds.Add(id.Value);
            Plugins.Add((id, plugin));
        }

        public void AddDoctorProbe(Re.Application.Doctor.IDoctorProbe probe) => _ = probe;

        public void AddGame(IGameStatus game)
        {
            GameIds.Add(game.Id);
            Games.Add(game);
        }

        public void AddGame(IGameStatus game, PluginId owner)
        {
            AddGame(game);
            GameOwners[game] = owner;
        }

        public void Attach(PluginId plugin, IPluginAttachment attachment) =>
            Attachments.Add((plugin, attachment));

        public void AddAccountProvider(Re.Accounts.IAccountProvider provider) =>
            AccountProviderIds.Add(provider.Id);

        public void AddShareGame(Re.Product.Sharing.IShareGame game)
        {
            ShareGameIds.Add(game.GameId);
            ShareGames.Add(game);
        }

        public void AddContentSortProvider(IContentSortProvider provider)
        {
            ContentSortProviderIds.Add(provider.GameId);
            ContentSortProviders.Add(provider);
        }

        public void AddLaunchExtension(ILaunchExtension extension)
        {
            LaunchExtensionIds.Add(extension.Id);
            LaunchExtensions.Add(extension);
        }

        public void AddStoreIntegration(IStoreIntegration integration)
        {
            StoreIntegrationKinds.Add(integration.Kind);
            StoreIntegrations.Add(integration);
        }

        public void AddDaemonHandler(
            string kind,
            Func<Re.Application.Operations.DaemonRequest, CancellationToken, Task<Re.Application.Operations.SubmitResolution>> handler) =>
            DaemonKinds.Add(kind);
    }

    private sealed class CapturingPluginBuilder(PluginId id) : IPluginBuilder
    {
        public PluginId Id { get; } = id;
        public List<Type> Commands { get; } = [];

        public void DefineExtensionPoint<TContribution>(
            ExtensionPointId id, ExtensionPointPolicy policy) => _ = (id, policy);

        public void DefineExtensionPoint(
            ExtensionPointContractDeclaration declaration, ExtensionPointPolicy policy) =>
            _ = (declaration, policy);

        public void Contribute(
            ExtensionPointId id, ExtensionContractContribution contribution,
            ContributionMeta? meta = null) => _ = (id, contribution, meta);

        public void Contribute<TContribution>(
            ExtensionPointId id, TContribution contribution, ContributionMeta? meta = null) =>
            _ = (id, contribution, meta);

        public void Contribute<TContribution>(
            ExtensionPointId id, Func<IServiceProvider, TContribution> factory,
            ContributionMeta? meta = null) => _ = (id, factory, meta);

        public void Export<TService>(Func<IServiceProvider, TService> factory)
            where TService : class => _ = factory;

        public IImport<TService> Import<TService>(ImportPolicy policy = ImportPolicy.Optional)
            where TService : class => new MissingImport<TService>();

        public void AddCommand<TCommand, TIn, TOut>() where TCommand : ICommand<TIn, TOut> =>
            Commands.Add(typeof(TCommand));

        public void Component<TComponent>() where TComponent : class
        {
        }

        public void Component<TComponent>(Func<JsonObject, JsonObject?> migrate) where TComponent : class
        {
        }
    }

    private sealed class MissingImport<TService> : IImport<TService> where TService : class
    {
        public bool IsAvailable => false;
        public TService Value => throw new InvalidOperationException(
            $"The conformance host does not provide '{typeof(TService).FullName}'.");
        public bool TryGet(out TService? service)
        {
            service = null;
            return false;
        }
    }
}
