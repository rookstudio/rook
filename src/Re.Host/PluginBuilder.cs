using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Re.Abi;

namespace Re.Host;

/// <summary>Accumulates a plugin's declarations during <see cref="IPlugin.Configure"/>; broker-internal, plugins only ever see <see cref="IPluginBuilder"/>.</summary>
internal sealed class PluginBuilder : IPluginBuilder
{
    private readonly PluginId _id;

    public PluginBuilder(PluginId id) => _id = id;

    public PluginId Id => _id;

    /// <summary>The broker that created this builder during resolution; allows host-owned
    /// plugin proxies to bind their guest session to the live broker without a service lookup.</summary>
    internal PluginHost? Host { get; init; }

    internal List<(ExtensionPointId Id, ExtensionPointPolicy Policy, Type ContributionType)> DeclaredExtensionPoints { get; } = new();

    internal List<(ExtensionPointContractDeclaration Declaration, ExtensionPointPolicy Policy)> DeclaredContractExtensionPoints { get; } = new();

    internal List<(ExtensionPointId Id, Type ContributionType, PendingContribution Pending)> StaticContributions { get; } = new();

    internal List<(Type Type, Func<IServiceProvider, object> Factory)> Exports { get; } = new();

    internal List<IImportBinding> Imports { get; } = new();

    internal Dictionary<CommandId, CommandRegistration> Commands { get; } = new();

    internal List<IComponentRegistration> Components { get; } = new();

    public void DefineExtensionPoint<TContribution>(ExtensionPointId id, ExtensionPointPolicy policy)
        => DeclaredExtensionPoints.Add((id, policy, typeof(TContribution)));

    public void DefineExtensionPoint(
        ExtensionPointContractDeclaration declaration, ExtensionPointPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(policy);
        DeclaredContractExtensionPoints.Add((declaration, policy));
    }

    public void Contribute(
        ExtensionPointId id, ExtensionContractContribution contribution, ContributionMeta? meta = null)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        StaticContributions.Add((id, typeof(ExtensionContractContribution), new PendingContribution
        {
            Source = Id,
            Meta = meta ?? new ContributionMeta(),
            Value = contribution,
        }));
    }

    public void Contribute<TContribution>(ExtensionPointId id, TContribution contribution, ContributionMeta? meta = null)
        => StaticContributions.Add((id, typeof(TContribution), new PendingContribution
        {
            Source = Id,
            Meta = meta ?? new ContributionMeta(),
            Value = contribution,
        }));

    public void Contribute<TContribution>(ExtensionPointId id, Func<IServiceProvider, TContribution> factory, ContributionMeta? meta = null)
        => StaticContributions.Add((id, typeof(TContribution), new PendingContribution
        {
            Source = Id,
            Meta = meta ?? new ContributionMeta(),
            Factory = sp => (object)factory(sp)!,
        }));

    public void Export<TService>(Func<IServiceProvider, TService> factory) where TService : class
        => Exports.Add((typeof(TService), sp => (object)factory(sp)!));

    public IImport<TService> Import<TService>(ImportPolicy policy = ImportPolicy.Optional) where TService : class
    {
        var import = new ImportImpl<TService>(policy);
        Imports.Add(import);
        return import;
    }

    public void AddCommand<TCommand, TIn, TOut>() where TCommand : ICommand<TIn, TOut>
    {
        var attribute = typeof(TCommand).GetCustomAttribute<CommandAttribute>()
            ?? throw new InvalidOperationException(
                $"{typeof(TCommand).Name} is registered as a command but lacks a [Command] attribute.");
        var declaration = CommandDeclarationBuilder.Build<TIn>(
            attribute, typeof(TCommand), out var completerConfig);
        var registration = new CommandRegistration(
            declaration, typeof(TCommand), typeof(TIn), typeof(TOut), completerConfig);
        Commands[new CommandId(attribute.Id)] = registration;
    }

    public void Component<TComponent>() where TComponent : class =>
        Components.Add(new ComponentRegistration<TComponent>());

    public void Component<TComponent>(Func<JsonObject, JsonObject?> migrate) where TComponent : class
    {
        ArgumentNullException.ThrowIfNull(migrate);
        Components.Add(new ComponentRegistration<TComponent>(migrate));
    }
}

/// <summary>The plugin's private export container: the only services resolvable are the ones the
/// plugin exported during Configure. A transient export invokes its factory on every resolution;
/// the factory receives this same container so nested resolutions stay inside the plugin. Multiple
/// exports of one type keep registration order and a single-type lookup wins with the last export,
/// matching the DI semantics the broker previously inherited. An empty container resolves nothing
/// (and an enumerated service as an empty array).</summary>
internal sealed class PluginExportContainer : IServiceProvider, IServiceProviderIsService
{
    private readonly Dictionary<Type, Func<IServiceProvider, object>[]> _factories;

    private PluginExportContainer(Dictionary<Type, Func<IServiceProvider, object>[]> factories) =>
        _factories = factories;

    internal static PluginExportContainer Empty { get; } = new(new());

    internal static PluginExportContainer Create(
        IReadOnlyList<(Type Type, Func<IServiceProvider, object> Factory)> exports)
    {
        if (exports.Count == 0)
            return Empty;

        var grouped = new Dictionary<Type, List<Func<IServiceProvider, object>>>();
        foreach (var (type, factory) in exports)
        {
            if (!grouped.TryGetValue(type, out var factories))
                grouped[type] = factories = [];
            factories.Add(factory);
        }

        var snapshot = new Dictionary<Type, Func<IServiceProvider, object>[]>(grouped.Count);
        foreach (var (type, factories) in grouped)
            snapshot[type] = [.. factories];
        return new PluginExportContainer(snapshot);
    }

    public object? GetService(Type serviceType)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        if (_factories.TryGetValue(serviceType, out var factories))
            return factories[^1](this);

        if (serviceType.IsConstructedGenericType
            && serviceType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
        {
            var elementType = serviceType.GetGenericArguments()[0];
            var count = _factories.TryGetValue(elementType, out var elementFactories)
                ? elementFactories.Length
                : 0;
            var values = Array.CreateInstance(elementType, count);
            for (var index = 0; index < count; index++)
                values.SetValue(elementFactories![index](this), index);
            return values;
        }

        return null;
    }

    public bool IsService(Type serviceType)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        if (_factories.ContainsKey(serviceType))
            return true;
        return serviceType.IsConstructedGenericType
            && serviceType.GetGenericTypeDefinition() == typeof(IEnumerable<>);
    }
}

/// <summary>The component identity a plugin declared, read back by the broker.</summary>
internal sealed class ComponentRegistration<TComponent> : IComponentRegistration
    where TComponent : class
{
    private readonly ComponentAttribute _attribute = typeof(TComponent).GetCustomAttribute<ComponentAttribute>()
        ?? throw new InvalidOperationException(
            $"{typeof(TComponent).Name} is declared as a component but lacks a [Component] attribute.");
    private readonly Func<JsonObject, JsonObject?>? _migrate;

    public ComponentRegistration(Func<JsonObject, JsonObject?>? migrate = null) => _migrate = migrate;

    public string Id => _attribute.Id;

    public Type ComponentType => typeof(TComponent);

    public int CurrentVersion => _attribute.Version;

    public bool Repair => _attribute.Repair;

    public bool SilentRepair => _attribute.SilentRepair;

    public Func<JsonObject, JsonObject?>? Migrate => _migrate;
}