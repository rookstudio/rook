using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Product;

namespace Re.Application.Diagnostics;

/// <summary>The verified revocation lookup available to the pack catalog. A registry-origin pack
/// fails closed when <see cref="Verified"/> is false; a local pinned pack is matched when a list
/// exists.</summary>
internal sealed class DiagnosticPackRevocation
{
    private readonly Func<string, string, string?, string?>? _match;

    internal DiagnosticPackRevocation(
        Func<string, string, string?, string?>? match,
        bool verified,
        string? unavailableReason = null)
    {
        _match = match;
        Verified = verified;
        UnavailableReason = unavailableReason;
    }

    internal bool Verified { get; }

    internal string? UnavailableReason { get; }

    internal static DiagnosticPackRevocation None { get; } = new(
        null,
        verified: false,
        "no verified revocation list is available");

    internal string? Match(string id, string version, string? sha256) =>
        Verified ? _match?.Invoke(id, version, sha256) : null;
}

internal enum DiagnosticPackOrigin
{
    Local = 0,
    Registry = 1,
}

/// <summary>Closed categories for catalog warnings that the doctor surfaces as stable
/// <c>diagnostics.pack-*</c> findings.</summary>
internal static class DiagnosticPackIssueKinds
{
    internal const string Invalid = "invalid";
    internal const string Revoked = "revoked";
    internal const string Duplicate = "duplicate";
    internal const string Orphan = "orphan";
    internal const string Unavailable = "unavailable";
}

internal sealed record DiagnosticPackIssue(
    string Kind,
    string Message,
    string? PackId = null,
    string? Version = null);

internal sealed record DiagnosticLoadedPack(
    DiagnosticRulePack Pack,
    DiagnosticPackOrigin Origin,
    string ArchiveSha256,
    string Entry,
    string PayloadJson)
{
    internal int Precedence => Origin == DiagnosticPackOrigin.Registry
        ? 2
        : Origin == DiagnosticPackOrigin.Local
            ? 0
            : 0;
}

internal sealed record DiagnosticPackCatalogSnapshot(
    IReadOnlyList<DiagnosticLoadedPack> Packs,
    IReadOnlyList<string> Warnings,
    string RuleCatalogDigest)
{
    internal static DiagnosticPackCatalogSnapshot Empty { get; } = new(
        [],
        [],
        DiagnosticPackCatalog.ComputeDigest([]));

    /// <summary>Structured classification of every bounded catalog warning for the doctor probe.
    /// A clean catalog carries an empty list; no skipped pack is silent.</summary>
    internal IReadOnlyList<DiagnosticPackIssue> Issues { get; init; } = [];

    internal IReadOnlyList<DiagnosticPackRule> ApplicableRules(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return [];
        var rules = new List<DiagnosticPackRule>();
        foreach (var loaded in Packs)
        {
            if (!loaded.Pack.GameIds.Any(candidate => GameIdAliases.Matches(candidate, gameId)))
                continue;
            foreach (var rule in loaded.Pack.Rules)
                rules.Add(new DiagnosticPackRule(loaded.Pack, rule));
        }
        return rules;
    }

    internal IReadOnlyList<DiagnosticLoadedPack> ApplicablePacks(string gameId) =>
        string.IsNullOrWhiteSpace(gameId)
            ? []
            : Packs.Where(pack =>
                    pack.Pack.GameIds.Any(candidate => GameIdAliases.Matches(candidate, gameId)))
                .ToArray();
}

/// <summary>Builds the per-run diagnostics pack catalog from installed data-only packages and
/// their receipts. It keys one pack per package id, validates every declaration again with the
/// closed schema, excludes revoked packs and registry packs without verified revocation
/// evidence, records duplicates and rule-code collisions deterministically, and hashes the final
/// ordered pack set as <see cref="DiagnosticPackCatalogSnapshot.RuleCatalogDigest"/>.</summary>
internal sealed class DiagnosticPackCatalog
{
    private const int MaximumManifestBytes = 64 * 1024;
    private const int MaximumWarnings = 64;

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly string? _assetRoot;
    private readonly DiagnosticPackRevocation _revocation;

    internal DiagnosticPackCatalog(
        string? assetRoot,
        DiagnosticPackRevocation? revocation = null)
    {
        _assetRoot = string.IsNullOrWhiteSpace(assetRoot)
            ? null
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(assetRoot));
        _revocation = revocation ?? DiagnosticPackRevocation.None;
    }

    internal DiagnosticPackCatalogSnapshot Load(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_assetRoot is null || !Directory.Exists(_assetRoot))
            return DiagnosticPackCatalogSnapshot.Empty;
        if (DiagnosticPathSafety.HasReparsePoint(_assetRoot, _assetRoot))
        {
            const string message = "Diagnostics asset root is a link; rule packs were skipped.";
            return new DiagnosticPackCatalogSnapshot(
                [],
                [message],
                ComputeDigest([]))
            {
                Issues = [new DiagnosticPackIssue(DiagnosticPackIssueKinds.Unavailable, message)],
            };
        }

        var warnings = new List<string>();
        var issues = new List<DiagnosticPackIssue>();
        var loaded = new List<DiagnosticLoadedPack>();
        string[] idDirectories;
        try
        {
            idDirectories = Directory.EnumerateDirectories(_assetRoot)
                .Where(path => !Path.GetFileName(path).StartsWith(".", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            const string message = "Diagnostics pack directory could not be read.";
            return new DiagnosticPackCatalogSnapshot(
                [],
                [message],
                ComputeDigest([]))
            {
                Issues = [new DiagnosticPackIssue(DiagnosticPackIssueKinds.Unavailable, message)],
            };
        }

        foreach (var idDirectory in idDirectories)
        {
            ct.ThrowIfCancellationRequested();
            var id = Path.GetFileName(idDirectory);
            if (DiagnosticPathSafety.HasReparsePoint(idDirectory, _assetRoot))
            {
                Warn(
                    warnings,
                    issues,
                    DiagnosticPackIssueKinds.Invalid,
                    $"Diagnostics pack '{id}' directory is a link and was skipped.",
                    id);
                continue;
            }
            DiagnosticAssetManifest? selectedManifest = null;
            string? selectedVersionDir = null;
            DiagnosticAssetReceipt? selectedReceipt = null;
            var candidates = new List<(DiagnosticAssetManifest Manifest, string VersionDir)>();
            string[] versionDirectories;
            try
            {
                versionDirectories = Directory.EnumerateDirectories(idDirectory)
                    .Order(StringComparer.Ordinal)
                    .ToArray();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Warn(
                    warnings,
                    issues,
                    DiagnosticPackIssueKinds.Unavailable,
                    $"Diagnostics pack '{id}' could not be inspected.",
                    id);
                continue;
            }

            foreach (var versionDirectory in versionDirectories)
            {
                var versionName = Path.GetFileName(versionDirectory);
                if (DiagnosticPathSafety.HasReparsePoint(versionDirectory, _assetRoot))
                {
                    Warn(
                        warnings,
                        issues,
                        DiagnosticPackIssueKinds.Invalid,
                        $"Diagnostics pack '{id}' version '{versionName}' directory is a link and was skipped.",
                        id,
                        versionName);
                    continue;
                }
                if (!TryReadManifest(
                        versionDirectory,
                        _assetRoot,
                        out var manifest,
                        out var manifestError))
                {
                    if (manifestError is not null)
                    {
                        Warn(
                            warnings,
                            issues,
                            DiagnosticPackIssueKinds.Invalid,
                            $"Diagnostics pack '{id}' version '{versionName}' has an unusable assets.json: {manifestError}",
                            id,
                            versionName);
                    }
                    else
                    {
                        Warn(
                            warnings,
                            issues,
                            DiagnosticPackIssueKinds.Invalid,
                            $"Asset package '{id}' version '{versionName}' has no assets.json manifest and was skipped.",
                            id,
                            versionName);
                    }
                    continue;
                }
                if (manifest!.Kind != AssetPackageKindsDiagnostics)
                    continue;
                if (!string.Equals(manifest.Id, id, StringComparison.Ordinal))
                {
                    Warn(
                        warnings,
                        issues,
                        DiagnosticPackIssueKinds.Invalid,
                        $"Diagnostics pack manifest id '{manifest.Id}' does not match its directory and was skipped.",
                        id,
                        versionName);
                    continue;
                }
                candidates.Add((manifest, versionDirectory));
            }

            if (candidates.Count == 0)
                continue;

            var receipt = DiagnosticAssetReceiptStore.Read(_assetRoot, id, out var receiptError);
            if (receiptError is not null)
            {
                Warn(
                    warnings,
                    issues,
                    DiagnosticPackIssueKinds.Invalid,
                    $"Diagnostics pack '{id}' receipt was refused: {receiptError}.",
                    id);
                continue;
            }
            if (receipt is null)
            {
                var versions = string.Join(", ", candidates.Select(item => item.Manifest.Version));
                Warn(
                    warnings,
                    issues,
                    DiagnosticPackIssueKinds.Orphan,
                    $"Diagnostics pack '{id}' ({versions}) has no verified install receipt and was skipped.",
                    id);
                continue;
            }
            if (receipt.Kind != AssetPackageKindsDiagnostics)
            {
                Warn(
                    warnings,
                    issues,
                    DiagnosticPackIssueKinds.Invalid,
                    $"Receipt for '{id}' does not declare a diagnostics pack and the pack was skipped.",
                    id,
                    receipt.Version);
                continue;
            }

            foreach (var candidate in candidates)
            {
                if (!string.Equals(candidate.Manifest.Version, receipt.Version, StringComparison.Ordinal))
                    continue;
                if (!string.Equals(candidate.Manifest.Entry, receipt.Entry, StringComparison.Ordinal))
                    continue;
                selectedManifest = candidate.Manifest;
                selectedVersionDir = candidate.VersionDir;
                selectedReceipt = receipt;
                break;
            }

            if (selectedManifest is null || selectedVersionDir is null || selectedReceipt is null)
            {
                Warn(
                    warnings,
                    issues,
                    DiagnosticPackIssueKinds.Orphan,
                    $"Diagnostics pack '{id}' has no installed payload matching receipt version '{receipt.Version}' and was skipped.",
                    id,
                    receipt.Version);
                continue;
            }

            var origin = selectedReceipt.Origin switch
            {
                DiagnosticAssetOrigins.Registry => DiagnosticPackOrigin.Registry,
                _ => DiagnosticPackOrigin.Local,
            };
            if (origin == DiagnosticPackOrigin.Registry
                && selectedReceipt.RegistrySigned
                && !_revocation.Verified)
            {
                Warn(
                    warnings,
                    issues,
                    DiagnosticPackIssueKinds.Unavailable,
                    $"Diagnostics pack '{id}' {selectedManifest.Version} is from a signed registry and "
                    + "verified revocation evidence is unavailable; the pack was skipped.",
                    id,
                    selectedManifest.Version);
                continue;
            }

            var revocationReason = _revocation.Match(
                selectedManifest.Id,
                selectedManifest.Version,
                selectedReceipt.Sha256);
            if (revocationReason is not null)
            {
                Warn(
                    warnings,
                    issues,
                    DiagnosticPackIssueKinds.Revoked,
                    $"Diagnostics pack '{id}' {selectedManifest.Version} is revoked: {revocationReason}",
                    id,
                    selectedManifest.Version);
                continue;
            }

            if (!TryResolveEntry(
                    _assetRoot,
                    selectedVersionDir,
                    selectedManifest.Entry,
                    out var entryPath,
                    out var entryError))
            {
                Warn(
                    warnings,
                    issues,
                    DiagnosticPackIssueKinds.Invalid,
                    $"Diagnostics pack '{id}' {selectedManifest.Version} entry is unusable: {entryError}",
                    id,
                    selectedManifest.Version);
                continue;
            }

            string payloadJson;
            try
            {
                var info = new FileInfo(entryPath);
                if (!info.Exists)
                {
                    Warn(
                        warnings,
                        issues,
                        DiagnosticPackIssueKinds.Orphan,
                        $"Diagnostics pack '{id}' {selectedManifest.Version} entry is missing and was skipped.",
                        id,
                        selectedManifest.Version);
                    continue;
                }
                if (info.Length > DiagnosticRulePackConstants.MaxDocumentBytes)
                {
                    Warn(
                        warnings,
                        issues,
                        DiagnosticPackIssueKinds.Invalid,
                        $"Diagnostics pack '{id}' {selectedManifest.Version} entry is larger than "
                        + $"{DiagnosticRulePackConstants.MaxDocumentBytes} bytes and was skipped.",
                        id,
                        selectedManifest.Version);
                    continue;
                }
                payloadJson = File.ReadAllText(entryPath, StrictUtf8);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or DecoderFallbackException)
            {
                Warn(
                    warnings,
                    issues,
                    DiagnosticPackIssueKinds.Orphan,
                    $"Diagnostics pack '{id}' {selectedManifest.Version} entry could not be read and was skipped.",
                    id,
                    selectedManifest.Version);
                continue;
            }

            if (!DiagnosticRulePackValidator.TryValidate(
                    payloadJson,
                    out var pack,
                    out var validationError))
            {
                Warn(
                    warnings,
                    issues,
                    DiagnosticPackIssueKinds.Invalid,
                    $"Diagnostics pack '{id}' {selectedManifest.Version} is invalid: {validationError}",
                    id,
                    selectedManifest.Version);
                continue;
            }
            if (!string.Equals(pack!.Id, selectedManifest.Id, StringComparison.Ordinal)
                || !string.Equals(pack.Version, selectedManifest.Version, StringComparison.Ordinal))
            {
                Warn(
                    warnings,
                    issues,
                    DiagnosticPackIssueKinds.Invalid,
                    $"Diagnostics pack '{id}' {selectedManifest.Version} payload identity does not match its manifest and was skipped.",
                    id,
                    selectedManifest.Version);
                continue;
            }

            loaded.Add(new DiagnosticLoadedPack(
                pack,
                origin,
                selectedReceipt.Sha256.ToLowerInvariant(),
                selectedManifest.Entry,
                payloadJson));
        }

        loaded = SelectByPrecedence(loaded, warnings, issues);
        loaded = ResolveRuleCollisions(loaded, warnings, issues);
        var ordered = loaded
            .OrderBy(pack => pack.Precedence * -1)
            .ThenBy(pack => pack.Pack.Id, StringComparer.Ordinal)
            .ThenByDescending(pack => pack.Pack.Version, VersionComparer.Instance)
            .ToArray();
        return new DiagnosticPackCatalogSnapshot(
            ordered,
            BoundWarnings(warnings),
            ComputeDigest(loaded))
        {
            Issues = BoundIssues(issues),
        };
    }

    private static void Warn(
        List<string> warnings,
        List<DiagnosticPackIssue> issues,
        string kind,
        string message,
        string? packId = null,
        string? version = null)
    {
        warnings.Add(message);
        issues.Add(new DiagnosticPackIssue(kind, message, packId, version));
    }

    private static List<DiagnosticLoadedPack> SelectByPrecedence(
        List<DiagnosticLoadedPack> loaded,
        List<string> warnings,
        List<DiagnosticPackIssue> issues)
    {
        var result = new List<DiagnosticLoadedPack>();
        foreach (var group in loaded.GroupBy(pack => pack.Pack.Id, StringComparer.Ordinal))
        {
            var candidates = group
                .OrderByDescending(pack => pack.Precedence)
                .ThenByDescending(pack => pack.Pack.Version, VersionComparer.Instance)
                .ToArray();
            result.Add(candidates[0]);
            foreach (var skipped in candidates.Skip(1))
            {
                Warn(
                    warnings,
                    issues,
                    DiagnosticPackIssueKinds.Duplicate,
                    $"Diagnostics pack '{skipped.Pack.Id}' {skipped.Pack.Version} "
                    + $"({skipped.Origin.ToString().ToLowerInvariant()}) was skipped because a higher-precedence pack with the same id is active.",
                    skipped.Pack.Id,
                    skipped.Pack.Version);
            }
        }
        return result;
    }

    private static List<DiagnosticLoadedPack> ResolveRuleCollisions(
        List<DiagnosticLoadedPack> loaded,
        List<string> warnings,
        List<DiagnosticPackIssue> issues)
    {
        var ordered = loaded
            .OrderByDescending(pack => pack.Precedence)
            .ThenBy(pack => pack.Pack.Id, StringComparer.Ordinal)
            .ThenByDescending(pack => pack.Pack.Version, VersionComparer.Instance)
            .ToArray();
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        var result = new List<DiagnosticLoadedPack>(ordered.Length);
        foreach (var pack in ordered)
        {
            var rules = new List<DiagnosticRule>(pack.Pack.Rules.Count);
            foreach (var rule in pack.Pack.Rules)
            {
                if (owners.TryGetValue(rule.Code, out var owner))
                {
                    Warn(
                        warnings,
                        issues,
                        DiagnosticPackIssueKinds.Duplicate,
                        $"Rule '{rule.Code}' from diagnostics pack '{pack.Pack.Id}' "
                        + $"{pack.Pack.Version} was skipped because pack '{owner}' already emits it.",
                        pack.Pack.Id,
                        pack.Pack.Version);
                    continue;
                }
                owners[rule.Code] = pack.Pack.Id;
                rules.Add(rule);
            }
            result.Add(pack with
            {
                Pack = rules.Count == pack.Pack.Rules.Count
                    ? pack.Pack
                    : pack.Pack with { Rules = rules },
            });
        }
        return result;
    }

    internal static string ComputeDigest(IReadOnlyList<DiagnosticLoadedPack> packs)
    {
        var builder = new StringBuilder("diagnostics-rule-pack-v1\n");
        foreach (var pack in packs
                     .OrderBy(pack => pack.Pack.Id, StringComparer.Ordinal)
                     .ThenBy(pack => pack.Pack.Version, StringComparer.Ordinal))
        {
            var payloadHash = Convert.ToHexString(
                    SHA256.HashData(Encoding.UTF8.GetBytes(pack.PayloadJson)))
                .ToLowerInvariant();
            builder.Append(pack.Pack.Id).Append('\0')
                .Append(pack.Pack.Version).Append('\0')
                .Append(payloadHash).Append('\n');
        }
        return Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())))
            .ToLowerInvariant();
    }

    private static bool TryReadManifest(
        string versionDirectory,
        string assetRoot,
        out DiagnosticAssetManifest? manifest,
        out string? error)
    {
        manifest = null;
        error = null;
        var path = Path.Combine(versionDirectory, "assets.json");
        if (!DiagnosticPathSafety.ExistsOrIsLink(path))
            return false;
        if (DiagnosticPathSafety.HasReparsePoint(path, assetRoot))
        {
            error = "assets.json is a link";
            return false;
        }

        string json;
        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaximumManifestBytes)
            {
                error = $"assets.json is larger than {MaximumManifestBytes} bytes";
                return false;
            }
            json = File.ReadAllText(path, StrictUtf8);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or DecoderFallbackException)
        {
            error = "assets.json could not be read as strict UTF-8";
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            error = "assets.json is not valid JSON";
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "assets.json root must be a JSON object";
                return false;
            }
            var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
            {
                if (property.Name is not ("schemaVersion" or "id" or "version" or "kind"
                    or "displayName" or "entry"))
                {
                    error = "assets.json contains unknown properties";
                    return false;
                }
                if (!fields.TryAdd(property.Name, property.Value))
                {
                    error = "assets.json contains duplicate properties";
                    return false;
                }
            }
            if (!fields.TryGetValue("schemaVersion", out var schema)
                || schema.ValueKind != JsonValueKind.Number
                || !schema.TryGetInt32(out var schemaVersion)
                || schemaVersion != 1
                || !TryString(fields, "id", out var id)
                || !TryString(fields, "version", out var version)
                || !TryString(fields, "kind", out var kind)
                || !TryString(fields, "displayName", out _)
                || !TryString(fields, "entry", out var entry)
                || string.IsNullOrWhiteSpace(entry))
            {
                error = "assets.json does not match the package manifest shape";
                return false;
            }
            manifest = new DiagnosticAssetManifest(id, version, kind, entry);
            return true;
        }
    }

    private static bool TryString(
        IReadOnlyDictionary<string, JsonElement> fields,
        string name,
        out string value)
    {
        value = string.Empty;
        if (!fields.TryGetValue(name, out var element)
            || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }
        value = element.GetString() ?? string.Empty;
        return !value.Any(char.IsControl);
    }

    private static bool TryResolveEntry(
        string assetRoot,
        string versionDirectory,
        string entry,
        out string path,
        out string error)
    {
        path = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(entry)
            || Path.IsPathRooted(entry)
            || entry.Contains('\\')
            || entry.Split('/').Any(segment => segment is "" or "." or ".."))
        {
            error = "the entry must be a relative file name inside the package";
            return false;
        }
        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(versionDirectory));
            var full = Path.GetFullPath(Path.Combine(root, entry));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, PathComparison))
            {
                error = "the entry escapes the package directory";
                return false;
            }
            if (DiagnosticPathSafety.HasReparsePoint(full, assetRoot))
            {
                error = "the entry or a parent directory is a link";
                return false;
            }
            path = full;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            error = "the entry path is unusable";
            return false;
        }
    }

    private static StringComparison PathComparison => DiagnosticPathSafety.PathComparison;

    private static IReadOnlyList<string> BoundWarnings(List<string> warnings) =>
        warnings
            .Where(warning => !string.IsNullOrWhiteSpace(warning))
            .Distinct(StringComparer.Ordinal)
            .Take(MaximumWarnings)
            .ToArray();

    private static IReadOnlyList<DiagnosticPackIssue> BoundIssues(List<DiagnosticPackIssue> issues) =>
        issues
            .Where(issue => !string.IsNullOrWhiteSpace(issue.Message))
            .Take(MaximumWarnings)
            .ToArray();

    private const string AssetPackageKindsDiagnostics = "diagnostics";

    private sealed record DiagnosticAssetManifest(
        string Id,
        string Version,
        string Kind,
        string Entry);

    private sealed class VersionComparer : IComparer<string>
    {
        internal static VersionComparer Instance { get; } = new();

        public int Compare(string? x, string? y)
        {
            var leftOk = DiagnosticVersion.TryParse(x, out var left);
            var rightOk = DiagnosticVersion.TryParse(y, out var right);
            if (leftOk && rightOk)
                return left.CompareTo(right);
            return leftOk ? 1 : rightOk ? -1 : StringComparer.Ordinal.Compare(x, y);
        }
    }
}
