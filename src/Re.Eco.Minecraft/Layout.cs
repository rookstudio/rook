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

    /// <summary>The asset object store, addressed by the first two hex digits of an object's
    /// SHA-1. ReLib knows the same constant but keeps it internal, so this is a second
    /// copy.</summary>
    public const string AssetHost = "https://resources.download.minecraft.net/";

    /// <summary>Modrinth's version metadata API: what versions of a project exist, and each one's
    /// files, digests and dependencies. Read at plan time to resolve a desired mod set.</summary>
    public const string ModrinthApiHost = "https://api.modrinth.com/";

    /// <summary>Modrinth's content delivery host: the exact mod artifact bytes a resolved version
    /// points at, addressed under a digest-derived path.</summary>
    public const string ModrinthCdnHost = "https://cdn.modrinth.com/";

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
            "net", AssetHost,
            "the game's assets: sounds, languages and textures"),
        new SourceDeclaration(
            "net", ModrinthApiHost,
            "Modrinth's catalog: which mod versions exist and what each one depends on"),
        new SourceDeclaration(
            "net", ModrinthCdnHost,
            "the mod files you chose to install from Modrinth"),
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
    /// <para>The architecture-qualified name is tried before the bare family because metadata uses
    /// both: LWJGL's ARM builds key on <c>linux-arm64</c> alone, while everything published before
    /// those ports keys on the family. This is the second copy of ReLib's internal resolution, kept
    /// for the same reason as the path algorithm below - it decides which file is fetched, and the
    /// engine's copy decides which file the JVM is pointed at.</para></summary>
    /// <param name="natives">OS name to classifier, as the manifest published it.</param>
    /// <param name="osName">The platform to resolve for, in the engine's own OS naming.</param>
    public static string? NativeClassifier(
        IReadOnlyDictionary<string, string>? natives, string osName)
    {
        if (natives is null || natives.Count == 0)
            return null;

        if (!natives.TryGetValue(osName, out var classifier))
        {
            var family = Platform.OsFamily(osName);
            if (string.Equals(family, osName, StringComparison.Ordinal)
                || !natives.TryGetValue(family, out classifier))
                return null;
        }

        // "natives-windows-${arch}" is bitness, not architecture: 64 and 32 are the only values
        // Mojang ever published there.
        return classifier?.Replace(
            "${arch}", Environment.Is64BitOperatingSystem ? "64" : "32", StringComparison.Ordinal);
    }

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
    public static string AssetObjectUrl(string hash) => $"{AssetHost}{hash[..2]}/{hash}";
}
