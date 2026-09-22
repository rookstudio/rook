namespace Re.Eco.Minecraft.Catalog;

/// <summary>A catalog profile the product may display before it can install every profile.</summary>
internal enum MinecraftProfile
{
    Vanilla,
    Fabric,
    Forge,
    NeoForge,
    Quilt,
    LiteLoader,
    UnknownLoader,
}

/// <summary>A version offered by the Minecraft catalog.</summary>
internal sealed record MinecraftVersionEntry(
    string Version,
    string? Name,
    string? ReleaseType,
    string? ReleaseTime,
    bool Recommended,
    bool Supported);

/// <summary>A loader version compatible with one selected Minecraft version.</summary>
internal sealed record MinecraftLoaderEntry(
    MinecraftProfile Profile,
    string Uid,
    string Version,
    string? Name,
    string? ReleaseType,
    string? ReleaseTime,
    bool Recommended,
    bool Supported);
