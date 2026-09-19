using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Libraries;
using ReLib.Meta.Abstractions.Profiles;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Acceptance.Tests;

/// <summary>One vanilla version, published the way Mojang publishes one, with every digest computed
/// from the bytes actually served under it.
///
/// <para>This is the difference between this fixture and <c>Re.Eco.Minecraft.Tests/Fixtures.cs</c>,
/// and it is the whole reason this file exists. That one invents digests, because it proves the
/// ecosystem <em>plans</em> the right steps and never lets a byte reach a realm. Here the bytes do
/// reach a realm: they are staged, verified against the publisher's promise, admitted to the content
/// store, materialized, and one of them is opened as an archive. A made-up digest would fail every
/// one of those, so the fixture has to be self-consistent - the promise is the SHA-1 of the served
/// body, and the asset objects are named by their own.</para></summary>
internal static class Vanilla
{
    /// <summary>The pinned version of <c>docs/mvp.md</c>: the subject id, the granted area, and the
    /// name of the client jar.</summary>
    public const string Version = "1.20.1";

    /// <summary>The asset index id. Anything but "legacy" and "pre-1.6" selects the hashed
    /// layout.</summary>
    public const string AssetIndexId = "5";

    /// <summary>The class the assembled command line has to name; the seam between ReLib's
    /// assembly and the process the kernel starts.</summary>
    public const string MainClass = "net.minecraft.client.main.Main";

    /// <summary>The client jar's bytes. Nothing opens them - to the platform a client jar is
    /// content named by a digest - so what they say only has to be stable.</summary>
    public static readonly byte[] ClientJar = Encoding.UTF8.GetBytes(
        "ReLauncherEx acceptance fixture: the vanilla client jar of " + Version);

    /// <summary>An ordinary library's bytes.</summary>
    public static readonly byte[] PlainJar = Encoding.UTF8.GetBytes(
        "ReLauncherEx acceptance fixture: com.example:plain:1.0");

    /// <summary>The main artifact of the library that also publishes natives.</summary>
    public static readonly byte[] LwjglJar = Encoding.UTF8.GetBytes(
        "ReLauncherEx acceptance fixture: org.lwjgl:lwjgl:3.3.1");

    /// <summary>Two asset objects, the second shared by two names in the index below.</summary>
    public static readonly byte[] AssetSound = Encoding.UTF8.GetBytes("ambient.ogg");

    public static readonly byte[] AssetLanguage = Encoding.UTF8.GetBytes("{\"key\":\"value\"}");

    /// <summary>Each object's SHA-1, which is also its name, its address and its promise: the one
    /// place in this plan where content addressing is the publisher's idea and not the
    /// platform's.</summary>
    public static readonly string SoundHash = Sha1(AssetSound);

    public static readonly string LanguageHash = Sha1(AssetLanguage);

    /// <summary>The asset index body. Two names for one object is the normal case and is what makes
    /// the plan name a target once rather than twice.</summary>
    public static readonly byte[] AssetIndex = Encoding.UTF8.GetBytes(
        "{\"objects\":{"
        + "\"minecraft/lang/en_us.json\":{\"hash\":\"" + LanguageHash + "\",\"size\":"
        + AssetLanguage.Length + "},"
        + "\"minecraft/sounds/ambient.ogg\":{\"hash\":\"" + SoundHash + "\",\"size\":"
        + AssetSound.Length + "},"
        + "\"minecraft/sounds/ambient.copy.ogg\":{\"hash\":\"" + SoundHash + "\",\"size\":"
        + AssetSound.Length + "}"
        + "}}");

    /// <summary>Which classifier this platform's natives are published under. The MVP ships Linux
    /// x86-64, but all three are published so the fixture answers the same question wherever the
    /// suite runs.</summary>
    public static readonly string NativeClassifier = Platform.OsFamily(Platform.OsName) switch
    {
        "windows" => "natives-windows",
        "osx" => "natives-macos",
        "linux" => "natives-linux",
        var other => throw new InvalidOperationException(
            $"the fixture publishes no native for the '{other}' family"),
    };

    /// <summary>The file the projection is expected to extract on this platform.</summary>
    public static readonly string NativeFile = Platform.OsFamily(Platform.OsName) switch
    {
        "windows" => "lwjgl.dll",
        "osx" => "liblwjgl.dylib",
        _ => "liblwjgl.so",
    };

    /// <summary>A real zip container, because the archive projection opens this one. It carries a
    /// manifest that must not be extracted and a native that must be, so "the selection rule ran"
    /// and "everything was copied" are distinguishable outcomes.</summary>
    public static readonly byte[] NativeArchive = Zip(
        ("META-INF/MANIFEST.MF", "Manifest-Version: 1.0\n"),
        (NativeFile, "ELF is not checked here; the platform copies bytes it does not parse\n"));

    /// <summary>The extracted native's own bytes, to assert the projection published content rather
    /// than an empty file.</summary>
    public static readonly byte[] NativeContent = Encoding.UTF8.GetBytes(
        "ELF is not checked here; the platform copies bytes it does not parse\n");

    /// <summary>Where each artifact is published, under the prefixes the ecosystem declares. A url
    /// outside them is refused while it is still a plan, so the fixture cannot invent a host.</summary>
    public static readonly string ClientUrl =
        "https://piston-data.mojang.com/v1/objects/" + Sha1(ClientJar) + "/client.jar";

    public static readonly string AssetIndexUrl =
        "https://piston-meta.mojang.com/v1/packages/" + Sha1(AssetIndex) + "/" + AssetIndexId
        + ".json";

    public static readonly string PlainUrl =
        "https://libraries.minecraft.net/com/example/plain/1.0/plain-1.0.jar";

    public static readonly string LwjglUrl =
        "https://libraries.minecraft.net/org/lwjgl/lwjgl/3.3.1/lwjgl-3.3.1.jar";

    public static readonly string NativeUrl =
        "https://libraries.minecraft.net/org/lwjgl/lwjgl/3.3.1/lwjgl-3.3.1-" + NativeClassifier
        + ".jar";

    /// <summary>Where each artifact lands, as the realm addresses it. Written out rather than
    /// derived from <c>Layout</c>: the ecosystem's layout is under test, and a test that computed
    /// its expectations the same way the code does would agree with any change to it.</summary>
    public static readonly string ClientTarget = $"{Version}/{Version}.jar";

    public static readonly string PlainTarget =
        $"{Version}/libraries/com/example/plain/1.0/plain-1.0.jar";

    public static readonly string LwjglTarget =
        $"{Version}/libraries/org/lwjgl/lwjgl/3.3.1/lwjgl-3.3.1.jar";

    public static readonly string NativeTarget =
        $"{Version}/libraries/org/lwjgl/lwjgl/3.3.1/lwjgl-3.3.1-{NativeClassifier}.jar";

    public static readonly string AssetIndexTarget =
        $"{Version}/assets/indexes/{AssetIndexId}.json";

    public static readonly string SoundTarget =
        $"{Version}/assets/objects/{SoundHash[..2]}/{SoundHash}";

    public static readonly string LanguageTarget =
        $"{Version}/assets/objects/{LanguageHash[..2]}/{LanguageHash}";

    /// <summary>Every fetched target this version plans, in no particular order.</summary>
    public static IReadOnlyList<string> Targets =>
    [
        ClientTarget, PlainTarget, LwjglTarget, NativeTarget, AssetIndexTarget, SoundTarget,
        LanguageTarget,
    ];

    /// <summary>A transport already serving every byte this version publishes.</summary>
    public static CannedHttp Transport() => new CannedHttp()
        .Serve(ClientUrl, ClientJar)
        .Serve(PlainUrl, PlainJar)
        .Serve(LwjglUrl, LwjglJar)
        .Serve(NativeUrl, NativeArchive)
        .Serve(AssetIndexUrl, AssetIndex)
        .Serve("https://resources.download.minecraft.net/" + SoundHash[..2] + "/" + SoundHash,
            AssetSound)
        .Serve("https://resources.download.minecraft.net/" + LanguageHash[..2] + "/" + LanguageHash,
            AssetLanguage);

    /// <summary>This version as the metadata engine merges it.</summary>
    public static MetaComponent Component() => new()
    {
        Uid = WellKnownUids.Minecraft,
        Version = Version,
        Kind = ComponentKind.Game,
        Name = "Minecraft",
        Order = -2,
        MainJarUrl = ClientUrl,
        MainJarSha1 = Sha1(ClientJar),
        MainJarSize = ClientJar.Length,

        // 1.20.1 is the first pinned version that requires 17: the old Java 8 assumption is exactly
        // the trap the launch slice has to close, and a fixture that asked for 8 could not prove it.
        JavaRequirement = new JavaRequirement
        {
            MajorVersions = [17],
            ComponentName = "java-runtime-gamma",
        },
        AssetIndex = new AssetEntry
        {
            Id = AssetIndexId,
            Sha1 = Sha1(AssetIndex),
            Url = AssetIndexUrl,
            Size = AssetIndex.Length,
            TotalSize = AssetSound.Length + AssetLanguage.Length,
        },
        Fragment = new LaunchFragment
        {
            MainClass = MainClass,
            Tier = LaunchTier.Vanilla,
            GameArguments =
            [
                RuledArgument.FromValues("--username", "${auth_player_name}"),
                RuledArgument.FromValues("--uuid", "${auth_uuid}"),
                RuledArgument.FromValues("--accessToken", "${auth_access_token}"),
                RuledArgument.FromValues("--userType", "${user_type}"),
                RuledArgument.FromValues("--gameDir", "${game_directory}"),
                RuledArgument.FromValues("--assetsDir", "${assets_root}"),
                RuledArgument.FromValues("--assetIndex", "${assets_index_name}"),
            ],
            Libraries =
            [
                new LibraryEntry
                {
                    Name = "com.example:plain:1.0",
                    Url = PlainUrl,
                    Sha1 = Sha1(PlainJar),
                    Size = PlainJar.Length,
                },
                new LibraryEntry
                {
                    // One coordinate, two artifacts: the jar on the classpath and the native beside
                    // it, which is what the projection reads.
                    Name = "org.lwjgl:lwjgl:3.3.1",
                    Url = LwjglUrl,
                    Sha1 = Sha1(LwjglJar),
                    Size = LwjglJar.Length,
                    Natives = new NativeLibrarySpec
                    {
                        Natives = new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["windows"] = "natives-windows",
                            ["osx"] = "natives-macos",
                            ["linux"] = "natives-linux",
                        },
                    },
                    Classifiers = new Dictionary<string, ClassifierEntry>(StringComparer.Ordinal)
                    {
                        [NativeClassifier] = new()
                        {
                            Url = NativeUrl,
                            Sha1 = Sha1(NativeArchive),
                            Size = NativeArchive.Length,
                        },
                    },
                },
            ],
        },
    };

    /// <summary>Lowercase hex SHA-1, the currency Mojang publishes in.</summary>
    public static string Sha1(byte[] bytes) => Convert.ToHexStringLower(SHA1.HashData(bytes));

    private static byte[] Zip(params (string Name, string Body)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, body) in entries)
            {
                using var writer = new StreamWriter(
                    archive.CreateEntry(name, CompressionLevel.NoCompression).Open(),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(body);
            }
        }

        return buffer.ToArray();
    }
}

/// <summary>Fabric Loader, published the way the loader's own Maven publishes it: one library on a
/// host this ecosystem already declares, and a main class that replaces the game's own. An instance
/// can only read a mods directory through a loader, so every mods journey in this suite runs over
/// this component rather than over the vanilla one.</summary>
internal static class Fabric
{
    public const string LoaderVersion = "0.15.11";

    /// <summary>The class the assembled command line has to name once a loader is pinned: the seam
    /// that proves the loader fragment merged rather than the game's own.</summary>
    public const string MainClass = "net.fabricmc.loader.impl.launch.knot.KnotClient";

    public static readonly byte[] LoaderJar = Encoding.UTF8.GetBytes(
        "ReLauncherEx acceptance fixture: net.fabricmc:fabric-loader:" + LoaderVersion);

    public static readonly string LoaderUrl =
        "https://libraries.minecraft.net/net/fabricmc/fabric-loader/" + LoaderVersion
        + "/fabric-loader-" + LoaderVersion + ".jar";

    /// <summary>Where the loader jar lands under an instance root, written out rather than derived
    /// from the ecosystem's own layout.</summary>
    public static string LoaderTarget(string root) =>
        $"{root}/libraries/net/fabricmc/fabric-loader/{LoaderVersion}"
        + $"/fabric-loader-{LoaderVersion}.jar";

    /// <summary>This loader as the metadata engine merges it.</summary>
    public static MetaComponent Component() => new()
    {
        Uid = WellKnownUids.Fabric,
        Version = LoaderVersion,
        Kind = ComponentKind.Loader,
        Name = "Fabric Loader",
        Order = 10,
        Fragment = new LaunchFragment
        {
            MainClass = MainClass,
            Tier = LaunchTier.Vanilla,
            Libraries =
            [
                new LibraryEntry
                {
                    Name = $"net.fabricmc:fabric-loader:{LoaderVersion}",
                    Url = LoaderUrl,
                    Sha1 = Vanilla.Sha1(LoaderJar),
                    Size = LoaderJar.Length,
                },
            ],
        },
    };
}

/// <summary>One Modrinth mod, published the way Modrinth publishes one: a version document naming
/// the exact file, its byte size and its digest, and the CDN bytes that document promises. The
/// digest is computed from those very bytes, because a made-up one would be refused long before it
/// reached a realm and the journey would prove nothing.</summary>
internal static class Sodium
{
    public const string ProjectId = "sodium";
    public const string FileName = "sodium-fabric-0.5.8.jar";
    public const string FileVersionId = "AAANobbMI";

    public static readonly byte[] Jar = Encoding.UTF8.GetBytes(
        "ReLauncherEx acceptance fixture: modrinth:" + ProjectId);

    public static readonly string Sha512 = Convert.ToHexStringLower(SHA512.HashData(Jar));

    public static readonly string Url =
        "https://cdn.modrinth.com/data/" + FileVersionId + "/versions/" + FileVersionId + "/"
        + FileName;

    /// <summary>The version document the metadata provider reads: the one file a person gets when
    /// they ask for this project on this game version and this loader.</summary>
    public static readonly string VersionsUrl =
        "https://api.modrinth.com/v2/project/" + ProjectId + "/version";

    public static readonly byte[] Versions = Encoding.UTF8.GetBytes(
        "[{\"id\":\"" + FileVersionId + "\","
        + "\"project_id\":\"" + ProjectId + "\","
        + "\"version_number\":\"0.5.8\","
        + "\"date_published\":\"2026-01-01T00:00:00Z\","
        + "\"game_versions\":[\"" + Vanilla.Version + "\"],"
        + "\"loaders\":[\"fabric\"],"
        + "\"dependencies\":[],"
        + "\"files\":[{\"url\":\"" + Url + "\","
        + "\"filename\":\"" + FileName + "\","
        + "\"primary\":true,"
        + "\"size\":" + Jar.Length + ","
        + "\"hashes\":{\"sha512\":\"" + Sha512 + "\"}}]}]");

    // A newer release of the same project: a later publish date, so the planner ranks it above the
    // one an add resolved, which is exactly what an update has to follow.
    public const string NewerFileName = "sodium-fabric-0.5.9.jar";
    public const string NewerFileVersionId = "BBBnewer99";

    public static readonly byte[] NewerJar = Encoding.UTF8.GetBytes(
        "ReLauncherEx acceptance fixture: modrinth:" + ProjectId + "@0.5.9");

    public static readonly string NewerSha512 = Convert.ToHexStringLower(SHA512.HashData(NewerJar));

    public static readonly string NewerUrl =
        "https://cdn.modrinth.com/data/" + NewerFileVersionId + "/versions/" + NewerFileVersionId + "/"
        + NewerFileName;

    /// <summary>The version list once the newer release exists: both versions, so ranking by publish
    /// date is what picks the update rather than the list order.</summary>
    public static readonly byte[] VersionsWithUpdate = Encoding.UTF8.GetBytes(
        "[{\"id\":\"" + FileVersionId + "\","
        + "\"project_id\":\"" + ProjectId + "\","
        + "\"version_number\":\"0.5.8\","
        + "\"date_published\":\"2026-01-01T00:00:00Z\","
        + "\"game_versions\":[\"" + Vanilla.Version + "\"],"
        + "\"loaders\":[\"fabric\"],"
        + "\"dependencies\":[],"
        + "\"files\":[{\"url\":\"" + Url + "\","
        + "\"filename\":\"" + FileName + "\","
        + "\"primary\":true,"
        + "\"size\":" + Jar.Length + ","
        + "\"hashes\":{\"sha512\":\"" + Sha512 + "\"}}]},"
        + "{\"id\":\"" + NewerFileVersionId + "\","
        + "\"project_id\":\"" + ProjectId + "\","
        + "\"version_number\":\"0.5.9\","
        + "\"date_published\":\"2026-06-01T00:00:00Z\","
        + "\"game_versions\":[\"" + Vanilla.Version + "\"],"
        + "\"loaders\":[\"fabric\"],"
        + "\"dependencies\":[],"
        + "\"files\":[{\"url\":\"" + NewerUrl + "\","
        + "\"filename\":\"" + NewerFileName + "\","
        + "\"primary\":true,"
        + "\"size\":" + NewerJar.Length + ","
        + "\"hashes\":{\"sha512\":\"" + NewerSha512 + "\"}}]}]");
}

/// <summary>A transport that answers from a table and records every address it was asked for. An
/// address nobody put in the table answers 404 rather than throwing, because that is what a wrong
/// url does in the world.</summary>
internal sealed class CannedHttp : HttpMessageHandler
{
    private readonly Dictionary<string, byte[]> _canned = new(StringComparer.Ordinal);

    /// <summary>Every address asked for, in order.</summary>
    public List<string> Requested { get; } = [];

    /// <summary>Serves <paramref name="bytes"/> at <paramref name="url"/>.</summary>
    public CannedHttp Serve(string url, byte[] bytes)
    {
        _canned[url] = bytes;
        return this;
    }

    /// <summary>Replaces one response body while leaving metadata unchanged.</summary>
    public CannedHttp Replace(string url, byte[] bytes) => Serve(url, bytes);

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        lock (Requested)
            Requested.Add(url);

        return Task.FromResult(_canned.TryGetValue(url, out var bytes)
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes),
            }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

/// <summary>A metadata source that reads nothing: it answers for one component and, exactly as
/// Mojang's own source does, answers null for a uid it does not speak for.</summary>
internal sealed class FixedSource(params MetaComponent[] components) : IMetaSource
{
    public Task<IReadOnlyList<MetaComponentRef>> GetIndexAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<MetaComponentRef>>(
            [.. components.Select(component =>
                new MetaComponentRef { Uid = component.Uid, Version = component.Version })]);

    public Task<MetaComponent?> GetComponentAsync(
        string uid, string version, CancellationToken ct = default) =>
        Task.FromResult(components.FirstOrDefault(component =>
            string.Equals(uid, component.Uid, StringComparison.Ordinal)
            && string.Equals(version, component.Version, StringComparison.Ordinal)));
}
