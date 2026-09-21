using Re.Eco.Minecraft.Mods;
using Re.Vocab.Core;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Libraries;

namespace Re.Eco.Minecraft;

/// <summary>Where this ecosystem's bytes come from and where they land. Both halves live here
/// because they are one decision: a target is only meaningful next to the address it was fetched
/// from, and the platform reads both as opaque strings.</summary>
internal static class Layout
{
    /// <summary>Mojang's metadata host: the version manifest, each version's own JSON, and the
    /// asset index the version JSON points at.</summary>
    public const string MetaHost = "https://piston-meta.mojang.com/";

    /// <summary>Mojang's payload host: the client jar.</summary>
    public const string DataHost = "https://piston-data.mojang.com/";

    /// <summary>Fabric's own Maven repository: the loader, the intermediary mappings, and the
    /// loader's runtime libraries (ASM, sponge-mixin). A Fabric instance's loader metadata publishes
    /// these as bare Maven coordinates under this host, so a Fabric install reaches it for every jar
    /// the loader links against — and, at metadata-resolution time, for each one's <c>.sha1</c>
    /// sidecar, since the loader metadata itself carries no digest.</summary>
    public const string FabricMavenHost = "https://maven.fabricmc.net/";

    /// <summary>Quilt's own Maven repository: the Quilt loader and its runtime libraries. Quilt is a
    /// Fabric-loader fork that reuses Fabric's <c>net.fabricmc:intermediary</c> mappings (reached
    /// under <see cref="FabricMavenHost"/>), so a Quilt install reaches this host for the loader's
    /// own coordinates and the Fabric host for the shared mappings.</summary>
    public const string QuiltMavenHost = "https://maven.quiltmc.org/";

    /// <summary>Forge's own Maven repository: the Forge loader, its ForgeWrapper-driven installer
    /// toolchain (installer jar, binarypatcher, jarsplitter, ForgeAutoRenamingTool, mcp_config), and
    /// the loader's runtime libraries. A modern Forge instance launches through the ModLauncher tier
    /// and reaches this host for every coordinate the loader metadata publishes here.</summary>
    public const string ForgeMavenHost = "https://maven.minecraftforge.net/";

    /// <summary>NeoForge's own Maven repository: the NeoForge loader and its installer toolchain,
    /// the same ModLauncher-tier shape as Forge under a separate publisher.</summary>
    public const string NeoForgeMavenHost = "https://maven.neoforged.net/";

    /// <summary>PrismLauncher's Maven mirror, which is where the meta-launcher metadata publishes
    /// the ForgeWrapper jar itself — the ModLauncher tier's launch main class, which runs the loader
    /// installer in-process. A Forge or NeoForge install reaches it for that one jar.</summary>
    public const string PrismFilesHost = "https://files.prismlauncher.org/";

    /// <summary>The asset object store host, from ReLib's shared
    /// <see cref="MinecraftAssetStore"/> so the source this launcher consents to is the one the
    /// engine fetches from.</summary>
    public const string AssetHost = MinecraftAssetStore.BaseUrl;

    /// <summary>Modrinth's version metadata API: what versions of a project exist, and each one's
    /// files, digests and dependencies. Read at plan time to resolve a desired mod set.</summary>
    public const string ModrinthApiHost = "https://api.modrinth.com/";

    /// <summary>Modrinth's content delivery host: the exact mod artifact bytes a resolved version
    /// points at, addressed under a digest-derived path.</summary>
    public const string ModrinthCdnHost = "https://cdn.modrinth.com/";

    /// <summary>CurseForge's content delivery host: the mod jar a resolved CurseForge file points
    /// at. The API metadata read is keyed and happens at plan time outside any realm; only this
    /// keyless artifact download crosses the consented fetch boundary.</summary>
    public const string CurseForgeCdnHost = "https://edge.forgecdn.net/";

    /// <summary>CurseForge's alternate content host: the API also returns file download URLs under
    /// this host, so a consented CurseForge install must be allowed to reach it too.</summary>
    public const string CurseForgeMediaHost = "https://mediafilez.forgecdn.net/";

    /// <summary>Mojang's Java runtime manifest: the index of runtime components and, per component,
    /// the per-file manifest whose objects live under the already-declared Mojang meta and payload
    /// hosts. A managed Java install from Mojang reads this first.</summary>
    public const string MojangJavaHost = "https://launchermeta.mojang.com/";

    /// <summary>Adoptium's (Eclipse Temurin) release query API: which Temurin builds exist for a
    /// major version, platform and image type, and each one's package link, checksum and size.</summary>
    public const string AdoptiumApiHost = "https://api.adoptium.net/";

    /// <summary>Adoptium publishes its runtime archives as GitHub release assets under its own
    /// organisation, so a managed Java install from Adoptium reaches the release download here.</summary>
    public const string AdoptiumBinariesHost = "https://github.com/adoptium/";

    /// <summary>Where GitHub serves a release asset after redirecting the download from the release
    /// page. The bounded fetch checks every redirect hop against consent, so the destination the
    /// Adoptium download lands on is declared alongside the release host it starts from.</summary>
    public const string GithubReleaseAssetsHost = "https://objects.githubusercontent.com/";

    /// <summary>Every prefix this ecosystem needs to reach, in the order a surface shows them. The
    /// purposes are written for a person deciding whether to say yes, not for a log.</summary>
    public static IReadOnlyList<SourceDeclaration> Sources { get; } = new[]
    {
        new SourceDeclaration(
            "net", MetaHost,
            "Mojang's version manifests: which versions exist, and what each one is made of"),
        new SourceDeclaration(
            "net", DataHost,
            "the game client jar Mojang publishes for the chosen version"),
        new SourceDeclaration(
            "net", MavenRepositories.LibrariesMinecraftNet,
            "the libraries and native binaries the game links against"),
        new SourceDeclaration(
            "net", FabricMavenHost,
            "the Fabric loader, its mappings and runtime libraries, when an instance uses Fabric"),
        new SourceDeclaration(
            "net", QuiltMavenHost,
            "the Quilt loader and its runtime libraries, when an instance uses Quilt"),
        new SourceDeclaration(
            "net", ForgeMavenHost,
            "the Forge loader, its installer toolchain and runtime libraries, when an instance uses Forge"),
        new SourceDeclaration(
            "net", NeoForgeMavenHost,
            "the NeoForge loader, its installer toolchain and runtime libraries, when an instance uses NeoForge"),
        new SourceDeclaration(
            "net", PrismFilesHost,
            "the ForgeWrapper jar that launches a Forge or NeoForge instance"),
        new SourceDeclaration(
            "net", AssetHost,
            "the game's assets: sounds, languages and textures"),
        new SourceDeclaration(
            "net", ModrinthApiHost,
            "Modrinth's catalog: which mod versions exist and what each one depends on"),
        new SourceDeclaration(
            "net", ModrinthCdnHost,
            "the mod files you chose to install from Modrinth"),
        new SourceDeclaration(
            "net", CurseForgeCdnHost,
            "the mod files you chose to install from CurseForge"),
        new SourceDeclaration(
            "net", CurseForgeMediaHost,
            "CurseForge's alternate host for the mod files you chose to install"),
        new SourceDeclaration(
            "net", MojangJavaHost,
            "Mojang's Java runtime manifest, when an instance installs a managed runtime"),
        new SourceDeclaration(
            "net", AdoptiumApiHost,
            "Adoptium's catalog of Temurin Java builds, when an instance installs a managed runtime"),
        new SourceDeclaration(
            "net", AdoptiumBinariesHost,
            "the Adoptium Java runtime archive published as a GitHub release asset"),
        new SourceDeclaration(
            "net", GithubReleaseAssetsHost,
            "where GitHub serves the Adoptium runtime archive after redirecting the download"),
    };

    /// <summary>Returns <paramref name="url"/> when a declaration covers it, and refuses otherwise.
    /// The platform refuses it too, at the broker, and that refusal is the enforcement; this one is
    /// the earlier and more legible half. Reaching a host nobody consented to is a defect in the
    /// ecosystem, and it should read as one at plan time instead of as a capability denial in the
    /// middle of an apply.</summary>
    public static string Declared(string url)
    {
        foreach (var source in Sources)
            if (url.StartsWith(source.Prefix, StringComparison.Ordinal))
                return url;

        throw new InvalidOperationException(
            $"'{url}' is outside every source this ecosystem declared, so no consent could cover "
            + "it; the declaration is the promise, and a plan may not quietly widen it");
    }

    /// <summary>Turns a Maven coordinate into the relative path its artifact lands at.
    ///
    /// <para>This is deliberately the same algorithm ReLib's launch path uses to build a classpath
    /// entry, which it keeps internal. The two must agree exactly: this half decides where a file
    /// is written and that half decides where the JVM looks for it, so a divergence produces a
    /// complete install the game cannot start. Copied rather than guessed, and it changes only
    /// together with ReLib's copy.</para></summary>
    /// <param name="coordinate"><c>group:artifact:version[:classifier][@extension]</c>.</param>
    public static string MavenToRelativePath(string coordinate)
    {
        // An explicit extension rides on the last component ("...:1.20.1-2023@zip"); jar by
        // default.
        var extension = "jar";
        var at = coordinate.IndexOf('@', StringComparison.Ordinal);
        if (at >= 0)
        {
            extension = coordinate[(at + 1)..];
            coordinate = coordinate[..at];
        }

        var parts = coordinate.Split(':');
        if (parts.Length < 3)
            throw new InvalidOperationException(
                $"'{coordinate}' is not a Maven coordinate, so there is no path to write it to");

        var group = parts[0].Replace('.', '/');
        var artifact = parts[1];
        var version = parts[2];
        var classifier = parts.Length >= 4 ? $"-{parts[3]}" : string.Empty;
        return $"{group}/{artifact}/{version}/{artifact}-{version}{classifier}.{extension}";
    }

    /// <summary>Picks the native classifier for the platform this plan is being made on, or null
    /// when a library publishes none for it.
    ///
    /// <para>The resolution — variant before family, <c>${arch}</c> bitness fill — is ReLib's own,
    /// exposed on <see cref="NativeLibrarySpec.ResolveClassifier(string)"/> so the file this launcher
    /// fetches and the file the engine points the JVM at are chosen by one decision, not two copies
    /// that can drift.</para></summary>
    /// <param name="natives">OS name to classifier, as the manifest published it.</param>
    /// <param name="osName">The platform to resolve for, in the engine's own OS naming.</param>
    public static string? NativeClassifier(
        IReadOnlyDictionary<string, string>? natives, string osName) =>
        natives is null || natives.Count == 0
            ? null
            : new NativeLibrarySpec { Natives = natives }.ResolveClassifier(osName);

    /// <summary>Appends a classifier to a coordinate, the way a native artifact is named.</summary>
    public static string WithClassifier(string coordinate, string classifier)
    {
        var parts = coordinate.Split(':');
        return parts.Length >= 3
            ? $"{parts[0]}:{parts[1]}:{parts[2]}:{classifier}"
            : $"{coordinate}:{classifier}";
    }

    // Targets are joined with '/' and never with Path.Combine: a target is an opaque address the
    // realm resolves inside its own root, not a path on this machine. Path.Combine would bake in a
    // separator, and a plan made on one platform would then name different things on another.

    /// <summary>Turns a durable realm-relative target into the address the realm resolves:
    /// everything durable is stored relative, so a recipe stays portable across machines and realms,
    /// and every subject-rooted address is built here rather than persisted.</summary>
    public static string Target(string subject, string relative) => $"{subject}/{relative}";

    /// <summary>The directory one complete mod generation occupies. The launch points the loader
    /// here and the install wrote every jar inside it, so the relative spelling lives with the
    /// generation that owns it and this only roots it at the instance.</summary>
    public static string ModGeneration(string subject, string generation) =>
        Target(subject, Mods.ModGeneration.Directory(generation));

    /// <summary>The client jar, at the path ReLib's own default paths put it.</summary>
    public static string ClientJar(string subject, string version) => $"{subject}/{version}.jar";

    /// <summary>A library or native artifact, under the libraries directory.</summary>
    public static string Library(string subject, string coordinate) =>
        $"{subject}/libraries/{MavenToRelativePath(coordinate)}";

    /// <summary>The asset index JSON, which the game reads to find its own assets.</summary>
    public static string AssetIndex(string subject, string id) =>
        $"{subject}/assets/indexes/{id}.json";

    /// <summary>One asset object, addressed by its digest rather than by its name.</summary>
    public static string AssetObject(string subject, string hash) =>
        $"{subject}/assets/objects/{hash[..2]}/{hash}";

    /// <summary>Where an asset object is published.</summary>
    public static string AssetObjectUrl(string hash) => MinecraftAssetStore.ObjectUrl(hash);
}
