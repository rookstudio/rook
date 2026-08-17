using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Re.Abi;

namespace Re.Host;

/// <summary>Accumulates a plugin's declarations during <see cref="IPlugin.Configure"/>. Internal:
/// the broker consumes it; plugins only ever see <see cref="IPluginBuilder"/>.</summary>
internal sealed class PluginBuilder : IPluginBuilder
{
    private readonly PluginId _id;

    public PluginBuilder(PluginId id) => _id = id;

    public PluginId Id => _id;

    internal List<(ExtensionPointId Id, ExtensionPointPolicy Policy, Type ContributionType)> DeclaredExtensionPoints { get; } = new();

    internal List<(ExtensionPointId Id, PendingContribution Pending)> StaticContributions { get; } = new();

    internal List<(Type Type, Func<IServiceProvider, object> Factory)> Exports { get; } = new();

    internal List<IImportBinding> Imports { get; } = new();

    internal ServiceCollection Services { get; } = new();

    internal Dictionary<CommandId, Type> Commands { get; } = new();

    public void DefineExtensionPoint<TContribution>(ExtensionPointId id, ExtensionPointPolicy policy)
        => DeclaredExtensionPoints.Add((id, policy, typeof(TContribution)));

    public void Contribute<TContribution>(ExtensionPointId id, TContribution contribution, ContributionMeta? meta = null)
        => StaticContributions.Add((id, new PendingContribution
        {
            Source = Id,
            Meta = meta ?? new ContributionMeta(),
            Value = contribution,
        }));

    public void Contribute<TContribution>(ExtensionPointId id, Func<IServiceProvider, TContribution> factory, ContributionMeta? meta = null)
        => StaticContributions.Add((id, new PendingContribution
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
        Commands[new CommandId(attribute.Id)] = typeof(TCommand);
    }

    public void AddService<TService, TImplementation>() where TImplementation : class, TService
        => Services.AddTransient(typeof(TService), typeof(TImplementation));

    public IComponentBuilder<TComponent> Component<TComponent>() where TComponent : class
        => new ComponentBuilderImpl<TComponent>();
}

/// <summary>Migration chain accumulated by <see cref="ComponentBuilderImpl{TComponent}"/>.</summary>
internal sealed class ComponentBuilderImpl<TComponent> : IComponentBuilder<TComponent> where TComponent : class
{
    private readonly List<(int From, int To, Func<JsonObject, JsonObject> Migration)> _migrations = new();

    public IComponentBuilder<TComponent> Migrate(int from, int to, Func<JsonObject, JsonObject> migration)
    {
        _migrations.Add((from, to, migration));
        return this;
    }
}