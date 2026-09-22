using Re.Abi;
using ReLib.Meta.Abstractions;

namespace Re.Eco.Minecraft.Instances;

/// <summary>A durable, launcher-owned Minecraft instance descriptor.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record MinecraftInstance
{
    public const string ComponentId = MinecraftPlugin.Kind;
    public const int SchemaVersion = 1;
    public const int CurrentLayoutVersion = 1;

    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required string GameVersion { get; init; }
    public MinecraftLoader? Loader { get; init; }
    public required string StorageRoot { get; init; }
    public int LayoutVersion { get; init; } = CurrentLayoutVersion;
    public string? SelectedAccountId { get; init; }
    public MinecraftJavaPolicy Java { get; init; } = new();
    public MinecraftLaunchSettings Launch { get; init; } = new();
    public long DesiredModRevision { get; init; }
    public MinecraftPackProvenance? Pack { get; init; }
    public MinecraftInstallState Install { get; init; } = new();
    public bool AdoptedLegacyLayout { get; init; }
}

/// <summary>An exact loader component pinned by an instance.</summary>
internal sealed record MinecraftLoader(string Uid, string Version)
{
    public static MinecraftLoader Fabric(string version) => new(WellKnownUids.Fabric, version);

    public static MinecraftLoader Quilt(string version) => new(WellKnownUids.Quilt, version);

    public static MinecraftLoader Forge(string version) => new(WellKnownUids.Forge, version);

    public static MinecraftLoader NeoForge(string version) => new(WellKnownUids.NeoForge, version);

    public static MinecraftLoader LiteLoader(string version) => new(WellKnownUids.LiteLoader, version);
}

internal enum MinecraftJavaMode
{
    Automatic,
    Managed,
    Discovered,
    Explicit,
}

/// <summary>How the instance chooses a compatible Java runtime.</summary>
internal sealed record MinecraftJavaPolicy(
    MinecraftJavaMode Mode = MinecraftJavaMode.Automatic,
    string? Target = null,
    int? RequiredMajor = null);

/// <summary>Launch preferences which contain no credentials or machine paths. Memory is held in
/// MiB and the window in pixels; the launch path turns them into the JVM heap bounds and the
/// game's window and auto-join flags. A null <see cref="ServerAddress"/> means the game opens to its
/// own menu, and <see cref="ServerPort"/> is read only alongside an address.</summary>
internal sealed record MinecraftLaunchSettings(
    int MinimumMemoryMiB = 512,
    int MaximumMemoryMiB = 4096,
    int Width = 854,
    int Height = 480,
    string? ServerAddress = null,
    ushort? ServerPort = null,
    bool Fullscreen = false);

/// <summary>Origin of a pack which contributed the current desired state.</summary>
internal sealed record MinecraftPackProvenance(
    string Format,
    string ProjectId,
    string VersionId,
    string Digest);

/// <summary>Immutable install generation currently active and the generation being prepared.</summary>
internal sealed record MinecraftInstallState(
    string? ActiveSeal = null,
    string? PendingSeal = null,
    long AppliedModRevision = 0);
