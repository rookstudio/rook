using System.Buffers;
using System.Text.Json;

namespace Re.Host.Sandbox;

/// <summary>Host-owned durable policy epoch shared by brokers for one profile. Implementations
/// must advance and persist the epoch under a process-exclusive lock and never return an older
/// value than was already durable.</summary>
internal interface ISandboxPolicyEpochStore
{
    long Read();

    long Advance();

    T ExecuteLocked<T>(Func<long, T> action);
}

/// <summary>Atomic file-backed policy epoch store. A sibling lock file serializes the short
/// read/increment/write section across processes; the epoch file itself is replaced atomically
/// so a reader never observes a partial document. Missing state starts at epoch 1; malformed or
/// bounded-out state fails closed.</summary>
internal sealed class SandboxFilePolicyEpochStore : ISandboxPolicyEpochStore
{
    private const int SchemaVersion = 1;
    private const int MaxDocumentBytes = 4096;
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(1);
    private readonly object _gate = new();
    private readonly string _path;
    private readonly string _lockPath;

    internal SandboxFilePolicyEpochStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        _lockPath = _path + ".lock";
        var directory = Path.GetDirectoryName(_path)
            ?? throw new ArgumentException("The policy epoch path has no parent directory.", nameof(path));
        Directory.CreateDirectory(directory);
        _ = Read();
    }

    public long Read()
    {
        lock (_gate)
        {
            return ReadUnsafe();
        }
    }

    public long Advance()
    {
        lock (_gate)
        {
            return ExecuteLockedUnsafe(current =>
            {
                if (current == long.MaxValue)
                    throw new InvalidDataException("The durable sandbox policy epoch is exhausted.");
                var next = current + 1;
                var buffer = new ArrayBufferWriter<byte>();
                using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("schemaVersion", SchemaVersion);
                    writer.WriteNumber("policyEpoch", next);
                    writer.WriteEndObject();
                }

                SandboxFileOperationLedger.WriteAtomic(_path, buffer.WrittenSpan);
                return next;
            });
        }
    }

    public T ExecuteLocked<T>(Func<long, T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            return ExecuteLockedUnsafe(action);
        }
    }

    private T ExecuteLockedUnsafe<T>(Func<long, T> action)
    {
        using var processLock = AcquireProcessLock();
        return action(ReadUnsafe());
    }

    private long ReadUnsafe()
    {
        if (!File.Exists(_path))
            return 1;
        var info = new FileInfo(_path);
        if (info.Length > MaxDocumentBytes)
        {
            throw new InvalidDataException(
                $"Sandbox policy epoch '{_path}' is {info.Length} bytes, above the {MaxDocumentBytes}-byte bound.");
        }

        using var document = JsonDocument.Parse(File.ReadAllBytes(_path));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("schemaVersion", out var schema)
            || schema.GetInt32() != SchemaVersion
            || !root.TryGetProperty("policyEpoch", out var epochElement)
            || !epochElement.TryGetInt64(out var epoch)
            || epoch <= 0)
        {
            throw new InvalidDataException(
                $"Sandbox policy epoch '{_path}' has an unsupported shape or value.");
        }

        return epoch;
    }

    private FileStream AcquireProcessLock()
    {
        var deadline = Environment.TickCount64 + (long)LockTimeout.TotalMilliseconds;
        var delay = 5;
        while (true)
        {
            try
            {
                return new FileStream(
                    _lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    1,
                    FileOptions.None);
            }
            catch (IOException) when (Environment.TickCount64 < deadline)
            {
                Thread.Sleep(delay);
                delay = Math.Min(delay * 2, 50);
            }
        }
    }
}
