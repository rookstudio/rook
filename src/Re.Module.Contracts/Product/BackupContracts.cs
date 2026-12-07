namespace Re.Product;

/// <summary>How one backup item must travel in a restore recipe.
/// <para><see cref="Metadata"/> and <see cref="LocalContent"/> are always bundled: metadata is the
/// recipe itself, and local content cannot be re-fetched from a publisher. <see cref="RemoteContent"/>
/// is bundled only in a full archive; a recipe records its locator and digest instead.
/// <see cref="Excluded"/> is never bundled and is always recorded with a reason, so an omission is
/// visible in the manifest rather than silent.</para></summary>
public enum BackupContentClass
{
    /// <summary>JSON, configuration, manifests and other files needed to interpret the data.</summary>
    Metadata,

    /// <summary>Bytes that cannot be reproduced from a publisher.</summary>
    LocalContent,

    /// <summary>Bytes whose publisher, version and digest are known well enough to re-fetch.</summary>
    RemoteContent,

    /// <summary>A deliberate omission; <see cref="BackupItem.Reason"/> must say why.</summary>
    Excluded,
}

/// <summary>Where a remote item can be fetched and the digest that proves the fetch.</summary>
public sealed record BackupRemoteArtifact(string Locator, string Sha256);

/// <summary>One file or directory a game owns for backup. <see cref="SourcePath"/> is absolute;
/// a directory is expanded by the platform. A remote item must be a regular file (or an absent
/// file whose exact bytes are known) because a directory has no single verifiable artifact.</summary>
public sealed record BackupItem(
    string SourcePath,
    BackupContentClass Class,
    string? Reason = null,
    BackupRemoteArtifact? Remote = null);

/// <summary>One restorable unit a game declares: an instance, a profile set, or a game-wide data
/// root. <see cref="Root"/> is the absolute directory that <see cref="Items"/> paths are relative
/// to; the platform, not the game, turns that into an archive path. <see cref="RestoreHint"/> is
/// one post-restore command a person can run; it never performs a write itself.</summary>
public sealed record BackupSet(
    string Id,
    string DisplayName,
    string Root,
    IReadOnlyList<BackupItem> Items)
{
    /// <summary>One optional command to finish a restore, such as re-applying mods.</summary>
    public string? RestoreHint { get; init; }

    /// <summary>Non-fatal observations that must be shown before the archive is trusted.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>An optional game capability, like <see cref="IContentGame"/> and <see cref="ISaveGame"/>.
/// A game's <see cref="IGameStatus"/> contribution implements this interface; the platform
/// discovers it by type, so a game keeps one identity and one registration. The game classifies
/// its own content and the platform owns archive layout, traversal, validation and the manifest.
/// Implementations are trusted startup code and read local state only.</summary>
public interface IBackupGame
{
    /// <summary>Stable ecosystem id, shared with <see cref="IGameStatus.Id"/>.</summary>
    string GameId { get; }

    /// <summary>Describes every current instance/profile set. A game that is not installed returns
    /// an empty list. The call must not fetch network metadata or write a file.</summary>
    Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(CancellationToken ct = default);
}
