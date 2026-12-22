using Re.Abi;
using Re.Accounts;
using Re.Application.Doctor;
using Re.Application.Operations;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Sharing;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest.Fixture;

/// <summary>A module that contributes every guest registration seam, including the ones the
/// fresh-worker boundary cannot replay safely, so tests can verify diagnostic classification while
/// the retained registration lists keep their recorded behavior.</summary>
public sealed class UnsupportedContributionFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-unsupported-contributions";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddPlugin(
            new PluginId("fixture.unsupported.plugin"),
            new UnsupportedContributionPlugin());
        builder.Attach(
            new PluginId("fixture.unsupported.plugin"),
            new UnsupportedContributionAttachment());
        builder.AddAccountProvider(new UnsupportedAccountProvider());
        builder.AddShareGame(new UnsupportedShareGame());
        builder.AddLaunchExtension(new UnsupportedLaunchExtension());
        builder.AddStoreIntegration(new UnsupportedStoreIntegration());
        builder.AddContentSortProvider(new UnsupportedContentSortProvider());
        builder.AddDoctorProbe(new UnsupportedDoctorProbe());
        builder.AddDaemonHandler(
            "fixture.unsupported.daemon",
            (_, _) => Task.FromException<SubmitResolution>(
                new NotSupportedException("Fixture daemon handler is not executed in the guest.")));
    }
}

internal sealed class UnsupportedContributionPlugin : IPlugin
{
    public void Configure(IPluginBuilder builder) => ArgumentNullException.ThrowIfNull(builder);

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class UnsupportedContributionAttachment : IPluginAttachment
{
    public bool IsSuspended { get; private set; }

    public void Suspend() => IsSuspended = true;

    public void Resume() => IsSuspended = false;

    public void Dispose()
    {
    }
}

internal sealed class UnsupportedAccountProvider : IAccountProvider
{
    public string Id => "fixture.unsupported.account";

    public string DisplayName => "Unsupported Fixture Account";

    public IReadOnlyCollection<string> Capabilities => [];

    public Task<AccountLoginResult> LoginAsync(
        AccountLoginRequest request,
        CancellationToken ct = default) =>
        Task.FromException<AccountLoginResult>(
            new NotSupportedException("Fixture account provider is not executed in the guest."));

    public Task<AccountLoginResult> RefreshAsync(
        Account account,
        AccountCredential current,
        CancellationToken ct = default) =>
        Task.FromException<AccountLoginResult>(
            new NotSupportedException("Fixture account provider is not executed in the guest."));
}

internal sealed class UnsupportedShareGame : IShareGame
{
    public string GameId => "eco:fixture-unsupported-share";

    public string DisplayName => "Unsupported Fixture Share";

    public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ShareLocalTarget>>([]);

    public Task<ShareCapture> CaptureAsync(
        ShareCaptureRequest request,
        CancellationToken ct = default) =>
        Task.FromException<ShareCapture>(
            new NotSupportedException("Fixture share adapter is not executed in the guest."));

    public Task<SharePreview> PreviewAsync(
        SharePreviewRequest request,
        CancellationToken ct = default) =>
        Task.FromException<SharePreview>(
            new NotSupportedException("Fixture share adapter is not executed in the guest."));

    public Task<ShareApplyResult> ApplyAsync(
        ShareApplyRequest request,
        CancellationToken ct = default) =>
        Task.FromException<ShareApplyResult>(
            new NotSupportedException("Fixture share adapter is not executed in the guest."));

    public Task<string?> FingerprintAsync(
        string localTargetId,
        CancellationToken ct = default) =>
        Task.FromResult<string?>(null);
}

internal sealed class UnsupportedLaunchExtension : ILaunchExtension
{
    public string Id => "fixture.unsupported.extension";

    public Task<LaunchDescription> ExtendAsync(
        LaunchExtensionContext context,
        LaunchDescription description,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(description with
        {
            Arguments = [.. description.Arguments, "fixture-unsupported-extended"],
            Caveat = "fixture unsupported extension",
        });
    }

    public Task PrepareAsync(
        LaunchExtensionContext context,
        LaunchDescription approved,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}

internal sealed class UnsupportedStoreIntegration : IStoreIntegration
{
    public string Kind => "fixture-store";

    public string DisplayName => "Unsupported Fixture Store";

    public string InstallEvidenceKind => "fixture-store";

    public bool IsAvailable => false;

    public string? Root => null;

    public IReadOnlyList<StoreApp> Discover(IReadOnlyCollection<string> appIds) => [];

    public StoreApp? FindApp(string appId) => null;

    public StoreLaunchCommand BuildLaunchCommand(StoreLaunchRequest request) =>
        throw new NotSupportedException("Fixture store integration is not executed in the guest.");

    public Task<StoreLaunchResult> LaunchAsync(
        StoreLaunchRequest request,
        CancellationToken ct = default) =>
        Task.FromException<StoreLaunchResult>(
            new NotSupportedException("Fixture store integration is not executed in the guest."));

    public IReadOnlyDictionary<string, string> LaunchEnvironment(StoreApp app) =>
        new Dictionary<string, string>(StringComparer.Ordinal);

    public string? CompatibilityPrefix(StoreApp app) => null;

    public IReadOnlyList<CaptureRoot> CaptureRoots(string appId, string? instanceId = null) => [];

    public GameExternalIdentity ExternalIdentity(string appId) =>
        new("fixture-store", appId);

    public string DescribeInstall(StoreApp? app) => "fixture store";
}

internal sealed class UnsupportedContentSortProvider : IContentSortProvider
{
    public string GameId => "eco:fixture-unsupported-sort";

    public Task<ContentSortPlan> PlanAsync(
        ContentSortProviderRequest request,
        CancellationToken ct = default) =>
        Task.FromResult(new ContentSortPlan(
            request.InstanceId,
            [.. request.Entries.Select(entry => entry.Id)],
            [],
            []));
}

internal sealed class UnsupportedDoctorProbe : IDoctorProbe
{
    public string Id => "fixture.unsupported.doctor";

    public DoctorArea Area => DoctorArea.Ecosystem;

    public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<DoctorFinding>>([]);
}
