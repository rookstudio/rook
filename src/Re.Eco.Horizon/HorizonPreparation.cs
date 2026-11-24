using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace Re.Eco.Horizon;

/// <summary>Progress of the public-file preparation pipeline.</summary>
public sealed record HorizonPrepareProgress(string Message, double Fraction);

/// <summary>Prepared resources for one installed build.</summary>
public sealed record HorizonPrepareResult(
    string Version,
    string Minecraft,
    string ResourcesDirectory);

/// <summary>Builds Horizon's resources from Mojang's public version JSON, jars, libraries and asset
/// objects, then runs the `sunrise-prepare` tool shipped in the game archive. Horizon's launcher is
/// not involved.</summary>
public sealed class HorizonPreparation(HorizonLayout layout, HttpClient http)
{
    private const string Piston = "https://piston-meta.mojang.com";
    private const string Objects = "https://piston-data.mojang.com/v1/objects";
    private const string Resources = "https://resources.download.minecraft.net";

    /// <summary>Installs the pinned Java, downloads the pinned public Minecraft files and prepares
    /// the build's resources with the archive's own prepare tool.</summary>
    public async Task<HorizonPrepareResult> PrepareAsync(
        string tag,
        string? javaHome,
        IProgress<HorizonPrepareProgress>? progress,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        var versionDir = Path.Combine(layout.Versions, tag);
        if (!File.Exists(Path.Combine(versionDir, ".installed")))
            throw new HorizonGameException(
                $"Sunrise {tag} is not installed. Run: rl sunrise install");

        var (minecraft, javaMajor) = HorizonInstaller.ReadLock(versionDir);
        var cache = Path.Combine(layout.Cache, "minecraft", minecraft);
        Directory.CreateDirectory(cache);
        var versionJsonPath = Path.Combine(cache, $"version-{minecraft}.json");
        var versionJson = await DownloadVersionJsonAsync(
            versionDir, minecraft, versionJsonPath, progress, ct).ConfigureAwait(false);

        var client = Path.Combine(cache, "client.jar");
        var server = Path.Combine(cache, "server.jar");
        await DownloadAsync(
            versionJson.GetProperty("downloads").GetProperty("client").GetProperty("url").GetString()!,
            client,
            versionJson.GetProperty("downloads").GetProperty("client").GetProperty("sha1").GetString()!,
            progress, "client jar", 0.04, 0.12, ct).ConfigureAwait(false);
        await DownloadAsync(
            versionJson.GetProperty("downloads").GetProperty("server").GetProperty("url").GetString()!,
            server,
            versionJson.GetProperty("downloads").GetProperty("server").GetProperty("sha1").GetString()!,
            progress, "server jar", 0.12, 0.20, ct).ConfigureAwait(false);

        var libraries = Path.Combine(cache, "libraries");
        await DownloadLibrariesAsync(versionJson, libraries, progress, ct).ConfigureAwait(false);
        var assets = Path.Combine(cache, "assets");
        await DownloadAssetsAsync(versionJson, assets, progress, ct).ConfigureAwait(false);

        var java = await EnsureJavaAsync(javaMajor, javaHome, progress, ct).ConfigureAwait(false);
        var prepare = Path.Combine(
            versionDir,
            OperatingSystem.IsWindows() ? "sunrise-prepare.exe" : "sunrise-prepare");
        if (!File.Exists(prepare))
            throw new HorizonGameException(
                $"Sunrise {tag} has no sunrise-prepare tool. Reinstall it: rl sunrise install");
        progress?.Report(new("Preparing Sunrise resources", 0.86));
        var output = await RunPrepareAsync(
            prepare, versionDir, versionJsonPath, client, server, libraries, assets, java,
            progress, ct).ConfigureAwait(false);
        var manifest = Path.Combine(versionDir, ".local", "sunrise-client", minecraft,
            "sunrise-resources.json");
        if (!File.Exists(manifest))
        {
            throw new HorizonGameException(
                "sunrise-prepare completed but wrote no resource manifest; nothing is playable. "
                + "See its output above for the missing Minecraft file.");
        }
        progress?.Report(new("Resources ready", 1.0));
        return new HorizonPrepareResult(tag, minecraft, output);
    }

    private async Task<JsonElement> DownloadVersionJsonAsync(
        string versionDir,
        string minecraft,
        string path,
        IProgress<HorizonPrepareProgress>? progress,
        CancellationToken ct)
    {
        var lockPath = Path.Combine(versionDir, "research-lock.json");
        using var lockDocument = JsonDocument.Parse(File.ReadAllText(lockPath));
        var accepted = lockDocument.RootElement.GetProperty("minecraft")
            .GetProperty("accepted_manifest_sha1")
            .EnumerateArray()
            .Select(item => item.GetString())
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item!)
            .ToArray();

        if (File.Exists(path))
        {
            try
            {
                var text = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
                var cachedHash = Sha1Text(text);
                if (accepted.Contains(cachedHash, StringComparer.OrdinalIgnoreCase))
                {
                    using var cached = JsonDocument.Parse(text);
                    return cached.RootElement.Clone();
                }
                File.Delete(path);
            }
            catch (JsonException)
            {
                File.Delete(path);
            }
        }

        foreach (var sha1 in accepted)
        {
            var url = $"{Piston}/v1/packages/{sha1}/{minecraft}.json";
            string text;
            try
            {
                text = await http.GetStringAsync(url, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                // A pinned manifest Mojang no longer serves is skipped in favour of another
                // accepted hash; the final error below explains the whole set.
                continue;
            }
            if (string.Equals(Sha1Text(text), sha1, StringComparison.OrdinalIgnoreCase))
            {
                await File.WriteAllTextAsync(path, text, ct).ConfigureAwait(false);
                progress?.Report(new($"Minecraft {minecraft} metadata ready", 0.03));
                using var document = JsonDocument.Parse(text);
                return document.RootElement.Clone();
            }
        }

        throw new HorizonGameException(
            $"Sunrise {minecraft} pins no version JSON Mojang still serves under an accepted "
            + "manifest hash. Reinstall Sunrise so its research-lock matches a public version.");
    }

    private async Task DownloadLibrariesAsync(
        JsonElement versionJson,
        string libraries,
        IProgress<HorizonPrepareProgress>? progress,
        CancellationToken ct)
    {
        var artifacts = versionJson.GetProperty("libraries")
            .EnumerateArray()
            .Select(item => item.TryGetProperty("downloads", out var downloads)
                && downloads.TryGetProperty("artifact", out var artifact)
                && artifact.TryGetProperty("url", out var url)
                && url.GetString() is { Length: > 0 } address
                    ? (Path: artifact.GetProperty("path").GetString()!,
                        Url: address,
                        Sha1: artifact.GetProperty("sha1").GetString()!)
                    : default)
            .Where(item => item.Path is not null)
            .ToArray();
        var done = 0;
        await Parallel.ForEachAsync(
            artifacts,
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
            async (artifact, token) =>
            {
                var path = Path.Combine(libraries, artifact.Path);
                await DownloadAsync(
                    artifact.Url, path, artifact.Sha1, null, "library",
                    0.20, 0.28, token).ConfigureAwait(false);
                var current = Interlocked.Increment(ref done);
                progress?.Report(new(
                    $"Libraries {current}/{artifacts.Length}",
                    0.20 + (0.08 * current / Math.Max(1, artifacts.Length))));
            }).ConfigureAwait(false);
    }

    private async Task DownloadAssetsAsync(
        JsonElement versionJson,
        string assets,
        IProgress<HorizonPrepareProgress>? progress,
        CancellationToken ct)
    {
        var index = versionJson.GetProperty("assetIndex");
        var id = index.GetProperty("id").GetString()!;
        var indexPath = Path.Combine(assets, "indexes", $"{id}.json");
        await DownloadAsync(
            index.GetProperty("url").GetString()!, indexPath,
            index.GetProperty("sha1").GetString()!, progress, "asset index", 0.28, 0.30, ct)
            .ConfigureAwait(false);

        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(indexPath, ct)
            .ConfigureAwait(false));
        var objects = document.RootElement.GetProperty("objects")
            .EnumerateObject()
            .Select(item => (
                Hash: item.Value.GetProperty("hash").GetString()!,
                Size: item.Value.TryGetProperty("size", out var size) ? size.GetInt64() : 0))
            .GroupBy(item => item.Hash, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        var done = 0;
        await Parallel.ForEachAsync(
            objects,
            new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct },
            async (item, token) =>
            {
                var prefix = item.Hash[..2];
                var path = Path.Combine(assets, "objects", prefix, item.Hash);
                await DownloadAsync(
                    $"{Resources}/{prefix}/{item.Hash}", path, item.Hash, null, "asset",
                    0.30, 0.84, token).ConfigureAwait(false);
                var current = Interlocked.Increment(ref done);
                if (current % 64 == 0 || current == objects.Length)
                {
                    progress?.Report(new(
                        $"Assets {current}/{objects.Length}",
                        0.30 + (0.54 * current / Math.Max(1, objects.Length))));
                }
            }).ConfigureAwait(false);
    }

    private async Task<string> EnsureJavaAsync(
        int required,
        string? requested,
        IProgress<HorizonPrepareProgress>? progress,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var home = JavaHome(requested);
            if (JavaMajor(home) is { } major && major >= required)
                return home;
            throw new HorizonGameException(
                $"Java at '{requested}' is not version {required} or newer. Pass --java-home to a "
                + "JDK that Sunrise's research-lock names.");
        }

        foreach (var candidate in CandidateJavas())
        {
            if (JavaMajor(candidate) is { } major && major >= required)
                return candidate;
        }

        progress?.Report(new($"Downloading Java {required}", 0.85));
        return await DownloadJavaAsync(required, progress, ct).ConfigureAwait(false);
    }

    private IEnumerable<string> CandidateJavas()
    {
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } configured)
            yield return JavaHome(configured);
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator))
        {
            var java = Path.Combine(directory, OperatingSystem.IsWindows() ? "java.exe" : "java");
            if (File.Exists(java))
                yield return JavaHome(java);
        }
        if (Directory.Exists(layout.Runtime))
        {
            foreach (var directory in Directory.EnumerateDirectories(layout.Runtime))
            {
                yield return JavaHome(Path.Combine(directory, "bin",
                    OperatingSystem.IsWindows() ? "java.exe" : "java"));
            }
        }
    }

    private static string JavaHome(string path)
    {
        if (File.Exists(path))
        {
            var bin = Path.GetDirectoryName(path);
            return Path.GetDirectoryName(bin) ?? path;
        }
        return Path.GetFullPath(path);
    }

    private static int? JavaMajor(string javaHome)
    {
        var java = Path.Combine(javaHome, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        if (!File.Exists(java))
            return null;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(java)
            {
                ArgumentList = { "-version" },
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            });
            if (process is null)
                return null;
            var text = process.StandardError.ReadToEnd();
            process.WaitForExit(10_000);
            var quoted = text.Split('"');
            if (quoted.Length < 2)
                return null;
            var version = quoted[1].Split('.');
            return int.TryParse(version[0], out var major) ? major : null;
        }
        catch (Exception) when (javaHome.Length > 0)
        {
            return null;
        }
    }

    internal async Task<string> DownloadJavaAsync(
        int required,
        IProgress<HorizonPrepareProgress>? progress,
        CancellationToken ct)
    {
        var architecture = OperatingSystem.IsWindows() && !Environment.Is64BitProcess
            ? "aarch64"
            : "x64";
        var os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "mac" : "linux";
        var api = $"https://api.adoptium.net/v3/assets/latest/{required}/hotspot"
            + $"?architecture={architecture}&image_type=jdk&os={os}&vendor=eclipse";
        using var document = await http.GetFromJsonAsync<JsonDocument>(api, ct).ConfigureAwait(false)
            ?? throw new HorizonGameException("Adoptium returned no Java asset.");
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new HorizonGameException("Adoptium's Java listing is not an array.");
        var first = document.RootElement.EnumerateArray().FirstOrDefault();
        if (first.ValueKind != JsonValueKind.Object)
            throw new HorizonGameException("Adoptium has no Java build for this platform.");
        var package = first.GetProperty("binary").GetProperty("package");
        var url = package.GetProperty("link").GetString()!;
        var checksum = package.GetProperty("checksum").GetString()!;
        var extension = url.EndsWith(".zip", StringComparison.Ordinal) ? ".zip" : ".tar.gz";
        var archive = Path.Combine(layout.Runtime, $".java-{Guid.NewGuid():n}{extension}");
        Directory.CreateDirectory(layout.Runtime);
        var target = Path.Combine(layout.Runtime, $"java-{required}");
        var temporary = Path.Combine(layout.Runtime, $".java-{Guid.NewGuid():n}");
        try
        {
            // Adoptium's package checksum is SHA-256, unlike Mojang's SHA-1 artifact currency.
            await DownloadAsync(
                url, archive, checksum, progress, "Java runtime", 0.85, 0.94, ct, "sha256")
                .ConfigureAwait(false);
            Directory.CreateDirectory(temporary);
            if (extension == ".zip")
            {
                System.IO.Compression.ZipFile.ExtractToDirectory(
                    archive, temporary, overwriteFiles: true);
            }
            else
            {
                using var file = File.OpenRead(archive);
                using var gzip = new System.IO.Compression.GZipStream(
                    file, System.IO.Compression.CompressionMode.Decompress);
                System.Formats.Tar.TarFile.ExtractToDirectory(
                    gzip, temporary, overwriteFiles: true);
            }
            if (Directory.Exists(target))
                Directory.Delete(target, recursive: true);
            var top = Directory.EnumerateFileSystemEntries(temporary).ToArray();
            if (top.Length == 1 && Directory.Exists(top[0]))
                Directory.Move(top[0], target);
            else
                Directory.Move(temporary, target);
            progress?.Report(new($"Java {required} ready", 0.95));
            return JavaHome(Path.Combine(target, "bin",
                OperatingSystem.IsWindows() ? "java.exe" : "java"));
        }
        finally
        {
            File.Delete(archive);
            if (Directory.Exists(temporary))
                Directory.Delete(temporary, recursive: true);
        }
    }

    private async Task<string> RunPrepareAsync(
        string prepare,
        string versionDir,
        string versionJson,
        string client,
        string server,
        string libraries,
        string assets,
        string java,
        IProgress<HorizonPrepareProgress>? progress,
        CancellationToken ct)
    {
        var info = new ProcessStartInfo(prepare)
        {
            WorkingDirectory = versionDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[]
        {
            "--prepare",
            "--server-jar", server,
            "--version-json", versionJson,
            "--client-jar", client,
            "--libraries-dir", libraries,
            "--assets-dir", assets,
            "--java-home", java,
            "--root", versionDir,
            "--complete",
            "--progress", "json",
        })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)
            ?? throw new HorizonGameException("sunrise-prepare could not be started.");
        var errors = new System.Text.StringBuilder();
        var stderr = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (errors.Length < 8000)
                    errors.AppendLine(line);
            }
        }, ct);
        while (await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            try
            {
                using var progressLine = JsonDocument.Parse(line);
                var root = progressLine.RootElement;
                if (root.TryGetProperty("message", out var message)
                    && message.GetString() is { Length: > 0 } said)
                {
                    progress?.Report(new(said, 0.86));
                }
                else if (root.TryGetProperty("fraction", out var fraction))
                {
                    progress?.Report(new(
                        "Preparing Sunrise resources",
                        0.86 + (0.14 * fraction.GetDouble())));
                }
                else if (root.TryGetProperty("error", out var error))
                {
                    errors.AppendLine(error.GetString());
                }
            }
            catch (JsonException)
            {
                // A tool that writes a plain line still says something useful to a human.
                if (line.Length > 0)
                    progress?.Report(new(line, 0.86));
            }
        }
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        await stderr.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            var detail = errors.ToString().Trim();
            throw new HorizonGameException(
                $"sunrise-prepare failed with exit {process.ExitCode}"
                + (detail.Length == 0 ? "." : $":\n{detail}"));
        }
        return Path.Combine(versionDir, ".local", "sunrise-client",
            HorizonInstaller.ReadLock(versionDir).Minecraft);
    }

    private async Task DownloadAsync(
        string url,
        string path,
        string expectedHash,
        IProgress<HorizonPrepareProgress>? progress,
        string label,
        double start,
        double end,
        CancellationToken ct,
        string algorithm = "sha1")
    {
        if (File.Exists(path)
            && await HashAsync(path, algorithm, ct).ConfigureAwait(false) is { } existing
            && string.Equals(existing, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + $".part-{Guid.NewGuid():n}";
        try
        {
            using var response = await http.GetAsync(
                url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using (var source = await response.Content.ReadAsStreamAsync(ct)
                .ConfigureAwait(false))
            await using (var target = File.Create(temporary))
            {
                await source.CopyToAsync(target, ct).ConfigureAwait(false);
            }
            var actual = await HashAsync(temporary, algorithm, ct).ConfigureAwait(false);
            if (!string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new HorizonGameException(
                    $"{label} from {url} failed its {Label(algorithm)} check; nothing was kept.");
            }
            File.Move(temporary, path, overwrite: true);
            progress?.Report(new($"{label} ready", Math.Min(end, start + 0.01)));
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static async Task<string> HashAsync(
        string path,
        string algorithm,
        CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var hash = algorithm switch
        {
            "sha1" => await SHA1.HashDataAsync(stream, ct).ConfigureAwait(false),
            "sha256" => await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false),
            _ => throw new ArgumentException(
                $"unsupported artifact hash '{algorithm}'", nameof(algorithm)),
        };
        return Convert.ToHexStringLower(hash);
    }

    private static string Label(string algorithm) => algorithm switch
    {
        "sha1" => "SHA-1",
        "sha256" => "SHA-256",
        _ => algorithm.ToUpperInvariant(),
    };

    private static string Sha1Text(string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        return Convert.ToHexStringLower(SHA1.HashData(bytes));
    }
}
