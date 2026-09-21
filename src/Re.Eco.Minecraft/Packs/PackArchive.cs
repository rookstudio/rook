using System.IO.Compression;

namespace Re.Eco.Minecraft.Packs;

/// <summary>Picks the inspector for a pack archive by the marker file it carries, so a person runs
/// one <c>pack inspect</c> / <c>pack import</c> and the launcher recognizes the format rather than
/// making them name it. Detection reads only the archive's central directory — the entry names, not
/// their bytes — so it is cheap and touches nothing. An archive that matches no known marker is
/// refused with a typed diagnostic naming the formats this build understands.
///
/// <para>Formats that resolve entirely offline (Modrinth mrpack, Prism/MultiMC instance) are
/// inspected here. A CurseForge pack must resolve its <c>projectID</c>/<c>fileID</c> pairs through the
/// CurseForge API, so it needs a keyed network reach and a source consent that offline inspection
/// never does; it is handled on the import path that can grant that, not here.</para></summary>
internal static class PackArchive
{
    /// <summary>Reads only the archive's entry names to decide the format.</summary>
    public enum Format
    {
        Unknown,
        Mrpack,
        Prism,
        CurseForge,
    }

    /// <summary>Inspects a pack archive at <paramref name="path"/>, dispatching to the inspector for
    /// its detected format. Only offline formats are inspected here; a CurseForge archive is reported
    /// so the caller can route it to the keyed, consented import path.</summary>
    public static async Task<InspectedPack> InspectAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return await (DetectFormat(path) switch
        {
            Format.Mrpack => MrpackArchive.InspectAsync(path, ct),
            Format.Prism => PrismInstanceArchive.InspectAsync(path, ct),
            Format.CurseForge => throw new PackResolutionException(
                "This is a CurseForge pack: its files resolve through the CurseForge API, so import "
                + "it with 'pack import' and a configured CurseForge API key rather than inspecting it "
                + "offline."),
            _ => throw new PackResolutionException(
                "The archive is not a recognized modpack. Supported formats: Modrinth (.mrpack), "
                + "Prism/MultiMC instance export, and CurseForge (with an API key)."),
        }).ConfigureAwait(false);
    }

    /// <summary>The format an archive declares, by the marker file it carries. A Modrinth index and a
    /// Prism component list are unambiguous; a CurseForge pack is a bare <c>manifest.json</c>, checked
    /// last so a format that also happens to ship one is recognized by its own marker first.</summary>
    public static Format DetectFormat(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var archive = ZipFile.OpenRead(path);
        bool Has(string name) => archive.GetEntry(name) is not null;

        if (Has("modrinth.index.json"))
            return Format.Mrpack;
        if (Has(PrismInstanceArchive.ComponentIndex))
            return Format.Prism;
        if (Has("manifest.json"))
            return Format.CurseForge;
        return Format.Unknown;
    }
}
