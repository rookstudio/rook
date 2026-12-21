using System.Buffers;
using System.Text;
using System.Text.Json;
using Re.Abi;

namespace Re.Accounts;

/// <summary>The accepted shape of one projected session file value.</summary>
public enum AccountSessionFieldKind
{
    /// <summary>An arbitrary non-empty bounded string.</summary>
    Text,

    /// <summary>A string accepted by <see cref="Guid.TryParse(string, out Guid)"/>.</summary>
    Uuid,

    /// <summary>A non-empty token of ASCII letters, digits, <c>_</c>, <c>.</c> or <c>-</c>.</summary>
    SafeToken,
}

/// <summary>Maps one provider-derived material name to one JSON property in a session file.</summary>
public sealed record AccountSessionFileField(
    string MaterialName,
    string PropertyName,
    bool Required = true,
    AccountSessionFieldKind Kind = AccountSessionFieldKind.Text);

/// <summary>A capability-specific request to project selected derived materials into a private
/// host-owned session file. Field names never select a provider or a game implementation.</summary>
public sealed record AccountSessionFileRequest(
    string Capability,
    IReadOnlyList<AccountSessionFileField> Fields,
    IReadOnlyDictionary<string, string>? Parameters = null);

/// <summary>A host-owned path reserved for exactly one future session file write. It carries no
/// secret material; the path is only valid with the projection instance that issued it.</summary>
public sealed record AccountSessionFileReservation(string Path);

/// <summary>Owns one materialized session file and deletes it when disposed.</summary>
public sealed class AccountSessionFileLease : IAsyncDisposable
{
    private readonly Func<ValueTask>? _remoteDispose;
    private int _disposed;

    internal AccountSessionFileLease(string path, string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Path = path;
        Id = id;
    }

    private AccountSessionFileLease(string path, string id, Func<ValueTask> remoteDispose)
        : this(path, id)
    {
        _remoteDispose = remoteDispose;
    }

    /// <summary>Creates a lease whose disposal is performed by the host that owns the file.</summary>
    internal static AccountSessionFileLease Remote(
        string path,
        string id,
        Func<ValueTask> dispose)
    {
        ArgumentNullException.ThrowIfNull(dispose);
        return new AccountSessionFileLease(path, id, dispose);
    }

    /// <summary>The absolute path of the session file.</summary>
    public string Path { get; }

    /// <summary>The host-owned reservation identifier that produced this file.</summary>
    public string Id { get; }

    /// <summary>Whether this lease has been disposed.</summary>
    public bool Disposed => Volatile.Read(ref _disposed) != 0;

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return ValueTask.CompletedTask;

        if (_remoteDispose is not null)
            return _remoteDispose();

        AccountSessionFileProjection.TryDeleteOwnedFile(Path);
        return ValueTask.CompletedTask;
    }
}

/// <summary>Reserves, materializes and releases host-private session files containing selected
/// account session material. The host keeps the file path; a guest receives only the path.</summary>
public interface IAccountSessionFileProjection
{
    /// <summary>Reserves a unique path for a future projection of <paramref name="request"/> for
    /// <paramref name="account"/>. No file is created and no material is acquired yet.</summary>
    Task<AccountSessionFileReservation> ReserveAsync(
        Account account,
        AccountSessionFileRequest request,
        CancellationToken ct = default);

    /// <summary>Materializes a previously reserved file. A reservation is single-use, expires,
    /// and only accepts the exact account it was issued for. The returned lease deletes the file
    /// on disposal.</summary>
    Task<AccountSessionFileLease> MaterializeAsync(
        Account account,
        AccountSessionFileReservation reservation,
        CancellationToken ct = default);

    /// <summary>Discards an unused reservation. A consumed or unknown reservation is a no-op.</summary>
    Task ReleaseAsync(
        AccountSessionFileReservation reservation,
        CancellationToken ct = default);
}

/// <summary>Shared validation and JSON writing for projected session files. It never embeds a
/// material value in an error message.</summary>
public static class AccountSessionFileFormat
{
    /// <summary>Maximum number of fields in one projection.</summary>
    public const int MaxFields = 64;

    /// <summary>Maximum length of a material or JSON property name.</summary>
    public const int MaxNameLength = 128;

    /// <summary>Maximum UTF-8 byte count of one projected value.</summary>
    public const int MaxValueBytes = 4096;

    /// <summary>Maximum UTF-8 byte count of the serialized JSON document.</summary>
    public const int MaxDocumentBytes = 65536;

    /// <summary>Validates the capability, fields and parameters of a projection request. Errors
    /// name the offending field or property but never a value.</summary>
    public static void ValidateRequest(AccountSessionFileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateSafeText(request.Capability, 256, nameof(request.Capability));
        ValidateFields(request.Fields);
        if (request.Parameters is { } parameters)
        {
            if (parameters.Count > 32)
                throw new ArgumentException("A projection request accepts at most 32 parameters.");
            foreach (var (key, value) in parameters)
            {
                ValidateSafeText(key, MaxNameLength, "parameter name");
                if (value is null)
                    throw new ArgumentException("A projection parameter value cannot be null.");
                ValidateSafeText(value, 1024, "parameter value");
            }
        }
    }

    /// <summary>Validates the projected value for one field without including the value in any
    /// thrown error.</summary>
    public static void ValidateValue(AccountSessionFileField field, string value)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (value is null)
            throw InvalidField(field, "is missing");
        if (value.Length == 0)
            throw InvalidField(field, "is empty");
        if (Encoding.UTF8.GetByteCount(value) > MaxValueBytes)
            throw InvalidField(field, $"exceeds {MaxValueBytes} UTF-8 bytes");

        switch (field.Kind)
        {
            case AccountSessionFieldKind.Text:
                return;
            case AccountSessionFieldKind.Uuid:
                if (!Guid.TryParse(value, out _))
                    throw InvalidField(field, "is not a UUID");
                return;
            case AccountSessionFieldKind.SafeToken:
                if (!IsSafeToken(value))
                    throw InvalidField(field, "is not a safe token");
                return;
            default:
                throw InvalidField(field, "has an unsupported kind");
        }
    }

    /// <summary>Serializes the present materials into a compact UTF-8 JSON object with the exact
    /// property names declared by <paramref name="fields"/>, without a BOM. Optional fields whose
    /// material is absent are omitted; missing required materials are refused.</summary>
    public static byte[] Serialize(
        IReadOnlyList<AccountSessionFileField> fields,
        IReadOnlyDictionary<string, string> materialValues)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(materialValues);
        ValidateFields(fields);

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            foreach (var field in fields)
            {
                if (materialValues.TryGetValue(field.MaterialName, out var value))
                {
                    ValidateValue(field, value);
                    writer.WriteString(field.PropertyName, value);
                }
                else if (field.Required)
                {
                    throw new AccountProviderException(
                        "session-material-missing",
                        $"Session material '{field.MaterialName}' is required for property "
                        + $"'{field.PropertyName}'.");
                }
            }
            writer.WriteEndObject();
        }

        if (buffer.WrittenCount > MaxDocumentBytes)
        {
            throw new AccountProviderException(
                "session-field-invalid",
                $"The session document exceeds {MaxDocumentBytes} UTF-8 bytes.");
        }
        return buffer.WrittenSpan.ToArray();
    }

    internal static void ValidateFields(IReadOnlyList<AccountSessionFileField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (fields.Count is 0 || fields.Count > MaxFields)
        {
            throw new ArgumentException(
                $"A session projection requires between 1 and {MaxFields} fields.");
        }

        var propertyNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (field is null)
                throw new ArgumentException("A session field cannot be null.");
            if (!IsSafeName(field.MaterialName, MaxNameLength))
            {
                throw new ArgumentException(
                    "A material name must be 1-128 ASCII letters, digits, '_', '.' or '-'.");
            }
            if (!IsSafeName(field.PropertyName, MaxNameLength))
            {
                throw new ArgumentException(
                    "A JSON property name must be 1-128 ASCII letters, digits, '_', '.' or '-'.");
            }
            if (!propertyNames.Add(field.PropertyName))
                throw new ArgumentException($"Duplicate session property name '{field.PropertyName}'.");
            if (!Enum.IsDefined(field.Kind))
                throw new ArgumentException($"Unsupported field kind for '{field.PropertyName}'.");
        }
    }

    private static void ValidateSafeText(string? value, int maxLength, string what)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"A session projection {what} cannot be empty.");
        if (value.Length > maxLength)
            throw new ArgumentException($"A session projection {what} is too long.");
        foreach (var character in value)
        {
            if (char.IsControl(character))
                throw new ArgumentException($"A session projection {what} contains a control character.");
        }
    }

    private static bool IsSafeName(string? value, int maxLength)
    {
        if (value is not { Length: > 0 } || value.Length > maxLength)
            return false;
        foreach (var character in value)
        {
            if (!IsSafeCharacter(character))
                return false;
        }
        return true;
    }

    private static bool IsSafeToken(string value)
    {
        foreach (var character in value)
        {
            if (!IsSafeCharacter(character))
                return false;
        }
        return value.Length > 0;
    }

    private static bool IsSafeCharacter(char character) =>
        character is >= 'A' and <= 'Z'
            or >= 'a' and <= 'z'
            or >= '0' and <= '9'
            or '_' or '.' or '-';

    private static AccountProviderException InvalidField(
        AccountSessionFileField field,
        string reason) =>
        new(
            "session-field-invalid",
            $"Session field '{field.PropertyName}' (material '{field.MaterialName}') {reason}.");
}

/// <summary>In-process session file projection over an <see cref="IAccountSessionBroker"/>.
/// Reservations and leases live only in this instance; the session directory is host-owned,
/// absolute, private to the current user, and never contains more than the active files.</summary>
public sealed class AccountSessionFileProjection : IAccountSessionFileProjection
{
    private static readonly TimeSpan DefaultReservationLifetime = TimeSpan.FromMinutes(2);
    internal const int MaxOutstandingReservations = 256;

    private readonly IAccountSessionBroker _broker;
    private readonly string _root;
    private readonly TimeSpan _reservationLifetime;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ReservationState> _reservations =
        new(StringComparer.Ordinal);

    /// <summary>Creates a projection rooted at <paramref name="sessionDirectory"/> with the
    /// default reservation lifetime.</summary>
    public AccountSessionFileProjection(IAccountSessionBroker broker, string sessionDirectory)
        : this(broker, sessionDirectory, DefaultReservationLifetime)
    {
    }

    /// <summary>Creates a projection rooted at <paramref name="sessionDirectory"/> with an
    /// explicit reservation lifetime.</summary>
    public AccountSessionFileProjection(
        IAccountSessionBroker broker,
        string sessionDirectory,
        TimeSpan reservationLifetime)
    {
        ArgumentNullException.ThrowIfNull(broker);
        if (string.IsNullOrWhiteSpace(sessionDirectory))
            throw new ArgumentException("A session directory is required.", nameof(sessionDirectory));
        if (!Path.IsPathFullyQualified(sessionDirectory))
        {
            throw new ArgumentException(
                "The session directory must be an absolute path.", nameof(sessionDirectory));
        }
        if (reservationLifetime <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(reservationLifetime), "The reservation lifetime must be positive.");
        }
        if (sessionDirectory.IndexOf('\0') >= 0)
            throw new ArgumentException("The session directory is invalid.", nameof(sessionDirectory));

        _broker = broker;
        _root = Path.GetFullPath(sessionDirectory);
        _reservationLifetime = reservationLifetime;
        EnsureRootDirectory();
    }

    /// <inheritdoc />
    public Task<AccountSessionFileReservation> ReserveAsync(
        Account account,
        AccountSessionFileRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentException.ThrowIfNullOrWhiteSpace(account.Id);
        AccountSessionFileFormat.ValidateRequest(request);
        ct.ThrowIfCancellationRequested();

        var fields = request.Fields.ToArray();
        IReadOnlyDictionary<string, string>? parameters = request.Parameters is { } source
            ? new Dictionary<string, string>(source, StringComparer.Ordinal)
            : null;

        EnsureRootDirectory();
        var id = Guid.NewGuid().ToString("N");
        var path = Path.Combine(_root, id + ".json");
        var now = DateTimeOffset.UtcNow;

        lock (_gate)
        {
            PruneExpiredLocked(now);
            if (_reservations.Count >= MaxOutstandingReservations)
            {
                throw new AccountProviderException(
                    "session-file-busy",
                    "Too many session file reservations are outstanding; retry after they expire.");
            }
            while (_reservations.ContainsKey(path) || File.Exists(path))
            {
                id = Guid.NewGuid().ToString("N");
                path = Path.Combine(_root, id + ".json");
            }
            _reservations.Add(path, new ReservationState(
                id,
                path,
                account.Id,
                account.Provider,
                request.Capability,
                fields,
                parameters,
                now.Add(_reservationLifetime)));
        }

        return Task.FromResult(new AccountSessionFileReservation(path));
    }

    /// <inheritdoc />
    public async Task<AccountSessionFileLease> MaterializeAsync(
        Account account,
        AccountSessionFileReservation reservation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(reservation);
        ArgumentException.ThrowIfNullOrWhiteSpace(account.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(reservation.Path);
        ct.ThrowIfCancellationRequested();

        ReservationState state;
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            if (!_reservations.TryGetValue(reservation.Path, out var found))
            {
                throw new AccountProviderException(
                    "reservation-invalid",
                    "The session file reservation is unknown, expired or already used.");
            }
            if (found.ExpiresUtc <= now)
            {
                _reservations.Remove(reservation.Path);
                throw new AccountProviderException(
                    "reservation-expired",
                    "The session file reservation has expired.");
            }
            if (!string.Equals(found.AccountId, account.Id, StringComparison.Ordinal)
                || !string.Equals(found.Provider, account.Provider, StringComparison.Ordinal))
            {
                throw new AccountProviderException(
                    "reservation-invalid",
                    "The session file reservation belongs to a different account.");
            }
            _reservations.Remove(reservation.Path);
            state = found;
        }

        ValidateOwnedPath(state.Path, state.Id);
        EnsureRootDirectory();

        AccountSessionLease materialLease;
        try
        {
            materialLease = await _broker.AcquireMaterialAsync(
                account,
                state.Capability,
                state.Parameters,
                ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw SanitizeBrokerFailure(exception);
        }

        if (materialLease is null)
        {
            throw new AccountProviderException(
                "session-incomplete", "The account broker returned no session material.");
        }

        try
        {
            var materials = materialLease.Materials;
            if (materials is null)
            {
                throw new AccountProviderException(
                    "session-incomplete", "The account broker returned no session material.");
            }

            var requested = new HashSet<string>(
                state.Fields.Select(field => field.MaterialName), StringComparer.Ordinal);
            var byName = new Dictionary<string, AccountSecretMaterial>(StringComparer.Ordinal);
            foreach (var material in materials)
            {
                if (material is null || string.IsNullOrWhiteSpace(material.Name))
                {
                    throw new AccountProviderException(
                        "session-incomplete", "The account broker returned an unnamed material.");
                }
                if (!byName.TryAdd(material.Name, material))
                {
                    throw new AccountProviderException(
                        "session-material-duplicate",
                        $"The account broker returned duplicate material '{material.Name}'.");
                }
                if (!requested.Contains(material.Name))
                {
                    throw new AccountProviderException(
                        "session-material-unknown",
                        $"The account broker returned unrequested material '{material.Name}'.");
                }
                if (material.Source is null || string.IsNullOrWhiteSpace(material.Reference.Value))
                {
                    throw new AccountProviderException(
                        "session-incomplete",
                        $"The account broker returned an unusable material '{material.Name}'.");
                }
            }

            foreach (var field in state.Fields)
            {
                if (field.Required && !byName.ContainsKey(field.MaterialName))
                {
                    throw new AccountProviderException(
                        "session-material-missing",
                        $"Session material '{field.MaterialName}' is required for property "
                        + $"'{field.PropertyName}'.");
                }
            }

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var field in state.Fields)
            {
                if (values.ContainsKey(field.MaterialName)
                    || !byName.TryGetValue(field.MaterialName, out var material))
                {
                    continue;
                }
                var value = await material.Source.UseAsync(
                    material.Reference,
                    static raw => Task.FromResult(raw),
                    ct).ConfigureAwait(false);
                if (value is null)
                {
                    throw new AccountProviderException(
                        "session-incomplete",
                        $"Session material '{material.Name}' has no value.");
                }
                values[field.MaterialName] = value;
            }

            var bytes = AccountSessionFileFormat.Serialize(state.Fields, values);
            await WriteFileAsync(state.Path, bytes, ct).ConfigureAwait(false);
            return new AccountSessionFileLease(state.Path, state.Id);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw SanitizeFailure(exception);
        }
        finally
        {
            await materialLease.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task ReleaseAsync(
        AccountSessionFileReservation reservation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        ArgumentException.ThrowIfNullOrWhiteSpace(reservation.Path);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            PruneExpiredLocked(DateTimeOffset.UtcNow);
            _reservations.Remove(reservation.Path);
        }
        return Task.CompletedTask;
    }

    private async Task WriteFileAsync(string path, byte[] bytes, CancellationToken ct)
    {
        if (File.Exists(path)
            || Directory.Exists(path)
            || new FileInfo(path).LinkTarget is not null)
        {
            throw new AccountProviderException(
                "reservation-invalid", "The reserved session file path is already occupied.");
        }

        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.None,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        var created = false;
        try
        {
            await using var stream = new FileStream(path, options);
            created = true;
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            if (created)
                TryDeleteOwnedFile(path);
            if (exception is IOException or UnauthorizedAccessException)
            {
                throw new AccountProviderException(
                    "session-file-failed", "The account session file could not be created.");
            }
            throw;
        }
    }

    private void EnsureRootDirectory()
    {
        if (Directory.Exists(_root))
        {
            if (new DirectoryInfo(_root).LinkTarget is not null)
            {
                throw new InvalidOperationException(
                    "The account session directory cannot be a symbolic link.");
            }
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    _root,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            return;
        }
        if (File.Exists(_root))
        {
            throw new InvalidOperationException(
                "The account session directory path is occupied by a file.");
        }

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(_root);
        }
        else
        {
            Directory.CreateDirectory(
                _root,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private void ValidateOwnedPath(string path, string id)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0)
        {
            throw new AccountProviderException(
                "reservation-invalid", "The reserved session file path is invalid.");
        }
        var full = Path.GetFullPath(path);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!string.Equals(full, path, StringComparison.Ordinal)
            || !string.Equals(Path.GetDirectoryName(full), _root, comparison)
            || !string.Equals(Path.GetFileName(full), id + ".json", StringComparison.Ordinal))
        {
            throw new AccountProviderException(
                "reservation-invalid",
                "The reserved session file path is outside the private session directory.");
        }
    }

    private void PruneExpiredLocked(DateTimeOffset now)
    {
        if (_reservations.Count == 0)
            return;
        List<string>? expired = null;
        foreach (var (path, state) in _reservations)
        {
            if (state.ExpiresUtc <= now)
                (expired ??= []).Add(path);
        }
        if (expired is null)
            return;
        foreach (var path in expired)
            _reservations.Remove(path);
    }

    private static AccountProviderException SanitizeBrokerFailure(Exception exception) =>
        exception as AccountProviderException
        ?? new AccountProviderException(
            "session-unavailable",
            "The account broker could not derive session material.");

    private static AccountProviderException SanitizeFailure(Exception exception) =>
        exception as AccountProviderException
        ?? new AccountProviderException(
            "session-file-failed",
            "The account session file could not be materialized.");

    internal static void TryDeleteOwnedFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // Cleanup is best effort; an already-missing or locked file is the same end state
            // for a short-lived credential projection.
        }
    }

    private sealed record ReservationState(
        string Id,
        string Path,
        string AccountId,
        string Provider,
        string Capability,
        AccountSessionFileField[] Fields,
        IReadOnlyDictionary<string, string>? Parameters,
        DateTimeOffset ExpiresUtc);
}
