using System.Text.Json;
using Re.GameKit;

namespace Re.Modules;

/// <summary>One exact package in a lockfile. Archive and archive digest are present only when the
/// installation has a portable download; a local directory install cannot be restored elsewhere.</summary>
internal sealed record ModuleLockEntry(
    string Id,
    string Version,
    string ManifestSha256,
    string? Archive,
    string? ArchiveSha256,
    string Source,
    IReadOnlyList<ModuleReceiptDependency> Dependencies);

/// <summary>The writable module root's reproducible set. It is a local, unsigned snapshot of the
/// receipts: the archive digest binds the bytes, and every module signature is still verified when
/// the archive is restored.</summary>
internal sealed record ModuleLockDocument(
    int SchemaVersion,
    DateTimeOffset GeneratedAt,
    IReadOnlyList<ModuleLockEntry> Modules)
{
    /// <summary>The one lockfile schema this host writes and reads.</summary>
    public const int CurrentSchemaVersion = 1;
}

/// <summary>Writes and reads <c>modules.lock.json</c> beside the installed modules and audits it
/// against the actual set. The lock is derived from receipts, never trusted as a signature.</summary>
internal static class ModuleLockStore
{
    /// <summary>The lockfile name below the writable module root.</summary>
    public const string FileName = "modules.lock.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The default lockfile path for one module root.</summary>
    public static string PathFor(string root) =>
        Path.Combine(Path.GetFullPath(root), FileName);

    /// <summary>Writes the receipt set in dependency-first order. Local installs keep their
    /// receipt but carry no archive, which makes restore refuse them explicitly.</summary>
    public static string Write(string root, IReadOnlyList<ModuleReceipt> receipts, DateTimeOffset generatedAt)
    {
        var path = PathFor(root);
        var ordered = Order(receipts);
        var document = new ModuleLockDocument(
            ModuleLockDocument.CurrentSchemaVersion,
            generatedAt,
            ordered.Select(receipt => new ModuleLockEntry(
                receipt.Id,
                receipt.Version,
                receipt.Sha256,
                receipt.Archive,
                receipt.ArchiveSha256,
                receipt.Source,
                receipt.Dependencies)).ToArray());
        AtomicFile.WriteJson(path, document, Json);
        return path;
    }

    /// <summary>Refreshes an existing lock from the receipts. Returns a warning instead of
    /// failing a completed module mutation; the lock is derived data, not the installation.</summary>
    public static string? Refresh(string root)
    {
        var receipts = ModuleReceiptStore.ReadAll(root, out var errors);
        if (errors.Count > 0)
            return "modules.lock.json was not refreshed: " + string.Join(" ", errors);
        try
        {
            Write(root, receipts, DateTimeOffset.UtcNow);
            return null;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return $"modules.lock.json was not refreshed: {exception.Message}";
        }
    }

    /// <summary>Reads the default lockfile. A missing lock is not an error; malformed content is.</summary>
    public static ModuleLockDocument? Read(string root, out string? error) =>
        ReadFile(PathFor(root), out error);

    /// <summary>Reads one lockfile path.</summary>
    public static ModuleLockDocument? ReadFile(string path, out string? error)
    {
        error = null;
        if (!File.Exists(path))
            return null;
        try
        {
            var document = JsonSerializer.Deserialize<ModuleLockDocument>(
                RegularFile.ReadAllText(path),
                Json);
            if (document is null
                || document.SchemaVersion != ModuleLockDocument.CurrentSchemaVersion
                || document.Modules is null)
            {
                error = $"Module lockfile '{path}' is invalid or uses an unknown schema.";
                return null;
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            var normalized = new List<ModuleLockEntry>(document.Modules.Count);
            foreach (var entry in document.Modules)
            {
                if (!IsSafeId(entry.Id)
                    || !ModuleVersion.TryParse(entry.Version, out _, out _)
                    || string.IsNullOrWhiteSpace(entry.ManifestSha256))
                {
                    error = $"Module lockfile '{path}' has an invalid module entry.";
                    return null;
                }

                if (!ids.Add(entry.Id))
                {
                    error = $"Module lockfile '{path}' lists '{entry.Id}' twice.";
                    return null;
                }

                if (entry.Archive is not null
                    && (entry.Archive.Length == 0
                        || entry.ArchiveSha256 is null
                        || entry.ArchiveSha256.Length != 64
                        || !entry.ArchiveSha256.All(char.IsAsciiHexDigit)))
                {
                    error = $"Module lockfile '{path}' has no valid archive digest for '{entry.Id}'.";
                    return null;
                }

                normalized.Add(entry with { Dependencies = entry.Dependencies ?? [] });
            }

            return document with { Modules = normalized };
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            error = $"Module lockfile '{path}' could not be read: {exception.Message}";
            return null;
        }
    }

    /// <summary>Compares a lockfile with the installed version map. Only lock entries are checked;
    /// a module with no receipt is reported by the receipt audit, not invented here.</summary>
    public static IReadOnlyList<ModuleDependencyFinding> Check(
        string root,
        IReadOnlyDictionary<string, string> installed)
    {
        var findings = new List<ModuleDependencyFinding>();
        var document = Read(root, out var error);
        if (error is not null)
        {
            findings.Add(new ModuleDependencyFinding("lock-unreadable", error, true));
            return findings;
        }

        if (document is null)
            return findings;
        var byId = document.Modules.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        foreach (var entry in document.Modules)
        {
            if (!installed.TryGetValue(entry.Id, out var version))
            {
                findings.Add(new ModuleDependencyFinding(
                    "lock-owner-missing",
                    $"modules.lock.json records '{entry.Id}' {entry.Version}, but it is not installed.",
                    true));
                continue;
            }

            if (!string.Equals(version, entry.Version, StringComparison.Ordinal))
            {
                findings.Add(new ModuleDependencyFinding(
                    "lock-version-mismatch",
                    $"modules.lock.json records '{entry.Id}' {entry.Version}, but {version} is installed.",
                    true));
            }

            foreach (var dependency in entry.Dependencies ?? [])
            {
                if (!byId.TryGetValue(dependency.Id, out var locked))
                {
                    var satisfiedByInstalled = installed.TryGetValue(dependency.Id, out var available)
                        && string.Equals(dependency.Version, available, StringComparison.Ordinal);
                    if (!satisfiedByInstalled)
                        findings.Add(new ModuleDependencyFinding(
                            "lock-dependency-missing",
                            $"modules.lock.json has no entry for '{entry.Id}' dependency '{dependency.Id}'.",
                            true));
                }
                else if (!string.Equals(dependency.Version, locked.Version, StringComparison.Ordinal))
                {
                    findings.Add(new ModuleDependencyFinding(
                        "lock-dependency-mismatch",
                        $"modules.lock.json records '{entry.Id}' dependency '{dependency.Id}' "
                        + $"{dependency.Version}, but the locked entry is {locked.Version}.",
                        true));
                }
            }
        }

        return findings;
    }

    /// <summary>Dependency-first order for restore and for stable diffs.</summary>
    private static IReadOnlyList<ModuleReceipt> Order(IReadOnlyList<ModuleReceipt> receipts)
    {
        var byId = receipts.ToDictionary(receipt => receipt.Id, StringComparer.Ordinal);
        var ordered = new List<ModuleReceipt>(receipts.Count);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        void Visit(ModuleReceipt receipt)
        {
            if (!visited.Add(receipt.Id))
                return;
            if (!visiting.Add(receipt.Id))
                return;
            foreach (var dependency in receipt.Dependencies.OrderBy(d => d.Id, StringComparer.Ordinal))
            {
                if (byId.TryGetValue(dependency.Id, out var dependencyReceipt))
                    Visit(dependencyReceipt);
            }

            visiting.Remove(receipt.Id);
            ordered.Add(receipt);
        }

        foreach (var receipt in receipts.OrderBy(r => r.Id, StringComparer.Ordinal))
            Visit(receipt);
        return ordered;
    }

    private static bool IsSafeId(string id) =>
        id.Length is > 0 and <= 64
        && id.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-');
}
