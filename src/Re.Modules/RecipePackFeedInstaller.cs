using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.GameKit;
using Re.Product;

namespace Re.Modules;

/// <summary>One pack document named by a signed feed index.</summary>
public sealed record RecipePackFeedEntry(string Id, string Version, string Sha256, string File);

/// <summary>A verified feed that has not been written. <see cref="Bytes"/> is the total size of
/// the pack documents, not of the index and signature.</summary>
public sealed record RecipePackFeedPreview(
    string Source,
    bool Remote,
    IReadOnlyList<RecipePackFeedEntry> Packs,
    long Bytes);

/// <summary>An installed feed. <see cref="Directory"/> is the live <c>recipe-packs</c> root.</summary>
public sealed record RecipePackFeedInstallResult(
    string Source,
    string Directory,
    IReadOnlyList<RecipePackFeedEntry> Packs,
    long Bytes);

/// <summary>A refusal from feed admission, transport, verification or the swap. The code is stable
/// so a command can turn it into a typed product error instead of parsing the message.</summary>
public sealed class RecipePackFeedException : Exception
{
    /// <summary>Creates one refusal with a stable code.</summary>
    public RecipePackFeedException(string code, string message)
        : base(message) => Code = code;

    /// <summary>The stable machine code, such as <c>pack-feed.signature-invalid</c>.</summary>
    public string Code { get; }
}

/// <summary>Installs a separately shipped game-pack feed below a launcher data root. The feed is
/// data, not a package: the host verifies the detached signature over the exact index bytes with
/// <see cref="IPackAdmission"/>, bounds every response, verifies each pack digest and revocation,
/// stages the whole tree with <see cref="ConfinedFileSet"/>, then swaps it into
/// <c>&lt;data&gt;/recipe-packs</c>. The previous feed is moved aside first and restored on a failed
/// swap, so a network, signature or digest failure never leaves a half-installed feed. The feed is
/// only read by a game-pack module after a restart; this type never fetches at startup.</summary>
public static class RecipePackFeedInstaller
{
    /// <summary>The directory the game-pack runtime reads below the product data root.</summary>
    public const string FeedDirectoryName = "recipe-packs";

    /// <summary>The exact signed index bytes.</summary>
    public const string IndexFileName = "index.json";

    /// <summary>The detached base64 signature over <see cref="IndexFileName"/>.</summary>
    public const string SignatureFileName = "index.sig";

    internal const int MaximumIndexBytes = 1024 * 1024;
    internal const int MaximumSignatureBytes = 8 * 1024;
    internal const int MaximumPackBytes = 4 * 1024 * 1024;
    internal const long MaximumFeedBytes = 64L * 1024 * 1024;
    internal const int MaximumRedirects = 3;

    /// <summary>How long one HTTP request, including its redirects, may take.</summary>
    public static TimeSpan RequestTimeout => TimeSpan.FromSeconds(20);

    private const int MaximumPacks = 1024;
    private const int MaximumFileStem = 128;
    private const string ProbeId = "re.feed-install-probe";
    private const string ProbeVersion = "0.0.0";
    private static readonly string ProbeDigest = new('0', 64);

    private static readonly JsonSerializerOptions IndexJson = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
    };

    /// <summary>The reason a signed feed cannot be admitted before any network request, or null
    /// when admission looks usable. A missing verifier and an unreadable revocation path both fail
    /// closed, matching the runtime loader that refuses every external pack in that state.</summary>
    public static string? AdmissionProblem(IPackAdmission? admission)
    {
        if (admission is null)
        {
            return "This launcher has no pack admission verifier, so a signed feed cannot be "
                + "accepted. Install a launcher build that includes the host admission port.";
        }

        // A revocation list that is missing or unreadable answers every identity with its own
        // configuration error. A synthetic identity cannot collide with a published pack, so a
        // non-null answer here is the admission gate refusing every external pack.
        var reason = admission.RevocationReason(ProbeId, ProbeVersion, ProbeDigest);
        return reason is null
            ? null
            : $"Signed pack feeds are refused because pack admission is not ready: {reason} "
                + "Run 'rl module audit' to refresh the signed revocation list, then retry.";
    }

    /// <summary>Fetches and verifies a feed without writing anything.</summary>
    public static async Task<RecipePackFeedPreview> PreviewAsync(
        string source,
        IPackAdmission admission,
        HttpClient http,
        CancellationToken ct = default)
    {
        var feed = await LoadAsync(source, admission, http, ct).ConfigureAwait(false);
        return new RecipePackFeedPreview(
            feed.Source,
            feed.Remote,
            feed.Packs.Select(pack => pack.Entry).ToArray(),
            feed.Packs.Sum(pack => (long)pack.Bytes.Length));
    }

    /// <summary>Fetches, verifies and atomically installs a feed below <paramref name="dataRoot"/>.
    /// Every refusal happens before the previous feed is moved; a failure during the swap restores
    /// it and removes the staging tree.</summary>
    public static async Task<RecipePackFeedInstallResult> InstallAsync(
        string source,
        string dataRoot,
        IPackAdmission admission,
        HttpClient http,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        var data = Path.GetFullPath(dataRoot);
        var destination = Path.Combine(data, FeedDirectoryName);
        RefuseLinkedDestination(destination);
        var feed = await LoadAsync(source, admission, http, ct).ConfigureAwait(false);
        Directory.CreateDirectory(data);
        var staging = Path.Combine(
            data, ".recipe-packs-staging-" + Guid.NewGuid().ToString("n"));
        try
        {
            using (var files = new ConfinedFileSet(staging))
            {
                files.Write(IndexFileName, feed.IndexBytes);
                files.Write(SignatureFileName, feed.SignatureBytes);
                foreach (var pack in feed.Packs)
                    files.Write(pack.Entry.File, pack.Bytes);
                await files.CommitAsync(ct).ConfigureAwait(false);
            }

            // The destination may have changed while the packs were staged; never follow a link
            // that appeared between the first check and the swap.
            RefuseLinkedDestination(destination);
            Swap(staging, destination, data);
        }
        finally
        {
            if (Directory.Exists(staging))
                TryDeleteDirectory(staging);
        }

        return new RecipePackFeedInstallResult(
            feed.Source,
            destination,
            feed.Packs.Select(pack => pack.Entry).ToArray(),
            feed.Packs.Sum(pack => (long)pack.Bytes.Length));
    }

    private static async Task<LoadedFeed> LoadAsync(
        string source,
        IPackAdmission admission,
        HttpClient http,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            throw new RecipePackFeedException(
                "pack-feed.source-invalid",
                "Name an https directory or a local feed directory.");
        }
        ArgumentNullException.ThrowIfNull(http);
        if (admission is null)
        {
            throw new RecipePackFeedException(
                "pack-feed.admission-unavailable",
                AdmissionProblem(null)!);
        }
        ct.ThrowIfCancellationRequested();

        var remote = IsUrl(source);
        var baseUri = remote ? DirectoryUrl(source) : null;
        var directory = remote ? null : LocalDirectory(source);

        var indexBytes = remote
            ? await FetchAsync(
                http,
                new Uri(baseUri!, IndexFileName),
                MaximumIndexBytes,
                "pack index",
                ct).ConfigureAwait(false)
            : await ReadLocalAsync(
                Path.Combine(directory!, IndexFileName),
                MaximumIndexBytes,
                "pack index",
                ct).ConfigureAwait(false);
        var signatureBytes = remote
            ? await FetchAsync(
                http,
                new Uri(baseUri!, SignatureFileName),
                MaximumSignatureBytes,
                "index signature",
                ct).ConfigureAwait(false)
            : await ReadLocalAsync(
                Path.Combine(directory!, SignatureFileName),
                MaximumSignatureBytes,
                "index signature",
                ct).ConfigureAwait(false);

        // The exact bytes are what the publisher signed; parsing before this check would let a
        // document the host refuses still influence which files are fetched.
        var signature = Encoding.UTF8.GetString(signatureBytes).Trim();
        if (admission.VerifyDocument(indexBytes, signature) is { } signatureError)
        {
            throw new RecipePackFeedException(
                "pack-feed.signature-invalid",
                $"The feed index signature is not accepted: {signatureError}");
        }

        var entries = ParseIndex(indexBytes);
        var expected = entries
            .Select(entry => entry.File)
            .ToHashSet(StringComparer.Ordinal);

        var packs = new List<LoadedPack>(entries.Count);
        long total = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            var bytes = remote
                ? await FetchAsync(
                    http,
                    new Uri(baseUri!, entry.File),
                    MaximumPackBytes,
                    $"pack '{entry.Id}'",
                    ct).ConfigureAwait(false)
                : await ReadLocalAsync(
                    Path.Combine(directory!, entry.File),
                    MaximumPackBytes,
                    $"pack '{entry.Id}'",
                    ct).ConfigureAwait(false);
            total += bytes.Length;
            if (total > MaximumFeedBytes)
            {
                throw new RecipePackFeedException(
                    "pack-feed.too-large",
                    $"The feed is larger than {MaximumFeedBytes.ToString(CultureInfo.InvariantCulture)} "
                    + "bytes. Publish a smaller feed.");
            }

            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!string.Equals(digest, entry.Sha256, StringComparison.Ordinal))
            {
                throw new RecipePackFeedException(
                    "pack-feed.digest-mismatch",
                    $"Pack '{entry.Id}' {entry.Version} does not match the digest in the signed "
                    + "index; the previous feed was kept.");
            }

            if (admission.RevocationReason(entry.Id, entry.Version, digest) is { } revocation)
            {
                throw new RecipePackFeedException(
                    "pack-feed.revoked",
                    $"Pack '{entry.Id}' {entry.Version} is refused: {revocation}");
            }

            packs.Add(new LoadedPack(entry, bytes));
        }

        if (!remote)
            RefuseExtraFiles(directory!, expected);

        return new LoadedFeed(
            remote ? baseUri!.AbsoluteUri : directory!,
            remote,
            indexBytes,
            signatureBytes,
            packs);
    }

    private static IReadOnlyList<RecipePackFeedEntry> ParseIndex(byte[] indexBytes)
    {
        PackIndexDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<PackIndexDocument>(indexBytes, IndexJson);
        }
        catch (JsonException exception)
        {
            throw InvalidIndex($"the signed index is not readable: {exception.Message}");
        }

        if (document is null)
            throw InvalidIndex("the signed index is empty");
        var errors = new List<string>();
        if (document.Schema != 1)
            errors.Add($"schema {document.Schema} is not 1");
        var listed = document.Packs;
        if (listed is null || listed.Count == 0)
            throw InvalidIndex(string.Join("; ", errors.Append("no packs are listed")));
        if (listed.Count > MaximumPacks)
            errors.Add($"more than {MaximumPacks} packs are listed");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<RecipePackFeedEntry>(listed.Count);
        foreach (var entry in listed)
        {
            if (entry is null)
            {
                errors.Add("one entry is empty");
                continue;
            }

            if (!IsSlug(entry.Id))
                errors.Add($"id '{entry.Id}' is not a safe pack id");
            if (!IsVersion(entry.Version))
                errors.Add($"version '{entry.Version}' is not semantic version text");
            if (!IsSha256(entry.Sha256))
                errors.Add($"digest for '{entry.Id}' is not lowercase SHA-256");
            if (!IsPackFile(entry.File))
            {
                errors.Add($"file for '{entry.Id}' is not a safe '<name>.json' basename");
            }
            else
            {
                if (string.Equals(entry.File, IndexFileName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(
                        entry.File, SignatureFileName, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"file for '{entry.Id}' reuses the feed's own '{entry.File}'");
                }
                if (!files.Add(entry.File!))
                    errors.Add($"file '{entry.File}' is listed more than once");
            }
            if (entry.Id is not null && !ids.Add(entry.Id))
                errors.Add($"id '{entry.Id}' is listed more than once");

            if (errors.Count == 0)
            {
                entries.Add(new RecipePackFeedEntry(
                    entry.Id!, entry.Version!, entry.Sha256!, entry.File!));
            }
        }

        if (errors.Count > 0)
            throw InvalidIndex(string.Join("; ", errors));
        return entries;
    }

    private static void RefuseExtraFiles(string directory, HashSet<string> expected)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(
            directory, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(path);
            if (string.Equals(name, IndexFileName, StringComparison.Ordinal)
                || string.Equals(name, SignatureFileName, StringComparison.Ordinal)
                || expected.Contains(name))
            {
                continue;
            }

            throw new RecipePackFeedException(
                "pack-feed.extra-file",
                $"The feed directory contains '{name}', which the signed index does not name. "
                + "Publish an exact feed directory and retry.");
        }
    }

    private static async Task<byte[]> FetchAsync(
        HttpClient http,
        Uri uri,
        int maximum,
        string label,
        CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            using var response = await SendWithRedirectsAsync(http, uri, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new RecipePackFeedException(
                    "pack-feed.fetch-failed",
                    $"Fetching the {label} from '{uri}' returned HTTP "
                    + $"{(int)response.StatusCode}.");
            }

            if (response.Content.Headers.ContentLength is { } length && length > maximum)
                throw TooLarge(label, maximum);
            await using var stream = await response.Content
                .ReadAsStreamAsync(timeout.Token)
                .ConfigureAwait(false);
            return await ReadLimitedAsync(stream, maximum, label, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (RecipePackFeedException)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or OperationCanceledException
            or IOException
            or InvalidOperationException)
        {
            throw new RecipePackFeedException(
                "pack-feed.fetch-failed",
                $"The {label} could not be fetched from '{uri}': {exception.Message}");
        }
    }

    private static async Task<HttpResponseMessage> SendWithRedirectsAsync(
        HttpClient http,
        Uri uri,
        CancellationToken ct)
    {
        var current = uri;
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            var response = await http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                ct).ConfigureAwait(false);
            if (!IsRedirect(response.StatusCode))
                return response;

            var location = response.Headers.Location;
            var status = (int)response.StatusCode;
            response.Dispose();
            if (location is null)
            {
                throw new RecipePackFeedException(
                    "pack-feed.fetch-failed",
                    $"Redirect from '{current}' returned HTTP {status} without a Location.");
            }
            if (redirects >= MaximumRedirects)
            {
                throw new RecipePackFeedException(
                    "pack-feed.fetch-failed",
                    $"Fetching '{uri}' exceeded {MaximumRedirects} redirects.");
            }

            current = new Uri(current, location);
            if (current.Scheme != Uri.UriSchemeHttps)
            {
                throw new RecipePackFeedException(
                    "pack-feed.fetch-failed",
                    $"A feed redirect points to insecure '{current}'; pack feeds require https.");
            }
        }
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Redirect
            or HttpStatusCode.RedirectMethod
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static async Task<byte[]> ReadLimitedAsync(
        Stream stream,
        int maximum,
        string label,
        CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maximum)
                throw TooLarge(label, maximum);
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static async Task<byte[]> ReadLocalAsync(
        string path,
        int maximum,
        string label,
        CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            throw new RecipePackFeedException(
                "pack-feed.source-invalid",
                $"The {label} '{path}' does not exist.");
        }
        if (new FileInfo(path).Length > maximum)
            throw TooLarge(label, maximum);
        return await RegularFile.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
    }

    private static RecipePackFeedException TooLarge(string label, int maximum) =>
        new("pack-feed.too-large",
            $"The {label} is larger than {maximum.ToString(CultureInfo.InvariantCulture)} bytes.");

    private static RecipePackFeedException InvalidIndex(string detail) =>
        new("pack-feed.index-invalid", $"The signed pack index is invalid: {detail}.");

    private static bool IsUrl(string source) =>
        source.StartsWith("https:", StringComparison.OrdinalIgnoreCase)
        || source.StartsWith("http:", StringComparison.OrdinalIgnoreCase)
        || source.Contains("://", StringComparison.Ordinal);

    private static Uri DirectoryUrl(string source)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.Host.Length == 0)
        {
            throw new RecipePackFeedException(
                "pack-feed.source-invalid",
                $"Remote feed '{source}' must be an absolute https directory URL.");
        }
        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new RecipePackFeedException(
                "pack-feed.source-invalid",
                $"Remote feed '{source}' must not carry a query, fragment or credentials.");
        }

        var text = uri.AbsoluteUri;
        return text.EndsWith('/') ? uri : new Uri(text + "/");
    }

    private static string LocalDirectory(string source)
    {
        string directory;
        try
        {
            directory = Path.GetFullPath(source);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            throw new RecipePackFeedException(
                "pack-feed.source-invalid",
                $"Feed source '{source}' is not a usable path: {exception.Message}");
        }
        if (!Directory.Exists(directory))
        {
            throw new RecipePackFeedException(
                "pack-feed.source-invalid",
                $"Feed source '{source}' is neither an https directory URL nor a local directory.");
        }
        return directory;
    }

    private static void RefuseLinkedDestination(string destination)
    {
        if (IsLink(destination))
        {
            throw new RecipePackFeedException(
                "pack-feed.destination-linked",
                $"The pack feed destination '{destination}' is a symbolic link. "
                + "Remove the link and let the installer own a real directory.");
        }
        if (File.Exists(destination))
        {
            throw new RecipePackFeedException(
                "pack-feed.destination-invalid",
                $"The pack feed destination '{destination}' exists and is not a directory.");
        }
    }

    private static bool IsLink(string path)
    {
        var info = Directory.Exists(path)
            ? (FileSystemInfo)new DirectoryInfo(path)
            : new FileInfo(path);
        return info.LinkTarget is not null
            || ((Directory.Exists(path) || File.Exists(path))
                && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0);
    }

    private static void Swap(string staging, string destination, string data)
    {
        var backup = Path.Combine(
            data, ".recipe-packs-old-" + Guid.NewGuid().ToString("n"));
        var moved = false;
        try
        {
            if (Directory.Exists(destination))
            {
                Directory.Move(destination, backup);
                moved = true;
            }
            Directory.Move(staging, destination);
        }
        catch
        {
            if (moved && !Directory.Exists(destination))
            {
                try
                {
                    Directory.Move(backup, destination);
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException)
                {
                    // The previous feed is still intact at the backup path; the original failure
                    // is the useful diagnostic and names the staging tree that was removed.
                }
            }
            throw;
        }

        if (moved)
            TryDeleteDirectory(backup);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort: a leftover backup or staging tree is reported by the next inspection,
            // never by turning a successful install into a failure.
        }
    }

    private static bool IsSlug(string? value) =>
        value is { Length: > 0 and <= 64 }
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private static bool IsVersion(string? value)
    {
        if (value is null)
            return false;
        var core = value;
        var dash = value.IndexOf('-');
        if (dash >= 0)
        {
            core = value[..dash];
            var pre = value[(dash + 1)..];
            if (pre.Length == 0
                || !pre.All(character => char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '-'))
            {
                return false;
            }
        }

        var parts = core.Split('.');
        return parts.Length == 3
            && parts.All(part => part.Length > 0 && part.All(char.IsAsciiDigit));
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 }
        && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool IsPackFile(string? value) =>
        value is not null
        && value.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        && value.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '.' or '-' or '_')
        && PathSafety.TryFileStem(value, MaximumFileStem, out _);

    private sealed record PackIndexDocument
    {
        public int Schema { get; init; }

        public IReadOnlyList<PackIndexEntryDocument?>? Packs { get; init; }
    }

    private sealed record PackIndexEntryDocument
    {
        public string? Id { get; init; }

        public string? Version { get; init; }

        public string? Sha256 { get; init; }

        public string? File { get; init; }
    }

    private sealed record LoadedPack(RecipePackFeedEntry Entry, byte[] Bytes);

    private sealed record LoadedFeed(
        string Source,
        bool Remote,
        byte[] IndexBytes,
        byte[] SignatureBytes,
        IReadOnlyList<LoadedPack> Packs);
}
