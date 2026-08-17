using System.Text.Json.Nodes;

namespace Re.Abi;

/// <summary>Declares a component: a stateless scheme plus a version and its migrations.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ComponentAttribute : Attribute
{
    /// <summary>Declares a component with <paramref name="id"/> at scheme version
    /// <paramref name="schemeVersion"/>.</summary>
    public ComponentAttribute(string id, int schemeVersion)
    {
        Id = id;
        Version = schemeVersion;
    }

    /// <summary>The component's stable id.</summary>
    public string Id { get; }

    /// <summary>The current version of the component scheme.</summary>
    public int Version { get; }
}

/// <summary>The component store: typed entities addressed by <see cref="EntityRef"/>.</summary>
public interface IStore
{
    /// <summary>Reads <typeparamref name="T"/> at <paramref name="entity"/>, or null if absent or
    /// of a different type.</summary>
    Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class;

    /// <summary>Stores <paramref name="value"/> at <paramref name="entity"/>.</summary>
    Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default) where T : class;

    /// <summary>Deletes <paramref name="entity"/>. True if it existed.</summary>
    Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class;

    /// <summary>Enumerates all stored entities whose value is <typeparamref name="T"/>.</summary>
    IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(CancellationToken ct = default) where T : class;
}

/// <summary>Describes a component's migration chain; the store refuses to load a component that
/// is not migrated to the current version.</summary>
public interface IComponentBuilder<TComponent> where TComponent : class
{
    /// <summary>Registers a migration raising version <paramref name="from"/> to
    /// <paramref name="to"/>.</summary>
    IComponentBuilder<TComponent> Migrate(int from, int to, Func<JsonObject, JsonObject> migration);
}