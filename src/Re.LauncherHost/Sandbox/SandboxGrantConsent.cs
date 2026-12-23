using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Abi;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;

namespace Re.LauncherHost;

/// <summary>Host-side approval gate between a module's declared sandbox grants and effective
/// confinement. Declarations are never self-authorizing: every non-empty grant set is bound to
/// an explicit per-profile approval record keyed by the verified package snapshot and resolved
/// root paths.</summary>
internal interface IGuestGrantConsent
{
    void EnsureApproved(
        ModuleManifest manifest,
        string snapshotDirectory,
        ModuleSandboxGrants grants,
        IReadOnlyDictionary<string, string> resolvedRoots,
        IReadOnlyDictionary<string, string> resolvedWritableRoots) =>
        throw new NotSupportedException(
            "The sandbox grant consent implementation must handle additional roots.");

    /// <summary>Approval variant that also binds additional resolved paths for one grant, such
    /// as <c>kernel-store</c> spanning the primary and additional content-store roots.</summary>
    void EnsureApproved(
        ModuleManifest manifest,
        string snapshotDirectory,
        ModuleSandboxGrants grants,
        IReadOnlyDictionary<string, string> resolvedRoots,
        IReadOnlyDictionary<string, string> resolvedWritableRoots,
        IReadOnlyDictionary<string, IReadOnlyList<string>> resolvedAdditionalRoots) =>
        EnsureApproved(
            manifest,
            snapshotDirectory,
            grants,
            resolvedRoots,
            resolvedWritableRoots);
}

/// <summary>Interactive, profile-durable grant approval. A changed package snapshot, changed
/// declared grants or a changed resolved root path produces a new fingerprint and requires a new
/// decision. Non-interactive hosts fail closed unless the exact fingerprint was approved earlier.</summary>
internal sealed class PromptSandboxGrantConsent(
    ProductPaths paths,
    IPrompt? prompt) : IGuestGrantConsent
{
    internal const string StoreDirectoryName = "sandbox";
    internal const string StoreFileName = "grant-approvals.json";
    internal const int StoreSchemaVersion = 1;
    internal const int MaxStoreBytes = 1024 * 1024;

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoAdditionalRoots =
        ImmutableDictionary<string, IReadOnlyList<string>>.Empty;

    private readonly string _storePath = Path.Combine(paths.Data, StoreDirectoryName, StoreFileName);

    public void EnsureApproved(
        ModuleManifest manifest,
        string snapshotDirectory,
        ModuleSandboxGrants grants,
        IReadOnlyDictionary<string, string> resolvedRoots,
        IReadOnlyDictionary<string, string> resolvedWritableRoots) =>
        EnsureApproved(
            manifest,
            snapshotDirectory,
            grants,
            resolvedRoots,
            resolvedWritableRoots,
            NoAdditionalRoots);

    public void EnsureApproved(
        ModuleManifest manifest,
        string snapshotDirectory,
        ModuleSandboxGrants grants,
        IReadOnlyDictionary<string, string> resolvedRoots,
        IReadOnlyDictionary<string, string> resolvedWritableRoots,
        IReadOnlyDictionary<string, IReadOnlyList<string>> resolvedAdditionalRoots)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(grants);
        ArgumentNullException.ThrowIfNull(resolvedRoots);
        ArgumentNullException.ThrowIfNull(resolvedWritableRoots);
        ArgumentNullException.ThrowIfNull(resolvedAdditionalRoots);
        if (grants.IsEmpty)
            return;

        var fingerprint = Fingerprint(
            manifest,
            snapshotDirectory,
            grants,
            resolvedRoots,
            resolvedWritableRoots,
            resolvedAdditionalRoots);
        var approvals = ReadApprovals();
        if (approvals.TryGetValue(manifest.Id, out var existing)
            && string.Equals(existing, fingerprint, StringComparison.Ordinal))
        {
            return;
        }

        if (prompt is null || !prompt.IsInteractive)
        {
            throw new GuestModuleFailure(
                "sandbox.grant-consent-required",
                $"Module '{manifest.Id}' declares sandbox grants that need interactive approval "
                + "for this profile before it can run.");
        }

        var question = BuildQuestion(
            manifest,
            snapshotDirectory,
            grants,
            resolvedRoots,
            resolvedWritableRoots,
            resolvedAdditionalRoots);
        bool approved;
        try
        {
            approved = Task.Run(() => prompt.ConfirmAsync(question, false, CancellationToken.None))
                .GetAwaiter()
                .GetResult();
        }
        catch (OperationCanceledException)
        {
            throw new GuestModuleFailure(
                "sandbox.grant-consent-cancelled",
                $"Sandbox grant approval for module '{manifest.Id}' was cancelled.");
        }

        if (!approved)
        {
            throw new GuestModuleFailure(
                "sandbox.grant-denied",
                $"Sandbox grants for module '{manifest.Id}' were declined.");
        }

        approvals[manifest.Id] = fingerprint;
        WriteApprovals(approvals);
    }

    private static string BuildQuestion(
        ModuleManifest manifest,
        string snapshotDirectory,
        ModuleSandboxGrants grants,
        IReadOnlyDictionary<string, string> resolvedRoots,
        IReadOnlyDictionary<string, string> resolvedWritableRoots,
        IReadOnlyDictionary<string, IReadOnlyList<string>> resolvedAdditionalRoots)
    {
        var lines = new List<string>
        {
            $"Sandboxed module '{manifest.Id}' requests these grants for this profile:",
        };
        lines.AddRange(grants.Summarize());
        foreach (var (name, path) in resolvedRoots.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            lines.Add($"root path {name} -> {Path.GetFullPath(path)}");
        foreach (var (name, paths) in resolvedAdditionalRoots
                     .OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (paths is null)
                continue;
            foreach (var path in paths)
            {
                lines.Add(
                    $"additional root path {name} -> {Path.GetFullPath(path)}");
            }
        }
        foreach (var (name, path) in resolvedWritableRoots.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            lines.Add($"storage path {name} -> {Path.GetFullPath(path)}");
        lines.Add("Approve these grants for this package and profile?");
        return string.Join(Environment.NewLine, lines);
    }

    internal static string Fingerprint(
        ModuleManifest manifest,
        string snapshotDirectory,
        ModuleSandboxGrants grants,
        IReadOnlyDictionary<string, string> resolvedRoots,
        IReadOnlyDictionary<string, string> resolvedWritableRoots,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? resolvedAdditionalRoots = null)
    {
        var snapshotName = Path.GetFileName(Path.TrimEndingDirectorySeparator(snapshotDirectory));
        var builder = new StringBuilder();
        builder.Append("rook-sandbox-grants-v1\n");
        builder.Append(manifest.Id).Append('\n');
        builder.Append(manifest.Version).Append('\n');
        builder.Append(manifest.Assembly).Append('\n');
        builder.Append(snapshotName).Append('\n');
        foreach (var line in grants.Summarize().Order(StringComparer.Ordinal))
            builder.Append("grant:").Append(line).Append('\n');
        foreach (var (name, path) in resolvedRoots.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            builder.Append("root:").Append(name).Append('=').Append(Path.GetFullPath(path)).Append('\n');
        if (resolvedAdditionalRoots is not null)
        {
            foreach (var (name, paths) in resolvedAdditionalRoots
                         .OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (paths is null)
                    continue;
                foreach (var path in paths)
                {
                    builder.Append("root-additional:")
                        .Append(name)
                        .Append('=')
                        .Append(Path.GetFullPath(path))
                        .Append('\n');
                }
            }
        }
        foreach (var (name, path) in resolvedWritableRoots.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            builder.Append("storage:").Append(name).Append('=').Append(Path.GetFullPath(path)).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())))
            .ToLowerInvariant();
    }

    private Dictionary<string, string> ReadApprovals()
    {
        if (!File.Exists(_storePath))
            return new Dictionary<string, string>(StringComparer.Ordinal);

        try
        {
            var info = new FileInfo(_storePath);
            if (info.LinkTarget is not null)
            {
                throw new GuestModuleFailure(
                    "sandbox.grant-store-invalid",
                    "The sandbox grant approval store is a symbolic link.");
            }

            if (info.Length is <= 0 or > MaxStoreBytes)
            {
                throw new GuestModuleFailure(
                    "sandbox.grant-store-invalid",
                    "The sandbox grant approval store is empty or exceeds its size bound.");
            }

            using var document = JsonDocument.Parse(
                File.ReadAllText(_storePath, Encoding.UTF8),
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 8,
                });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var version)
                || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var schema)
                || schema != StoreSchemaVersion
                || !root.TryGetProperty("approvals", out var approvalsElement)
                || approvalsElement.ValueKind != JsonValueKind.Object)
            {
                throw new GuestModuleFailure(
                    "sandbox.grant-store-invalid",
                    "The sandbox grant approval store has an invalid shape.");
            }

            var approvals = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in approvalsElement.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(property.Name)
                    || property.Name.Length > 128
                    || property.Value.ValueKind != JsonValueKind.String
                    || property.Value.GetString() is not { Length: 64 } digest
                    || digest.Any(character => character is not ((>= '0' and <= '9')
                        or (>= 'a' and <= 'f'))))
                {
                    throw new GuestModuleFailure(
                        "sandbox.grant-store-invalid",
                        "The sandbox grant approval store contains an invalid record.");
                }

                approvals[property.Name] = digest;
            }

            return approvals;
        }
        catch (GuestModuleFailure)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException
                or ArgumentException)
        {
            throw new GuestModuleFailure(
                "sandbox.grant-store-invalid",
                $"The sandbox grant approval store could not be read: {exception.Message}");
        }
    }

    private void WriteApprovals(Dictionary<string, string> approvals)
    {
        try
        {
            var directory = Path.GetDirectoryName(_storePath)!;
            Directory.CreateDirectory(directory);
            var temp = _storePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var payload = JsonSerializer.Serialize(
                    new
                    {
                        schemaVersion = StoreSchemaVersion,
                        approvals,
                    },
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)
                    {
                        WriteIndented = true,
                    });
                File.WriteAllText(temp, payload, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.Move(temp, _storePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new GuestModuleFailure(
                "sandbox.grant-store-write-failed",
                $"The sandbox grant approval store could not be saved: {exception.Message}");
        }
    }
}
