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

    internal List<(ExtensionPointId Id, ExtensionPointPolicy Policy, Type ContributionType)> DeclaredExtensionPoints { get; } = new();

    internal List<(ExtensionPointId Id, Type ContributionType, PendingContribution Pending)> StaticContributions { get; } = new();

    internal List<(Type Type, Func<IServiceProvider, object> Factory)> Exports { get; } = new();

    internal List<IImportBinding> Imports { get; } = new();

    internal ServiceCollection Services { get; } = new();

    internal Dictionary<CommandId, CommandRegistration> Commands { get; } = new();

    internal List<IComponentRegistration> Components { get; } = new();

    public void DefineExtensionPoint<TContribution>(ExtensionPointId id, ExtensionPointPolicy policy)
        => DeclaredExtensionPoints.Add((id, policy, typeof(TContribution)));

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
        var declaration = CommandDeclarationBuilder.Build<TIn>(attribute, typeof(TCommand));
        var registration = new CommandRegistration(
            declaration, typeof(TCommand), typeof(TIn), typeof(TOut),
            CommandDeclarationBuilder.CompleterConfig<TIn>());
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