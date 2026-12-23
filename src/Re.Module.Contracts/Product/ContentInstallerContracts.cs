namespace Re.Product;

/// <summary>Stable refusals for an archive installer plan and apply.</summary>
public static class ContentInstallErrorCodes
{
    /// <summary>The archive format is not implemented (RAR is an explicit refusal; 7z is
    /// supported by the platform reader).</summary>
    public const string UnsupportedFormat = "content.install.unsupported-format";

    /// <summary>A mapping or archive entry is not a confined relative path.</summary>
    public const string PathEscape = "content.install.path-escape";

    /// <summary>Two archive entries map to the same target.</summary>
    public const string DuplicateTarget = "content.install.duplicate-target";

    /// <summary>A target is also the parent folder of another target.</summary>
    public const string FileVsFolder = "content.install.file-vs-folder";

    /// <summary>A mapped file requires a choice that the headless request did not provide.</summary>
    public const string ChoiceRequired = "content.install.choice-required";

    /// <summary>The archive selected no installable file.</summary>
    public const string Empty = "content.install.empty";

    /// <summary>The caller did not confirm the apply.</summary>
    public const string ConsentRequired = "content.install.consent-required";

    /// <summary>The plan the caller approved is no longer reproducible.</summary>
    public const string PlanMismatch = "content.install.plan-mismatch";

    /// <summary>The archive or an extracted entry could not be read.</summary>
    public const string SourceMissing = "content.install.source-missing";
}

/// <summary>One manual mapping from an archive prefix to a deployment root and target prefix.
/// An empty prefix maps the archive root. When <see cref="ChoiceKey"/> is set, the plan requires
/// that key in <see cref="ContentInstallChoices"/> to equal <see cref="ChoiceValue"/>.</summary>
public sealed record ContentArchiveMapping(
    string ArchivePrefix,
    string TargetPrefix,
    string RootId = "root",
    string? ChoiceKey = null,
    string? ChoiceValue = null);

/// <summary>Headless choices for an installer plan. Choices are data, never a UI callback, so a
/// terminal, desktop and unattended import can run the same plan.</summary>
public sealed record ContentInstallChoices(IReadOnlyDictionary<string, string>? Values = null)
{
    /// <summary>Reads one selected value.</summary>
    public string? Get(string key) =>
        Values is not null && Values.TryGetValue(key, out var value) ? value : null;
}

/// <summary>One selected archive entry and where it will be placed.</summary>
public sealed record ContentArchiveFile(
    string ArchivePath,
    ContentFileTarget Target,
    long Size);

/// <summary>A read-only installer plan. The archive is named by path and digest; a caller can
/// review the exact files and choices before confirming an apply.</summary>
public sealed record ContentArchiveInstallPlan(
    string GameId,
    string InstanceId,
    string ArchivePath,
    string ArchiveSha256,
    string PlanHash,
    bool CanApply,
    IReadOnlyList<ContentArchiveFile> Files,
    IReadOnlyList<ContentFileConflict> Conflicts,
    IReadOnlyList<string> Warnings,
    IReadOnlyDictionary<string, string> Choices);

/// <summary>One consented archive install. <see cref="ExpectedPlanHash"/> pins the reviewed plan.</summary>
public sealed record ContentArchiveInstallRequest(
    string GameId,
    string InstanceId,
    string ArchivePath,
    IReadOnlyList<ContentArchiveMapping> Mappings,
    ContentInstallChoices Choices,
    bool Confirmed = false,
    string? ExpectedPlanHash = null);

/// <summary>What an archive install planned or applied. <see cref="Deployment"/> is present only
/// after an apply; the installer files were materialized and then owned by the deployment engine.</summary>
public sealed record ContentArchiveInstallResult(
    string GameId,
    string InstanceId,
    string PlanHash,
    int Installed,
    ContentDeploymentResult? Deployment,
    IReadOnlyList<string> Warnings);

/// <summary>The observed state of one installed file for installer dependency evaluation.</summary>
public enum InstalledFileState
{
    /// <summary>No installed copy was observed.</summary>
    Missing = 0,

    /// <summary>A copy is installed in the profile but is not active in the game tree.</summary>
    Inactive = 1,

    /// <summary>A copy is active in the game tree or enabled profile.</summary>
    Active = 2,

    /// <summary>The inventory could not observe the path because its source was unavailable.</summary>
    Unknown = 3,
}

/// <summary>Read-only installed-file inventory port used when evaluating installer file
/// dependencies. Paths are normalized forward-slash paths relative to the game/profile root. A
/// caller that has no observed inventory passes null; an absent inventory is explicit and is never
/// treated as an empty one.</summary>
public interface IInstalledFileInventory
{
    /// <summary>Reports the observed state of the exact relative path without guessing.</summary>
    InstalledFileState State(string relativePath);
}

/// <summary>An immutable inventory over explicit active and inactive game-relative paths.</summary>
public sealed class InstalledFileInventory : IInstalledFileInventory
{
    private readonly HashSet<string> _active;
    private readonly HashSet<string> _inactive;

    /// <summary>Builds an inventory from active paths and optional installed-but-inactive paths.</summary>
    public InstalledFileInventory(
        IEnumerable<string> active,
        IEnumerable<string>? inactive = null)
    {
        ArgumentNullException.ThrowIfNull(active);
        _active = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in active)
        {
            if (!string.IsNullOrWhiteSpace(path))
                _active.Add(Normalize(path));
        }
        _inactive = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in inactive ?? [])
        {
            if (!string.IsNullOrWhiteSpace(path))
                _inactive.Add(Normalize(path));
        }
        _inactive.ExceptWith(_active);
    }

    /// <inheritdoc />
    public InstalledFileState State(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        var path = Normalize(relativePath);
        if (_active.Contains(path))
            return InstalledFileState.Active;
        return _inactive.Contains(path)
            ? InstalledFileState.Inactive
            : InstalledFileState.Missing;
    }

    private static string Normalize(string path) => path.Replace('\\', '/');
}

/// <summary>Optional installer capability on a game contribution. An implementation owns archive
/// interpretation and manual mapping; the deployment engine owns target ownership and effects.</summary>
public interface IContentInstaller
{
    /// <summary>Stable ecosystem id, shared with the game contribution.</summary>
    string GameId { get; }

    /// <summary>Builds the exact install plan without extracting or writing a target.</summary>
    Task<ContentArchiveInstallPlan> PlanAsync(
        string instanceId,
        string archivePath,
        IReadOnlyList<ContentArchiveMapping> mappings,
        ContentInstallChoices choices,
        CancellationToken ct = default);

    /// <summary>Materializes the approved plan through the deployment engine. It refuses without
    /// consent or when the plan hash no longer matches.</summary>
    Task<ContentArchiveInstallResult> ApplyAsync(
        ContentArchiveInstallRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default);
}
