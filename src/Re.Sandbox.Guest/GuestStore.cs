using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Abi;

namespace Re.Sandbox.Guest;

/// <summary>Durable JSON <see cref="IStore"/> confined to the bootstrap state root's private
/// <c>store</c> subdirectory. Entity keys are hashed into file names, values are bounded and
/// written atomically, and the stored type identity is matched against <c>typeof(T)</c> so a
/// different CLR type reads as absent rather than an exception.</summary>
internal sealed class GuestStore : IStore
{
    internal const int MaxEntityKeyBytes = 1024;
    internal const int MaxValueBytes = 4 * 1024 * 1024;
    internal const int MaxEntities = 4096;
    private const int MaxRecordBytes = MaxValueBytes + 64 * 1024;
    private const int StoreSchemaVersion = 1;

    private readonly string _storeRoot;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public GuestStore(string stateRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stateRoot);
        var full = Path.GetFullPath(stateRoot);
        if (!Path.IsPathFullyQualified(full))
            throw new ArgumentException("State root must be an absolute path.", nameof(stateRoot));
        _storeRoot = Path.Combine(full, "store");
    }

    public async Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default)
        where T : class
    {
        ValidateEntity(entity);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!TryGetPath(entity, out var path))
                return null;
            if (!File.Exists(path))
                return null;
            var record = await ReadRecordAsync(path, ct).ConfigureAwait(false);
            if (record is null || !Matches<T>(record))
                return null;
            return Deserialize<T>(record);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(value);
        ValidateEntity(entity);
        var entityPath = GetPath(entity);
        JsonElement valueElement;
        try
        {
            valueElement = JsonSerializer.SerializeToElement(value, typeof(T), GuestJson.Options);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            throw new InvalidOperationException(
                $"Entity '{entity.Kind}/{entity.Id}' value could not be serialized: {exception.Message}",
                exception);
        }

        var record = new GuestStoreRecord(
            StoreSchemaVersion,
            entity.Kind,
            entity.Id,
            typeof(T).FullName ?? typeof(T).Name,
            typeof(T).Assembly.GetName().Name ?? string.Empty,
            valueElement);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(record, GuestJson.Options);
        if (bytes.Length > MaxRecordBytes)
        {
            throw new InvalidOperationException(
                $"Entity '{entity.Kind}/{entity.Id}' exceeds the {MaxValueBytes} byte store value limit.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_storeRoot);
            if (!File.Exists(entityPath))
            {
                var count = Directory.EnumerateFiles(_storeRoot, "*.json").Count();
                if (count >= MaxEntities)
                {
                    throw new InvalidOperationException(
                        $"The guest store is full ({MaxEntities} entities).");
                }
            }

            await WriteAtomicAsync(entityPath, bytes, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default)
        where T : class
    {
        ValidateEntity(entity);
        var path = GetPath(entity);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(path))
                return false;
            File.Delete(path);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
        [EnumeratorCancellation] CancellationToken ct = default)
        where T : class
    {
        string[] paths;
        if (!Directory.Exists(_storeRoot))
            yield break;
        paths = [.. Directory.EnumerateFiles(_storeRoot, "*.json").Order(StringComparer.Ordinal)];
        if (paths.Length > MaxEntities)
            throw new InvalidOperationException($"The guest store exceeds {MaxEntities} entities.");
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            GuestStoreRecord? record;
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!File.Exists(path))
                    continue;
                record = await ReadRecordAsync(path, ct).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }

            if (record is null || !Matches<T>(record))
                continue;
            T value;
            try
            {
                value = Deserialize<T>(record);
            }
            catch (JsonException)
            {
                throw new InvalidDataException(
                    $"Guest store entity '{record.EntityKind}/{record.EntityId}' is corrupt.");
            }

            yield return (new EntityRef(record.EntityKind, record.EntityId), value);
        }
    }

    private static bool Matches<T>(GuestStoreRecord record) =>
        string.Equals(record.TypeName, typeof(T).FullName ?? typeof(T).Name, StringComparison.Ordinal)
        && string.Equals(
            record.TypeAssembly,
            typeof(T).Assembly.GetName().Name ?? string.Empty,
            StringComparison.Ordinal);

    private static T Deserialize<T>(GuestStoreRecord record)
        where T : class =>
        JsonSerializer.Deserialize<T>(record.Value, GuestJson.Options)
        ?? throw new InvalidDataException("Guest store entity value is null.");

    private static void ValidateEntity(EntityRef entity)
    {
        if (string.IsNullOrEmpty(entity.Kind) || string.IsNullOrEmpty(entity.Id))
            throw new ArgumentException("Store entity kind and id must be non-empty.", nameof(entity));
        if (GuestJson.HasControl(entity.Kind) || GuestJson.HasControl(entity.Id))
            throw new ArgumentException("Store entity kind and id must not contain control characters.", nameof(entity));
        if (!GuestJson.TryGetUtf8ByteCount(entity.Kind, out var kindBytes)
            || !GuestJson.TryGetUtf8ByteCount(entity.Id, out var idBytes)
            || kindBytes + idBytes > MaxEntityKeyBytes)
        {
            throw new ArgumentException("Store entity key exceeds the bounded size.", nameof(entity));
        }
    }

    private string GetPath(EntityRef entity)
    {
        var key = entity.Kind + "\0" + entity.Id;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Combine(_storeRoot, hash + ".json");
    }

    private bool TryGetPath(EntityRef entity, out string path)
    {
        path = GetPath(entity);
        return path.StartsWith(_storeRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private async Task<GuestStoreRecord?> ReadRecordAsync(string path, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxRecordBytes)
        {
            throw new InvalidDataException(
                $"Guest store file '{Path.GetFileName(path)}' exceeds the bounded record size.");
        }

        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        if (bytes.Length > MaxRecordBytes)
            throw new InvalidDataException("Guest store record exceeds the bounded size.");
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 32,
            });
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Guest store record is not valid JSON.", exception);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || GuestJson.FindDuplicateProperty(document.RootElement) is not null)
            {
                throw new InvalidDataException("Guest store record is malformed.");
            }

            GuestStoreRecord? record;
            try
            {
                record = JsonSerializer.Deserialize<GuestStoreRecord>(document.RootElement, GuestJson.Options);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("Guest store record is malformed.", exception);
            }

            if (record is null
                || record.SchemaVersion != StoreSchemaVersion
                || string.IsNullOrEmpty(record.EntityKind)
                || string.IsNullOrEmpty(record.EntityId)
                || string.IsNullOrEmpty(record.TypeName)
                || string.IsNullOrEmpty(record.TypeAssembly))
            {
                throw new InvalidDataException("Guest store record is malformed.");
            }

            if (GetPath(new EntityRef(record.EntityKind, record.EntityId)) != path)
                throw new InvalidDataException("Guest store record key does not match its file name.");
            return record;
        }
    }

    private async Task WriteAtomicAsync(string path, byte[] bytes, CancellationToken ct)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(
                temp,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 8192,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try
                {
                    File.Delete(temp);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    public sealed record GuestStoreRecord(
        int SchemaVersion,
        string EntityKind,
        string EntityId,
        string TypeName,
        string TypeAssembly,
        JsonElement Value);
}
