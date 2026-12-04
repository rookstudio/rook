using System.Formats.Tar;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;

namespace Re.Cli.App;

/// <summary>An update refusal with a stable code and an actionable message.</summary>
internal sealed class ProductUpdateException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>The signed launcher update document. The detached <c>.sig</c> beside the document is
/// verified before any field is trusted; the archive's digest is authenticated by the signed
/// <c>SHA256SUMS</c>, not by a field this document could forge.</summary>
internal sealed record UpdateManifestDocument(
    string Version,
    string Channel,
    string Archive,
    string? Notes);

internal sealed record LoadedUpdateManifest(
    UpdateManifestDocument Document,
    string Source,
    string LatestVersion);

/// <summary>Checks and applies a signed launcher update using the same release key and atomic
/// directory swap the shell installer uses. The service never trusts a manifest field before the
/// detached signature verifies, and never trusts an archive before the signed checksum names it.</summary>
internal sealed class ProductUpdateService(
    HttpClient http,
    ProductPaths paths,
    ISettingsService settings,
    string? currentVersion = null,
    string? binDirectory = null,
    string? releaseKeyPem = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _currentVersion = Normalize(
        currentVersion ?? Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "2.0.2");
    private readonly string _releaseKeyPem = releaseKeyPem ?? string.Empty;

    public async Task<LauncherUpdateView> CheckAsync(CancellationToken ct)
    {
        var channel = await ChannelAsync(ct).ConfigureAwait(false);
        var configured = (await settings.GetAsync(ProductSettingKeys.UpdateManifest, ct)
            .ConfigureAwait(false)).Value.Trim();
        var loaded = await ReadManifestAsync(ct).ConfigureAwait(false);
        if (loaded is null)
        {
            return new LauncherUpdateView(
                channel,
                _currentVersion,
                _currentVersion,
                Available: false,
                Verified: false,
                Source: configured,
                Notes: configured.Length == 0
                    ? "No signed update source is configured. Set updates.manifest or RL_UPDATE_MANIFEST."
                    : "No signed update manifest is published at the configured source yet.");
        }
        var available = IsNewer(loaded.LatestVersion, _currentVersion)
            && ChannelAllows(channel, loaded.Document.Channel);
        return new LauncherUpdateView(
            channel,
            _currentVersion,
            loaded.LatestVersion,
            available,
            Verified: true,
            loaded.Source,
            loaded.Document.Notes);
    }

    public async Task<LauncherUpdateApplyView> ApplyAsync(CancellationToken ct)
    {
        var channel = await ChannelAsync(ct).ConfigureAwait(false);
        var loaded = await ReadManifestAsync(ct).ConfigureAwait(false)
            ?? throw new ProductUpdateException(
                "UPDATE_SOURCE_MISSING",
                "No signed update source is configured. Set updates.manifest or RL_UPDATE_MANIFEST.");
        if (!IsNewer(loaded.LatestVersion, _currentVersion))
            throw new ProductUpdateException(
                "UPDATE_UNAVAILABLE",
                $"The latest published version is {loaded.LatestVersion}; "
                + $"this launcher is already {_currentVersion}.");
        if (!ChannelAllows(channel, loaded.Document.Channel))
            throw new ProductUpdateException(
                "UPDATE_CHANNEL_MISMATCH",
                $"The manifest publishes the {loaded.Document.Channel} channel; "
                + $"this launcher follows {channel}.");

        var archiveSource = ResolveSibling(loaded.Source, loaded.Document.Archive);
        var directory = Path.Combine(Path.GetTempPath(), $"re-update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        // The staging tree must share the CLI root's filesystem: /tmp is often tmpfs, and a
        // cross-device Directory.Move would fail after a successful download and verification.
        var cliParent = Path.GetDirectoryName(paths.CliRoot)
            ?? throw new ProductUpdateException(
                "UPDATE_INSTALL_FAILED", "The CLI root has no parent directory.");
        Directory.CreateDirectory(cliParent);
        var staging = Path.Combine(cliParent, $".rl-update-{Guid.NewGuid():N}");
        try
        {
            var archive = Path.Combine(directory, Path.GetFileName(archiveSource));
            await DownloadAsync(archiveSource, archive, ct).ConfigureAwait(false);
            await VerifyArchiveAsync(archive, archiveSource, ct).ConfigureAwait(false);

            Extract(archive, staging);
            if (!File.Exists(Path.Combine(staging, "rl")))
                throw new ProductUpdateException(
                    "UPDATE_INVALID_ARCHIVE", "The update archive has no rl executable.");
            if (!Directory.Exists(Path.Combine(staging, "modules")))
                throw new ProductUpdateException(
                    "UPDATE_INVALID_ARCHIVE", "The update archive has no modules directory.");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(
                    Path.Combine(staging, "rl"),
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            Install(staging);
            return new LauncherUpdateApplyView(
                loaded.LatestVersion,
                paths.CliRoot,
                archiveSource,
                RestartRequired: true);
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // The OS may still hold an extracted file; the temp tree is disposable.
            }
        }
    }

    private async Task<LoadedUpdateManifest?> ReadManifestAsync(CancellationToken ct)
    {
        var source = (await settings.GetAsync(ProductSettingKeys.UpdateManifest, ct)
            .ConfigureAwait(false)).Value.Trim();
        if (source.Length == 0)
            return null;

        byte[] bytes;
        try
        {
            bytes = await ReadResourceAsync(source, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // The default source points at the latest public release. Before the first release is
            // published, that URL has no manifest; an absent release is "not configured", while a
            // present manifest with a missing or invalid signature remains a hard refusal.
            return null;
        }
        var signature = await ReadResourceAsync(source + ".sig", ct).ConfigureAwait(false);
        using (var key = ReleaseKey())
        {
            var error = ModuleTrustVerifier.VerifySignature(
                key, bytes, Convert.ToBase64String(signature));
            if (error is not null)
                throw new ProductUpdateException(
                    "UPDATE_SIGNATURE_INVALID",
                    $"The update manifest signature is not from the release key: {error}");
        }

        UpdateManifestDocument document;
        try
        {
            document = JsonSerializer.Deserialize<UpdateManifestDocument>(bytes, Json)
                ?? throw new JsonException("the document is empty");
        }
        catch (JsonException exception)
        {
            throw new ProductUpdateException(
                "UPDATE_MANIFEST_INVALID",
                $"The signed update manifest is not readable: {exception.Message}");
        }
        if (string.IsNullOrWhiteSpace(document.Version)
            || string.IsNullOrWhiteSpace(document.Channel)
            || string.IsNullOrWhiteSpace(document.Archive))
            throw new ProductUpdateException(
                "UPDATE_MANIFEST_INVALID",
                "The signed update manifest must name version, channel and archive.");
        var latest = Normalize(document.Version);
        return new LoadedUpdateManifest(document, source, latest);
    }

    private async Task VerifyArchiveAsync(
        string archive, string archiveSource, CancellationToken ct)
    {
        var sumsSource = ResolveSibling(archiveSource, "SHA256SUMS");
        var signatureSource = sumsSource + ".sig";
        var sums = await ReadResourceAsync(sumsSource, ct).ConfigureAwait(false);
        var signature = await ReadResourceAsync(signatureSource, ct).ConfigureAwait(false);
        using (var key = ReleaseKey())
        {
            var error = ModuleTrustVerifier.VerifySignature(
                key, sums, Convert.ToBase64String(signature));
            if (error is not null)
                throw new ProductUpdateException(
                    "UPDATE_CHECKSUM_SIGNATURE_INVALID",
                    $"SHA256SUMS is not from the release key: {error}");
        }

        var name = Path.GetFileName(archiveSource);
        var expected = ParseSums(sums, name)
            ?? throw new ProductUpdateException(
                "UPDATE_CHECKSUM_MISSING", $"SHA256SUMS has no entry for {name}.");
        await using var stream = File.OpenRead(archive);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false))
            .ToLowerInvariant();
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            throw new ProductUpdateException(
                "UPDATE_CHECKSUM_MISMATCH",
                $"The update archive does not match the signed checksum "
                + $"(expected {expected}, got {actual}).");
    }

    private void Install(string staging)
    {
        var parent = Path.GetDirectoryName(paths.CliRoot)
            ?? throw new ProductUpdateException(
                "UPDATE_INSTALL_FAILED", "The CLI root has no parent directory.");
        Directory.CreateDirectory(parent);
        var old = $"{paths.CliRoot}.old-{Guid.NewGuid():N}";
        var movedOld = false;
        try
        {
            if (Directory.Exists(paths.CliRoot))
            {
                Directory.Move(paths.CliRoot, old);
                movedOld = true;
            }
            Directory.Move(staging, paths.CliRoot);
            if (movedOld)
                Directory.Delete(old, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (movedOld && !Directory.Exists(paths.CliRoot) && Directory.Exists(old))
                Directory.Move(old, paths.CliRoot);
            throw new ProductUpdateException(
                "UPDATE_INSTALL_FAILED",
                $"Could not replace {paths.CliRoot}: {exception.Message}");
        }

        var bin = binDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin");
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            Directory.CreateDirectory(bin);
            var link = Path.Combine(bin, "rl");
            if (File.Exists(link) || Directory.Exists(link))
                File.Delete(link);
            File.CreateSymbolicLink(link, Path.Combine(paths.CliRoot, "rl"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The tree is installed; a missing convenience link is not worth failing the update.
            _ = exception.Message;
        }
    }

    private static void Extract(string archive, string staging)
    {
        Directory.CreateDirectory(staging);
        using var file = File.OpenRead(archive);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        var root = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
        while (reader.GetNextEntry() is { } entry)
        {
            var name = entry.Name.Replace('\\', '/');
            if (Path.IsPathRooted(name)
                || name.Split('/').Any(part => part == ".."))
                throw new ProductUpdateException(
                    "UPDATE_INVALID_ARCHIVE", $"The archive contains an unsafe path: {name}");
            var destination = Path.GetFullPath(Path.Combine(staging, name));
            if (!destination.StartsWith(root, StringComparison.Ordinal))
                throw new ProductUpdateException(
                    "UPDATE_INVALID_ARCHIVE", $"The archive escapes the staging root: {name}");
            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(destination);
                continue;
            }
            if (entry.EntryType != TarEntryType.RegularFile)
                throw new ProductUpdateException(
                    "UPDATE_INVALID_ARCHIVE",
                    $"The archive contains unsupported entry {entry.EntryType}: {name}");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);
        }
    }

    private async Task DownloadAsync(string source, string destination, CancellationToken ct)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
        {
            await using var stream = await http.GetStreamAsync(uri, ct).ConfigureAwait(false);
            await using var output = File.Create(destination);
            await stream.CopyToAsync(output, ct).ConfigureAwait(false);
            return;
        }
        File.Copy(LocalPath(source), destination, overwrite: true);
    }

    private async Task<byte[]> ReadResourceAsync(string source, CancellationToken ct)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme is "http" or "https")
                return await http.GetByteArrayAsync(uri, ct).ConfigureAwait(false);
            if (uri.Scheme == "file")
                return await File.ReadAllBytesAsync(uri.LocalPath, ct).ConfigureAwait(false);
        }
        return await File.ReadAllBytesAsync(LocalPath(source), ct).ConfigureAwait(false);
    }

    private static string LocalPath(string source)
    {
        if (source.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            return new Uri(source).LocalPath;
        return Path.GetFullPath(source);
    }

    private static string ResolveSibling(string source, string sibling)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
            return new Uri(uri, sibling).AbsoluteUri;
        if (Uri.TryCreate(sibling, UriKind.Absolute, out var absolute))
            return absolute.AbsoluteUri;
        var directory = Path.GetDirectoryName(LocalPath(source)) ?? ".";
        return Path.Combine(directory, sibling);
    }

    private static string? ParseSums(byte[] sums, string name)
    {
        foreach (var line in System.Text.Encoding.UTF8.GetString(sums)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
                continue;
            var file = parts[1].TrimStart('*').TrimStart('.', '/');
            if (string.Equals(file, name, StringComparison.Ordinal))
                return parts[0].ToLowerInvariant();
        }
        return null;
    }

    private async Task<string> ChannelAsync(CancellationToken ct) =>
        (await settings.GetAsync(ProductSettingKeys.UpdateChannel, ct).ConfigureAwait(false))
        .Value.Trim().ToLowerInvariant() is { Length: > 0 } channel ? channel : "stable";

    private static bool ChannelAllows(string configured, string published) =>
        string.Equals(configured, "beta", StringComparison.OrdinalIgnoreCase)
            ? published is "stable" or "beta"
            : string.Equals(published, "stable", StringComparison.OrdinalIgnoreCase);

    private static bool IsNewer(string latest, string current) =>
        Version.TryParse(latest, out var latestVersion)
        && Version.TryParse(current, out var currentVersion)
        && latestVersion > currentVersion;

    private static string Normalize(string version)
    {
        var text = version.Split('-', '+')[0];
        if (!Version.TryParse(text, out var parsed))
            return version;
        return parsed.Revision > 0
            ? $"{parsed.Major}.{parsed.Minor}.{parsed.Build}.{parsed.Revision}"
            : $"{parsed.Major}.{parsed.Minor}.{parsed.Build}";
    }

    private ECDsa ReleaseKey()
    {
        var configured = Environment.GetEnvironmentVariable("RL_RELEASE_TRUST_KEY");
        var pem = _releaseKeyPem.Length > 0
            ? _releaseKeyPem
            : configured is { Length: > 0 } path
                ? File.ReadAllText(path)
                : OfficialTrust.PublicKeyPem;
        if (!ModuleTrustVerifier.TryImportPublicKey(pem, out var key, out var error))
            throw new ProductUpdateException(
                "UPDATE_TRUST_KEY_INVALID", error ?? "The release key is invalid.");
        return key!;
    }
}
