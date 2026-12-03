using System.Text.Json;
using System.Text.Json.Nodes;
using Re.Abi;

namespace Re.Host;

/// <summary>The store's interface to a component (design doc §4.7): a scheme id, current
/// version, and an ordered migration chain; values are stored as JSON so migrations can
/// transform them in place.</summary>
internal interface IComponentRegistration
{
    string Id { get; }

    /// <summary>The component's CLR type, so a typed query loads only the rows that are actually
    /// that component rather than attempting every registered kind and quarantining the mismatches.</summary>
    Type ComponentType { get; }

    int CurrentVersion { get; }

    IReadOnlyList<ComponentMigration> Migrations { get; }
}

/// <summary>A single step raising a component's data from <c>From</c> to <c>To</c> by transforming
/// its JSON.</summary>
internal readonly record struct ComponentMigration(
    int From,
    int To,
    Func<JsonObject, JsonObject> Apply);

/// <summary>A component value at rest: the schema version it was written as, plus its JSON body.</summary>
internal sealed record StoredComponent(int Version, JsonObject Data);

internal enum ComponentQuarantineReason
{
    MigrationGap,
    FutureVersion,
    MigrationFailed,
    DeserializationFailed,
}

internal sealed record ComponentQuarantine(
    string Kind,
    string Id,
    ComponentQuarantineReason Reason,
    int StoredVersion,
    int CurrentVersion,
    string Details)
{
    public EntityRef Entity => new(Kind, Id);
}

/// <summary><see cref="IStore"/> wrapper that honours registered component migrations. A load
/// that cannot migrate quarantines the entity without changing its component payload;
/// non-component entities fall through untouched.</summary>
internal sealed class ComponentStore : IStore, IStoreAtomic
{
    private const string QuarantineKind = "re.host.component-quarantine";

    private readonly IStore _inner;
    private readonly SemaphoreSlim _atomicFallback = new(1, 1);
    private readonly Dictionary<string, IComponentRegistration> _definitions = new();
    private readonly Dictionary<EntityRef, ComponentQuarantine> _quarantined = new();
    private bool _quarantineLoaded;

    public ComponentStore(IStore inner) => _inner = inner;

    public IReadOnlyCollection<EntityRef> Quarantined => _quarantined.Keys;

    public IReadOnlyCollection<ComponentQuarantine> QuarantineRecords => _quarantined.Values;

    public void Register(IComponentRegistration definition)
    {
        if (definition.Id == QuarantineKind)
            throw new InvalidOperationException($"Component id '{QuarantineKind}' is reserved by the host.");

        _definitions[definition.Id] = definition;
    }

    public async Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
    {
        RejectReserved(entity);
        if (!_definitions.TryGetValue(entity.Kind, out var definition))
            return await _inner.GetAsync<T>(entity, ct);

        await LoadQuarantineAsync(ct);
        if (_quarantined.TryGetValue(entity, out var existing))
            throw Failure(existing);

        var raw = await _inner.GetAsync<StoredComponent>(entity, ct);
        if (raw is null)
            return null;

        var loaded = await LoadAsync<T>(entity, raw, definition, ct);
        return loaded;
    }

    public async Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default) where T : class
    {
        RejectReserved(entity);
        if (_definitions.TryGetValue(entity.Kind, out var definition))
        {
            var json = JsonSerializer.SerializeToNode(value)!.AsObject();
            await _inner.SetAsync(entity, new StoredComponent(definition.CurrentVersion, json), ct);
            await ClearQuarantineAsync(entity, ct);
            return;
        }

        await _inner.SetAsync(entity, value, ct);
    }

    public async Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
    {
        RejectReserved(entity);
        var removed = await _inner.DeleteAsync<object>(entity, ct);
        await ClearQuarantineAsync(entity, ct);
        return removed;
    }

    /// <inheritdoc />
    public async Task<StoreWriteResult<T>> TryAddAsync<T>(
        EntityRef entity,
        T value,
        CancellationToken ct = default) where T : class
    {
        RejectReserved(entity);
        RejectMigratedComponent(entity);
        if (_inner is IStoreAtomic atomic)
            return await atomic.TryAddAsync(entity, value, ct);

        await _atomicFallback.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (await _inner.GetAsync<T>(entity, ct).ConfigureAwait(false) is not null)
                return new StoreWriteResult<T>(StoreWriteStatus.AlreadyExists, 0, null);
            await _inner.SetAsync(entity, value, ct).ConfigureAwait(false);
            return new StoreWriteResult<T>(StoreWriteStatus.Written, 1, value);
        }
        finally
        {
            _atomicFallback.Release();
        }
    }

    /// <inheritdoc />
    public async Task<StoreWriteResult<T>> UpdateAsync<T>(
        EntityRef entity,
        Func<T, T> update,
        CancellationToken ct = default) where T : class
    {
        RejectReserved(entity);
        RejectMigratedComponent(entity);
        if (_inner is IStoreAtomic atomic)
            return await atomic.UpdateAsync(entity, update, ct);

        await _atomicFallback.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = await _inner.GetAsync<T>(entity, ct).ConfigureAwait(false);
            if (current is null)
                return new StoreWriteResult<T>(StoreWriteStatus.Missing, 0, null);
            var next = update(current);
            await _inner.SetAsync(entity, next, ct).ConfigureAwait(false);
            return new StoreWriteResult<T>(StoreWriteStatus.Written, 1, next);
        }
        finally
        {
            _atomicFallback.Release();
        }
    }

    private void RejectMigratedComponent(EntityRef entity)
    {
        if (_definitions.ContainsKey(entity.Kind))
            throw new NotSupportedException(
                $"Entity kind '{entity.Kind}' is a migrated component; use GetAsync/SetAsync so "
                + "the component migration boundary is honoured.");
    }

    public async IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        where T : class
    {
        await LoadQuarantineAsync(ct);
        var componentRows = new List<(EntityRef Entity, StoredComponent Value)>();
        await foreach (var row in _inner.QueryAsync<StoredComponent>(ct))
            componentRows.Add(row);

        foreach (var (entity, raw) in componentRows)
        {
            // Only load rows that are actually this component type. Without the type check a query
            // for one component would try to deserialize every other registered kind as T, fail its
            // required properties, and quarantine a perfectly good row of a different kind.
            if (!_definitions.TryGetValue(entity.Kind, out var definition)
                || definition.ComponentType != typeof(T)
                || _quarantined.ContainsKey(entity))
                continue;

            T? typed;
            try
            {
                typed = await LoadAsync<T>(entity, raw, definition, ct);
            }
            catch (ComponentStoreException)
            {
                continue;
            }

            if (typed is not null)
                yield return (entity, typed);
        }

        await foreach (var (entity, value) in _inner.QueryAsync<T>(ct))
            if (entity.Kind != QuarantineKind && !_definitions.ContainsKey(entity.Kind))
                yield return (entity, value);
    }

    private async Task<T?> LoadAsync<T>(
        EntityRef entity,
        StoredComponent raw,
        IComponentRegistration definition,
        CancellationToken ct)
        where T : class
    {
        var result = TryMigrate(raw, definition);
        if (!result.Success)
        {
            var quarantine = new ComponentQuarantine(
                entity.Kind,
                entity.Id,
                result.Reason,
                raw.Version,
                definition.CurrentVersion,
                result.Details);
            await QuarantineAsync(quarantine, ct);
            throw Failure(quarantine);
        }

        T? typed;
        try
        {
            typed = JsonSerializer.Deserialize<T>(result.Data!);
            if (typed is null)
                throw new JsonException("The component payload deserialized to null.");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            var quarantine = new ComponentQuarantine(
                entity.Kind,
                entity.Id,
                ComponentQuarantineReason.DeserializationFailed,
                raw.Version,
                definition.CurrentVersion,
                ex.Message);
            await QuarantineAsync(quarantine, ct);
            throw Failure(quarantine, ex);
        }

        if (result.Migrated)
            await _inner.SetAsync(
                entity,
                new StoredComponent(definition.CurrentVersion, result.Data!),
                ct);

        return typed;
    }

    /// <summary>Applies the migration chain over a deep clone so at-rest data is never mutated.</summary>
    private static MigrationResult TryMigrate(
        StoredComponent raw,
        IComponentRegistration definition)
    {
        if (raw.Version > definition.CurrentVersion)
        {
            return MigrationResult.Refused(
                ComponentQuarantineReason.FutureVersion,
                $"Stored version {raw.Version} is newer than current version " +
                $"{definition.CurrentVersion}.");
        }

        var version = raw.Version;
        var node = (JsonObject)raw.Data.DeepClone();
        while (version < definition.CurrentVersion)
        {
            var step = definition.Migrations.FirstOrDefault(m => m.From == version);
            if (step.Apply is null || step.To <= version || step.To > definition.CurrentVersion)
            {
                return MigrationResult.Refused(
                    ComponentQuarantineReason.MigrationGap,
                    $"No valid migration step starts at version {version}.");
            }

            try
            {
                node = step.Apply(node)
                    ?? throw new InvalidOperationException("The migration returned null.");
            }
            catch (Exception ex)
            {
                return MigrationResult.Refused(
                    ComponentQuarantineReason.MigrationFailed,
                    $"Migration {step.From} -> {step.To} failed: {ex.Message}");
            }

            version = step.To;
        }

        return version == definition.CurrentVersion
            ? MigrationResult.Loaded(node, raw.Version != version)
            : MigrationResult.Refused(
                ComponentQuarantineReason.MigrationGap,
                $"Migration stopped at version {version}.");
    }

    private async Task LoadQuarantineAsync(CancellationToken ct)
    {
        if (_quarantineLoaded)
            return;

        await foreach (var (key, record) in _inner.QueryAsync<ComponentQuarantine>(ct))
        {
            if (key.Kind == QuarantineKind)
                _quarantined[record.Entity] = record;
        }

        _quarantineLoaded = true;
    }

    private async Task QuarantineAsync(ComponentQuarantine record, CancellationToken ct)
    {
        await _inner.SetAsync(QuarantineEntity(record.Entity), record, ct);
        _quarantined[record.Entity] = record;
    }

    private async Task ClearQuarantineAsync(EntityRef entity, CancellationToken ct)
    {
        await LoadQuarantineAsync(ct);
        if (!_quarantined.ContainsKey(entity))
            return;

        await _inner.DeleteAsync<ComponentQuarantine>(QuarantineEntity(entity), ct);
        _quarantined.Remove(entity);
    }

    private static void RejectReserved(EntityRef entity)
    {
        if (entity.Kind == QuarantineKind)
            throw new InvalidOperationException($"Entity kind '{QuarantineKind}' is reserved by the host.");
    }

    private static EntityRef QuarantineEntity(EntityRef entity) =>
        new(QuarantineKind, $"{Uri.EscapeDataString(entity.Kind)}/{Uri.EscapeDataString(entity.Id)}");

    private static ComponentStoreException Failure(
        ComponentQuarantine quarantine,
        Exception? inner = null) =>
        new(
            quarantine,
            $"Refusing to load component '{quarantine.Kind}' at '{quarantine.Entity}': " +
            $"{quarantine.Reason}: {quarantine.Details}",
            inner);

    private readonly record struct MigrationResult(
        bool Success,
        bool Migrated,
        JsonObject? Data,
        ComponentQuarantineReason Reason,
        string Details)
    {
        public static MigrationResult Loaded(JsonObject data, bool migrated) =>
            new(true, migrated, data, default, string.Empty);

        public static MigrationResult Refused(ComponentQuarantineReason reason, string details) =>
            new(false, false, null, reason, details);
    }
}

/// <summary>Thrown when a component load is refused. The component's at-rest payload is preserved.</summary>
internal sealed class ComponentStoreException : InvalidOperationException
{
    public ComponentStoreException(
        ComponentQuarantine quarantine,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Quarantine = quarantine;
    }

    public ComponentQuarantine Quarantine { get; }
}
