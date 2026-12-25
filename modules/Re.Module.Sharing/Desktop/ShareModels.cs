namespace Re.Module.Sharing.Desktop;

/// <summary>One durable shared profile as the provider reports it to the desktop surface.
/// <see cref="Revision"/> is the provider's opaque write-guard token for item actions;
/// <see cref="RevisionNumber"/> is the human document revision.</summary>
internal sealed record ShareProfileData(
    string Id,
    string ItemId,
    string Revision,
    string Name,
    string ProfileName,
    string GameId,
    string GameName,
    string Role,
    string Policy,
    bool AutoApply,
    int RevisionNumber,
    string RevisionId,
    string SourceKind,
    bool HasFeed,
    string? FeedLabel,
    long ApproximateBytes,
    int Attachments,
    string? Description,
    string? Author,
    string? LocalTarget,
    string? LocalTargetName,
    bool Published,
    string? PublishedRevisionId,
    string? PublishedName,
    bool HasPublishedDestination,
    string? CaptureWarning,
    string? LastError,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? LastCheckedAt,
    bool CanSync,
    bool CanPublish,
    bool CanPublishAgain,
    bool CanRefresh,
    bool CanRemove,
    bool CanToggleAutoApply,
    bool CanKeepLocalExtras,
    bool KeepLocalExtras,
    bool GameInstalled,
    string? OpenItemId)
{
    internal bool IsOwned => string.Equals(Role, "owned", StringComparison.OrdinalIgnoreCase);

    internal bool IsFollowed => !IsOwned;

    internal bool IsTracked =>
        IsFollowed && string.Equals(Policy, "track", StringComparison.OrdinalIgnoreCase)
        && HasFeed;
}

internal sealed record ShareListData(
    IReadOnlyList<ShareProfileData> Profiles,
    string Revision,
    bool TargetReadFailed,
    bool RecordReadFailed,
    int AdapterErrorCount,
    int TargetCount,
    int ProfileCount,
    bool Truncated)
{
    internal static ShareListData Empty { get; } =
        new([], string.Empty, false, false, 0, 0, 0, false);
}

internal sealed record ShareSourceData(string Kind, string Prefix, string Purpose);

internal sealed record ShareFileData(
    string Id,
    string Change,
    string Name,
    string? Version,
    long Size,
    bool Required,
    bool Trusted,
    string? Reason);

internal sealed record SharePreviewData(
    string Name,
    string ProfileName,
    string GameId,
    string GameName,
    string Author,
    string Description,
    int RevisionNumber,
    string RevisionId,
    int CodeLength,
    string SourceKind,
    string? FeedLabel,
    string PlanId,
    bool CanApply,
    bool Blocked,
    bool GameInstalled,
    string RequiredGameId,
    IReadOnlyList<string> RequiredProviders,
    bool ManageModules,
    string Summary,
    IReadOnlyList<string> Steps,
    IReadOnlyList<ShareSourceData> Sources,
    long DownloadBytes,
    IReadOnlyList<string> Conflicts,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<ShareFileData> Files,
    bool NeedsUserData,
    long ApproximateBytes,
    string? StageText,
    bool PreserveLocalAdditionsSupported,
    string RefusalCode);

internal sealed record ShareImportData(
    ShareProfileData? Profile,
    bool Updated,
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Warnings);

internal sealed record ShareSyncData(
    ShareProfileData? Profile,
    string Status,
    string? Detail,
    bool Updated,
    bool Blocked,
    string? ErrorCode,
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Warnings);

internal sealed record SharePublishData(ShareProfileData? Profile, string Path, bool Refreshed);

internal sealed record ShareImportRequest(
    string Reference,
    bool FromFile,
    string PlanId,
    string RevisionId,
    bool Follow,
    bool AutoApply,
    bool IncludeUserData,
    bool? PreserveLocalAdditions,
    IReadOnlyList<string> SourcePrefixes);

/// <summary>The typed protocol boundary between the desktop view model and the sharing
/// provider's exchange actions. Implementations translate requests/results to the host
/// transport; the view model never depends on wire JSON. Row actions address the shared
/// snapshot item id (<see cref="ShareProfileData.ItemId"/>) and identify the exact record via
/// the <c>profileId</c> option (<see cref="ShareProfileData.Id"/>); dedup and selection use
/// the profile id only.</summary>
internal interface IShareGateway
{
    Task<ShareListData> ListAsync(CancellationToken ct);

    Task<SharePreviewData> PreviewAsync(string reference, bool fromFile, bool feed, CancellationToken ct);

    Task<ShareImportData> ImportAsync(ShareImportRequest request, CancellationToken ct);

    Task<string> CodeAsync(string itemId, string profileId, CancellationToken ct);

    Task<SharePublishData> PublishAsync(
        string itemId,
        string profileId,
        string writeRevision,
        bool update,
        string? destination,
        CancellationToken ct);

    Task<ShareSyncData> SyncAsync(
        string itemId, string profileId, string writeRevision, CancellationToken ct);

    Task<ShareProfileData?> SetAutoApplyAsync(
        string itemId,
        string profileId,
        string writeRevision,
        bool enabled,
        CancellationToken ct);

    Task<ShareProfileData?> SetKeepLocalExtrasAsync(
        string itemId,
        string profileId,
        string writeRevision,
        bool enabled,
        CancellationToken ct);

    Task RemoveAsync(
        string itemId, string profileId, string writeRevision, CancellationToken ct);
}
