using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Re.Platform;
using Re.Vocab.Core;

namespace Re.GameKit;

/// <summary>One step of a managed Java runtime install.</summary>
public sealed record JavaRuntimeProgress(
    string Stage,
    double? Fraction = null,
    long? Done = null,
    long? Total = null);

/// <summary>What a game asks a managed runtime provisioner for. <see cref="Sources"/> is the
/// consent surface the caller shows before a download; the provisioner itself only talks to the
/// Adoptium release API and its binary host.</summary>
public sealed record JavaRuntimeRequest(
    int Major,
    string Vendor,
    string ImageType,
    string Root,
    bool AllowDownload,
    IReadOnlyList<SourceDeclaration> Sources)
{
    /// <summary>Additional roots to inspect before conventional system locations; the managed
    /// <see cref="Root"/> still comes first so it wins ties against a same-major runtime.</summary>
    public IReadOnlyList<string> ExtraRoots { get; init; } = [];
}

/// <summary>One installed runtime this launcher owns.</summary>
public sealed record JavaRuntimeResult(
    string Version,
    string JavaExecutable,
    string Os,
    string Arch,
    bool Installed);

/// <summary>Provisions an Adoptium-published Java runtime into a launcher-owned root. A matching
/// runtime already on disk is reused before consent is checked; otherwise the release API names one
/// archive, its SHA-256 is verified through <see cref="ContentFetcher"/>, and extraction goes through
/// a staging directory so a failure never leaves a half-installed tree.</summary>
public sealed class JavaRuntimeProvisioner
{
    /// <summary>The Adoptium release API host.</summary>
    public const string AdoptiumApiPrefix = "https://api.adoptium.net/";

    /// <summary>The Adoptium binary host.</summary>
    public const string AdoptiumBinariesPrefix = "https://github.com/adoptium/";

    private const string DownloadStage = "download";
    private const int MaxArchiveEntries = 200_000;
    private static readonly ArchiveLimits RuntimeLimits = new()
    {
        MaxEntries = MaxArchiveEntries,
        MaxEntryBytes = 512L * 1024 * 1024,
        MaxTotalBytes = 2L * 1024 * 1024 * 1024,
    };

    private readonly HttpClient _http;
    private readonly IJavaRuntimeProbe _probe;
    private readonly IPlatformEnvironment? _environment;
    private readonly ContentFetcher _content;

    /// <summary>Creates a provisioner over one HTTP client and the host's Java probe.</summary>
    public JavaRuntimeProvisioner(HttpClient http, IJavaRuntimeProbe probe)
        : this(http, probe, environment: null)
    {
    }

    /// <summary>Creates a provisioner over one HTTP client, the host's Java probe and an optional
    /// platform environment used for system-path discovery.</summary>
    public JavaRuntimeProvisioner(
        HttpClient http,
        IJavaRuntimeProbe probe,
        IPlatformEnvironment? environment)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _environment = environment;
        _content = new ContentFetcher(http);
    }

    /// <summary>Finds an installed runtime at or above the requested major, or null.</summary>
    public async Task<JavaRuntimeResult?> FindAsync(
        JavaRuntimeRequest request,
        CancellationToken ct = default)
    {
        Validate(request);
        if (_environment is not null)
        {
            var roots = new List<string> { request.Root };
            roots.AddRange(InstalledDirectories(request.Root));
            if (request.ExtraRoots is not null)
            {
                foreach (var extra in request.ExtraRoots)
                {
                    if (!string.IsNullOrWhiteSpace(extra))
                        roots.Add(extra);
                }
            }
            var found = await JavaHomes.FindAsync(
                _environment,
                _probe,
                new JavaRequirement(request.Major, roots),
                ct).ConfigureAwait(false);
            if (found is not { } home)
                return null;
            var (os, arch) = Host();
            return new JavaRuntimeResult(
                VersionOf(home.Home, Path.GetFileName(home.Home)),
                JavaHomes.Executable(home.Home),
                os,
                arch,
                true);
        }

        foreach (var directory in InstalledDirectories(request.Root))
        {
            ct.ThrowIfCancellationRequested();
            var home = LocateJavaHome(directory);
            if (home is null)
                continue;
            var executable = JavaHomes.Executable(home);
            var info = await _probe.InspectAsync(executable, request.Major, ct)
                .ConfigureAwait(false);
            if (!info.Compatible)
                continue;
            var (hostOs, hostArch) = Host();
            return new JavaRuntimeResult(
                VersionOf(home, Path.GetFileName(directory)),
                executable,
                hostOs,
                hostArch,
                true);
        }

        return null;
    }

    /// <summary>Reuses a compatible runtime or downloads and extracts one. A caller that owns
    /// instance state persists the returned executable itself.</summary>
    public async Task<JavaRuntimeResult> InstallAsync(
        JavaRuntimeRequest request,
        IProgress<JavaRuntimeProgress>? progress = null,
        CancellationToken ct = default)
    {
        Validate(request);
        var existing = await FindAsync(request, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            progress?.Report(new JavaRuntimeProgress("cached", 1));
            return existing;
        }

        if (!request.AllowDownload)
        {
            throw new JavaRuntimeException(
                "java.consent-required",
                $"Installing Java {request.Major} downloads a runtime; re-run with --allow-download.");
        }

        var root = Path.GetFullPath(request.Root);
        var (os, arch) = Host();
        progress?.Report(new JavaRuntimeProgress("query", 0));
        var asset = await QueryAsync(request, os, arch, ct).ConfigureAwait(false);

        Directory.CreateDirectory(root);
        var downloads = Path.Combine(root, "downloads");
        var archiveName = ArchiveName(asset, request.Major);
        var archive = Path.Combine(downloads, archiveName);
        try
        {
            await _content.DownloadToAsync(
                new ContentRequest(
                    asset.Link,
                    downloads,
                    asset.Checksum,
                    "sha256",
                    asset.Size,
                    CacheExtension: Path.GetExtension(archiveName)),
                archive,
                new DownloadProgress(progress),
                ct).ConfigureAwait(false);
        }
        catch (ContentException exception) when (exception.Code == "content.checksum-mismatch")
        {
            throw new JavaRuntimeException(
                "java.checksum-mismatch",
                "The Java runtime download did not match its declared SHA-256 checksum; "
                + "the bytes were discarded.",
                exception);
        }
        catch (ContentException exception)
        {
            throw new JavaRuntimeException(
                "java.download-failed",
                $"The Java runtime could not be downloaded: {exception.Message}",
                exception);
        }

        var staging = Path.Combine(
            root,
            ".staging-" + Guid.NewGuid().ToString("n", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(staging);
        var extracted = false;
        try
        {
            progress?.Report(new JavaRuntimeProgress("extract", 0.85));
            try
            {
                await Archives.ExtractAsync(archive, staging, RuntimeLimits, ct: ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is PathSafetyException or ArchiveLimitException or InvalidDataException)
            {
                throw new JavaRuntimeException(
                    "java.invalid-archive",
                    $"The Java runtime archive is invalid: {exception.Message}",
                    exception);
            }

            extracted = true;
            TryDelete(archive);
            var home = LocateJavaHome(staging)
                ?? throw new JavaRuntimeException(
                    "java.invalid-archive",
                    "The runtime archive did not contain a Java runtime (bin/java).");
            MakeExecutable(JavaHomes.Executable(home));
            progress?.Report(new JavaRuntimeProgress("verify", 0.9));
            var probed = await JavaHomes.InspectAsync(home, _probe, ct).ConfigureAwait(false);
            if (probed is not { } homeInfo || homeInfo.Major < request.Major)
            {
                throw new JavaRuntimeException(
                    "java.incompatible",
                    $"The downloaded runtime is not Java {request.Major} or newer "
                    + (probed is { } found
                        ? $"(found Java {found.Major})."
                        : "(its release file is missing and the runtime could not be inspected)."));
            }

            var target = Path.Combine(root, VersionDirectory(asset.Version, request.Major));
            if (Directory.Exists(target))
            {
                throw new JavaRuntimeException(
                    "java.target-exists",
                    $"The Java runtime directory '{target}' already exists but does not report "
                    + $"Java {request.Major}; remove it and retry.");
            }

            Directory.Move(home, target);
            var result = new JavaRuntimeResult(
                asset.Version,
                JavaHomes.Executable(target),
                os,
                arch,
                true);
            progress?.Report(new JavaRuntimeProgress("done", 1));
            return result;
        }
        finally
        {
            if (extracted)
                TryDelete(archive);
            TryDeleteDirectory(staging);
        }
    }

    private static void Validate(JavaRuntimeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Major < 1)
            throw new JavaRuntimeException("java.invalid-major", "Java major must be positive.");
        if (string.IsNullOrWhiteSpace(request.Root))
            throw new JavaRuntimeException("java.invalid-root", "A runtime root is required.");
        if (string.IsNullOrWhiteSpace(request.Vendor))
            throw new JavaRuntimeException("java.invalid-vendor", "A runtime vendor is required.");
        if (string.IsNullOrWhiteSpace(request.ImageType))
            throw new JavaRuntimeException("java.invalid-image", "A runtime image type is required.");
    }

    private static IEnumerable<string> InstalledDirectories(string root)
    {
        root = Path.GetFullPath(root);
        if (!Directory.Exists(root))
            return [];
        try
        {
            return Directory.EnumerateDirectories(root)
                .Where(directory => !string.Equals(
                    Path.GetFileName(directory), "downloads", StringComparison.Ordinal)
                    && !Path.GetFileName(directory).StartsWith(".staging-", StringComparison.Ordinal))
                .OrderDescending(StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private async Task<Asset> QueryAsync(
        JavaRuntimeRequest request,
        string os,
        string arch,
        CancellationToken ct)
    {
        var url = AdoptiumApiPrefix
            + "v3/assets/latest/"
            + request.Major.ToString(CultureInfo.InvariantCulture)
            + "/hotspot?architecture=" + arch
            + "&image_type=" + Uri.EscapeDataString(request.ImageType)
            + "&os=" + os
            + "&vendor=" + Uri.EscapeDataString(request.Vendor);
        using var response = await _http
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new JavaRuntimeException(
                "java.catalog-unavailable",
                "Could not read the Java runtime catalog: HTTP "
                + $"{(int)response.StatusCode} {response.ReasonPhrase}.");
        }

        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                cancellationToken: ct).ConfigureAwait(false);
        }
        catch (JsonException exception)
        {
            throw new JavaRuntimeException(
                "java.catalog-invalid", "The Java runtime catalog was not valid JSON.", exception);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new JavaRuntimeException(
                    "java.catalog-invalid", "The Java runtime catalog is not an array.");
            }
            var first = document.RootElement.EnumerateArray().FirstOrDefault();
            if (first.ValueKind != JsonValueKind.Object)
            {
                throw new JavaRuntimeException(
                    "java.unavailable",
                    $"No Java {request.Major} {request.ImageType} runtime is published for "
                    + $"{os}/{arch}.");
            }

            var binary = Object(first, "binary", "Java runtime asset");
            var package = Object(binary, "package", "Java runtime asset");
            var link = RequiredString(package, "link", "Java runtime asset");
            var checksum = RequiredString(package, "checksum", "Java runtime asset");
            if (string.IsNullOrWhiteSpace(checksum))
            {
                throw new JavaRuntimeException(
                    "java.checksum-missing",
                    "The runtime catalog did not declare a SHA-256 checksum; refusing unverified bytes.");
            }

            if (!Uri.TryCreate(link, UriKind.Absolute, out var uri))
            {
                throw new JavaRuntimeException(
                    "java.invalid-link",
                    $"The runtime catalog returned an invalid link '{link}'.");
            }

            var version = OptionalString(Object(first, "version", "Java runtime asset"), "semver")
                ?? request.Major.ToString(CultureInfo.InvariantCulture);
            return new Asset(
                uri,
                checksum,
                OptionalString(package, "name"),
                OptionalLong(package, "size"),
                version);
        }
    }

    private static JsonElement Object(JsonElement parent, string name, string context)
    {
        foreach (var property in parent.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        }

        throw new JavaRuntimeException(
            "java.catalog-invalid", $"The {context} did not contain '{name}'.");
    }

    private static string RequiredString(JsonElement parent, string name, string context) =>
        OptionalString(parent, name)
        ?? throw new JavaRuntimeException(
            "java.catalog-invalid", $"The {context} did not contain '{name}'.");

    private static string? OptionalString(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in parent.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String)
            {
                var value = property.Value.GetString();
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
        }

        return null;
    }

    private static long? OptionalLong(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in parent.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (property.Value.ValueKind == JsonValueKind.Number
                && property.Value.TryGetInt64(out var value))
            {
                return value;
            }
        }

        return null;
    }

    private static string ArchiveName(Asset asset, int major)
    {
        var extension = Path.GetExtension(asset.Link.AbsolutePath);
        if (extension is not (".zip" or ".tar.gz" or ".tgz")) extension = ".tar.gz";
        if (!string.IsNullOrWhiteSpace(asset.Name))
        {
            var name = Path.GetFileName(asset.Name.Trim());
            if (!string.IsNullOrWhiteSpace(name)
                && PathSafety.TryFileStem(name, 128, out _))
            {
                return name;
            }
        }

        return "java-" + major.ToString(CultureInfo.InvariantCulture) + extension;
    }

    private static string VersionDirectory(string version, int major)
    {
        var safe = new string(version
            .Select(character =>
                char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_'
                    ? character
                    : '-')
            .ToArray()).Trim('-', '.');
        if (safe.Length == 0)
            safe = major.ToString(CultureInfo.InvariantCulture);
        return safe.Length > 48 ? safe[..48] : safe;
    }

    private static string VersionOf(string home, string fallback)
    {
        var release = Path.Combine(home, "release");
        if (File.Exists(release))
        {
            try
            {
                foreach (var line in File.ReadLines(release))
                {
                    if (!line.StartsWith("JAVA_VERSION=", StringComparison.Ordinal))
                        continue;
                    var value = line["JAVA_VERSION=".Length..].Trim().Trim('"');
                    if (value.Length > 0)
                        return value;
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                return fallback;
            }
        }

        return fallback;
    }

    private static string? LocateJavaHome(string root)
    {
        var candidates = new List<string>
        {
            root,
            Path.Combine(root, "Contents", "Home"),
        };
        try
        {
            foreach (var child in Directory
                .EnumerateDirectories(root)
                .Order(StringComparer.Ordinal)
                .Take(8))
            {
                candidates.Add(child);
                candidates.Add(Path.Combine(child, "Contents", "Home"));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A directory that cannot be listed is not a runtime; the candidates found so far
            // still cover a caller that named the Java home directly.
        }

        foreach (var candidate in candidates)
        {
            if (File.Exists(JavaHomes.Executable(candidate)))
                return candidate;
        }

        return null;
    }

    private static void MakeExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        var mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(
            path,
            mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    }

    private static (string Os, string Arch) Host()
    {
        var os = OperatingSystem.IsWindows()
            ? "windows"
            : OperatingSystem.IsMacOS()
                ? "macos"
                : OperatingSystem.IsLinux()
                    ? "linux"
                    : throw new JavaRuntimeException(
                        "java.unsupported-host",
                        "No Java runtime is published for this operating system.");
        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "aarch64",
            _ => throw new JavaRuntimeException(
                "java.unsupported-host",
                "No Java runtime is published for architecture "
                + $"'{RuntimeInformation.ProcessArchitecture}'."),
        };
        return (os, arch);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover archive is harmless; the next install verifies and replaces it.
        }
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
            // A leftover staging directory never contains a runtime the state points at.
        }
    }

    private sealed record Asset(
        Uri Link,
        string Checksum,
        string? Name,
        long? Size,
        string Version);

    private sealed class DownloadProgress(IProgress<JavaRuntimeProgress>? progress)
        : IProgress<ContentProgress>
    {
        public void Report(ContentProgress value) =>
            progress?.Report(new JavaRuntimeProgress(
                DownloadStage,
                value.Total is > 0 ? Math.Clamp((double)value.Bytes / value.Total.Value, 0, 1) : null,
                value.Bytes,
                value.Total));
    }
}

/// <summary>A stable managed-Java failure with a machine-readable code.</summary>
public sealed class JavaRuntimeException(
    string code,
    string message,
    Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Stable token a caller can map to its own surface.</summary>
    public string Code { get; } = code;
}
