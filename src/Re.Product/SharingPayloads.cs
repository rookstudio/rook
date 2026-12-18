using System.Text.Json.Serialization;
using Re.Product.Sharing;

namespace Re.Product;

/// <summary>One durable shared profile as a list, detail or confirmation panel reads it.</summary>
public sealed record LauncherShareProfileView(
    string ProfileId,
    string Name,
    string ProfileName,
    string GameId,
    string GameName,
    int Revision,
    string RevisionId,
    string Role,
    string Policy,
    string? LocalTarget,
    string? Feed,
    string SourceKind,
    int Attachments,
    long ApproximateBytes,
    string? Description,
    string? Author,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? LastCheckedAt,
    string? LastError,
    string? PublishedPath,
    string? PublishedRevisionId)
{
    /// <summary>Whether the background timer may apply a newer revision without a person.</summary>
    public bool AutoApply { get; init; }

    /// <summary>The locally stored generations, newest last. Only a row with
    /// <see cref="LauncherShareRevisionView.HasSnapshot"/> can be restored offline.</summary>
    public IReadOnlyList<LauncherShareRevisionView> History { get; init; } = [];

    /// <summary>A non-blocking observation reported by the game adapter during capture, or null
    /// when the capture was clean.</summary>
    public string? CaptureWarning { get; init; }
}

/// <summary>One generation recorded for a followed profile.</summary>
public sealed record LauncherShareRevisionView(
    int Revision,
    string RevisionId,
    DateTimeOffset AppliedAt,
    bool HasSnapshot);

/// <summary>Every durable shared profile.</summary>
public sealed record LauncherShareProfileList(IReadOnlyList<LauncherShareProfileView> Profiles);

/// <summary>One local instance/profile/load order a game module can export.</summary>
public sealed record LauncherShareTargetView(
    string GameId,
    string GameName,
    string Id,
    string Name,
    string? Version,
    string Detail,
    int ContentCount)
{
    /// <summary>The platform target kind token: instance, profile or global.</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>The platform isolation token.</summary>
    public string Isolation { get; init; } = string.Empty;

    /// <summary>Whether this target declares a platform selection rule.</summary>
    public bool CanSelect { get; init; }

    /// <summary>Whether the compiled game module permits a background apply.</summary>
    public bool AllowsAutoApply { get; init; }
}

/// <summary>Every exportable local target plus adapters that could not be read.</summary>
public sealed record LauncherShareTargetList(
    IReadOnlyList<LauncherShareTargetView> Targets,
    IReadOnlyList<string> Errors);

/// <summary>One declared outside source in a preview.</summary>
public sealed record LauncherShareSourceView(string Kind, string Prefix, string Purpose);

/// <summary>One per-file review row in a preview.</summary>
public sealed record LauncherShareFileView(
    string Id,
    string Change,
    string Name,
    string? Version,
    long Size,
    bool Required,
    bool Trusted,
    string? Reason);

/// <summary>What an import would do, before consent is granted.</summary>
public sealed record LauncherSharePreviewView(
    string Name,
    string ProfileName,
    string GameId,
    string GameName,
    int Revision,
    string RevisionId,
    int CodeLength,
    string SourceKind,
    string? Feed,
    bool CanApply,
    string Summary,
    IReadOnlyList<string> Steps,
    IReadOnlyList<LauncherShareSourceView> Sources,
    long DownloadBytes,
    IReadOnlyList<string> Conflicts,
    IReadOnlyList<string> Warnings)
{
    /// <summary>The opaque plan identity this previewed document and local target produced. A
    /// surface passes it to import so the source cannot change between review and apply.</summary>
    public string PlanId { get; init; } = string.Empty;

    /// <summary>The per-file review rows, empty when the profile has no manifest.</summary>
    public IReadOnlyList<LauncherShareFileView> Files { get; init; } = [];
}

/// <summary>An imported or updated profile and what the adapter materialized.</summary>
public sealed record LauncherShareImportView(
    LauncherShareProfileView Profile,
    bool Updated,
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Warnings);

/// <summary>The encoded form of one profile, for a surface with a copy button.</summary>
public sealed record LauncherShareCodeView(
    LauncherShareProfileView Profile,
    string Code);

/// <summary>One profile's relative state after a check.</summary>
public sealed record LauncherShareCheckView(
    LauncherShareProfileView Profile,
    string Status,
    int RemoteRevision,
    string? Detail);

/// <summary>One profile's outcome in a synchronisation run.</summary>
public sealed record LauncherShareSyncItemView(
    string ProfileId,
    string Name,
    string Status,
    int Revision,
    string? Detail);

/// <summary>The whole synchronisation run, including per-profile failures.</summary>
public sealed record LauncherShareSyncView(IReadOnlyList<LauncherShareSyncItemView> Items)
{
    /// <summary>Whether every profile is current, was updated, or is deliberately pinned.</summary>
    [JsonIgnore]
    public bool Succeeded => Items.All(item =>
        item.Status is ShareStatuses.Current or ShareStatuses.Updated
            or ShareStatuses.Pinned or ShareStatuses.CheckOnly
            or ShareStatuses.UpdateAvailable);
}

/// <summary>A published profile and the exact file written.</summary>
public sealed record LauncherSharePublishView(
    LauncherShareProfileView Profile,
    string Path)
{
    /// <summary>Whether publish captured the current local target first.</summary>
    public bool Refreshed { get; init; }
}

/// <summary>A restored generation and what the adapter did to materialize it.</summary>
public sealed record LauncherShareRollbackView(
    LauncherShareProfileView Profile,
    int FromRevision,
    int ToRevision,
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Warnings);
