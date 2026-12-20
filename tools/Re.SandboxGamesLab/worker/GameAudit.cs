using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Re.Sandbox.GamesWorker;

internal sealed record StagedOutput(string Path, int Bytes, string Sha256);
internal sealed record ComponentInfo(string Uid, string Version);
internal sealed record MinecraftInstanceInfo(
    string Root,
    string Name,
    string ConfigPath,
    long ConfigBytes,
    int TopLevelDirectories,
    string[] TopLevelDirectoryNames);
internal sealed record MinecraftJavaInfo(
    string ConfiguredPath,
    bool WithinGrantedRoot,
    bool Exists,
    string RuntimeName,
    string Version,
    string Vendor);
internal sealed record MinecraftLoaderInfo(
    string MinecraftVersion,
    string LoaderKind,
    string LoaderUid,
    string LoaderVersion,
    ComponentInfo[] Components,
    int ComponentCount);
internal sealed record MinecraftModsInfo(
    string Directory,
    int JarFiles,
    bool JarFilesTruncated,
    int MetadataParsed,
    int WithoutMetadata,
    int MetadataUnparsed,
    int Unreadable,
    Dictionary<string, int> LoaderCounts,
    string[] SampleNames,
    long MetadataBytes,
    bool MetadataTruncated);
internal sealed record MinecraftAuditReport(
    string Schema,
    string Kind,
    string Game,
    bool Ok,
    long ElapsedMs,
    MinecraftInstanceInfo Instance,
    MinecraftJavaInfo Java,
    MinecraftLoaderInfo Loader,
    MinecraftModsInfo Mods,
    StagedOutput Staged);
internal sealed record ModRecord(string File, string Loader, string Id, string Name, string Version);
internal sealed record MinecraftInventory(
    string Schema,
    string Game,
    string InstanceName,
    string InstanceRoot,
    string MinecraftVersion,
    string LoaderUid,
    string LoaderVersion,
    MinecraftJavaInfo Java,
    ComponentInfo[] Components,
    ModRecord[] Mods);
internal sealed record TerrariaEnabledInfo(string Path, int Count, string[] Names, int MatchedInstalled);
internal sealed record TerrariaAppManifest(
    string Path,
    string AppId,
    string Name,
    string InstallDir,
    string BuildId,
    string SizeOnDisk,
    string StateFlags);
internal sealed record TerrariaLoaderInfo(
    string TModLoaderDll,
    bool Present,
    bool HeaderOk,
    long Bytes,
    string BuildId);
internal sealed record TerrariaWorkshopInfo(
    string Root,
    int Directories,
    int TmodFiles,
    bool Truncated,
    int Parsed,
    int Unreadable,
    int LoaderVersionCount,
    string[] LoaderVersions,
    string[] SampleNames);
internal sealed record TerrariaAuditReport(
    string Schema,
    string Kind,
    string Game,
    bool Ok,
    long ElapsedMs,
    string ModsRoot,
    string SteamAppsRoot,
    TerrariaEnabledInfo Enabled,
    TerrariaAppManifest AppManifest,
    TerrariaLoaderInfo Loader,
    TerrariaWorkshopInfo Workshop,
    StagedOutput Staged);
internal sealed record TerrariaModRecord(string File, string Name, string Version, string Loader);
internal sealed record TerrariaModPlan(
    string Schema,
    string AppId,
    string Name,
    string BuildId,
    string[] Enabled,
    TerrariaModRecord[] Mods);

/// <summary>Read-only game inventory audit. It opens real game roots mounted read-only, never
/// executes game content, never writes outside /scratch, and returns bounded structured counts,
/// versions, samples and the SHA-256/length of the staged inventory written into /scratch.</summary>
internal static class GameAudit
{
    internal const string AuditSchema = "rook.sandbox.games.audit.v1";
    private const int MaxJarArchiveBytes = 256 * 1024 * 1024;

    internal static string Run(GrantConfig grant, CancellationToken ct) =>
        grant.Game switch
        {
            "minecraft" => RunMinecraft(grant, ct),
            "terraria" => RunTerraria(grant, ct),
            _ => throw new LabFormatException("grant game is not supported"),
        };

    private static string RunMinecraft(GrantConfig grant, CancellationToken ct)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var bounds = grant.Bounds;
        var instanceRoot = grant.RequireRoot("instance");
        var javaRoot = grant.RequireRoot("java");
        GameFiles.RequireDirectory(instanceRoot, "instance root");
        GameFiles.RequireDirectory(javaRoot, "java root");
        ct.ThrowIfCancellationRequested();

        var instanceCfgPath = Path.Combine(instanceRoot, "instance.cfg");
        var cfgBytes = GameFiles.ReadBytesBounded(instanceCfgPath, 512 * 1024, "instance.cfg");
        var cfg = GameFiles.ParseKeyValueLines(Encoding.UTF8.GetString(cfgBytes));
        var instanceName = GameFiles.Sanitize(
            cfg.TryGetValue("name", out var configuredName) && !string.IsNullOrWhiteSpace(configuredName)
                ? configuredName
                : Path.GetFileName(instanceRoot),
            128);
        if (string.IsNullOrEmpty(instanceName))
            throw new LabOperationException("instance.cfg has no usable name");

        if (!cfg.TryGetValue("JavaPath", out var rawJavaPath) ||
            string.IsNullOrWhiteSpace(rawJavaPath) ||
            !Path.IsPathFullyQualified(rawJavaPath))
            throw new LabOperationException("instance.cfg JavaPath is missing or not absolute");
        string javaPath;
        try
        {
            javaPath = Path.GetFullPath(rawJavaPath);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new LabOperationException("instance.cfg JavaPath is not a valid path");
        }

        if (!GameFiles.IsSameOrWithin(javaRoot, javaPath) ||
            string.Equals(Path.TrimEndingDirectorySeparator(javaRoot), javaPath, StringComparison.Ordinal))
            throw new LabOperationException("instance.cfg JavaPath is outside the granted java root");
        bool javaExists;
        try
        {
            javaExists = File.Exists(javaPath) &&
                (File.GetAttributes(javaPath) & FileAttributes.Directory) == 0;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            javaExists = false;
        }

        if (!javaExists)
            throw new LabOperationException("instance.cfg JavaPath does not exist under the granted java root");

        var runtimeName = GameFiles.Sanitize(
            Path.GetFileName(Path.TrimEndingDirectorySeparator(javaRoot)),
            64);
        var javaInfo = new MinecraftJavaInfo(
            ConfiguredPath: GameFiles.Sanitize(javaPath, 1024),
            WithinGrantedRoot: true,
            Exists: true,
            RuntimeName: runtimeName,
            Version: GameFiles.Sanitize(cfg.GetValueOrDefault("JavaVersion"), 64),
            Vendor: GameFiles.Sanitize(cfg.GetValueOrDefault("JavaVendor"), 64));

        ct.ThrowIfCancellationRequested();
        var mmcPackPath = Path.Combine(instanceRoot, "mmc-pack.json");
        var mmcPackText = GameFiles.ReadTextBounded(mmcPackPath, 512 * 1024, "mmc-pack.json");
        var loaderInfo = ParseMmcPack(mmcPackText);

        var topDirs = GameFiles.ListImmediateDirectories(instanceRoot, 16);
        var topDirCount = GameFiles.CountImmediateDirectories(instanceRoot);
        var instanceInfo = new MinecraftInstanceInfo(
            Root: GameFiles.Sanitize(instanceRoot, 1024),
            Name: instanceName,
            ConfigPath: GameFiles.Sanitize(instanceCfgPath, 1024),
            ConfigBytes: cfgBytes.Length,
            TopLevelDirectories: topDirCount,
            TopLevelDirectoryNames: topDirs.ToArray());

        var modsDirectory = Path.Combine(instanceRoot, "minecraft", "mods");
        var jars = GameFiles.ListJarFiles(modsDirectory, bounds.MaxModJars);
        var loaderCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["fabric"] = 0,
            ["quilt"] = 0,
            ["forge"] = 0,
        };
        var records = new List<ModRecord>();
        var sampleNames = new List<string>();
        var metadataParsed = 0;
        var withoutMetadata = 0;
        var metadataUnparsed = 0;
        var unreadable = 0;
        long metadataBytes = 0;
        var metadataTruncated = false;
        foreach (var fileName in jars.FileNames)
        {
            ct.ThrowIfCancellationRequested();
            var jarPath = Path.Combine(modsDirectory, fileName);
            var scan = ScanJar(jarPath, fileName, bounds, ref metadataBytes, ref metadataTruncated, ct);
            if (!scan.Readable)
            {
                unreadable++;
                continue;
            }

            foreach (var loader in scan.RecognizedLoaders)
            {
                if (loaderCounts.ContainsKey(loader))
                    loaderCounts[loader]++;
            }

            if (scan.RecognizedLoaders.Count == 0)
            {
                withoutMetadata++;
                continue;
            }

            if (scan.Record is null)
            {
                metadataUnparsed++;
                continue;
            }

            if (records.Count >= bounds.MaxModRecords)
                throw new LabOperationException("mod record bound was exceeded");
            metadataParsed++;
            records.Add(scan.Record);
            if (!string.IsNullOrEmpty(scan.SampleName))
                sampleNames.Add(scan.SampleName);
        }

        records.Sort((left, right) => string.CompareOrdinal(left.File, right.File));
        var distinctSamples = GameFiles.DistinctSortedTake(sampleNames, 16);
        var modsInfo = new MinecraftModsInfo(
            Directory: GameFiles.Sanitize(modsDirectory, 1024),
            JarFiles: jars.FileNames.Count,
            JarFilesTruncated: jars.Truncated,
            MetadataParsed: metadataParsed,
            WithoutMetadata: withoutMetadata,
            MetadataUnparsed: metadataUnparsed,
            Unreadable: unreadable,
            LoaderCounts: loaderCounts,
            SampleNames: distinctSamples,
            MetadataBytes: metadataBytes,
            MetadataTruncated: metadataTruncated);

        var inventory = new MinecraftInventory(
            Schema: "rook.sandbox.games.minecraft.inventory.v1",
            Game: "minecraft",
            InstanceName: instanceName,
            InstanceRoot: GameFiles.Sanitize(instanceRoot, 1024),
            MinecraftVersion: loaderInfo.MinecraftVersion,
            LoaderUid: loaderInfo.LoaderUid,
            LoaderVersion: loaderInfo.LoaderVersion,
            Java: javaInfo,
            Components: loaderInfo.Components,
            Mods: records.ToArray());
        var stagedBytes = JsonSerializer.SerializeToUtf8Bytes(
            inventory,
            GamesJsonContext.Default.MinecraftInventory);
        var staged = Stage("minecraft-inventory.json", stagedBytes);

        var report = new MinecraftAuditReport(
            Schema: AuditSchema,
            Kind: "audit",
            Game: "minecraft",
            Ok: true,
            ElapsedMs: stopwatch.ElapsedMilliseconds,
            Instance: instanceInfo,
            Java: javaInfo,
            Loader: loaderInfo,
            Mods: modsInfo,
            Staged: staged);
        return SerializeReport(
            report,
            GamesJsonContext.Default.MinecraftAuditReport,
            bounds.MaxReportBytes,
            "minecraft audit");
    }

    private static string RunTerraria(GrantConfig grant, CancellationToken ct)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var bounds = grant.Bounds;
        var modsRoot = grant.RequireRoot("mods");
        var steamAppsRoot = grant.RequireRoot("steamApps");
        GameFiles.RequireDirectory(modsRoot, "Terraria Mods root");
        GameFiles.RequireDirectory(steamAppsRoot, "Steam apps root");
        ct.ThrowIfCancellationRequested();

        var enabledPath = Path.Combine(modsRoot, "enabled.json");
        var enabledText = GameFiles.ReadTextBounded(enabledPath, 256 * 1024, "Mods/enabled.json");
        var enabledNames = ParseEnabledJson(enabledText);

        ct.ThrowIfCancellationRequested();
        var manifestPath = Path.Combine(steamAppsRoot, "appmanifest_1281930.acf");
        var manifestText = GameFiles.ReadTextBounded(manifestPath, 256 * 1024, "appmanifest_1281930.acf");
        var manifestValues = GameFiles.ParseAppManifest(manifestText);
        var appId = GameFiles.Sanitize(manifestValues.GetValueOrDefault("appid"), 32);
        var appName = GameFiles.Sanitize(manifestValues.GetValueOrDefault("name"), 128);
        var installDir = GameFiles.Sanitize(manifestValues.GetValueOrDefault("installdir"), 128);
        var buildId = GameFiles.Sanitize(manifestValues.GetValueOrDefault("buildid"), 64);
        if (appId != "1281930")
            throw new LabOperationException("appmanifest_1281930.acf has an unexpected appid");
        if (string.IsNullOrEmpty(appName) || string.IsNullOrEmpty(buildId))
            throw new LabOperationException("appmanifest_1281930.acf is missing name or buildid");
        var manifestInfo = new TerrariaAppManifest(
            Path: GameFiles.Sanitize(manifestPath, 1024),
            AppId: appId,
            Name: appName,
            InstallDir: installDir,
            BuildId: buildId,
            SizeOnDisk: GameFiles.Sanitize(manifestValues.GetValueOrDefault("SizeOnDisk"), 32),
            StateFlags: GameFiles.Sanitize(manifestValues.GetValueOrDefault("StateFlags"), 32));

        ct.ThrowIfCancellationRequested();
        var loaderDllPath = Path.Combine(steamAppsRoot, "common", "tModLoader", "tModLoader.dll");
        long loaderBytes;
        bool headerOk;
        try
        {
            var info = new FileInfo(loaderDllPath);
            if (!info.Exists || info.LinkTarget is not null || info.Length <= 0)
                throw new LabOperationException("tModLoader.dll is missing");
            loaderBytes = info.Length;
            var header = new byte[2];
            using var stream = new FileStream(loaderDllPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var read = stream.Read(header, 0, header.Length);
            headerOk = read == 2 && header[0] == (byte)'M' && header[1] == (byte)'Z';
        }
        catch (LabOperationException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException)
        {
            throw new LabOperationException("tModLoader.dll cannot be inspected");
        }

        if (!headerOk)
            throw new LabOperationException("tModLoader.dll does not have a valid PE header");

        var loaderInfo = new TerrariaLoaderInfo(
            TModLoaderDll: GameFiles.Sanitize(loaderDllPath, 1024),
            Present: true,
            HeaderOk: true,
            Bytes: loaderBytes,
            BuildId: buildId);

        ct.ThrowIfCancellationRequested();
        var workshopRoot = Path.Combine(steamAppsRoot, "workshop", "content", "1281930");
        GameFiles.RequireDirectory(workshopRoot, "workshop content root");
        var workshopDirectories = 0;
        var directoriesTruncated = false;
        try
        {
            foreach (var entry in Directory.EnumerateDirectories(workshopRoot))
            {
                if (GameFiles.IsReparsePoint(entry))
                    continue;
                workshopDirectories++;
                if (workshopDirectories > bounds.MaxScanDirectories)
                {
                    directoriesTruncated = true;
                    break;
                }
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new LabOperationException("workshop content root cannot be listed");
        }

        var scan = GameFiles.EnumerateTmodFiles(workshopRoot, bounds, ct);
        var mods = new List<TerrariaModRecord>();
        var unreadable = 0;
        var installedNames = new HashSet<string>(StringComparer.Ordinal);
        var loaderVersions = new HashSet<string>(StringComparer.Ordinal);
        var modNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relativePath in scan.RelativePaths)
        {
            ct.ThrowIfCancellationRequested();
            var fullPath = Path.Combine(
                workshopRoot,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!GameFiles.TryReadTmod(fullPath, bounds.MaxTmodBytes, out var header) ||
                header is null)
            {
                unreadable++;
                continue;
            }

            var name = GameFiles.Sanitize(header.Name, 128);
            var version = GameFiles.Sanitize(header.Version, 64);
            var loaderVersion = GameFiles.Sanitize(header.LoaderVersion, 64);
            mods.Add(new TerrariaModRecord(
                File: GameFiles.Sanitize(relativePath, 1024),
                Name: name,
                Version: version,
                Loader: loaderVersion));
            installedNames.Add(name);
            loaderVersions.Add(loaderVersion);
            modNames.Add(name);
        }

        mods.Sort((left, right) => string.CompareOrdinal(left.File, right.File));
        var orderedLoaderVersions = GameFiles.Sorted(loaderVersions);
        var sampleNames = GameFiles.SortedTake(modNames, 16);
        var matchedInstalled = 0;
        foreach (var name in enabledNames)
        {
            if (installedNames.Contains(name))
                matchedInstalled++;
        }

        var enabledInfo = new TerrariaEnabledInfo(
            Path: GameFiles.Sanitize(enabledPath, 1024),
            Count: enabledNames.Count,
            Names: GameFiles.Take(enabledNames, 16),
            MatchedInstalled: matchedInstalled);

        var workshopInfo = new TerrariaWorkshopInfo(
            Root: GameFiles.Sanitize(workshopRoot, 1024),
            Directories: workshopDirectories,
            TmodFiles: scan.RelativePaths.Count,
            Truncated: scan.Truncated || directoriesTruncated,
            Parsed: mods.Count,
            Unreadable: unreadable,
            LoaderVersionCount: orderedLoaderVersions.Length,
            LoaderVersions: GameFiles.Take(orderedLoaderVersions, 16),
            SampleNames: sampleNames);

        var enabledSorted = GameFiles.DistinctSorted(enabledNames);
        var plan = new TerrariaModPlan(
            Schema: "rook.sandbox.games.terraria.mod-plan.v1",
            AppId: appId,
            Name: appName,
            BuildId: buildId,
            Enabled: enabledSorted,
            Mods: mods.ToArray());
        var stagedBytes = JsonSerializer.SerializeToUtf8Bytes(
            plan,
            GamesJsonContext.Default.TerrariaModPlan);
        var staged = Stage("terraria-mod-plan.json", stagedBytes);

        var report = new TerrariaAuditReport(
            Schema: AuditSchema,
            Kind: "audit",
            Game: "terraria",
            Ok: true,
            ElapsedMs: stopwatch.ElapsedMilliseconds,
            ModsRoot: GameFiles.Sanitize(modsRoot, 1024),
            SteamAppsRoot: GameFiles.Sanitize(steamAppsRoot, 1024),
            Enabled: enabledInfo,
            AppManifest: manifestInfo,
            Loader: loaderInfo,
            Workshop: workshopInfo,
            Staged: staged);
        return SerializeReport(
            report,
            GamesJsonContext.Default.TerrariaAuditReport,
            bounds.MaxReportBytes,
            "terraria audit");
    }

    private static MinecraftLoaderInfo ParseMmcPack(string text)
    {
        List<ComponentInfo> components = [];
        var componentCount = 0;
        string? minecraftVersion = null;
        var loaderCandidates = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var document = JsonDocument.Parse(
                text,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 12,
                });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("components", out var componentsElement) ||
                componentsElement.ValueKind != JsonValueKind.Array)
                throw new LabOperationException("mmc-pack.json is missing components");
            foreach (var component in componentsElement.EnumerateArray())
            {
                if (componentCount >= 128)
                    throw new LabOperationException("mmc-pack.json has too many components");
                if (component.ValueKind != JsonValueKind.Object)
                    continue;
                var uid = ReadString(component, "uid");
                var version = ReadString(component, "version");
                if (string.IsNullOrWhiteSpace(uid))
                    continue;
                componentCount++;
                var cleanUid = GameFiles.Sanitize(uid, 128);
                var cleanVersion = GameFiles.Sanitize(version, 128);
                if (components.Count < 16)
                    components.Add(new ComponentInfo(cleanUid, cleanVersion));
                if (cleanUid == "net.minecraft" && minecraftVersion is null)
                    minecraftVersion = cleanVersion;
                if (cleanUid is "net.fabricmc.fabric-loader"
                    or "org.quiltmc.quilt-loader"
                    or "net.minecraftforge"
                    or "net.neoforged")
                    loaderCandidates.TryAdd(cleanUid, cleanVersion);
            }
        }
        catch (JsonException)
        {
            throw new LabOperationException("mmc-pack.json is not valid JSON");
        }

        if (string.IsNullOrEmpty(minecraftVersion))
            throw new LabOperationException("mmc-pack.json has no net.minecraft component");

        (string Kind, string Uid)[] loaders =
        [
            ("fabric", "net.fabricmc.fabric-loader"),
            ("quilt", "org.quiltmc.quilt-loader"),
            ("forge", "net.minecraftforge"),
            ("neoforge", "net.neoforged"),
        ];
        var loaderKind = "vanilla";
        var loaderUid = string.Empty;
        var loaderVersion = string.Empty;
        foreach (var (kind, uid) in loaders)
        {
            if (!loaderCandidates.TryGetValue(uid, out var version))
                continue;
            loaderKind = kind;
            loaderUid = uid;
            loaderVersion = version;
            break;
        }

        return new MinecraftLoaderInfo(
            MinecraftVersion: minecraftVersion,
            LoaderKind: loaderKind,
            LoaderUid: loaderUid,
            LoaderVersion: loaderVersion,
            Components: components.ToArray(),
            ComponentCount: componentCount);
    }

    private static List<string> ParseEnabledJson(string text)
    {
        var names = new List<string>();
        try
        {
            using var document = JsonDocument.Parse(
                text,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 4,
                });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
                throw new LabOperationException("Mods/enabled.json must be an array");
            foreach (var item in root.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                    throw new LabOperationException("Mods/enabled.json entries must be strings");
                var value = item.GetString();
                if (string.IsNullOrWhiteSpace(value))
                    continue;
                if (names.Count >= 4096)
                    throw new LabOperationException("Mods/enabled.json has too many entries");
                names.Add(GameFiles.Sanitize(value, 128));
            }
        }
        catch (JsonException)
        {
            throw new LabOperationException("Mods/enabled.json is not valid JSON");
        }

        return names;
    }

    private static JarScan ScanJar(
        string path,
        string fileName,
        GrantBounds bounds,
        ref long metadataBytes,
        ref bool metadataTruncated,
        CancellationToken ct)
    {
        var recognized = new List<string>();
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.LinkTarget is not null ||
                info.Length <= 4 || info.Length > MaxJarArchiveBytes)
                return new JarScan(false, recognized, null, null);
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.None);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            ct.ThrowIfCancellationRequested();
            var fabricEntry = archive.GetEntry("fabric.mod.json");
            var quiltEntry = archive.GetEntry("quilt.mod.json");
            var forgeEntry = archive.GetEntry("META-INF/mods.toml");
            if (fabricEntry is not null)
                recognized.Add("fabric");
            if (quiltEntry is not null)
                recognized.Add("quilt");
            if (forgeEntry is not null)
                recognized.Add("forge");
            if (recognized.Count == 0)
                return new JarScan(true, recognized, null, null);

            var fabricText = fabricEntry is null
                ? null
                : ReadZipEntry(fabricEntry, bounds, ref metadataBytes, ref metadataTruncated);
            var quiltText = quiltEntry is null
                ? null
                : ReadZipEntry(quiltEntry, bounds, ref metadataBytes, ref metadataTruncated);
            var forgeText = forgeEntry is null
                ? null
                : ReadZipEntry(forgeEntry, bounds, ref metadataBytes, ref metadataTruncated);

            if (fabricText is not null &&
                TryParseFabric(fabricText, fileName, out var record, out var sampleName))
                return new JarScan(true, recognized, record, sampleName);
            if (quiltText is not null &&
                TryParseQuilt(quiltText, fileName, out record, out sampleName))
                return new JarScan(true, recognized, record, sampleName);
            if (forgeText is not null &&
                TryParseForge(forgeText, fileName, out record, out sampleName))
                return new JarScan(true, recognized, record, sampleName);
            return new JarScan(true, recognized, null, null);
        }
        catch (Exception exception) when (
            exception is InvalidDataException or IOException or UnauthorizedAccessException
                or NotSupportedException or ArgumentException)
        {
            return new JarScan(false, recognized, null, null);
        }
    }

    private static string? ReadZipEntry(
        ZipArchiveEntry entry,
        GrantBounds bounds,
        ref long metadataBytes,
        ref bool metadataTruncated)
    {
        if (entry.Length <= 0 || entry.Length > bounds.MaxZipEntryBytes)
            return null;
        if (metadataBytes + entry.Length > bounds.MaxZipTotalMetadataBytes)
        {
            metadataTruncated = true;
            return null;
        }

        try
        {
            using var stream = entry.Open();
            var length = checked((int)entry.Length);
            var buffer = new byte[length];
            var read = 0;
            while (read < length)
            {
                var chunk = stream.Read(buffer, read, length - read);
                if (chunk <= 0)
                    break;
                read += chunk;
            }

            if (read != length)
                return null;
            metadataBytes += length;
            return Encoding.UTF8.GetString(buffer);
        }
        catch (Exception exception) when (
            exception is InvalidDataException or IOException or UnauthorizedAccessException
                or NotSupportedException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    private static bool TryParseFabric(
        string text,
        string fileName,
        out ModRecord? record,
        out string? sampleName)
    {
        record = null;
        sampleName = null;
        try
        {
            using var document = JsonDocument.Parse(
                text,
                new JsonDocumentOptions { AllowTrailingCommas = false, MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;
            var id = ReadString(root, "id");
            var version = ReadString(root, "version");
            var name = ReadString(root, "name");
            if (string.IsNullOrWhiteSpace(id))
                return false;
            var displayName = string.IsNullOrWhiteSpace(name) ? id : name;
            var cleanName = GameFiles.Sanitize(displayName, 128);
            record = new ModRecord(
                File: GameFiles.Sanitize(fileName, 256),
                Loader: "fabric",
                Id: GameFiles.Sanitize(id, 128),
                Name: cleanName,
                Version: GameFiles.Sanitize(version, 64));
            sampleName = cleanName;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseQuilt(
        string text,
        string fileName,
        out ModRecord? record,
        out string? sampleName)
    {
        record = null;
        sampleName = null;
        try
        {
            using var document = JsonDocument.Parse(
                text,
                new JsonDocumentOptions { AllowTrailingCommas = false, MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("quilt_loader", out var loader) ||
                loader.ValueKind != JsonValueKind.Object)
                return false;
            var id = ReadString(loader, "id");
            var version = ReadString(loader, "version");
            var name = loader.TryGetProperty("metadata", out var metadata) &&
                metadata.ValueKind == JsonValueKind.Object
                ? ReadString(metadata, "name")
                : null;
            name ??= ReadString(root, "name");
            if (string.IsNullOrWhiteSpace(id))
                return false;
            var displayName = string.IsNullOrWhiteSpace(name) ? id : name;
            var cleanName = GameFiles.Sanitize(displayName, 128);
            record = new ModRecord(
                File: GameFiles.Sanitize(fileName, 256),
                Loader: "quilt",
                Id: GameFiles.Sanitize(id, 128),
                Name: cleanName,
                Version: GameFiles.Sanitize(version, 64));
            sampleName = cleanName;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseForge(
        string text,
        string fileName,
        out ModRecord? record,
        out string? sampleName)
    {
        record = null;
        sampleName = null;
        string? modId = null;
        string? version = null;
        string? displayName = null;
        var inModsSection = false;
        var lines = text.Split('\n');
        var limit = Math.Min(lines.Length, 512);
        var entries = 0;
        for (var index = 0; index < limit; index++)
        {
            var line = lines[index].Trim();
            if (line.StartsWith("[[mods]]", StringComparison.Ordinal))
            {
                if (inModsSection)
                    break;
                inModsSection = true;
                continue;
            }

            if (!inModsSection)
                continue;
            if (line.StartsWith('[') && !line.StartsWith("[[", StringComparison.Ordinal))
                break;
            if (!TryReadTomlQuoted(line, out var key, out var value))
                continue;
            entries++;
            if (entries > 64)
                break;
            if (key == "modId" && modId is null)
                modId = value;
            else if (key == "version" && version is null)
                version = value;
            else if (key == "displayName" && displayName is null)
                displayName = value;
        }

        if (string.IsNullOrWhiteSpace(modId))
            return false;
        var safeName = GameFiles.Sanitize(
            string.IsNullOrWhiteSpace(displayName) ? modId : displayName,
            128);
        record = new ModRecord(
            File: GameFiles.Sanitize(fileName, 256),
            Loader: "forge",
            Id: GameFiles.Sanitize(modId, 128),
            Name: safeName,
            Version: GameFiles.Sanitize(version, 64));
        sampleName = safeName;
        return true;
    }

    private static bool TryReadTomlQuoted(string line, out string key, out string value)
    {
        key = string.Empty;
        value = string.Empty;
        var equals = line.IndexOf('=');
        if (equals <= 0)
            return false;
        key = line[..equals].Trim();
        var rest = line[(equals + 1)..].Trim();
        if (key.Length == 0 || rest.Length < 2 || rest[0] != '"')
            return false;
        var end = rest.LastIndexOf('"');
        if (end <= 0)
            return false;
        value = rest[1..end].Replace("\\\"", "\"", StringComparison.Ordinal)
            .Replace("\\\\", "\\", StringComparison.Ordinal);
        return value.Length <= 512;
    }

    private static string? ReadString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property) ||
            property.ValueKind != JsonValueKind.String)
            return null;
        return property.GetString();
    }

    private static StagedOutput Stage(string name, byte[] bytes)
    {
        if (bytes.Length <= 0 || bytes.Length > 28 * 1024 * 1024)
            throw new LabOperationException("staged output size is out of range");
        var path = "/scratch/" + name;
        try
        {
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException)
        {
            throw new LabOperationException("staged output cannot be written");
        }

        var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return new StagedOutput(path, bytes.Length, digest);
    }

    private static string SerializeReport<T>(
        T report,
        JsonTypeInfo<T> typeInfo,
        int maxBytes,
        string label)
    {
        var text = JsonSerializer.Serialize(report, typeInfo);
        if (Encoding.UTF8.GetByteCount(text) > maxBytes)
            throw new LabOperationException($"{label} report exceeds the configured bound");
        return text;
    }

    private sealed record JarScan(
        bool Readable,
        List<string> RecognizedLoaders,
        ModRecord? Record,
        string? SampleName);
}
