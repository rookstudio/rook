using System.Security.Cryptography;
using System.Text;
using Re.Abi;
using Re.Modules.Management;
using Re.Platform.Local;
using Re.Product;

namespace Re.Modules;

/// <summary>The exact admitted package identity an unsandboxed grant binds. Every field is derived
/// from verified bytes and host/profile/trust state, never from a manifest claim alone.</summary>
internal sealed record ModuleUnsandboxedGrantIdentity(
    string ModuleId,
    string Version,
    string CanonicalDescriptorDigest,
    string TreeDigest,
    string PackageSha256,
    string Assembly,
    string Verification,
    string? SignerId,
    string? SignerSha256,
    string PlatformRid,
    string ProfileScope)
{
    internal static string ScopeFor(ProductPaths? paths) =>
        ReadModelCompatibilityRules.ScopeFor(paths?.ProfileRoot, paths?.PortableRoot);

    internal static string CurrentPlatformRid => OfficialAddonHost.Rid;

    internal static string VerificationText(ModuleVerification verification) => verification switch
    {
        ModuleVerification.Signed => "signed",
        ModuleVerification.DigestOnly => "digest-only",
        ModuleVerification.Revoked => "revoked",
        _ => "unsigned",
    };

    internal static bool TryCreate(
        ModuleManifest manifest,
        string directory,
        ModuleTrustCheck trust,
        out ModuleUnsandboxedGrantIdentity? identity,
        out string? error)
    {
        identity = null;
        error = null;
        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id)
            || string.IsNullOrWhiteSpace(manifest.Version)
            || string.IsNullOrWhiteSpace(manifest.Assembly))
        {
            error = "Module identity is incomplete.";
            return false;
        }
        var tree = ModuleFileTree.Inspect(directory, out var treeError);
        if (treeError is not null)
        {
            error = $"Module '{manifest.Id}' file tree could not be inspected: {treeError}";
            return false;
        }
        var errors = new List<string>();
        var canonical = ModulePackageInspector.ComputeCanonicalDescriptorDigest(
            manifest,
            tree,
            errors);
        if (errors.Count > 0 || string.IsNullOrEmpty(canonical))
        {
            error = errors.Count > 0
                ? string.Join(Environment.NewLine, errors)
                : $"Module '{manifest.Id}' canonical descriptor digest is unavailable.";
            return false;
        }
        var assemblyPath = ModulePackageInspector.ResolveAssemblyPath(directory, manifest.Assembly);
        if (assemblyPath is null || !File.Exists(assemblyPath))
        {
            error = $"Module '{manifest.Id}' assembly '{manifest.Assembly}' is missing or escapes its module directory.";
            return false;
        }
        string sha;
        try
        {
            sha = ModuleTrustVerifier.ComputeSha256(assemblyPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error = $"Module '{manifest.Id}' assembly digest could not be computed: {exception.Message}";
            return false;
        }
        var verification = VerificationText(trust.Verification);
        if (trust.Verification == ModuleVerification.Revoked)
        {
            error = $"Module '{manifest.Id}' is revoked.";
            return false;
        }
        identity = new ModuleUnsandboxedGrantIdentity(
            manifest.Id,
            manifest.Version,
            canonical,
            tree.Digest,
            sha,
            manifest.Assembly,
            verification,
            string.IsNullOrWhiteSpace(trust.SignerId) ? null : trust.SignerId,
            string.IsNullOrWhiteSpace(trust.SignerSha256) ? null : trust.SignerSha256,
            CurrentPlatformRid,
            string.Empty);
        return true;
    }
}

/// <summary>One durable unsandboxed execution grant. A revoked grant stays as a tombstone with
/// revocation provenance; it can never authorize execution again.</summary>
internal sealed record ModuleUnsandboxedGrant(
    string GrantId,
    string ModuleId,
    string Version,
    string CanonicalDescriptorDigest,
    string TreeDigest,
    string PackageSha256,
    string Assembly,
    string Verification,
    string? SignerId,
    string? SignerSha256,
    string PlatformRid,
    string ProfileScope,
    DateTimeOffset GrantedAt,
    DateTimeOffset? ExpiresAt,
    string Actor,
    string State,
    DateTimeOffset? RevokedAt,
    string? RevokedActor,
    string? RevocationReason)
{
    internal const string ActiveState = "active";
    internal const string RevokedState = "revoked";

    internal static ModuleUnsandboxedGrant Create(
        ModuleUnsandboxedGrantIdentity identity,
        string grantId,
        DateTimeOffset grantedAt,
        string actor,
        DateTimeOffset? expiresAt = null) =>
        new(
            grantId,
            identity.ModuleId,
            identity.Version,
            identity.CanonicalDescriptorDigest,
            identity.TreeDigest,
            identity.PackageSha256,
            identity.Assembly,
            identity.Verification,
            identity.SignerId,
            identity.SignerSha256,
            identity.PlatformRid,
            identity.ProfileScope,
            grantedAt,
            expiresAt,
            actor,
            ActiveState,
            null,
            null,
            null);

    internal bool IsActiveAt(DateTimeOffset now) =>
        string.Equals(State, ActiveState, StringComparison.Ordinal)
        && (ExpiresAt is null || ExpiresAt.Value > now);

    internal ModuleUnsandboxedGrant Revoke(
        DateTimeOffset revokedAt,
        string actor,
        string reason) =>
        this with
        {
            State = RevokedState,
            RevokedAt = revokedAt,
            RevokedActor = actor,
            RevocationReason = reason,
        };
}

/// <summary>The host-owned product-store component holding every unsandboxed grant for one profile
/// scope. It lives in product.db, never in a module directory; a malformed row fails closed.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record ModuleUnsandboxedGrantRecord
{
    internal const string ComponentId = "re.modules/unsandboxed-grants";
    internal const int SchemaVersion = 1;
    internal const string Kind = "re.modules.unsandboxed-grants";
    internal const int CurrentDocumentVersion = 1;
    internal const int MaximumGrants = 256;
    internal const int MaximumScopeLength = 1024;

    public int DocumentVersion { get; init; } = CurrentDocumentVersion;
    public string DocumentKind { get; init; } = Kind;
    public string Scope { get; init; } = string.Empty;
    public IReadOnlyList<ModuleUnsandboxedGrant>? Grants { get; init; } = [];

    internal static ModuleUnsandboxedGrantRecord ForScope(
        string scope,
        IReadOnlyList<ModuleUnsandboxedGrant>? grants = null) =>
        new()
        {
            DocumentVersion = CurrentDocumentVersion,
            DocumentKind = Kind,
            Scope = scope,
            Grants = grants ?? [],
        };

    internal static bool Validate(
        ModuleUnsandboxedGrantRecord? record,
        string expectedScope,
        out string error)
    {
        error = string.Empty;
        if (record is null)
        {
            error = "Unsandboxed grant store row is empty.";
            return false;
        }
        if (record.DocumentVersion != CurrentDocumentVersion)
        {
            error = $"Unsandboxed grant store schema {record.DocumentVersion} is unsupported.";
            return false;
        }
        if (!string.Equals(record.DocumentKind, Kind, StringComparison.Ordinal))
        {
            error = "Unsandboxed grant store kind marker is invalid.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(record.Scope)
            || record.Scope.Length > MaximumScopeLength
            || record.Scope.Any(char.IsControl))
        {
            error = "Unsandboxed grant store scope is invalid.";
            return false;
        }
        if (!string.Equals(record.Scope, expectedScope, StringComparison.Ordinal))
        {
            error = $"Unsandboxed grant store scope '{record.Scope}' does not match this profile.";
            return false;
        }
        if (record.Grants is null || record.Grants.Count > MaximumGrants)
        {
            error = $"Unsandboxed grant store has an invalid grant list (maximum {MaximumGrants}).";
            return false;
        }
        var grantIds = new HashSet<string>(StringComparer.Ordinal);
        var activeByModule = new HashSet<string>(StringComparer.Ordinal);
        foreach (var grant in record.Grants)
        {
            if (grant is null)
            {
                error = "Unsandboxed grant store contains a null grant.";
                return false;
            }
            if (!IsSafeToken(grant.GrantId, 128)
                || !ModuleManagementOperations.IsSafeModuleId(grant.ModuleId)
                || !ModuleVersion.TryParse(grant.Version, out _, out _)
                || !IsHexDigest(grant.CanonicalDescriptorDigest)
                || !IsHexDigest(grant.TreeDigest)
                || !IsHexDigest(grant.PackageSha256)
                || string.IsNullOrWhiteSpace(grant.Assembly)
                || grant.Assembly.Length > 260
                || grant.Assembly.Any(char.IsControl)
                || grant.Verification is not ("signed" or "digest-only" or "unsigned")
                || !IsOptionalSigner(grant.SignerId, 128)
                || !IsOptionalDigest(grant.SignerSha256)
                || !IsSafeToken(grant.PlatformRid, 32)
                || !string.Equals(grant.ProfileScope, record.Scope, StringComparison.Ordinal)
                || grant.GrantedAt == default
                || (grant.ExpiresAt is { } expiresAt && expiresAt <= grant.GrantedAt)
                || !IsSafeActor(grant.Actor))
            {
                error = $"Unsandboxed grant '{grant.GrantId}' has invalid identity fields.";
                return false;
            }
            if (string.Equals(grant.Verification, "signed", StringComparison.Ordinal)
                && string.IsNullOrWhiteSpace(grant.SignerSha256))
            {
                error = $"Signed unsandboxed grant '{grant.GrantId}' is missing signer evidence.";
                return false;
            }
            if (!grantIds.Add(grant.GrantId))
            {
                error = $"Unsandboxed grant id '{grant.GrantId}' is duplicated.";
                return false;
            }
            if (string.Equals(grant.State, ModuleUnsandboxedGrant.ActiveState, StringComparison.Ordinal))
            {
                if (grant.RevokedAt is not null
                    || grant.RevokedActor is not null
                    || grant.RevocationReason is not null
                    || !activeByModule.Add(grant.ModuleId))
                {
                    error = $"Unsandboxed grant '{grant.GrantId}' has an invalid active tombstone state.";
                    return false;
                }
            }
            else if (string.Equals(grant.State, ModuleUnsandboxedGrant.RevokedState, StringComparison.Ordinal))
            {
                if (grant.RevokedAt is null
                    || grant.RevokedAt == default
                    || !IsSafeActor(grant.RevokedActor)
                    || string.IsNullOrWhiteSpace(grant.RevocationReason)
                    || grant.RevocationReason.Length > 512
                    || grant.RevocationReason.Any(char.IsControl))
                {
                    error = $"Unsandboxed grant '{grant.GrantId}' has an invalid revocation record.";
                    return false;
                }
            }
            else
            {
                error = $"Unsandboxed grant '{grant.GrantId}' has an unknown state '{grant.State}'.";
                return false;
            }
        }
        return true;
    }

    internal static bool MatchesPackage(
        ModuleUnsandboxedGrant grant,
        ModuleUnsandboxedGrantIdentity identity) =>
        string.Equals(grant.ModuleId, identity.ModuleId, StringComparison.Ordinal)
        && string.Equals(grant.Version, identity.Version, StringComparison.Ordinal)
        && string.Equals(
            grant.CanonicalDescriptorDigest,
            identity.CanonicalDescriptorDigest,
            StringComparison.OrdinalIgnoreCase)
        && string.Equals(grant.TreeDigest, identity.TreeDigest, StringComparison.OrdinalIgnoreCase)
        && string.Equals(grant.PackageSha256, identity.PackageSha256, StringComparison.OrdinalIgnoreCase)
        && string.Equals(grant.Assembly, identity.Assembly, StringComparison.Ordinal)
        && string.Equals(grant.PlatformRid, identity.PlatformRid, StringComparison.Ordinal)
        && string.Equals(grant.ProfileScope, identity.ProfileScope, StringComparison.Ordinal);

    internal static bool MatchesTrust(
        ModuleUnsandboxedGrant grant,
        ModuleUnsandboxedGrantIdentity identity) =>
        string.Equals(grant.Verification, identity.Verification, StringComparison.Ordinal)
        && string.Equals(grant.SignerId, identity.SignerId, StringComparison.Ordinal)
        && string.Equals(grant.SignerSha256, identity.SignerSha256, StringComparison.OrdinalIgnoreCase);

    internal static bool Matches(
        ModuleUnsandboxedGrant grant,
        ModuleUnsandboxedGrantIdentity identity,
        DateTimeOffset now) =>
        grant.IsActiveAt(now)
        && MatchesPackage(grant, identity)
        && MatchesTrust(grant, identity);

    internal ModuleUnsandboxedGrant? FindActive(
        ModuleUnsandboxedGrantIdentity identity,
        DateTimeOffset now,
        bool includeTrust = true) =>
        (Grants ?? []).FirstOrDefault(grant =>
            grant.IsActiveAt(now)
            && MatchesPackage(grant, identity)
            && (!includeTrust || MatchesTrust(grant, identity)));

    internal ModuleUnsandboxedGrant? LatestForModule(string moduleId) =>
        (Grants ?? [])
            .Where(grant => string.Equals(grant.ModuleId, moduleId, StringComparison.Ordinal))
            .OrderByDescending(grant => grant.GrantedAt)
            .ThenByDescending(grant => grant.GrantId, StringComparer.Ordinal)
            .FirstOrDefault();

    internal string StateForModule(string moduleId, DateTimeOffset now)
    {
        var grants = (Grants ?? [])
            .Where(grant => string.Equals(grant.ModuleId, moduleId, StringComparison.Ordinal))
            .ToArray();
        if (grants.Any(grant => grant.IsActiveAt(now)))
            return ModuleUnsandboxedGrant.ActiveState;
        if (grants.Any(grant => string.Equals(
                grant.State,
                ModuleUnsandboxedGrant.RevokedState,
                StringComparison.Ordinal)))
        {
            return ModuleUnsandboxedGrant.RevokedState;
        }
        if (grants.Any(grant => string.Equals(
                grant.State,
                ModuleUnsandboxedGrant.ActiveState,
                StringComparison.Ordinal)))
        {
            return "expired";
        }
        return "none";
    }

    private static bool IsHexDigest(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static bool IsOptionalDigest(string? value) =>
        value is null || value.Length == 0 || IsHexDigest(value);

    private static bool IsSafeToken(string? value, int maximum) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maximum
        && value.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-' or ':');

    private static bool IsOptionalSigner(string? value, int maximum) =>
        value is null
        || (value.Length > 0
            && value.Length <= maximum
            && !value.Any(char.IsControl));

    private static bool IsSafeActor(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && !value.Any(char.IsControl);

    internal static string Actor(string surface)
    {
        var user = Environment.UserName;
        if (string.IsNullOrWhiteSpace(user))
            user = "local";
        user = new string(user.Where(character =>
            !char.IsControl(character) && character is not (' ' or '\t')).ToArray());
        if (user.Length == 0)
            user = "local";
        return $"{surface}:{user[..Math.Min(user.Length, 96)]}";
    }
}

internal sealed record ModuleUnsandboxedGrantRead(
    ModuleUnsandboxedGrantRecord? Record,
    bool Exists,
    string? Error);

internal sealed record ModuleUnsandboxedGrantWrite(
    ModuleUnsandboxedGrantRecord? Record,
    string? Error);

/// <summary>Host-owned durable store seam for unsandboxed grants. Reads and writes validate the
/// full bounded document and fail closed on a malformed or profile-mismatched row.</summary>
internal interface IModuleUnsandboxedGrantStore
{
    Task<ModuleUnsandboxedGrantRead> ReadAsync(string expectedScope, CancellationToken ct = default);

    Task<ModuleUnsandboxedGrantWrite> WriteAsync(
        ModuleUnsandboxedGrantRecord record,
        CancellationToken ct = default);
}

/// <summary>Production store over the shared versioned product component store. One row per
/// profile scope sits in product.db; no grant file ever lives under a module directory.</summary>
internal sealed class ModuleUnsandboxedGrantStore : IModuleUnsandboxedGrantStore
{
    private readonly IStore _store;
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal ModuleUnsandboxedGrantStore(IStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    private static EntityRef EntityFor(string scope)
    {
        var hash = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        return new EntityRef(ModuleUnsandboxedGrantRecord.ComponentId, "scope-" + hash[..32]);
    }

    public async Task<ModuleUnsandboxedGrantRead> ReadAsync(
        string expectedScope,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(expectedScope)
            || expectedScope.Length > ModuleUnsandboxedGrantRecord.MaximumScopeLength)
        {
            return new ModuleUnsandboxedGrantRead(
                null,
                false,
                "The unsandboxed grant profile scope is invalid.");
        }
        try
        {
            var record = await _store
                .GetAsync<ModuleUnsandboxedGrantRecord>(EntityFor(expectedScope), ct)
                .ConfigureAwait(false);
            if (record is null)
                return new ModuleUnsandboxedGrantRead(null, false, null);
            if (!ModuleUnsandboxedGrantRecord.Validate(record, expectedScope, out var error))
                return new ModuleUnsandboxedGrantRead(null, true, error);
            return new ModuleUnsandboxedGrantRead(record, true, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new ModuleUnsandboxedGrantRead(
                null,
                true,
                $"Unsandboxed grant store could not be read: {exception.Message}");
        }
    }

    public async Task<ModuleUnsandboxedGrantWrite> WriteAsync(
        ModuleUnsandboxedGrantRecord record,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!ModuleUnsandboxedGrantRecord.Validate(record, record.Scope, out var validationError))
            return new ModuleUnsandboxedGrantWrite(null, validationError);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var existing = await _store
                .GetAsync<ModuleUnsandboxedGrantRecord>(EntityFor(record.Scope), ct)
                .ConfigureAwait(false);
            if (existing is not null
                && !ModuleUnsandboxedGrantRecord.Validate(existing, record.Scope, out var existingError))
            {
                return new ModuleUnsandboxedGrantWrite(
                    null,
                    $"Unsandboxed grant store is malformed and refuses overwrite: {existingError}");
            }
            await _store.SetAsync(EntityFor(record.Scope), record, ct).ConfigureAwait(false);
            return new ModuleUnsandboxedGrantWrite(record, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new ModuleUnsandboxedGrantWrite(
                null,
                $"Unsandboxed grant store could not be written: {exception.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>Non-durable fallback used only by standalone management test compositions that did
/// not wire a product store. Production composition always provides the durable store.</summary>
internal sealed class MemoryModuleUnsandboxedGrantStore : IModuleUnsandboxedGrantStore
{
    private readonly Dictionary<string, ModuleUnsandboxedGrantRecord> _records =
        new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<ModuleUnsandboxedGrantRead> ReadAsync(
        string expectedScope,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_records.TryGetValue(expectedScope, out var record))
                return new ModuleUnsandboxedGrantRead(null, false, null);
            if (!ModuleUnsandboxedGrantRecord.Validate(record, expectedScope, out var error))
                return new ModuleUnsandboxedGrantRead(null, true, error);
            return new ModuleUnsandboxedGrantRead(record, true, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ModuleUnsandboxedGrantWrite> WriteAsync(
        ModuleUnsandboxedGrantRecord record,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ct.ThrowIfCancellationRequested();
        if (!ModuleUnsandboxedGrantRecord.Validate(record, record.Scope, out var error))
            return new ModuleUnsandboxedGrantWrite(null, error);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_records.TryGetValue(record.Scope, out var existing)
                && !ModuleUnsandboxedGrantRecord.Validate(existing, record.Scope, out var existingError))
            {
                return new ModuleUnsandboxedGrantWrite(
                    null,
                    $"Unsandboxed grant store is malformed and refuses overwrite: {existingError}");
            }
            _records[record.Scope] = record;
            return new ModuleUnsandboxedGrantWrite(record, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    internal void Corrupt(string scope, ModuleUnsandboxedGrantRecord record) =>
        _records[scope] = record;
}
