using Re.Module.Sdk;
using System.Security.Cryptography;
using System.Text;

namespace Re.Modules;

/// <summary>The typed outcome of checking one directory against the verified official add-on
/// inventory and the host-owned content-addressed store. Only <see cref="Admitted"/> grants
/// in-process official add-on execution.</summary>
internal enum OfficialAddonAdmissionStatus
{
    Admitted,
    NotListed,
    Reserved,
    OutsideStore,
    Mismatch,
    Invalid,
}

/// <summary>The precise reason paired with <see cref="OfficialAddonAdmissionStatus"/>.</summary>
internal enum OfficialAddonAdmissionReason
{
    None,
    ExactMatch,
    NotListed,
    PlainCopy,
    OutsideStore,
    InvalidDirectory,
    InvalidManifest,
    InspectionFailed,
    VersionMismatch,
    AssemblyMismatch,
    EntryMismatch,
    PackageDigestMismatch,
    DescriptorMismatch,
    TreeMismatch,
    FilesMismatch,
    BytesMismatch,
    MinHostApiMismatch,
    RoleMismatch,
    SignatureInvalid,
    EnrollmentUnavailable,
    EnrollmentPublisherMismatch,
    EnrollmentNamespaceMismatch,
    EnrollmentStale,
    InventoryInvalid,
    ReservedId,
    DuplicateId,
    DependencyMismatch,
}

/// <summary>The result of checking one official add-on directory. A non-null
/// <see cref="Entry"/> means the id is reserved by the official add-on inventory and may never
/// fall through to a plain copy or another package with the same id.</summary>
internal sealed record OfficialAddonMatch(
    OfficialAddonAdmissionStatus Status,
    OfficialAddonAdmissionReason Reason,
    OfficialAddonInventoryEntry? Entry,
    string? SignerSha256,
    string? Error)
{
    internal bool IsAdmitted => Status == OfficialAddonAdmissionStatus.Admitted && Entry is not null;
}

/// <summary>One official add-on directory refused before it could enter the loader candidate set
/// or any CLR probing. Kept separate from host release refusals so the local migration/cleanup
/// summary never treats the host-owned store as legacy user folders.</summary>
internal sealed record OfficialAddonRefusal(
    string? Directory,
    string? ModuleId,
    OfficialAddonInventoryEntry? Entry,
    OfficialAddonAdmissionStatus Status,
    OfficialAddonAdmissionReason Reason,
    string Error);

/// <summary>The update-key-approved official add-on authority. It binds the verified signed
/// snapshot to the verified official enrollment domain(s) and the host-owned content-addressed
/// store under the user module root. A candidate is admitted only with an exact inventory entry,
/// a valid signature-version-6 package signature from the enrolled official publisher key,
/// namespace ownership, exact descriptor/file-tree/bytes/RID/host-API match, dependency closure
/// membership and store path containment. It never reads the registry, manifest distribution,
/// trust history or receipts as authority.</summary>
internal sealed class OfficialAddonAuthority
{
    private readonly string _userRoot;
    private readonly HashSet<string> _reservedIds;

    private OfficialAddonAuthority(
        OfficialAddonInventory inventory,
        string userRoot,
        ModuleDomainEnrollmentDocument enrollment,
        IReadOnlyList<ModuleDomainOwnership> officialDomains,
        IReadOnlySet<string>? reservedIds)
    {
        Inventory = inventory;
        _userRoot = userRoot;
        Enrollment = enrollment;
        OfficialDomains = officialDomains;
        _reservedIds = reservedIds is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(reservedIds, StringComparer.Ordinal);
    }

    internal OfficialAddonInventory Inventory { get; }

    internal ModuleDomainEnrollmentDocument Enrollment { get; }

    internal IReadOnlyList<ModuleDomainOwnership> OfficialDomains { get; }

    internal string UserModulesRoot => _userRoot;

    internal static bool TryCreate(
        OfficialAddonInventory inventory,
        string userRoot,
        ModuleDomainEnrollmentDocument enrollment,
        IReadOnlySet<string>? reservedIds,
        out OfficialAddonAuthority? authority,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(enrollment);
        authority = null;
        error = null;
        if (!OfficialAddonInventory.Validate(inventory, reservedIds, out var validationError))
        {
            error = validationError ?? "Official add-on inventory is invalid.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(userRoot))
        {
            error = "Official add-on store root is missing.";
            return false;
        }
        string root;
        try
        {
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(userRoot));
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or IOException)
        {
            error = $"Official add-on store root '{userRoot}' is invalid: {exception.Message}";
            return false;
        }
        if (!string.Equals(inventory.Rid, OfficialAddonHost.Rid, StringComparison.Ordinal))
        {
            error = $"Official add-on inventory RID '{inventory.Rid}' does not match this host "
                + $"RID '{OfficialAddonHost.Rid}'.";
            return false;
        }
        if (inventory.HostContractVersion != ModuleContract.Version)
        {
            error = $"Official add-on inventory host contract version {inventory.HostContractVersion} "
                + $"does not match this host contract version {ModuleContract.Version}.";
            return false;
        }
        if (reservedIds is not null)
        {
            foreach (var entry in inventory.Entries)
            {
                if (reservedIds.Contains(entry.Id))
                {
                    error = $"Official add-on inventory entry '{entry.Id}' collides with a reserved "
                        + "host release id.";
                    return false;
                }
            }
        }
        var validation = ModuleRevocationV2.ValidateEnrollment(enrollment, requireSignature: true);
        if (validation is not null)
        {
            error = validation;
            return false;
        }
        var officialDomains = enrollment.Domains
            .Where(domain => string.Equals(
                domain.Authority,
                ModuleRevocationV2.OfficialAuthority,
                StringComparison.Ordinal))
            .ToArray();
        if (officialDomains.Length == 0)
        {
            error = "The verified enrollment statement declares no official domain.";
            return false;
        }
        if (OfficialAddonRules.ValidateEnrollmentNamespaces(inventory, officialDomains) is { } namespaceError)
        {
            error = namespaceError;
            return false;
        }
        authority = new OfficialAddonAuthority(
            inventory,
            root,
            enrollment,
            officialDomains,
            reservedIds);
        return true;
    }

    internal OfficialAddonInventoryEntry? FindEntry(string id) => Inventory.FindEntry(id);

    internal bool IsApprovedId(string id) => Inventory.FindEntry(id) is not null;

    /// <summary>True when an id belongs to the verified official add-on inventory or its enrolled
    /// official namespace; such an id must never be admitted by an unsandboxed grant.</summary>
    internal bool IsReservedOfficialId(string id) =>
        Inventory.FindEntry(id) is not null
        || OfficialDomains.Any(domain => domain.Namespaces.Any(@namespace =>
            OfficialAddonRules.IsWithinNamespace(id, @namespace)));

    internal IReadOnlyList<(OfficialAddonInstallRecord Record, string Directory)> DiscoverActiveDirectories(
        out IReadOnlyList<string> errors) =>
        OfficialAddonStore.ActiveDirectories(_userRoot, out errors);

    internal bool IsInStoreRoot(string directory)
    {
        try
        {
            var full = Path.GetFullPath(directory);
            var store = OfficialAddonStore.StoreRoot(_userRoot);
            return IsStrictlyUnder(store, full) || string.Equals(full, store, PathComparison);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or IOException)
        {
            return false;
        }
    }

    internal OfficialAddonMatch CheckDirectory(
        string directory,
        ModuleTrustPolicy policy,
        DateTimeOffset now,
        ModuleRevocationList? revocations = null)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.Invalid,
                OfficialAddonAdmissionReason.InvalidDirectory,
                null,
                null,
                "Official add-on directory is missing.");
        }
        if (HasParentSegment(directory))
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.OutsideStore,
                OfficialAddonAdmissionReason.OutsideStore,
                null,
                null,
                $"Official add-on directory '{directory}' contains a parent path segment.");
        }
        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or IOException)
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.Invalid,
                OfficialAddonAdmissionReason.InvalidDirectory,
                null,
                null,
                $"Official add-on directory '{directory}' is invalid: {exception.Message}");
        }

        var storeRoot = OfficialAddonStore.StoreRoot(_userRoot);
        var relative = Path.GetRelativePath(storeRoot, full);
        var lexicalInsideStore = !relative.StartsWith("..", StringComparison.Ordinal)
            && !Path.IsPathRooted(relative)
            && !string.Equals(relative, ".", StringComparison.Ordinal);
        if (!lexicalInsideStore)
            return CheckPlainCopy(full);

        if (HasReparsePoint(_userRoot, full))
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.OutsideStore,
                OfficialAddonAdmissionReason.OutsideStore,
                FindEntryByStoreName(full),
                null,
                $"Official add-on directory '{full}' crosses a symbolic link or reparse point.");
        }
        var physicalUser = ResolvePhysicalPath(_userRoot);
        var physicalDirectory = ResolvePhysicalPath(full);
        if (physicalUser is null || physicalDirectory is null)
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.OutsideStore,
                OfficialAddonAdmissionReason.OutsideStore,
                FindEntryByStoreName(full),
                null,
                $"Official add-on directory '{full}' could not be resolved inside the store root.");
        }
        var physicalStore = Path.Combine(
            physicalUser,
            OfficialAddonStore.DirectoryName,
            OfficialAddonStore.StoreDirectoryName);
        if (!IsStrictlyUnder(physicalStore, physicalDirectory))
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.OutsideStore,
                OfficialAddonAdmissionReason.OutsideStore,
                FindEntryByStoreName(full),
                null,
                $"Official add-on directory '{full}' is outside the host-owned content-addressed store.");
        }
        var segments = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 2)
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.Invalid,
                OfficialAddonAdmissionReason.InvalidDirectory,
                FindEntryByStoreName(full),
                null,
                $"Official add-on store directory '{full}' must have the layout "
                + "<store>/<treeDigest>/<id>.");
        }
        var treeDigest = segments[0];
        var id = segments[1];
        if (!OfficialAddonInventory.IsLowerHexDigest(treeDigest)
            || !OfficialAddonInventory.IsIdentifier(id, 128))
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.Invalid,
                OfficialAddonAdmissionReason.InvalidDirectory,
                null,
                null,
                $"Official add-on store directory '{full}' has an invalid tree digest or id.");
        }
        if (!Directory.Exists(full))
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.Invalid,
                OfficialAddonAdmissionReason.InvalidDirectory,
                Inventory.FindEntry(id),
                null,
                $"Official add-on store directory '{full}' does not exist.");
        }
        var entry = Inventory.FindEntry(id);
        if (entry is null)
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.NotListed,
                OfficialAddonAdmissionReason.NotListed,
                null,
                null,
                $"Official add-on store directory '{full}' is not listed in the verified "
                + $"official add-on inventory generation {Inventory.Generation}.");
        }
        if (!string.Equals(entry.TreeDigest, treeDigest, StringComparison.Ordinal))
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.Mismatch,
                OfficialAddonAdmissionReason.TreeMismatch,
                entry,
                null,
                $"Official add-on '{id}' store tree directory '{treeDigest}' does not match the "
                + $"inventory tree digest '{entry.TreeDigest}'.");
        }
        var match = MatchPackage(full, policy, now, revocations);
        if (match.Entry is null && match.Status != OfficialAddonAdmissionStatus.NotListed)
            return match with { Entry = entry };
        return match;
    }

    internal bool TryReservePlainCopy(string directory, out OfficialAddonMatch match)
    {
        match = CheckPlainCopy(directory);
        return match.Entry is not null;
    }

    internal OfficialAddonMatch MatchPackage(
        string directory,
        ModuleTrustPolicy policy,
        DateTimeOffset now,
        ModuleRevocationList? revocations = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (!ModuleManifestReader.TryRead(directory, out var manifest, out var manifestError))
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.Invalid,
                OfficialAddonAdmissionReason.InvalidManifest,
                null,
                null,
                manifestError);
        }
        var entry = Inventory.FindEntry(manifest.Id);
        if (entry is null)
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.NotListed,
                OfficialAddonAdmissionReason.NotListed,
                null,
                null,
                null);
        }
        if (OfficialAddonRules.ValidateForHost(
                Inventory,
                OfficialAddonHost.Rid,
                ModuleContract.Version,
                _reservedIds,
                now) is { } inventoryError)
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.Invalid,
                OfficialAddonAdmissionReason.InventoryInvalid,
                entry,
                null,
                inventoryError);
        }
        if (_reservedIds.Contains(entry.Id))
        {
            return Mismatch(
                entry,
                OfficialAddonAdmissionReason.ReservedId,
                $"Official add-on '{entry.Id}' collides with a reserved host release id.");
        }
        if (!string.Equals(
                entry.Role,
                OfficialAddonInventoryEntry.OfficialAddonRole,
                StringComparison.Ordinal))
        {
            return Mismatch(
                entry,
                OfficialAddonAdmissionReason.RoleMismatch,
                $"Official add-on '{entry.Id}' has non-official-addon role '{entry.Role}'.");
        }
        var timeliness = ModuleRevocationV2.CheckTimeliness(
            Enrollment.IssuedAt,
            Enrollment.ExpiresAt,
            now,
            OfficialAddonHost.MaximumFutureSkew);
        if (timeliness is not null)
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.Invalid,
                OfficialAddonAdmissionReason.EnrollmentStale,
                entry,
                null,
                $"Official add-on '{entry.Id}' enrollment is not timely: {timeliness}");
        }
        if (!string.Equals(
                manifest.Sha256?.Trim(),
                entry.PackageDigest,
                StringComparison.Ordinal))
        {
            return Mismatch(
                entry,
                OfficialAddonAdmissionReason.PackageDigestMismatch,
                $"Official add-on '{entry.Id}' package digest '{manifest.Sha256}' does not match "
                + $"inventory packageDigest '{entry.PackageDigest}'.");
        }
        if (manifest.MinHostApi != entry.MinHostApi
            || entry.MinHostApi < 1
            || entry.MinHostApi > ModuleContract.Version)
        {
            return Mismatch(
                entry,
                OfficialAddonAdmissionReason.MinHostApiMismatch,
                $"Official add-on '{entry.Id}' minHostApi {manifest.MinHostApi} does not match "
                + $"inventory minHostApi {entry.MinHostApi} for host API {ModuleContract.Version}.");
        }

        using var keys = ModuleTrustVerifier.LoadPolicyKeys(policy, out var keyError);
        var trust = ModuleTrustVerifier.VerifyManifest(
            manifest.Id,
            manifest.Version,
            manifest.Assembly,
            manifest.Sha256,
            manifest.Signature,
            manifest.SignatureAlgorithm,
            manifest.MinHostApi,
            manifest.Permissions,
            directory,
            policy,
            null,
            keyError,
            manifest.SignatureVersion,
            manifest.Files,
            revocations,
            keys.Keys,
            manifest.SignatureDeclarations(),
            manifest.PackageFormat);
        if (trust.Error is not null
            || trust.Verification != ModuleVerification.Signed
            || string.IsNullOrWhiteSpace(trust.SignerSha256))
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.Invalid,
                OfficialAddonAdmissionReason.SignatureInvalid,
                entry,
                trust.SignerSha256,
                trust.Error ?? $"Official add-on '{entry.Id}' does not carry a valid signature-version-6 "
                    + "package signature.");
        }
        var officialDomain = OfficialDomains.FirstOrDefault(domain =>
            string.Equals(domain.PublisherKeySha256, trust.SignerSha256, StringComparison.Ordinal)
            && domain.Namespaces.Any(@namespace =>
                OfficialAddonRules.IsWithinNamespace(manifest.Id, @namespace)));
        if (officialDomain is null)
        {
            var publisherMatches = OfficialDomains.Any(domain =>
                string.Equals(domain.PublisherKeySha256, trust.SignerSha256, StringComparison.Ordinal));
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.Invalid,
                publisherMatches
                    ? OfficialAddonAdmissionReason.EnrollmentNamespaceMismatch
                    : OfficialAddonAdmissionReason.EnrollmentPublisherMismatch,
                entry,
                trust.SignerSha256,
                publisherMatches
                    ? $"Official add-on '{entry.Id}' is outside the official enrollment namespaces "
                      + $"owned by publisher {trust.SignerSha256}."
                    : $"Official add-on '{entry.Id}' signer {trust.SignerSha256} does not match "
                      + "the enrolled official publisher key.");
        }

        var inspection = ModulePackageInspector.InspectDirectory(
            directory,
            policy,
            availableModuleIds: null,
            now: now,
            revocations: revocations,
            verifyTrust: false);
        if (!inspection.Valid
            || inspection.Descriptor is null
            || inspection.Tree is null
            || string.IsNullOrEmpty(inspection.CanonicalDescriptorDigest))
        {
            return Mismatch(
                entry,
                OfficialAddonAdmissionReason.InspectionFailed,
                inspection.Error ?? $"Official add-on '{entry.Id}' package inspection failed.");
        }
        if (!string.Equals(inspection.Descriptor.Id, entry.Id, StringComparison.Ordinal))
        {
            return Mismatch(
                entry,
                OfficialAddonAdmissionReason.EntryMismatch,
                $"Official add-on package id '{inspection.Descriptor.Id}' does not match entry '{entry.Id}'.");
        }
        if (!string.Equals(inspection.Descriptor.Version, entry.Version, StringComparison.Ordinal))
        {
            return Mismatch(
                entry,
                OfficialAddonAdmissionReason.VersionMismatch,
                $"Official add-on '{entry.Id}' version '{inspection.Descriptor.Version}' does not "
                + $"match inventory version '{entry.Version}'.");
        }
        if (!string.Equals(inspection.Descriptor.Assembly, entry.Assembly, StringComparison.Ordinal))
        {
            return Mismatch(
                entry,
                OfficialAddonAdmissionReason.AssemblyMismatch,
                $"Official add-on '{entry.Id}' assembly '{inspection.Descriptor.Assembly}' does not "
                + $"match inventory assembly '{entry.Assembly}'.");
        }
        if (!string.Equals(inspection.Descriptor.Entry, entry.Entry, StringComparison.Ordinal))
        {
            return Mismatch(
                entry,
                OfficialAddonAdmissionReason.EntryMismatch,
                $"Official add-on '{entry.Id}' entry '{inspection.Descriptor.Entry}' does not match "
                + $"inventory entry '{entry.Entry}'.");
        }
        if (!string.Equals(
                inspection.CanonicalDescriptorDigest,
                entry.DescriptorDigest,
                StringComparison.Ordinal))
        {
            return Mismatch(
                entry,
                OfficialAddonAdmissionReason.DescriptorMismatch,
                $"Official add-on '{entry.Id}' canonical descriptor does not match inventory "
                + $"descriptorDigest '{entry.DescriptorDigest}'.");
        }
        if (!string.Equals(inspection.Tree.Digest, entry.TreeDigest, StringComparison.Ordinal))
        {
            return Mismatch(
                entry,
                OfficialAddonAdmissionReason.TreeMismatch,
                $"Official add-on '{entry.Id}' file tree does not match inventory treeDigest "
                + $"'{entry.TreeDigest}'.");
        }
        if (inspection.Tree.Files.Count != entry.Files)
        {
            return Mismatch(
                entry,
                OfficialAddonAdmissionReason.FilesMismatch,
                $"Official add-on '{entry.Id}' file count {inspection.Tree.Files.Count} does not "
                + $"match inventory files {entry.Files}.");
        }
        if (inspection.Tree.TotalBytes != entry.Bytes)
        {
            return Mismatch(
                entry,
                OfficialAddonAdmissionReason.BytesMismatch,
                $"Official add-on '{entry.Id}' byte count {inspection.Tree.TotalBytes} does not "
                + $"match inventory bytes {entry.Bytes}.");
        }

        var pinned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pin in entry.Dependencies)
        {
            var separator = pin.IndexOf('@');
            if (separator > 0)
                pinned.Add(pin[..separator]);
        }
        foreach (var requirement in manifest.Requirements())
        {
            if (pinned.Contains(requirement.Id))
                continue;
            if (requirement.Optional && Inventory.FindEntry(requirement.Id) is null)
                continue;
            return Mismatch(
                entry,
                OfficialAddonAdmissionReason.DependencyMismatch,
                $"Official add-on '{entry.Id}' dependency '{requirement.Id}' is not approved by "
                + "the official add-on inventory closure.");
        }

        return new OfficialAddonMatch(
            OfficialAddonAdmissionStatus.Admitted,
            OfficialAddonAdmissionReason.ExactMatch,
            entry,
            trust.SignerSha256,
            null);
    }

    private OfficialAddonMatch CheckPlainCopy(string full)
    {
        OfficialAddonInventoryEntry? entry = null;
        if (ModuleManifestReader.TryRead(full, out var manifest, out _))
            entry = Inventory.FindEntry(manifest.Id);
        entry ??= FindEntryByStoreName(full);
        if (entry is null)
        {
            return new OfficialAddonMatch(
                OfficialAddonAdmissionStatus.NotListed,
                OfficialAddonAdmissionReason.NotListed,
                null,
                null,
                null);
        }
        return new OfficialAddonMatch(
            OfficialAddonAdmissionStatus.Reserved,
            OfficialAddonAdmissionReason.PlainCopy,
            entry,
            null,
            $"Official add-on '{entry.Id}' must be loaded from the host-owned content-addressed "
            + $"store under '{OfficialAddonStore.StoreRoot(_userRoot)}'; plain directory '{full}' "
            + "is refused.");
    }

    private OfficialAddonInventoryEntry? FindEntryByStoreName(string full) =>
        Inventory.FindEntry(Path.GetFileName(full));

    private static OfficialAddonMatch Mismatch(
        OfficialAddonInventoryEntry entry,
        OfficialAddonAdmissionReason reason,
        string error) =>
        new(
            OfficialAddonAdmissionStatus.Mismatch,
            reason,
            entry,
            null,
            error);

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool IsStrictlyUnder(string root, string candidate)
    {
        var comparison = PathComparison;
        if (string.Equals(candidate, root, comparison))
            return false;
        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            || root.EndsWith(Path.AltDirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return candidate.Length > prefix.Length
            && candidate.StartsWith(prefix, comparison);
    }

    private static bool HasParentSegment(string path)
    {
        foreach (var segment in path.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
                return true;
        }
        return false;
    }

    private static bool HasReparsePoint(string root, string full)
    {
        try
        {
            var relative = Path.GetRelativePath(Path.GetFullPath(root), full);
            if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                return true;
            var current = Path.GetFullPath(root);
            foreach (var segment in relative.Split(
                         [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                         StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                if (!File.Exists(current) && !Directory.Exists(current))
                    continue;
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    return true;
            }
            return false;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return true;
        }
    }

    private static string? ResolvePhysicalPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root))
                return null;
            var current = root;
            var segments = full[root.Length..].Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);
            foreach (var segment in segments)
            {
                var next = Path.Combine(current, segment);
                FileSystemInfo info = Directory.Exists(next)
                    ? new DirectoryInfo(next)
                    : new FileInfo(next);
                if (info.LinkTarget is not null)
                {
                    var target = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (target is null)
                        return null;
                    current = Path.GetFullPath(target.FullName);
                }
                else
                {
                    current = next;
                }
            }
            return Path.GetFullPath(current);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return null;
        }
    }
}
