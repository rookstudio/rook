using System.Text.Json;
using Re.GameKit;

namespace Re.Modules;

/// <summary>One dependency edge recorded when a registry module was installed. The range is the
/// publisher's signed requirement; the version is the concrete version the launcher installed to
/// satisfy it. Receipts live outside the signed module directory so signature version 2 keeps
/// covering exactly the publisher's files.</summary>
internal sealed record ModuleReceiptDependency(string Id, string Range, string Version);

/// <summary>What the launcher resolved and installed for one module id. A receipt is the on-disk
/// answer to "which dependencies does this installation promise?", which the registry document
/// alone cannot answer offline.</summary>
internal sealed record ModuleReceipt(
    int SchemaVersion,
    string Id,
    string Version,
    string Sha256,
    string Source,
    DateTimeOffset InstalledAt,
    IReadOnlyList<ModuleReceiptDependency> Dependencies)
{
    /// <summary>The one receipt schema this host writes and reads.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>The exact package archive this receipt was resolved from, when the source is a
    /// registry or index archive. Null for a local directory install, which has no portable
    /// archive to restore.</summary>
    public string? Archive { get; init; }

    /// <summary>The whole-archive SHA-256 named by the signed registry, when available.</summary>
    public string? ArchiveSha256 { get; init; }

    /// <summary>The canonical descriptor digest bound by an official add-on inventory entry, when
    /// this install is an approved official add-on. Audit evidence only.</summary>
    public string? DescriptorDigest { get; init; }

    /// <summary>The sealed file-tree digest bound by an official add-on inventory entry.</summary>
    public string? TreeDigest { get; init; }

    /// <summary>The official add-on inventory generation that approved this exact install.</summary>
    public long? InventoryGeneration { get; init; }

    /// <summary>The enrolled official publisher signer fingerprint verified for the package.</summary>
    public string? Signer { get; init; }
}

/// <summary>Reads and writes the writable root's receipt directory and names the delivery
/// transaction directory every mutation uses.</summary>
internal static class ModuleReceiptStore
{
    /// <summary>The receipt directory below the writable module root.</summary>
    public const string DirectoryName = ".receipts";

    /// <summary>The delivery journal directory below the writable module root.</summary>
    public const string TransactionDirectoryName = ".transactions";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The receipt directory for one module root.</summary>
    public static string DirectoryFor(string root) =>
        Path.Combine(Path.GetFullPath(root), DirectoryName);

    /// <summary>The delivery journal directory for one module root.</summary>
    public static string TransactionDirectoryFor(string root) =>
        Path.Combine(Path.GetFullPath(root), TransactionDirectoryName);

    /// <summary>The receipt path for one validated module id.</summary>
    public static string PathFor(string root, string id) =>
        Path.Combine(DirectoryFor(root), id + ".json");

    /// <summary>Reads one receipt, or null when the module has none.</summary>
    public static ModuleReceipt? Read(string root, string id) => ReadPath(PathFor(root, id));

    internal static ModuleReceipt? ReadPath(string path)
    {
        if (!File.Exists(path))
            return null;
        return JsonSerializer.Deserialize<ModuleReceipt>(RegularFile.ReadAllText(path), Json)
            ?? throw new InvalidDataException($"Module receipt '{path}' is empty.");
    }

    /// <summary>Reads every receipt. A malformed receipt is reported, not silently dropped.</summary>
    public static IReadOnlyList<ModuleReceipt> ReadAll(
        string root,
        out IReadOnlyList<string> errors)
    {
        var receiptDirectory = DirectoryFor(root);
        var receipts = new List<ModuleReceipt>();
        var failures = new List<string>();
        if (!Directory.Exists(receiptDirectory))
        {
            errors = failures;
            return receipts;
        }

        foreach (var path in Directory.EnumerateFiles(receiptDirectory, "*.json")
                     .Order(StringComparer.Ordinal))
        {
            try
            {
                var receipt = JsonSerializer.Deserialize<ModuleReceipt>(
                    RegularFile.ReadAllText(path),
                    Json);
                if (receipt is null
                    || receipt.SchemaVersion != ModuleReceipt.CurrentSchemaVersion
                    || string.IsNullOrWhiteSpace(receipt.Id))
                {
                    failures.Add($"Module receipt '{path}' is invalid or uses an unknown schema.");
                    continue;
                }

                receipts.Add(receipt);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or JsonException)
            {
                failures.Add($"Module receipt '{path}' could not be read: {exception.Message}");
            }
        }

        errors = failures;
        return receipts;
    }

    /// <summary>Stages one receipt below the transaction staging root and returns its path.</summary>
    public static string Stage(string stagingRoot, ModuleReceipt receipt)
    {
        var path = Path.Combine(
            Path.GetFullPath(stagingRoot),
            DirectoryName,
            receipt.Id + ".json");
        AtomicFile.WriteJson(path, receipt, Json);
        return path;
    }
}

/// <summary>One dependency-graph finding from the receipts. <see cref="IsError"/> means the
/// installed profile cannot satisfy the promise the launcher recorded.</summary>
internal sealed record ModuleDependencyFinding(string Code, string Message, bool IsError);

/// <summary>Audits receipts against the modules that are actually installed. This is the offline
/// check that was impossible when only signed registry metadata existed.</summary>
internal static class ModuleReceiptAudit
{
    /// <summary>Checks every receipt in the writable root against the installed version map.</summary>
    public static IReadOnlyList<ModuleDependencyFinding> Check(
        string root,
        IReadOnlyDictionary<string, string> installed)
    {
        var findings = new List<ModuleDependencyFinding>();
        var receipts = ModuleReceiptStore.ReadAll(root, out var readErrors);
        foreach (var error in readErrors)
            findings.Add(new ModuleDependencyFinding("receipt-unreadable", error, true));

        foreach (var receipt in receipts)
        {
            if (!installed.TryGetValue(receipt.Id, out var installedVersion))
            {
                findings.Add(new ModuleDependencyFinding(
                    "receipt-owner-missing",
                    $"Receipt for '{receipt.Id}' remains, but the module is not installed.",
                    false));
                continue;
            }

            if (!string.Equals(installedVersion, receipt.Version, StringComparison.Ordinal))
            {
                findings.Add(new ModuleDependencyFinding(
                    "receipt-version-mismatch",
                    $"Receipt for '{receipt.Id}' records {receipt.Version}, but "
                    + $"{installedVersion} is installed.",
                    true));
            }

            foreach (var dependency in receipt.Dependencies)
            {
                if (!installed.TryGetValue(dependency.Id, out var dependencyVersion))
                {
                    findings.Add(new ModuleDependencyFinding(
                        "dependency-missing",
                        $"'{receipt.Id}' requires '{dependency.Id}' {dependency.Range}, "
                        + "but it is not installed.",
                        true));
                    continue;
                }

                if (!ModuleVersionRange.TryParse(
                        dependency.Range,
                        out var range,
                        out var rangeError)
                    || range is null)
                {
                    findings.Add(new ModuleDependencyFinding(
                        "dependency-range-invalid",
                        $"Receipt for '{receipt.Id}' has an invalid range for "
                        + $"'{dependency.Id}': {rangeError}",
                        true));
                    continue;
                }

                if (!ModuleVersion.TryParse(
                        dependencyVersion,
                        out var installedDependency,
                        out _)
                    || !range.Contains(installedDependency))
                {
                    findings.Add(new ModuleDependencyFinding(
                        "dependency-unsatisfied",
                        $"'{receipt.Id}' requires '{dependency.Id}' {dependency.Range}, "
                        + $"but {dependencyVersion} is installed.",
                        true));
                }
            }
        }

        return findings;
    }
}
