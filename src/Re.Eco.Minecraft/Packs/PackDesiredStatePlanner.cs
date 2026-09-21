using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Re.Eco.Minecraft.Packs;

internal static class PackDesiredStatePlanner
{
    private static readonly string[] UserOwnedPrefixes =
        ["saves/", "config/", "screenshots/", "resourcepacks/"];

    // The pack formats an import understands. Each resolves to the same InspectedPack shape a plan
    // consumes; export still writes mrpack only, which is why an export validates the format it
    // writes rather than reading this set.
    private static readonly IReadOnlySet<string> KnownFormats =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "mrpack", "prism", "curseforge" };
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static PendingPackRevision PlanImport(
        InspectedPack pack,
        MinecraftPackDesiredState? current = null,
        PackImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pack);
        options ??= new PackImportOptions();
        ValidateIdentity(pack);
        if (pack.Conflicts.Count != 0)
            throw new PackResolutionException("The inspected pack reports unresolved conflicts.");

        var roots = pack.ComponentRoots
            .Select(root => new PackComponentRoot(
                Required(root.Uid, "component uid"),
                Required(root.Version, "component version")))
            .Distinct()
            .OrderBy(root => root.Uid, StringComparer.Ordinal)
            .ThenBy(root => root.Version, StringComparer.Ordinal)
            .ToArray();
        if (roots.Length == 0)
            throw new PackResolutionException("A pack must declare at least one component root.");

        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var downloads = pack.Downloads.Select(download =>
        {
            var target = Confined(download.Target);
            Claim(targets, target);
            var mirrors = ValidateMirrors(download.Mirrors);
            return new PlannedPackDownload(
                target,
                mirrors,
                Promise(download.Hashes),
                Positive(download.ExactSize));
        }).OrderBy(download => download.Target, StringComparer.Ordinal).ToArray();

        var overrides = pack.Overrides.Select(item =>
        {
            var archiveEntry = Confined(item.ArchiveEntry);
            var target = Confined(item.Target);
            Claim(targets, target);
            var custody = Custody(target);
            if (custody == PackOverrideCustody.UserOwned && !options.AllowUserOwnedOverrides)
                throw new PackResolutionException(
                    $"Override '{target}' enters user-owned storage without explicit consent.");
            if (item.ExistingTarget && !options.ReplaceExisting)
                throw new PackResolutionException(
                    $"Override '{target}' already exists and requires explicit replacement consent.");
            return new PlannedPackOverride(
                archiveEntry,
                target,
                Promise(item.Hashes),
                Positive(item.ExactSize),
                custody,
                item.ExistingTarget);
        }).OrderBy(item => item.Target, StringComparer.Ordinal).ToArray();

        var canonical = new CanonicalPack(pack.Format, pack.Name, pack.Version, pack.ProjectId,
            roots, downloads, overrides);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(canonical, Json);
        var generation = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var provenance = new PackProvenance(
            pack.Format,
            pack.ProjectId,
            pack.Version,
            "sha256:" + generation,
            pack.Name);
        var recipe = new PackGenerationRecipe(generation, roots, downloads, overrides);
        return new PendingPackRevision(
            new MinecraftPackDesiredState
            {
                Revision = checked((current?.Revision ?? 0) + 1),
                ActiveGeneration = current?.ActiveGeneration,
                Provenance = provenance,
                Pending = recipe,
                Active = current?.Active,
            },
            recipe);
    }

    /// <summary>Writes the active generation as a real <c>.mrpack</c>: one deterministic archive
    /// whose index declares the same paths, mirrors, digests and exact sizes the generation was
    /// fetched under, so the file is both what the format means and something this launcher can
    /// inspect and import again.
    ///
    /// <para>Determinism is a property of the exported bytes, not of the moment of export: a pack is
    /// a file somebody shares, so the same desired state has to produce the same archive on any
    /// machine at any time. Every entry therefore carries a fixed timestamp and the entries are
    /// written in the recipe's own order, which the planner already fixed by sorting.</para>
    ///
    /// <para>Nothing about this machine, this account or this instance's history reaches the
    /// archive: only the pack's published identity and its declared files. An absolute path, a
    /// journal reference or an account identifier is not something a shared file may carry.</para>
    ///
    /// <para>A generation carrying overrides exports them as real <c>overrides/</c> entries, their
    /// bytes read back through <paramref name="openOverride"/> — the resolver the caller backs with
    /// the content store, where every override's bytes were admitted under its own digest at import.
    /// Determinism holds: an override's bytes are a pure function of the digest the recipe already
    /// fixed, and the entries are written in the recipe's sorted order under the earliest timestamp a
    /// ZIP expresses. With no resolver, a generation carrying overrides is refused rather than
    /// exported without the files it is named after — a silent drop dressed up as a success.</para></summary>
    /// <param name="recipe">The active generation to export.</param>
    /// <param name="provenance">The pack's published identity, written into the index.</param>
    /// <param name="openOverride">Opens a readable stream of one override's bytes, addressed by the
    /// digest the recipe fixed. Required only when the generation carries overrides; the returned
    /// stream is disposed by this method.</param>
    public static byte[] Export(
        PackGenerationRecipe recipe,
        PackProvenance provenance,
        Func<PlannedPackOverride, Stream>? openOverride = null)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(provenance);
        if (recipe.Overrides.Count != 0 && openOverride is null)
            throw new PackResolutionException(
                $"The generation carries {recipe.Overrides.Count} override file(s); their bytes live "
                + "in the archive the pack was imported from rather than in this instance, so an "
                + "export would silently drop them. Refusing rather than writing an incomplete pack.");

        var index = JsonSerializer.SerializeToUtf8Bytes(
            new ExportedPack(
                1,
                "minecraft",
                provenance.Version,
                // A pack published a name; a slug is this launcher's invention, so it is only the
                // fallback for state written before the name was recorded.
                provenance.Name ?? provenance.ProjectId,
                [.. recipe.Downloads.Select(File)],
                Dependencies(recipe.ComponentRoots)),
            Json);

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(IndexEntry, CompressionLevel.Optimal);
            entry.LastWriteTime = Epoch;
            using (var stream = entry.Open())
                stream.Write(index);

            // The recipe already sorted the overrides by target, so the archive's entry order is a
            // function of the desired state. Each is written under the canonical overrides/ root the
            // inspector strips back to the same target on the next import.
            foreach (var item in recipe.Overrides)
            {
                var overrideEntry = archive.CreateEntry(OverrideRoot + item.Target, CompressionLevel.Optimal);
                overrideEntry.LastWriteTime = Epoch;
                using var source = openOverride!(item);
                using var target = overrideEntry.Open();
                source.CopyTo(target);
            }
        }
        return buffer.ToArray();
    }

    /// <summary>The fixed timestamp every exported entry carries: the earliest a ZIP can express, so
    /// the archive is a function of its content alone.</summary>
    private static readonly DateTimeOffset Epoch = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private const string IndexEntry = "modrinth.index.json";

    /// <summary>The canonical override root an export writes under; the inspector strips exactly this
    /// prefix back to the confined target, so a round trip lands on the same path.</summary>
    private const string OverrideRoot = "overrides/";

    private static ExportedFile File(PlannedPackDownload download)
    {
        var separator = download.Promise.IndexOf(':', StringComparison.Ordinal);
        if (separator <= 0)
            throw new PackResolutionException(
                $"Pack download '{download.Target}' has no algorithm-prefixed promise to publish.");
        return new ExportedFile(
            download.Target,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [download.Promise[..separator]] = download.Promise[(separator + 1)..],
            },
            [.. download.Mirrors.Select(mirror => mirror.AbsoluteUri)],
            download.ExactSize);
    }

    /// <summary>Turns the generation's component roots back into the dependency keys an mrpack
    /// declares, so an export is read back as the same roots. A root with no key would export an
    /// archive whose own reader reports it as unknown, which is a pack nobody can import.</summary>
    private static IReadOnlyDictionary<string, string> Dependencies(
        IReadOnlyList<PackComponentRoot> roots)
    {
        var dependencies = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var root in roots)
            dependencies[MrpackArchive.DependencyKey(root.Uid)
                ?? throw new PackResolutionException(
                    $"Component '{root.Uid}' has no mrpack dependency key, so the exported pack "
                    + "would not declare the root it was built from.")] = root.Version;
        return dependencies;
    }

    private static void ValidateIdentity(InspectedPack pack)
    {
        _ = Required(pack.Format, "format");
        _ = Required(pack.Name, "name");
        _ = Required(pack.Version, "version");
        _ = Required(pack.ProjectId, "project id");
        if (!KnownFormats.Contains(pack.Format))
            throw new PackResolutionException(
                $"Pack format '{pack.Format}' is not supported. Supported: "
                + string.Join(", ", KnownFormats) + ".");
    }

    private static IReadOnlyList<Uri> ValidateMirrors(IReadOnlyList<Uri> mirrors)
    {
        if (mirrors.Count == 0)
            throw new PackResolutionException("A download must have at least one mirror.");
        foreach (var mirror in mirrors)
        {
            if (!mirror.IsAbsoluteUri || mirror.Scheme != Uri.UriSchemeHttps
                || !string.IsNullOrEmpty(mirror.UserInfo))
                throw new PackResolutionException("Pack downloads require credential-free HTTPS URLs.");
        }
        return mirrors.Select(mirror => new Uri(mirror.AbsoluteUri)).ToArray();
    }

    private static long Positive(long size) => size > 0
        ? size
        : throw new PackResolutionException("Pack files require an exact positive size.");

    private static string Promise(IReadOnlyDictionary<string, string> hashes)
    {
        foreach (var algorithm in new[] { "sha512", "sha256", "sha1" })
        {
            if (hashes.TryGetValue(algorithm, out var value) && ValidHex(value, algorithm))
                return algorithm + ":" + value.ToLowerInvariant();
        }
        throw new PackResolutionException("Pack files require a supported publisher hash.");
    }

    private static bool ValidHex(string value, string algorithm)
    {
        var expected = algorithm switch { "sha1" => 40, "sha256" => 64, _ => 128 };
        return value.Length == expected && value.All(Uri.IsHexDigit);
    }

    private static string Confined(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path)
            || path.Contains('\\') || path.Split('/').Any(segment =>
                segment.Length == 0 || segment is "." or ".."))
            throw new PackResolutionException($"Pack path '{path}' is not confined.");
        return path;
    }

    private static void Claim(HashSet<string> targets, string target)
    {
        if (!targets.Add(target))
            throw new PackResolutionException($"Pack target collision '{target}'.");
    }

    /// <summary>Whose file an override target is: a person's own storage, which a pack may not
    /// enter without separate consent, or the publisher's, which a pack owns by definition. The
    /// planner and any surface explaining a refusal must agree, so the decision is made once,
    /// here.</summary>
    internal static PackOverrideCustody Custody(string target) =>
        UserOwnedPrefixes.Any(prefix => target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            ? PackOverrideCustody.UserOwned
            : PackOverrideCustody.PublisherOwned;

    private static string Required(string value, string field) =>
        !string.IsNullOrWhiteSpace(value) && !Path.IsPathRooted(value)
            ? value
            : throw new PackResolutionException($"Pack {field} is missing or invalid.");

    private sealed record CanonicalPack(
        string Format,
        string Name,
        string Version,
        string ProjectId,
        IReadOnlyList<PackComponentRoot> ComponentRoots,
        IReadOnlyList<PlannedPackDownload> Downloads,
        IReadOnlyList<PlannedPackOverride> Overrides);

    /// <summary>The mrpack index an export writes, in the shape the format defines and this
    /// launcher's own inspector reads.</summary>
    private sealed record ExportedPack(
        int FormatVersion,
        string Game,
        string VersionId,
        string Name,
        IReadOnlyList<ExportedFile> Files,
        IReadOnlyDictionary<string, string> Dependencies);

    private sealed record ExportedFile(
        string Path,
        IReadOnlyDictionary<string, string> Hashes,
        IReadOnlyList<string> Downloads,
        long FileSize);
}
