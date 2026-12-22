using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Abi;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Modules;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Modules.Management;

internal sealed partial class ModuleManagementOperations
{
    private const int MaximumPackOutput = 6000;
    private const string OfficialModuleKeySha256 =
        "4d441e2f5f99e67aac00bc0c2cc6d7c5573899c7ac80a1c6434cac9a93ee5dca";

    private async Task<ProductCommandResult> PackAsync(
        ModulePackInput input,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Project) && string.IsNullOrWhiteSpace(input.FromPublish))
        {
            return ProductCommandResult.Failure(
                "Pass a module project or --from-publish <package-dir>.");
        }
        var fromPublish = !string.IsNullOrWhiteSpace(input.FromPublish);
        var project = fromPublish
            ? Path.GetFullPath(input.FromPublish!)
            : ResolvePackProject(input.Project ?? string.Empty);
        if (project is null)
        {
            return ProductCommandResult.Failure(
                $"No module project found at '{input.Project}'. Pass a module directory or a .csproj.");
        }

        var moduleDirectory = fromPublish ? project : Path.GetDirectoryName(project)!;
        if (fromPublish && !File.Exists(Path.Combine(moduleDirectory, "module.json")))
        {
            return ProductCommandResult.Failure(
                $"--from-publish '{moduleDirectory}' has no module.json.");
        }
        if (!ModuleManifestReader.TryRead(moduleDirectory, out var manifest, out var manifestError))
            return ProductCommandResult.Failure(manifestError!);
        if (!IsSafeModuleId(manifest.Id))
        {
            return ProductCommandResult.Failure(
                $"Module manifest declares id '{manifest.Id}', which is not a safe module id.");
        }
        if (manifest.Version.Contains('/') || manifest.Version.Contains('\\'))
        {
            return ProductCommandResult.Failure(
                $"Module version '{manifest.Version}' cannot contain a path separator.");
        }

        var outputDirectory = Path.GetFullPath(
            string.IsNullOrWhiteSpace(input.Output)
                ? Path.Combine(moduleDirectory, "artifacts", "modules")
                : input.Output);
        var rid = input.Portable
            ? null
            : string.IsNullOrWhiteSpace(input.Rid)
                ? RuntimeIdentifier()
                : input.Rid.Trim();
        var keyPath = string.IsNullOrWhiteSpace(input.Key)
            ? Environment.GetEnvironmentVariable("RL_MODULE_SIGNING_KEY")
            : input.Key;
        if (!string.IsNullOrWhiteSpace(keyPath) && !File.Exists(keyPath))
            return ProductCommandResult.Failure($"Signing key '{keyPath}' does not exist.");

        var stage = Path.Combine(
            Path.GetTempPath(),
            "rl-module-pack-" + Guid.NewGuid().ToString("N"));
        var moduleStage = Path.Combine(stage, "modules", manifest.Id);
        try
        {
            Directory.CreateDirectory(moduleStage);
            if (fromPublish)
            {
                CopyPackage(moduleDirectory, moduleStage);
            }
            else
            {
                var publish = new List<string>
                {
                    "publish",
                    project,
                    "--configuration", "Release",
                    "--self-contained", "false",
                    "-p:DebugType=None",
                    "-p:DebugSymbols=false",
                    "-p:ModuleVersion=" + manifest.Version,
                    "--output", moduleStage,
                    "--nologo",
                };
                if (rid is not null)
                {
                    publish.Add("--runtime");
                    publish.Add(rid);
                }

                var build = await RunProcessAsync("dotnet", publish, moduleDirectory, ct)
                    .ConfigureAwait(false);
                if (build.ExitCode != 0)
                {
                    return ProductCommandResult.Failure(
                        $"dotnet publish failed with exit {build.ExitCode}.\n{Tail(build.Output)}");
                }
            }

            StripPackage(moduleStage);
            if (!fromPublish)
            {
                if (!ModuleSandboxGrantsReader.TryRead(
                        moduleDirectory, out var sourceGrants, out var sourceGrantsError))
                {
                    return ProductCommandResult.Failure(
                        $"Module '{manifest.Id}' sandbox grants invalid: {sourceGrantsError}");
                }
                if (sourceGrants is not null)
                {
                    File.Copy(
                        Path.Combine(moduleDirectory, ModuleSandboxGrantsFile.FileName),
                        Path.Combine(moduleStage, ModuleSandboxGrantsFile.FileName),
                        overwrite: true);
                }
            }
            var files = WriteProvenance(moduleStage, manifest.Id);
            if (!ModulePackageComponents.ValidateDirectory(
                    moduleStage,
                    manifest,
                    out _,
                    out var componentError))
            {
                return ProductCommandResult.Failure(
                    $"Module '{manifest.Id}' package components invalid: {componentError}");
            }
            var entry = Path.GetFullPath(Path.Combine(moduleStage, manifest.Assembly));
            if (!IsUnder(moduleStage, entry) || !File.Exists(entry))
                return ProductCommandResult.Failure(
                    $"Published output is missing entry assembly '{manifest.Assembly}'.");

            var abi = ModuleAbi.Inspect(entry);
            if (!abi.Admitted)
                return ProductCommandResult.Failure(
                    abi.Describe(manifest.Id) ?? "Published module failed the ABI check.");
            var dependencyAbi = ModuleAbi.InspectDependencies(moduleStage, entry);
            if (dependencyAbi.Count > 0)
            {
                return ProductCommandResult.Failure(
                    "Dependency ABI check failed:\n"
                    + string.Join("\n", dependencyAbi.Select(error => error.Error)));
            }

            var entryDigest = Sha256(entry);
            if (!string.IsNullOrWhiteSpace(keyPath))
            {
                manifest = Sign(moduleStage, manifest, files, entryDigest, keyPath);
            }
            else
            {
                // Never carry a stale signature into a rebuild. An unsigned package is explicit.
                manifest = manifest with
                {
                    Sha256 = null,
                    Signature = null,
                    SignatureVersion = null,
                    Files = null,
                };
            }

            WriteManifest(moduleStage, manifest);
            var verification = ModuleTrustAudit.VerifyPackage(
                moduleStage,
                string.IsNullOrWhiteSpace(keyPath)
                    ? ModuleTrustPolicy.Permissive
                    : new ModuleTrustPolicy(ModuleTrustMode.Pinned)
                    {
                        PublicKeyPem = PublicPem(keyPath),
                    });
            if (!verification.Valid)
            {
                return ProductCommandResult.Failure(
                    $"Packed module failed verification: {verification.Error}");
            }
            Directory.CreateDirectory(outputDirectory);
            var archive = Path.Combine(
                outputDirectory,
                $"{manifest.Id}-{manifest.Version}.tar.gz");
            CreateArchive(archive, Path.Combine(stage, "modules"), manifest.Id);
            var archiveDigest = Sha256(archive);
            var signed = !string.IsNullOrWhiteSpace(manifest.Signature);
            var fields = new List<ResultField>
            {
                new("Module", manifest.Id),
                new("Version", manifest.Version),
                new("Package", archive),
                new("Sha256", archiveDigest),
                new("ABI", $"{ModuleAbi.ContractAssembly} {abi.ActualText}"),
                new("Bytes", new FileInfo(archive).Length.ToString(CultureInfo.InvariantCulture)),
                new("Signature", signed ? "version 6" : "unsigned"),
                new("Next", $"rl module verify \"{archive}\""),
                new("Warning", TrustWarning),
            };
            return new ProductCommandResult(
                true,
                fields,
                new ModulePackView(
                    project,
                    manifest.Id,
                    manifest.Version,
                    archive,
                    archiveDigest,
                    new FileInfo(archive).Length,
                    signed,
                    abi.ActualText)
                {
                    Warnings = [TrustWarning],
                });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
        finally
        {
            TryDeleteDirectory(stage);
        }
    }

    private static string? ResolvePackProject(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var path = Path.GetFullPath(value);
        if (File.Exists(path))
            return Path.GetExtension(path).Equals(".csproj", StringComparison.OrdinalIgnoreCase)
                ? path
                : null;
        if (!Directory.Exists(path))
            return null;
        var candidates = Directory.EnumerateFiles(path, "*.csproj", SearchOption.TopDirectoryOnly)
            .Where(project => !project.Contains(
                Path.DirectorySeparatorChar + "tests" + Path.DirectorySeparatorChar,
                StringComparison.Ordinal))
            .OrderBy(project => project, StringComparer.Ordinal)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static string RuntimeIdentifier()
    {
        if (!string.IsNullOrWhiteSpace(RuntimeInformation.RuntimeIdentifier))
            return RuntimeInformation.RuntimeIdentifier;
        var architecture = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            _ => "x64",
        };
        return OperatingSystem.IsWindows()
            ? $"win-{architecture}"
            : OperatingSystem.IsMacOS()
                ? $"osx-{architecture}"
                : $"linux-{architecture}";
    }

    private static void StripPackage(string moduleDirectory)
    {
        foreach (var assembly in Directory.EnumerateFiles(
                     moduleDirectory, "*.dll", SearchOption.AllDirectories))
        {
            var name = Path.GetFileNameWithoutExtension(assembly);
            if (ModulePackagingPolicy.IsHostOwned(name)
                || name.StartsWith("SQLitePCLRaw.", StringComparison.Ordinal))
            {
                File.Delete(assembly);
            }
        }

        foreach (var file in Directory.EnumerateFiles(
                     moduleDirectory, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                || ModulePackagingPolicy.IsHostNative(name))
            {
                File.Delete(file);
            }
        }
    }

    internal static List<ModuleSignedFile> WriteProvenance(
        string moduleDirectory,
        string moduleId)
    {
        var assemblies = Directory.EnumerateFiles(
                moduleDirectory, "*.dll", SearchOption.TopDirectoryOnly)
            .OrderBy(path => Relative(moduleDirectory, path), StringComparer.Ordinal)
            .Select(path => new
            {
                name = Path.GetFileName(path),
                sha256 = Sha256(path),
                kind = ModulePackagingPolicy.Classify(Path.GetFileNameWithoutExtension(path)),
            })
            .ToArray();
        var path = Path.Combine(moduleDirectory, "provenance.json");
        File.WriteAllText(
            path,
            JsonSerializer.Serialize(
                new
                {
                    schemaVersion = 1,
                    moduleId,
                    assemblies,
                },
                JsonOptions) + "\n",
            new UTF8Encoding(false));
        return Directory.EnumerateFiles(moduleDirectory, "*", SearchOption.AllDirectories)
            .Where(file => !Path.GetFileName(file).Equals("module.json", StringComparison.Ordinal))
            .OrderBy(file => Relative(moduleDirectory, file), StringComparer.Ordinal)
            .Select(file => new ModuleSignedFile(
                Relative(moduleDirectory, file),
                Sha256(file),
                new FileInfo(file).Length))
            .ToList();
    }

    private static string PublicPem(string keyPath)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(File.ReadAllText(keyPath));
        return key.ExportSubjectPublicKeyInfoPem();
    }

    private static ModuleManifest Sign(
        string moduleDirectory,
        ModuleManifest manifest,
        IReadOnlyList<ModuleSignedFile> files,
        string entryDigest,
        string keyPath)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(File.ReadAllText(keyPath));
        var parameters = key.ExportParameters(includePrivateParameters: true);
        if (key.KeySize != 256 || parameters.D is null)
            throw new InvalidOperationException(
                "The signing key must be an ECDSA P-256 private key.");
        if (ModuleTrustVerifier.ComputeSignerHash(key).Equals(
                OfficialModuleKeySha256, StringComparison.Ordinal)
            && !string.Equals(
                Environment.GetEnvironmentVariable("GITHUB_ACTIONS"), "true",
                StringComparison.OrdinalIgnoreCase)
            && Environment.GetEnvironmentVariable("RL_RELEASE_SIGNING") != "1")
        {
            throw new InvalidOperationException(
                "Refusing the official module key outside CI; set RL_RELEASE_SIGNING=1 for an "
                + "explicit manual release.");
        }
        var payload = new ModuleSignaturePayload(
            manifest.Id,
            manifest.Version,
            entryDigest,
            manifest.MinHostApi,
            manifest.Permissions ?? [])
        {
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            PackageFormat = manifest.PackageFormat,
            Files = files,
            Declarations = manifest.SignatureDeclarations(),
        };
        var signature = key.SignData(
            payload.CanonicalBytes(),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return manifest with
        {
            Sha256 = entryDigest,
            Signature = Convert.ToBase64String(signature),
            SignatureAlgorithm = ModuleTrustVerifier.SignatureAlgorithm,
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            Files = files,
        };
    }

    private static void WriteManifest(string moduleDirectory, ModuleManifest manifest) =>
        File.WriteAllText(
            Path.Combine(moduleDirectory, "module.json"),
            JsonSerializer.Serialize(manifest, JsonOptions) + "\n",
            new UTF8Encoding(false));

    internal static void CreateArchive(string archive, string modulesRoot, string moduleId)
    {
        var root = Path.Combine(modulesRoot, moduleId);
        var temporary = archive + ".tmp";
        {
            using var file = File.Create(temporary);
            using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
            using var tar = new TarWriter(gzip, TarEntryFormat.Gnu);
            WriteDirectory(tar, moduleId + "/");
            foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                         .OrderBy(path => Relative(root, path), StringComparer.Ordinal))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Package contains a link: {Relative(root, path)}");
                var entry = new GnuTarEntry(
                    TarEntryType.RegularFile,
                    moduleId + "/" + Relative(root, path))
                {
                    ModificationTime = DateTimeOffset.UnixEpoch,
                    Uid = 0,
                    Gid = 0,
                    UserName = string.Empty,
                    GroupName = string.Empty,
                    Mode = ArchiveMode(path),
                };
                using var data = File.OpenRead(path);
                entry.DataStream = data;
                tar.WriteEntry(entry);
            }
        }
        File.Move(temporary, archive, overwrite: true);
    }

    private static UnixFileMode ArchiveMode(string path)
    {
        const UnixFileMode safe = UnixFileMode.UserRead | UnixFileMode.UserWrite
            | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        if (OperatingSystem.IsWindows())
            return UnixFileMode.UserRead | UnixFileMode.UserWrite
                | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        return File.GetUnixFileMode(path) & safe;
    }

    private static void WriteDirectory(TarWriter tar, string name)
    {
        tar.WriteEntry(new GnuTarEntry(TarEntryType.Directory, name)
        {
            ModificationTime = DateTimeOffset.UnixEpoch,
            Uid = 0,
            Gid = 0,
            UserName = string.Empty,
            GroupName = string.Empty,
            Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
        });
    }

    private static string Relative(string root, string path) =>
        Path.GetRelativePath(root, path).Replace('\\', '/');

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static async Task<(int ExitCode, string Output)> RunProcessAsync(
        string file,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        CancellationToken ct)
    {
        var result = await new ToolRunner().RunAsync(
            new ToolRequest(
                file,
                arguments,
                workingDirectory,
                Timeout: TimeSpan.FromMinutes(10),
                OutputLimit: 64 * 1024),
            ct).ConfigureAwait(false);
        var output = result.StandardOutput + result.StandardError;
        if (result.TimedOut)
        {
            return (-1, output + "\nThe tool exceeded its 10 minute deadline and was stopped.\n");
        }
        return (result.ExitCode ?? -1, output);
    }

    private static string Tail(string value) =>
        value.Length <= MaximumPackOutput ? value : value[^MaximumPackOutput..];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };
}

/// <summary>The typed payload of a successful <c>module pack</c>.</summary>
internal sealed record ModulePackView(
    string Project,
    string Module,
    string Version,
    string Package,
    string Sha256,
    long Bytes,
    bool Signed,
    string Abi)
{
    public IReadOnlyList<string> Warnings { get; init; } = [];
}
