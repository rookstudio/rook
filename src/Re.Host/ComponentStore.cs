using System.Text.Json;
using System.Text.Json.Nodes;
using Re.Abi;

namespace Re.Host;

/// <summary>The store's interface to a component: a scheme id and the one current version. Values
/// are stored as JSON beside their version so a mismatched row is quarantined rather than guessed.
/// A row at the declared version loads directly; an older row is repaired or migrated only when
/// the component registration opts in.</summary>
internal interface IComponentRegistration
{
    string Id { get; }

    /// <summary>The component's CLR type, so a typed query loads only the rows that are actually
    /// that component rather than attempting every registered kind and quarantining the mismatches.</summary>
    Type ComponentType { get; }

    int CurrentVersion { get; }

    /// <summary>Whether an older payload may be re-read as the current shape and rewritten.</summary>
    bool Repair { get; }

    /// <summary>Whether that repair is silent.</summary>
    bool SilentRepair { get; }

    /// <summary>An explicit migration from an older JSON shape, or null for shape repair only.</summary>
    Func<JsonObject, JsonObject?>? Migrate { get; }
}

/// <summary>A component value at rest: the schema version it was written as, plus its JSON body.</summary>
internal sealed record StoredComponent(int Version, JsonObject Data);

/// <summary>A durable migration intent/outcome for one component row. The record is written before
/// the migrated value and after it, so a crash leaves an intent that the next read can replay.</summary>
internal sealed record ComponentMigrationRecord(
    string Operation,
    string Component,
    string Entity,
    int FromVersion,
    int ToVersion,
    string State,
    string? Error);

internal enum ComponentQuarantineReason
{
    VersionMismatch,
    FutureVersion,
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

/// <summary><see cref="IStore"/> wrapper that enforces component versions. A mismatched or
/// undeserializable row is quarantined without changing its payload; non-component entities fall
/// through untouched.</summary>
internal sealed class ComponentStore : IStore, IStoreAtomic
{
    private const string QuarantineKind = "re.host.component-quarantine";
    private const string MigrationKind = "re.host.component-migration";

    private readonly IStore _inner;
    private readonly SemaphoreSlim _atomicFallback = new(1, 1);
    private readonly Dictionary<string, IComponentRegistration> _definitions = new();
    private readonly Dictionary<EntityRef, ComponentQuarantine> _quarantined = new();
    private readonly List<ComponentRepair> _repairs = [];
    private bool _quarantineLoaded;

    public ComponentStore(IStore inner) => _inner = inner;

    public IReadOnlyCollection<EntityRef> Quarantined => _quarantined.Keys;

    public IReadOnlyCollection<ComponentQuarantine> QuarantineRecords => _quarantined.Values;

    /// <summary>Rows repaired by a non-silent <c>Repair</c> switch in this process.</summary>
    public IReadOnlyCollection<ComponentRepair> Repairs => _repairs;

    public void Register(IComponentRegistration definition)
    {
        if (definition.Id is QuarantineKind or MigrationKind)
            throw new InvalidOperationException($"Component id '{definition.Id}' is reserved by the host.");

        _definitions[definition.Id] = definition;
    }

    public async Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
    {
        RejectReserved(entity);
        if (!_definitions.TryGetValue(entity.Kind, out var definition))
            return await _inner.GetAsync<T>(entity, ct);

        await LoadQuarantineAsync(ct);
        if (_quarantined.TryGetValue(entity, out var existing)
            && !CanRecover(existing, definition))
            throw Failure(existing);

        for (var attempt = 0; ; attempt++)
        {
            var raw = await _inner.GetAsync<StoredComponent>(entity, ct);
            if (raw is null)
                return null;

            try
            {
                return await LoadAsync<T>(entity, raw, definition, ct);
            }
            catch (ConcurrentComponentWriteException) when (attempt < 2)
            {
                // The daemon or another CLI process wrote the row between our read and the
                // compare-and-swap. Re-read and retry from the current value.
            }
        }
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
        RejectComponentEntity(entity);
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
        RejectComponentEntity(entity);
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

    private void RejectComponentEntity(EntityRef entity)
    {
        if (_definitions.ContainsKey(entity.Kind))
            throw new NotSupportedException(
                $"Entity kind '{entity.Kind}' is a versioned component; use GetAsync/SetAsync so "
                + "its stored version is preserved.");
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
            if (!_definitions.TryGetValue(entity.Kind, out var definition)
                || definition.ComponentType != typeof(T))
                continue;
            if (_quarantined.TryGetValue(entity, out var existing)
                && !CanRecover(existing, definition))
                continue;

            T? typed;
            try
            {
                typed = await LoadAsync<T>(entity, raw, definition, ct);
            }
            catch (Exception exception) when (exception is ComponentStoreException
                or ConcurrentComponentWriteException)
            {
                continue;
            }

            if (typed is not null)
                yield return (entity, typed);
        }

        await foreach (var (entity, value) in _inner.QueryAsync<T>(ct))
            if (entity.Kind is not (QuarantineKind or MigrationKind)
                && !_definitions.ContainsKey(entity.Kind))
                yield return (entity, value);
    }

    private async Task<T?> LoadAsync<T>(
        EntityRef entity,
        StoredComponent raw,
        IComponentRegistration definition,
        CancellationToken ct)
        where T : class
    {
        if (raw.Version > definition.CurrentVersion)
        {
            var quarantine = new ComponentQuarantine(
                entity.Kind,
                entity.Id,
                ComponentQuarantineReason.FutureVersion,
                raw.Version,
                definition.CurrentVersion,
                $"Stored version {raw.Version} is newer than current version "
                + $"{definition.CurrentVersion}; downgrades are not repaired.");
            await QuarantineAsync(quarantine, ct);
            throw Failure(quarantine);
        }

        if (raw.Version < definition.CurrentVersion && definition.Migrate is not null)
        {
            var migrationEntity = MigrationEntity(entity);
            var operation = Guid.NewGuid().ToString("n");
            await _inner.SetAsync(
                migrationEntity,
                new ComponentMigrationRecord(
                    operation,
                    entity.Kind,
                    entity.Id,
                    raw.Version,
                    definition.CurrentVersion,
                    "intent",
                    null),
                ct);

            T migratedValue;
            StoredComponent migratedRow;
            try
            {
                var migrated = definition.Migrate(
                        (JsonObject)raw.Data.DeepClone())
                    ?? throw new JsonException("The component migration returned null.");
                migratedValue = JsonSerializer.Deserialize<T>(migrated)
                    ?? throw new JsonException("The migrated payload deserialized to null.");
                migratedRow = new StoredComponent(
                    definition.CurrentVersion,
                    JsonSerializer.SerializeToNode(migratedValue)!.AsObject());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var quarantine = await FailMigrationAsync(
                    entity, migrationEntity, operation, raw, definition, ex, ct);
                throw Failure(quarantine, ex);
            }

            // The row write is a compare-and-swap against the exact bytes we migrated. A
            // concurrent writer makes this return false; the intent record stays for the retry.
            if (!await TryReplaceAsync(entity, raw, migratedRow, ct))
                throw new ConcurrentComponentWriteException(entity);

            try
            {
                await _inner.SetAsync(
                    migrationEntity,
                    new ComponentMigrationRecord(
                        operation,
                        entity.Kind,
                        entity.Id,
                        raw.Version,
                        definition.CurrentVersion,
                        "done",
                        null),
                    ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The row is already current. Leave the intent for the next read to close; do not
                // quarantine a successfully migrated value because journal persistence failed.
            }

            try
            {
                await ClearQuarantineAsync(entity, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A recoverable quarantine record is retried on the next read.
            }

            return migratedValue;
        }

        if (raw.Version < definition.CurrentVersion
            && (definition.Repair || definition.SilentRepair))
        {
            T? repaired;
            try
            {
                repaired = JsonSerializer.Deserialize<T>(raw.Data);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                var quarantine = new ComponentQuarantine(
                    entity.Kind,
                    entity.Id,
                    ComponentQuarantineReason.DeserializationFailed,
                    raw.Version,
                    definition.CurrentVersion,
                    "The older payload does not deserialize as the current shape: " + ex.Message);
                await QuarantineAsync(quarantine, ct);
                throw Failure(quarantine, ex);
            }

            if (repaired is not null)
            {
                var repairedRow = new StoredComponent(
                    definition.CurrentVersion,
                    JsonSerializer.SerializeToNode(repaired)!.AsObject());
                if (!await TryReplaceAsync(entity, raw, repairedRow, ct))
                    throw new ConcurrentComponentWriteException(entity);
                if (definition.Repair && !definition.SilentRepair)
                    _repairs.Add(new ComponentRepair(entity, raw.Version, definition.CurrentVersion));
                await ClearQuarantineAsync(entity, ct);
                return repaired;
            }
        }

        if (raw.Version != definition.CurrentVersion)
        {
            var quarantine = new ComponentQuarantine(
                entity.Kind,
                entity.Id,
                raw.Version > definition.CurrentVersion
                    ? ComponentQuarantineReason.FutureVersion
                    : ComponentQuarantineReason.VersionMismatch,
                raw.Version,
                definition.CurrentVersion,
                $"Stored version {raw.Version} does not match current version "
                + $"{definition.CurrentVersion}; no migration path is configured.");
            await QuarantineAsync(quarantine, ct);
            throw Failure(quarantine);
        }

        if (raw.Version == definition.CurrentVersion && definition.Migrate is not null)
        {
            var migrationEntity = MigrationEntity(entity);
            var record = await _inner.GetAsync<ComponentMigrationRecord>(migrationEntity, ct);
            if (record is { State: not "done" })
            {
                try
                {
                    await _inner.SetAsync(
                        migrationEntity,
                        record with { State = "done", Error = null },
                        ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // The row is already current; a later read can close the intent.
                }
            }
        }

        T? typed;
        try
        {
            typed = JsonSerializer.Deserialize<T>(raw.Data);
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

        await ClearQuarantineAsync(entity, ct);
        return typed;
    }

    private async Task<ComponentQuarantine> FailMigrationAsync(
        EntityRef entity,
        EntityRef migrationEntity,
        string operation,
        StoredComponent raw,
        IComponentRegistration definition,
        Exception error,
        CancellationToken ct)
    {
        await _inner.SetAsync(
            migrationEntity,
            new ComponentMigrationRecord(
                operation,
                entity.Kind,
                entity.Id,
                raw.Version,
                definition.CurrentVersion,
                "failed",
                error.Message),
            ct);
        var quarantine = new ComponentQuarantine(
            entity.Kind,
            entity.Id,
            ComponentQuarantineReason.DeserializationFailed,
            raw.Version,
            definition.CurrentVersion,
            "Component migration failed: " + error.Message);
        await QuarantineAsync(quarantine, ct);
        return quarantine;
    }

    private async Task<bool> TryReplaceAsync(
        EntityRef entity,
        StoredComponent expected,
        StoredComponent next,
        CancellationToken ct)
    {
        if (_inner is IStoreAtomic atomic)
        {
            var stale = false;
            var result = await atomic.UpdateAsync<StoredComponent>(
                entity,
                current =>
                {
                    if (current.Version != expected.Version
                        || !JsonNode.DeepEquals(current.Data, expected.Data))
                    {
                        stale = true;
                        return current;
                    }
                    return next;
                },
                ct);
            return result.Written && !stale;
        }

        await _atomicFallback.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = await _inner.GetAsync<StoredComponent>(entity, ct);
            if (current is null
                || current.Version != expected.Version
                || !JsonNode.DeepEquals(current.Data, expected.Data))
                return false;
            await _inner.SetAsync(entity, next, ct);
            return true;
        }
        finally
        {
            _atomicFallback.Release();
        }
    }

    private static bool CanRecover(
        ComponentQuarantine quarantine,
        IComponentRegistration definition) =>
        quarantine.Reason != ComponentQuarantineReason.FutureVersion
        && (definition.Migrate is not null || definition.Repair || definition.SilentRepair);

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
        if (entity.Kind is QuarantineKind or MigrationKind)
            throw new InvalidOperationException($"Entity kind '{entity.Kind}' is reserved by the host.");
    }

    private static EntityRef QuarantineEntity(EntityRef entity) =>
        new(QuarantineKind, $"{Uri.EscapeDataString(entity.Kind)}/{Uri.EscapeDataString(entity.Id)}");

    private static EntityRef MigrationEntity(EntityRef entity) =>
        new(MigrationKind, $"{Uri.EscapeDataString(entity.Kind)}/{Uri.EscapeDataString(entity.Id)}");

    private static ComponentStoreException Failure(
        ComponentQuarantine quarantine,
        Exception? inner = null) =>
        new(
            quarantine,
            $"Refusing to load component '{quarantine.Kind}' at '{quarantine.Entity}': " +
            $"{quarantine.Reason}: {quarantine.Details}",
            inner);
}

internal sealed record ComponentRepair(EntityRef Entity, int FromVersion, int ToVersion);

internal sealed class ConcurrentComponentWriteException(EntityRef entity)
    : Exception($"Component '{entity}' changed while it was being migrated; retrying.");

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
