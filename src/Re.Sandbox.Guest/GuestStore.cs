using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Abi;

namespace Re.Sandbox.Guest;

/// <summary>Durable JSON <see cref="IStore"/> confined to the bootstrap state root's private
/// <c>store</c> subdirectory. Entity keys are hashed into file names, values are bounded and
/// written atomically, and the stored type identity is matched against <c>typeof(T)</c> so a
/// different CLR type reads as absent rather than an exception. Atomic mutations serialize
/// through an OS file lock because each guest invocation runs in a fresh worker process.</summary>
internal sealed class GuestStore : IStore, IStoreAtomic
{
    internal const int MaxEntityKeyBytes = 1024;
    internal const int MaxValueBytes = 4 * 1024 * 1024;
    internal const int MaxEntities = 4096;
    private const int MaxRecordBytes = MaxValueBytes + 64 * 1024;
    private const int StoreSchemaVersion = 1;
    private const string LockFileName = ".store.lock";
    private const long LockTimeoutMilliseconds = 10_000;
    private const int LockRetryDelayMilliseconds = 15;

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly UnixFileMode PrivateFileMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite;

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
        var valueElement = SerializeValue<T>(entity, value);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            using var fileLock = await AcquireFileLockAsync(ct).ConfigureAwait(false);
            long revision = 1;
            if (File.Exists(entityPath))
            {
                try
                {
                    var existing = await ReadRecordAsync(entityPath, ct).ConfigureAwait(false);
                    if (existing is not null)
                        revision = checked(existing.Revision + 1);
                }
                catch (InvalidDataException)
                {
                    // A malformed record is replaced by Set, as before.
                }
            }
            else
            {
                var count = Directory.EnumerateFiles(_storeRoot, "*.json").Count();
                if (count >= MaxEntities)
                {
                    throw new InvalidOperationException(
                        $"The guest store is full ({MaxEntities} entities).");
                }
            }

            var bytes = BuildRecord<T>(entity, valueElement, revision);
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
            ct.ThrowIfCancellationRequested();
            using var fileLock = await AcquireFileLockAsync(ct).ConfigureAwait(false);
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

    public async Task<StoreWriteResult<T>> TryAddAsync<T>(
        EntityRef entity,
        T value,
        CancellationToken ct = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(value);
        ValidateEntity(entity);
        var entityPath = GetPath(entity);
        var valueElement = SerializeValue<T>(entity, value);
        var bytes = BuildRecord<T>(entity, valueElement, revision: 1);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            using var fileLock = await AcquireFileLockAsync(ct).ConfigureAwait(false);
            if (File.Exists(entityPath))
            {
                var existing = await ReadRecordAsync(entityPath, ct).ConfigureAwait(false);
                if (existing is not null)
                {
                    return Matches<T>(existing)
                        ? new StoreWriteResult<T>(StoreWriteStatus.AlreadyExists, 0, null)
                        : new StoreWriteResult<T>(StoreWriteStatus.TypeMismatch, 0, null);
                }
            }

            var count = Directory.EnumerateFiles(_storeRoot, "*.json").Count();
            if (count >= MaxEntities)
            {
                throw new InvalidOperationException(
                    $"The guest store is full ({MaxEntities} entities).");
            }

            await WriteAtomicAsync(entityPath, bytes, ct).ConfigureAwait(false);
            return new StoreWriteResult<T>(StoreWriteStatus.Written, 1, value);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StoreWriteResult<T>> UpdateAsync<T>(
        EntityRef entity,
        Func<T, T> update,
        CancellationToken ct = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(update);
        ValidateEntity(entity);
        var entityPath = GetPath(entity);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            using var fileLock = await AcquireFileLockAsync(ct).ConfigureAwait(false);
            if (!File.Exists(entityPath))
                return new StoreWriteResult<T>(StoreWriteStatus.Missing, 0, null);
            var record = await ReadRecordAsync(entityPath, ct).ConfigureAwait(false);
            if (record is null)
                return new StoreWriteResult<T>(StoreWriteStatus.Missing, 0, null);
            if (!Matches<T>(record))
                return new StoreWriteResult<T>(StoreWriteStatus.TypeMismatch, 0, null);

            var current = Deserialize<T>(record);
            ct.ThrowIfCancellationRequested();
            var next = update(current);
            ArgumentNullException.ThrowIfNull(next);
            var revision = checked(record.Revision + 1);
            var valueElement = SerializeValue<T>(entity, next);
            var bytes = BuildRecord<T>(entity, valueElement, revision);
            await WriteAtomicAsync(entityPath, bytes, ct).ConfigureAwait(false);
            return new StoreWriteResult<T>(StoreWriteStatus.Written, revision, next);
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

    private static JsonElement SerializeValue<T>(EntityRef entity, T value)
        where T : class
    {
        try
        {
            return JsonSerializer.SerializeToElement(value, typeof(T), GuestJson.Options);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            throw new InvalidOperationException(
                $"Entity '{entity.Kind}/{entity.Id}' value could not be serialized: {exception.Message}",
                exception);
        }
    }

    private static byte[] BuildRecord<T>(EntityRef entity, JsonElement valueElement, long revision)
        where T : class
    {
        var record = new GuestStoreRecord(
            StoreSchemaVersion,
            entity.Kind,
            entity.Id,
            typeof(T).FullName ?? typeof(T).Name,
            typeof(T).Assembly.GetName().Name ?? string.Empty,
            valueElement,
            revision);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(record, GuestJson.Options);
        if (bytes.Length > MaxRecordBytes)
        {
            throw new InvalidOperationException(
                $"Entity '{entity.Kind}/{entity.Id}' exceeds the {MaxValueBytes} byte store value limit.");
        }

        return bytes;
    }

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
        long length;
        try
        {
            length = info.Length;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        if (length > MaxRecordBytes)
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
                || string.IsNullOrEmpty(record.TypeAssembly)
                || record.Revision < 0)
            {
                throw new InvalidDataException("Guest store record is malformed.");
            }

            if (GetPath(new EntityRef(record.EntityKind, record.EntityId)) != path)
                throw new InvalidDataException("Guest store record key does not match its file name.");
            return record;
        }
    }

    private async Task<FileStream> AcquireFileLockAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EnsureStoreRoot();
        var lockPath = Path.Combine(_storeRoot, LockFileName);
        var started = Environment.TickCount64;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            RejectReparsePoint(lockPath);
            FileStream stream;
            try
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.OpenOrCreate,
                    Access = FileAccess.ReadWrite,
                    Share = FileShare.None,
                    BufferSize = 1,
                };
                if (!OperatingSystem.IsWindows())
                    options.UnixCreateMode = PrivateFileMode;
                stream = new FileStream(lockPath, options);
            }
            catch (IOException) when (Environment.TickCount64 - started < LockTimeoutMilliseconds)
            {
                await Task.Delay(LockRetryDelayMilliseconds, ct).ConfigureAwait(false);
                continue;
            }
            catch (IOException exception)
            {
                throw new IOException("Another guest invocation holds the store lock.", exception);
            }

            try
            {
                ValidateOpenedLock(stream, lockPath);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(stream.SafeFileHandle, PrivateFileMode);
                CleanupTemporaryFilesBestEffort();
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
    }

    private void EnsureStoreRoot()
    {
        Directory.CreateDirectory(_storeRoot);
        var info = new DirectoryInfo(_storeRoot);
        if (info.LinkTarget is not null
            || (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
        {
            throw new IOException("The guest store directory is a link or reparse point.");
        }
    }

    private static void RejectReparsePoint(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget is not null)
            throw new IOException("The guest store lock file is a link or reparse point.");
        if (info.Exists
            && (info.Attributes & (FileAttributes.Directory
                | FileAttributes.Device
                | FileAttributes.ReparsePoint)) != 0)
        {
            throw new IOException("The guest store lock path is not a regular file.");
        }
    }

    private static void ValidateOpenedLock(FileStream stream, string lockPath)
    {
        RejectReparsePoint(lockPath);
        var attributes = File.GetAttributes(lockPath);
        if ((attributes & (FileAttributes.Directory
            | FileAttributes.Device
            | FileAttributes.ReparsePoint)) != 0)
        {
            throw new IOException("The guest store lock path is not a regular file.");
        }

        if (OperatingSystem.IsLinux())
        {
            string? openedPath = null;
            try
            {
                var descriptor = (int)stream.SafeFileHandle.DangerousGetHandle();
                openedPath = File.ResolveLinkTarget(
                        $"/proc/self/fd/{descriptor}",
                        returnFinalTarget: true)
                    ?.FullName;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or NotSupportedException)
            {
            }

            if (openedPath is not null
                && !string.Equals(
                    Path.GetFullPath(openedPath),
                    Path.GetFullPath(lockPath),
                    PathComparison))
            {
                throw new IOException("The guest store lock handle does not match the lock path.");
            }
        }
    }

    private void CleanupTemporaryFilesBestEffort()
    {
        try
        {
            foreach (var temporary in Directory.EnumerateFiles(_storeRoot, "*.tmp"))
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private async Task WriteAtomicAsync(string path, byte[] bytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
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
        JsonElement Value,
        long Revision = 0);
}
