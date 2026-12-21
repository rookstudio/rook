using Re.Product;

namespace Re.GameKit;

/// <summary>Applies an already reviewed <see cref="ContentFomodPlan"/> through the deployment
/// engine. The planner remains read-only; this class extracts only the selected FOMOD sources,
/// verifies their bytes and hands one desired set to the engine with copy semantics so deleting the
/// temporary extraction cannot damage a target.</summary>
public sealed class ContentFomodInstaller(
    string gameId,
    ContentDeploymentEngine engine,
    string stagingDirectory,
    string rootId = "root")
{
    /// <inheritdoc cref="IContentInstaller.GameId" />
    public string GameId { get; } = string.IsNullOrWhiteSpace(gameId)
        ? throw new ArgumentException("A FOMOD installer needs a game id.", nameof(gameId))
        : gameId;

    /// <summary>Extracts and applies one approved plan. It refuses without consent, on a blocked
    /// plan, or when the plan hash changed.</summary>
    public async Task<ContentArchiveInstallResult> ApplyAsync(
        string instanceId,
        ContentFomodPlan plan,
        bool confirmed,
        string? expectedPlanHash = null,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!PathSafety.TryFileStem(instanceId, 64, out var instanceReason))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PathEscape,
                $"The instance id '{instanceId}' is not a safe state directory name: "
                + instanceReason);
        }
        ArgumentNullException.ThrowIfNull(plan);
        if (!confirmed)
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.ConsentRequired,
                "The caller did not confirm the FOMOD install.");
        }
        if (string.IsNullOrWhiteSpace(expectedPlanHash))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PlanMismatch,
                "Applying a FOMOD install requires the approved plan hash.");
        }
        if (!string.Equals(expectedPlanHash, plan.PlanHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PlanMismatch,
                "The FOMOD plan no longer matches the approved hash.");
        }
        if (plan.Files is null
            || plan.SelectedPlugins is null
            || plan.Flags is null
            || plan.Choices is null
            || plan.Files.Any(file => file is null)
            || plan.SelectedPlugins.Any(plugin => plugin is null)
            || string.IsNullOrWhiteSpace(plan.ArchivePath)
            || !string.Equals(
                ContentFomodPlanner.RecomputePlanHash(plan),
                plan.PlanHash,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PlanMismatch,
                "The FOMOD plan contents do not match the approved plan hash.");
        }
        if (!plan.CanApply)
        {
            var first = plan.Conflicts[0];
            throw new ContentCapabilityException(first.Kind, first.Message);
        }

        var stagingRoot = Path.GetFullPath(stagingDirectory);
        Directory.CreateDirectory(stagingRoot);
        var staging = Path.Combine(
            stagingRoot,
            "fomod-" + plan.PlanHash[..16] + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        if (new DirectoryInfo(staging).LinkTarget is not null
            || (File.GetAttributes(staging) & FileAttributes.ReparsePoint) != 0)
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PathEscape,
                $"The staging directory '{staging}' is a symbolic link or reparse point.");
        }
        try
        {
            string snapshot;
            try
            {
                snapshot = await InstallerArchiveSnapshot.CopyAndVerifyAsync(
                        plan.ArchivePath,
                        staging,
                        plan.ArchiveSha256,
                        ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                throw new ContentCapabilityException(
                    ContentInstallErrorCodes.SourceMissing,
                    $"The archive '{plan.ArchivePath}' cannot be read: {exception.Message}");
            }

            var content = Path.Combine(staging, "content");
            Directory.CreateDirectory(content);
            try
            {
                await Archives.ExtractAsync(snapshot, content, ct: ct)
                    .ConfigureAwait(false);
            }
            catch (ArchiveUnsupportedException exception)
            {
                throw new ContentCapabilityException(
                    ContentInstallErrorCodes.UnsupportedFormat, exception.Message);
            }

            var desired = new List<ContentDeploymentFile>(plan.Files.Count);
            foreach (var file in plan.Files)
            {
                ct.ThrowIfCancellationRequested();
                string source;
                try
                {
                    source = PathSafety.CombineWithin(content, file.Source);
                }
                catch (PathSafetyException exception)
                {
                    throw new ContentCapabilityException(
                        ContentInstallErrorCodes.PathEscape, exception.Message);
                }
                if (!File.Exists(source) || new FileInfo(source).LinkTarget is not null)
                {
                    throw new ContentCapabilityException(
                        ContentInstallErrorCodes.SourceMissing,
                        $"The FOMOD source '{file.Source}' did not extract to a regular file.");
                }
                var sha = await AtomicFile.Sha256Async(source, ct).ConfigureAwait(false);
                desired.Add(new ContentDeploymentFile(
                    "fomod:" + plan.ArchiveSha256 + ":" + file.Destination,
                    new ContentFileTarget(rootId, file.Destination),
                    source,
                    sha,
                    new FileInfo(source).Length));
            }

            var deploymentPlan = await engine.PlanAsync(
                    instanceId,
                    desired,
                    ContentDeploymentMethods.Copy,
                    ct)
                .ConfigureAwait(false);
            var deployment = await engine.ApplyAsync(
                    instanceId,
                    desired,
                    new ContentDeploymentRequest(
                        instanceId,
                        Confirmed: true,
                        Method: ContentDeploymentMethods.Copy,
                        ExpectedPlanHash: deploymentPlan.PlanHash),
                    progress,
                    ct)
                .ConfigureAwait(false);
            return new ContentArchiveInstallResult(
                GameId,
                instanceId,
                plan.PlanHash,
                desired.Count,
                deployment,
                plan.Warnings);
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Staging is rebuildable; a cleanup failure must not turn a committed install into
                // a failure.
            }
        }
    }
}
