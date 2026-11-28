using System.Reflection;
using Re.Abi;
using Re.Product;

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
    /// <summary>Account provider ids registered through <see cref="IModuleBuilder"/>.</summary>
    public IReadOnlyList<string> AccountProviders { get; init; } = [];

    /// <summary>Shared-profile game ids registered through <see cref="IModuleBuilder"/>.</summary>
    public IReadOnlyList<string> ShareGames { get; init; } = [];

    /// <summary>True when registration, plugin configuration and declaration checks all passed.</summary>
    public bool IsValid => Issues.Count == 0;
}

/// <summary>The one-reference SDK entry point. It checks the shape every module must have before
/// the platform will load it: a non-empty id, unique groups/plugins/readiness/game/daemon ids, and
/// declarative commands whose attribute id resolves to a declared group root. It does not sandbox
/// code or prove behavior; those remain separate trust and acceptance concerns.</summary>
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
            module.Register(moduleBuilder);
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
        CheckUnique(moduleBuilder.ReadinessIds, "readiness.duplicate",
            value => $"Readiness '{value}' is added twice.", issues);
        CheckUnique(moduleBuilder.GameIds, "game.duplicate",
            value => $"Launcher game '{value}' is added twice.", issues);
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
        if (kind == ModuleKind.Game
            && moduleBuilder.GameIds.Count == 0
            && moduleBuilder.ReadinessIds.Count == 0)
        {
            issues.Add(new ModuleConformanceIssue(
                "game.no-presence",
                $"Game module '{SafeId(module)}' contributes neither ecosystem readiness nor a "
                + "launcher game; the GUI will not list it. Add AddReadiness(...) or "
                + "AddLauncherGame(...)."));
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

    /// <summary>Mirrors the catalog's routing rule: the part after the last slash is split on dots,
    /// and its first segment is the game command root.</summary>
    private static string? RouteRoot(string id)
    {
        var slash = id.LastIndexOf('/');
        var local = slash >= 0 ? id[(slash + 1)..] : id;
        var dot = local.IndexOf('.');
        var root = dot >= 0 ? local[..dot] : local;
        return string.IsNullOrWhiteSpace(root) ? null : root;
    }

    private sealed class CapturingModuleBuilder(ModuleServices services) : IModuleBuilder
    {
        public ModuleServices Services { get; } = services;
        public List<(PluginId Id, IPlugin Plugin)> Plugins { get; } = [];
        public List<string> PluginIds { get; } = [];
        public List<string> ReadinessIds { get; } = [];
        public List<string> GameIds { get; } = [];
        public List<string> AccountProviderIds { get; } = [];
        public List<string> ShareGameIds { get; } = [];
        public List<string> DaemonKinds { get; } = [];

        public void AddPlugin(PluginId id, IPlugin plugin)
        {
            PluginIds.Add(id.Value);
            Plugins.Add((id, plugin));
        }

        public void AddDoctorProbe(Re.Application.Doctor.IDoctorProbe probe) => _ = probe;

        public void AddReadiness(IEcosystemReadiness readiness) =>
            ReadinessIds.Add(readiness.Id);

        public void AddLauncherGame(ILauncherGame game) => GameIds.Add(game.Id);

        public void AddAccountProvider(Re.Accounts.IAccountProvider provider) =>
            AccountProviderIds.Add(provider.Id);

        public void AddShareGame(Re.Product.Sharing.IShareGame game) =>
            ShareGameIds.Add(game.GameId);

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

        public IComponentBuilder<TComponent> Component<TComponent>() where TComponent : class =>
            new ComponentBuilder<TComponent>();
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

    private sealed class ComponentBuilder<TComponent> : IComponentBuilder<TComponent>
        where TComponent : class
    {
        public IComponentBuilder<TComponent> Migrate(
            int from, int to, Func<System.Text.Json.Nodes.JsonObject, System.Text.Json.Nodes.JsonObject> migration) =>
            this;
    }
}
