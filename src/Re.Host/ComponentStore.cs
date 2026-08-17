using System.Text.Json;
using System.Text.Json.Nodes;
using Re.Abi;

namespace Re.Host;

/// <summary>The store's interface to a component (see §4.7 of the design doc): a scheme id, its
/// current version, and an ordered migration chain. Component values are stored as JSON so
/// migrations can transform them in place.</summary>
internal interface IComponentRegistration
{
    string Id { get; }

    int CurrentVersion { get; }

    IReadOnlyList<ComponentMigration> Migrations { get; }
}

/// <summary>A single step raising a component's data from <c>From</c> to <c>To</c> by transforming
/// its JSON.</summary>
internal readonly record struct ComponentMigration(int From, int To, Func<JsonObject, JsonObject> Apply);

/// <summary>A component value at rest: the schema version it was written as, plus its JSON body.</summary>
internal sealed record StoredComponent(int Version, JsonObject Data);

/// <summary><see cref="IStore"/> wrapper that honours registered component migrations. Loading a
/// component refuses when the chain to the current version is absent, when the stored data is
/// newer than the code, or when migration fails — quarantining the entity while never losing its
/// raw data. Non-component entities fall through to the underlying store untouched.</summary>
internal sealed class ComponentStore : IStore
{
    private readonly IStore _inner;
    private readonly Dictionary<string, IComponentRegistration> _definitions = new();
    private readonly HashSet<EntityRef> _quarantined = new();

    public ComponentStore(IStore inner) => _inner = inner;

    public IReadOnlyCollection<EntityRef> Quarantined => _quarantined;

    public void Register(IComponentRegistration definition) => _definitions[definition.Id] = definition;

    public async Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
    {
        if (!_definitions.TryGetValue(entity.Kind, out var definition))
            return await _inner.GetAsync<T>(entity, ct);

        var raw = await _inner.GetAsync<StoredComponent>(entity, ct);
        if (raw is null)
            return null;

        if (!TryLoad(entity, raw, definition, out var data))
        {
            Quarantine(entity);
            throw new ComponentStoreException(
                $"Refusing to load component '{definition.Id}' at '{entity}': no complete migration chain " +
                $"from stored version {raw.Version} to {definition.CurrentVersion}.");
        }

        return JsonSerializer.Deserialize<T>(data);
    }

    public async Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default) where T : class
    {
        if (_definitions.TryGetValue(entity.Kind, out var definition))
        {
            var json = JsonSerializer.SerializeToNode(value)!.AsObject();
            await _inner.SetAsync(entity, new StoredComponent(definition.CurrentVersion, json), ct);
            _quarantined.Remove(entity);
            return;
        }

        await _inner.SetAsync(entity, value, ct);
    }

    public async Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
    {
        var removed = await _inner.DeleteAsync<object>(entity, ct);
        _quarantined.Remove(entity);
        return removed;
    }

    public async IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default) where T : class
    {
        await foreach (var (entity, value) in _inner.QueryAsync<object>(ct))
        {
            if (_definitions.TryGetValue(entity.Kind, out var definition))
            {
                if (value is StoredComponent raw
                    && TryLoad(entity, raw, definition, out var data)
                    && JsonSerializer.Deserialize<T>(data) is { } typed)
                    yield return (entity, typed);
            }
            else if (value is T typed)
            {
                yield return (entity, typed);
            }
        }
    }

    /// <summary>Applies the migration chain from the stored version to the current one, over a
    /// deep clone (the snapshot) so the at-rest data is never mutated and never lost.</summary>
    private bool TryLoad(EntityRef entity, StoredComponent raw, IComponentRegistration definition, out JsonObject data)
    {
        data = raw.Data;

        if (_quarantined.Contains(entity))
            return false;

        if (raw.Version > definition.CurrentVersion)
            return false;

        var version = raw.Version;
        var node = (JsonObject)raw.Data.DeepClone(); // snapshot taken before any migration

        while (version < definition.CurrentVersion)
        {
            var step = definition.Migrations.FirstOrDefault(m => m.From == version);
            if (step.Apply is null)
                return false; // gap in the chain

            try
            {
                node = step.Apply(node);
            }
            catch
            {
                return false; // migration failed; snapshot + raw data preserved
            }

            version = step.To;
        }

        if (version != definition.CurrentVersion)
            return false;

        data = node;
        return true;
    }

    private void Quarantine(EntityRef entity) => _quarantined.Add(entity);
}

/// <summary>Thrown when a component load is refused (missing chain, data newer than code, failed
/// migration, quarantined entity). The entity's raw data is always preserved.</summary>
internal sealed class ComponentStoreException : InvalidOperationException
{
    public ComponentStoreException(string message) : base(message)
    {
    }
}