using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace Re.Eco.Horizon;

/// <summary>One published Horizon build the installer can fetch.</summary>
public sealed record HorizonRelease(
    string Tag,
    string Name,
    bool Prerelease,
    string? AssetName,
    string? AssetUrl,
    long AssetSize,
    string? SumsUrl);

/// <summary>A download or extraction step for the terminal/JSON surface.</summary>
public sealed record HorizonInstallProgress(string Message, double Fraction);

/// <summary>Downloads Horizon's published game archive directly, verifies its published SHA-256 and
/// installs the archive's version folder. Horizon's launcher is not involved.</summary>
public sealed class HorizonInstaller(HorizonLayout layout, HttpClient http)
{
    private const string ReleasesUrl =
        "https://api.github.com/repos/horizon-rust/horizon/releases?per_page=100";

    /// <summary>Every published build with a download for this platform, newest first.</summary>
    public async Task<IReadOnlyList<HorizonRelease>> ReleasesAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesUrl);
        request.Headers.UserAgent.ParseAdd("rl/1.0 (Horizon installer)");
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            // The API is rate-limited per IP; the public release URLs are not. A listing failure
            // must not make the one build the direct installer can always fetch invisible.
            var fallbackAsset = GameAsset();
            var fallback =
                "https://github.com/horizon-rust/horizon/releases/download/nightly/";
            return
            [
                new HorizonRelease(
                    "nightly", "Nightly", false, fallbackAsset,
                    fallback + fallbackAsset, 0, fallback + "SHA256SUMS"),
            ];
        }

        using var document = await response.Content.ReadFromJsonAsync<JsonDocument>(
            cancellationToken: ct).ConfigureAwait(false)
            ?? throw new HorizonGameException("GitHub returned an empty release listing.");
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new HorizonGameException("GitHub's release listing is not an array.");

        var asset = GameAsset();
        var releases = new List<HorizonRelease>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var tag = item.TryGetProperty("tag_name", out var tagValue)
                ? tagValue.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(tag)
                || !(tag == "nightly" || tag.StartsWith('v')))
            {
                continue;
            }
            var assets = item.TryGetProperty("assets", out var assetList)
                && assetList.ValueKind == JsonValueKind.Array
                ? assetList.EnumerateArray().ToArray()
                : [];
            var game = assets.FirstOrDefault(entry =>
                string.Equals(entry.GetProperty("name").GetString(), asset, StringComparison.Ordinal));
            if (game.ValueKind != JsonValueKind.Object)
                continue;
            var sums = assets.FirstOrDefault(entry =>
                string.Equals(entry.GetProperty("name").GetString(), "SHA256SUMS", StringComparison.Ordinal));
            releases.Add(new HorizonRelease(
                tag,
                item.TryGetProperty("name", out var name) ? name.GetString() ?? tag : tag,
                item.TryGetProperty("prerelease", out var pre) && pre.GetBoolean(),
                asset,
                game.GetProperty("browser_download_url").GetString(),
                game.TryGetProperty("size", out var size) ? size.GetInt64() : 0,
                sums.ValueKind == JsonValueKind.Object
                    ? sums.GetProperty("browser_download_url").GetString()
                    : null));
        }
        return releases;
    }

    /// <summary>Installs the newest nightly (or the requested tag/release) and returns its local
    /// layout facts. An existing folder is replaced only after the new archive is verified.</summary>
    public async Task<HorizonInstallResult> InstallAsync(
        string? requested,
        IProgress<HorizonInstallProgress>? progress,
        CancellationToken ct)
    {
        // The release download URL is stable and public; GitHub's API is rate-limited per IP and
        // is not needed to install. A direct tag also avoids trusting an API's asset ordering.
        var tag = string.IsNullOrWhiteSpace(requested) ? "nightly" : requested.Trim();
        if (tag is "." or ".."
            || tag.IndexOf('/') >= 0
            || tag.IndexOf('\\') >= 0)
        {
            throw new HorizonGameException(
                $"'{tag}' is not a usable Horizon release tag.");
        }
        var asset = GameAsset();
        var baseUrl = "https://github.com/horizon-rust/horizon/releases/download/"
            + Uri.EscapeDataString(tag);
        var release = new HorizonRelease(
            tag,
            tag,
            tag != "nightly",
            asset,
            $"{baseUrl}/{asset}",
            0,
            $"{baseUrl}/SHA256SUMS");

        Directory.CreateDirectory(layout.Root);
        var archive = Path.Combine(layout.Root, $".download-{Guid.NewGuid():n}");
        var unpacked = Path.Combine(layout.Root, $".unpack-{Guid.NewGuid():n}");
        try
        {
            progress?.Report(new("Fetching published checksums", 0.01));
            var sums = await http.GetStringAsync(release.SumsUrl!, ct).ConfigureAwait(false);
            var expected = ParseSums(sums, release.AssetName!);
            progress?.Report(new($"Downloading {release.AssetName}", 0.03));
            await DownloadAsync(release.AssetUrl!, archive, release.AssetSize, progress, ct)
                .ConfigureAwait(false);
            var actual = await Sha256Async(archive, ct).ConfigureAwait(false);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new HorizonGameException(
                    $"Horizon {release.Tag}'s archive failed its published SHA-256 check; "
                    + "nothing was installed.");
            }

            progress?.Report(new("Unpacking Horizon", 0.94));
            Directory.CreateDirectory(unpacked);
            Extract(archive, release.AssetName!, unpacked);
            var top = FindTop(unpacked);
            var client = Path.Combine(top, OperatingSystem.IsWindows()
                ? "horizon-client.exe"
                : "horizon-client");
            if (!File.Exists(client))
                throw new HorizonGameException("Horizon's archive has no horizon-client binary.");
            if (!File.Exists(Path.Combine(top, "horizon-prepare")))
                throw new HorizonGameException("Horizon's archive has no horizon-prepare tool.");
            if (!File.Exists(Path.Combine(top, "research-lock.json")))
                throw new HorizonGameException("Horizon's archive has no research-lock.json.");

            var target = Path.Combine(layout.Versions, release.Tag);
            Directory.CreateDirectory(layout.Versions);
            var previous = target + $".old-{Guid.NewGuid():n}";
            if (Directory.Exists(target))
                Directory.Move(target, previous);
            try
            {
                Directory.Move(top, target);
                File.WriteAllText(Path.Combine(target, ".installed"), string.Empty);
                if (!OperatingSystem.IsWindows())
                {
                    foreach (var name in new[]
                    {
                        "horizon-client", "horizon-prepare", "horizon-ctl", "horizon-server",
                    })
                    {
                        var path = Path.Combine(target, name);
                        if (File.Exists(path))
                        {
                            File.SetUnixFileMode(
                                path,
                                UnixFileMode.UserRead | UnixFileMode.UserWrite
                                | UnixFileMode.UserExecute | UnixFileMode.GroupRead
                                | UnixFileMode.GroupExecute | UnixFileMode.OtherRead
                                | UnixFileMode.OtherExecute);
                        }
                    }
                }
            }
            catch
            {
                if (Directory.Exists(target))
                    Directory.Delete(target, recursive: true);
                if (Directory.Exists(previous))
                    Directory.Move(previous, target);
                throw;
            }
            if (Directory.Exists(previous))
                Directory.Delete(previous, recursive: true);

            var lockFile = ReadLock(target);
            File.WriteAllText(Path.Combine(layout.Versions, "selected"), release.Tag);
            progress?.Report(new($"Installed Horizon {release.Tag}", 1.0));
            return new HorizonInstallResult(
                release.Tag, target, lockFile.Minecraft, lockFile.JavaMajor);
        }
        finally
        {
            File.Delete(archive);
            if (Directory.Exists(unpacked))
                Directory.Delete(unpacked, recursive: true);
        }
    }

    /// <summary>The game asset this platform's Horizon builds are published as.</summary>
    public static string GameAsset()
    {
        if (OperatingSystem.IsWindows())
            return Environment.Is64BitProcess ? "horizon-windows-x64.zip" : "horizon-windows-arm64.zip";
        if (OperatingSystem.IsMacOS())
            return Environment.Is64BitProcess ? "horizon-macos-x64.zip" : "horizon-macos-arm64.zip";
        return "horizon-linux-x86_64.tar.gz";
    }

    internal static (string Minecraft, int JavaMajor) ReadLock(string versionDir)
    {
        var path = Path.Combine(versionDir, "research-lock.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var minecraft = document.RootElement.GetProperty("minecraft");
        return (
            minecraft.GetProperty("version").GetString()
                ?? throw new HorizonGameException("Horizon's research-lock has no Minecraft version."),
            minecraft.TryGetProperty("java_major", out var java) ? java.GetInt32() : 0);
    }

    private async Task DownloadAsync(
        string url,
        string path,
        long size,
        IProgress<HorizonInstallProgress>? progress,
        CancellationToken ct)
    {
        using var response = await http.GetAsync(
            url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var target = File.Create(path);
        var buffer = new byte[1 << 16];
        long done = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
                break;
            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            done += read;
            if (size > 0)
            {
                progress?.Report(new(
                    $"Downloading {Path.GetFileName(path)}",
                    0.03 + (0.9 * done / size)));
            }
        }
    }

    private static void Extract(string archive, string name, string directory)
    {
        if (name.EndsWith(".tar.gz", StringComparison.Ordinal))
        {
            using var file = File.OpenRead(archive);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            TarFile.ExtractToDirectory(gzip, directory, overwriteFiles: true);
        }
        else if (name.EndsWith(".zip", StringComparison.Ordinal))
        {
            ZipFile.ExtractToDirectory(archive, directory, overwriteFiles: true);
        }
        else
        {
            throw new HorizonGameException($"Unsupported Horizon archive '{name}'.");
        }
    }

    private static string FindTop(string directory)
    {
        var entries = Directory.EnumerateFileSystemEntries(directory).ToArray();
        return entries.Length == 1 && Directory.Exists(entries[0]) ? entries[0] : directory;
    }

    private static string ParseSums(string sums, string asset)
    {
        foreach (var line in sums.Split('\n'))
        {
            var trimmed = line.Trim();
            var split = trimmed.IndexOfAny([' ', '\t']);
            if (split <= 0)
                continue;
            var hash = trimmed[..split];
            var name = trimmed[(split + 1)..].TrimStart('*', ' ');
            if (string.Equals(name, asset, StringComparison.Ordinal))
            {
                if (hash.Length != 64 || !hash.All(Uri.IsHexDigit))
                    throw new HorizonGameException("Horizon published a malformed SHA-256 sum.");
                return hash;
            }
        }
        throw new HorizonGameException(
            $"Horizon's SHA256SUMS does not name {asset}; refusing to install an unverified archive.");
    }

    private static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }
}

/// <summary>The one build an install left on disk.</summary>
public sealed record HorizonInstallResult(
    string Tag,
    string Directory,
    string Minecraft,
    int JavaMajor);
