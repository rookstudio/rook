using System.Text.Json;

namespace Rook.Desktop.Core.Preferences;

/// <summary>Stores <see cref="DesktopPreferences"/> as JSON at an injected path using atomic
/// temp-file replacement. A missing or corrupt file reads as defaults; no secrets are stored.</summary>
public sealed class JsonDesktopPreferencesStore : IDesktopPreferencesStore
{
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    /// <summary>Creates a store over the supplied file path. The caller owns platform path
    /// resolution (for example XDG config or roaming app data).</summary>
    public JsonDesktopPreferencesStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = Path.GetFullPath(filePath);
    }

    /// <summary>The absolute file path this store reads and writes.</summary>
    public string FilePath { get; }

    /// <inheritdoc />
    public async Task<DesktopPreferences> LoadAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return await ReadCoreAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SaveAsync(DesktopPreferences preferences, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ct.ThrowIfCancellationRequested();
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await WriteCoreAsync(preferences, ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<DesktopPreferences> UpdateAsync(
        Func<DesktopPreferences, DesktopPreferences> update,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        ct.ThrowIfCancellationRequested();
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = await ReadCoreAsync(ct).ConfigureAwait(false);
            var updated = update(current)
                ?? throw new InvalidOperationException("The preferences update returned null.");
            var sanitized = updated.Sanitize();
            if (sanitized != current)
                await WriteCoreAsync(sanitized, ct).ConfigureAwait(false);
            return sanitized;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task<DesktopPreferences> ReadCoreAsync(CancellationToken ct)
    {
        if (!File.Exists(FilePath))
            return new DesktopPreferences();
        try
        {
            var json = await File.ReadAllTextAsync(FilePath, ct).ConfigureAwait(false);
            var loaded = JsonSerializer.Deserialize(
                json,
                DesktopPreferencesJsonContext.Default.DesktopPreferences);
            return (loaded ?? new DesktopPreferences()).Sanitize();
        }
        catch (Exception exception) when (
            exception is JsonException
                or IOException
                or UnauthorizedAccessException
                or NotSupportedException)
        {
            return new DesktopPreferences();
        }
    }

    private async Task WriteCoreAsync(DesktopPreferences preferences, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(FilePath);
        var tempPath = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            var json = JsonSerializer.Serialize(
                preferences.Sanitize(),
                DesktopPreferencesJsonContext.Default.DesktopPreferences);
            var bytes = System.Text.Encoding.UTF8.GetBytes(json);
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
            File.Move(tempPath, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }
}
