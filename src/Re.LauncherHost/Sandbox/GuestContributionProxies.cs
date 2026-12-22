using Re.Abi;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Sharing;
using Re.Sandbox.Guest;

namespace Re.LauncherHost;

/// <summary>Host proxy for one guest share adapter. Metadata comes from the registration snapshot;
/// every operation dispatches a fresh confined worker and returns the validated host DTO.</summary>
internal class GuestShareGameProxy(
    GuestModuleSession session,
    GuestShareGameSummary descriptor) : IShareGame
{
    private readonly GuestModuleSession _session =
        session ?? throw new ArgumentNullException(nameof(session));
    private readonly GuestShareGameSummary _descriptor =
        descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    internal GuestShareGameSummary Descriptor => _descriptor;

    public string GameId => _descriptor.GameId;

    public string DisplayName => _descriptor.DisplayName;

    public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
        CancellationToken ct = default) =>
        _session.ListShareTargetsAsync(_descriptor, ct);

    public Task<ShareCapture> CaptureAsync(
        ShareCaptureRequest request,
        CancellationToken ct = default) =>
        _session.CaptureShareAsync(_descriptor, request, ct);

    public Task<SharePreview> PreviewAsync(
        SharePreviewRequest request,
        CancellationToken ct = default) =>
        _session.PreviewShareAsync(_descriptor, request, ct);

    public Task<ShareApplyResult> ApplyAsync(
        ShareApplyRequest request,
        CancellationToken ct = default) =>
        _session.ApplyShareAsync(_descriptor, request, ct);

    public Task<string?> FingerprintAsync(
        string localTargetId,
        CancellationToken ct = default) =>
        _session.FingerprintShareAsync(_descriptor, localTargetId, ct);
}

/// <summary>Host proxy for a guest share adapter that declared
/// <see cref="IShareGamePayloadContract"/>; the host proxy implements the contract with the same
/// normalized flag and accepted gap so sharing consumers see no difference.</summary>
internal sealed class GuestShareGameWithPayloadContractProxy(
    GuestModuleSession session,
    GuestShareGameSummary descriptor,
    GuestSharePayloadContractSummary contract) : GuestShareGameProxy(session, descriptor),
    IShareGamePayloadContract
{
    private readonly SharePayloadContract _contract = contract is null
        ? throw new ArgumentNullException(nameof(contract))
        : new SharePayloadContract(contract.NormalizedReferences, contract.AcceptedGap);

    public SharePayloadContract PayloadContract => _contract;
}

/// <summary>Host proxy for one guest server browser. Each list call dispatches a fresh confined
/// worker and validates the bounded server list.</summary>
internal class GuestServerBrowserProxy(
    GuestModuleSession session,
    GuestServerBrowserSummary descriptor) : IServerBrowser
{
    private readonly GuestModuleSession _session =
        session ?? throw new ArgumentNullException(nameof(session));
    private readonly GuestServerBrowserSummary _descriptor =
        descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    internal GuestServerBrowserSummary Descriptor => _descriptor;

    internal GuestModuleSession Session => _session;

    public string GameId => _descriptor.GameId;

    public Task<LauncherServerBrowserList> ListAsync(
        ServerBrowserQuery query,
        CancellationToken ct = default) =>
        _session.ListServerBrowserAsync(_descriptor, query, ct);
}

/// <summary>Host proxy for a guest server browser that also declared
/// <see cref="IServerBrowserJoin"/>; join resolution dispatches a fresh confined worker.</summary>
internal sealed class GuestServerBrowserJoinProxy(
    GuestModuleSession session,
    GuestServerBrowserSummary descriptor) : GuestServerBrowserProxy(session, descriptor),
    IServerBrowserJoin
{
    public Task<LauncherServerJoin> ResolveJoinAsync(
        ServerBrowserJoinRequest request,
        CancellationToken ct = default) =>
        Session.ResolveServerBrowserJoinAsync(Descriptor, request, ct);
}

/// <summary>Host proxy for one guest netplay adapter. Discovery and join launch each dispatch a
/// fresh confined worker. The host launch proxy supplies the one-shot dispatch consent; the guest
/// adapter receives its own guest execution context rather than the host context object.</summary>
internal sealed class GuestNetplayGameProxy(
    GuestModuleSession session,
    GuestNetplayGameSummary descriptor) : INetplayGame
{
    private readonly GuestModuleSession _session =
        session ?? throw new ArgumentNullException(nameof(session));
    private readonly GuestNetplayGameSummary _descriptor =
        descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public string GameId => _descriptor.GameId;

    public Task<NetplayHostEndpoint?> DiscoverHostAsync(CancellationToken ct) =>
        _session.DiscoverNetplayHostAsync(_descriptor, ct);

    public Task<NetplayJoinResult> LaunchJoinAsync(
        string? instance,
        string host,
        int port,
        IExecutionContext context,
        CancellationToken ct)
    {
        // The host context carries host plugin authority and never crosses the worker seam; the
        // guest runtime constructs its own guest-bound execution context for the adapter.
        _ = context;
        return _session.LaunchNetplayJoinAsync(_descriptor, instance, host, port, ct);
    }
}

/// <summary>Host attachment adapter for a guest plugin attachment that is not already backed by a
/// host provider-registration handle. Suspend and resume dispatch to the guest attachment by
/// ordinal and reflect the attachment's declared suspended state.</summary>
internal sealed class GuestAttachmentProxy(
    GuestModuleSession session,
    GuestAttachmentSummary descriptor) : IPluginAttachment
{
    private readonly GuestModuleSession _session =
        session ?? throw new ArgumentNullException(nameof(session));
    private readonly GuestAttachmentSummary _descriptor =
        descriptor ?? throw new ArgumentNullException(nameof(descriptor));
    private int _suspended;
    private int _disposed;

    public bool IsSuspended => Volatile.Read(ref _suspended) != 0;

    public void Suspend()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        var suspended = Run(suspend: true);
        Volatile.Write(ref _suspended, suspended ? 1 : 0);
    }

    public void Resume()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        var suspended = Run(suspend: false);
        Volatile.Write(ref _suspended, suspended ? 1 : 0);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            Volatile.Write(ref _suspended, 0);
    }

    private bool Run(bool suspend) =>
        Task.Run(async () => await _session
                .SetAttachmentSuspendedAsync(_descriptor, suspend, CancellationToken.None)
                .ConfigureAwait(false))
            .GetAwaiter()
            .GetResult();
}
