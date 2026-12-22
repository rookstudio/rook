using Re.Accounts;
using Re.GameKit;
using Re.Platform;
using Re.Product;

namespace Re.Sandbox.Guest;

/// <summary>Host-proxied launch gate: <c>gate.launch</c> with <c>{gameId, instanceId}</c> and a
/// <see cref="LaunchGateDecision"/> JSON value.</summary>
internal sealed class GuestLaunchGate(GuestHostCaller caller) : IGameLaunchGate
{
    public async Task<LaunchGateDecision> PrepareLaunchAsync(
        string gameId,
        string? instanceId,
        CancellationToken ct = default)
    {
        ValidateId(gameId, nameof(gameId));
        ValidateOptionalId(instanceId, nameof(instanceId));
        return await caller.CallValueAsync<LaunchGateDecision>(
            "gate.launch", null, new { gameId, instanceId }, ct).ConfigureAwait(false);
    }

    private static void ValidateId(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256 || GuestJson.HasControl(value))
            throw new ArgumentException($"The {label} is empty, too long or contains control characters.", label);
    }

    private static void ValidateOptionalId(string? value, string label)
    {
        if (value is not null)
            ValidateId(value, label);
    }
}

/// <summary>Host-proxied update gate: <c>gate.update</c> with <c>{gameId, instanceId}</c> and a
/// <see cref="GameUpdateGate"/> JSON value.</summary>
internal sealed class GuestUpdateGate(GuestHostCaller caller) : IGameUpdateGate
{
    public async Task<GameUpdateGate> PrepareLaunchAsync(
        string gameId,
        string? instanceId,
        CancellationToken ct = default)
    {
        Validate(gameId, nameof(gameId));
        if (instanceId is not null)
            Validate(instanceId, nameof(instanceId));
        return await caller.CallValueAsync<GameUpdateGate>(
            "gate.update", null, new { gameId, instanceId }, ct).ConfigureAwait(false);
    }

    private static void Validate(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256 || GuestJson.HasControl(value))
            throw new ArgumentException($"The {label} is empty, too long or contains control characters.", label);
    }
}

/// <summary>Host-proxied content update gate: <c>gate.content-update</c> with
/// <c>{gameId, instanceId}</c> and a <see cref="ContentUpdateGate"/> JSON value.</summary>
internal sealed class GuestContentUpdateGate(GuestHostCaller caller) : IContentUpdateGate
{
    public async Task<ContentUpdateGate> PrepareLaunchAsync(
        string gameId,
        string? instanceId,
        CancellationToken ct = default)
    {
        Validate(gameId, nameof(gameId));
        if (instanceId is not null)
            Validate(instanceId, nameof(instanceId));
        return await caller.CallValueAsync<ContentUpdateGate>(
            "gate.content-update", null, new { gameId, instanceId }, ct).ConfigureAwait(false);
    }

    private static void Validate(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256 || GuestJson.HasControl(value))
            throw new ArgumentException($"The {label} is empty, too long or contains control characters.", label);
    }
}

/// <summary>Host-proxied external play session seam: <c>external-play.begin</c> and
/// <c>external-play.stop</c>.</summary>
internal sealed class GuestExternalPlaySessions(GuestHostCaller caller) : IExternalPlaySessions
{
    public async Task<PlaySession> BeginAsync(
        ExternalPlayWatch watch,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(watch);
        ArgumentNullException.ThrowIfNull(watch.Start);
        ArgumentNullException.ThrowIfNull(watch.Evidence);
        return await caller.CallValueAsync<PlaySession>(
            "external-play.begin", null, watch, ct).ConfigureAwait(false);
    }

    public async Task<bool> StopAsync(string sessionId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.Length > 256 || GuestJson.HasControl(sessionId))
            throw new ArgumentException("The session id is invalid.", nameof(sessionId));
        var result = await caller.CallValueAsync<GuestExternalPlayStopResult>(
            "external-play.stop", null, new { sessionId }, ct).ConfigureAwait(false);
        return result.Stopped;
    }
}

/// <summary>DTO for the <c>external-play.stop</c> host reply value.</summary>
internal sealed record GuestExternalPlayStopResult(bool Stopped);

/// <summary>Host-proxied external handoff: <c>external.handoff</c> with a bounded request and a
/// strict <see cref="ExternalHandoffResult"/> reply. The host decides which declared launchable
/// grants and process consent authorize the target.</summary>
internal sealed class GuestExternalHandoff(GuestHostCaller caller) : IExternalHandoff
{
    public async Task<ExternalHandoffResult> HandoffAsync(
        ExternalHandoffRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);
        return await caller.CallStrictValueAsync<ExternalHandoffResult>(
            "external.handoff", null, request, ct).ConfigureAwait(false);
    }

    private static void Validate(ExternalHandoffRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Target)
            || request.Target.Length > 4096
            || GuestJson.HasControl(request.Target))
        {
            throw new ArgumentException("External handoff target is invalid.", nameof(request));
        }
        if (request.Name is { } name
            && (string.IsNullOrWhiteSpace(name)
                || name.Length > 48
                || GuestJson.HasControl(name)))
        {
            throw new ArgumentException("External handoff name is invalid.", nameof(request));
        }
        if (request.Scheme is { } scheme
            && (scheme.Length == 0
                || scheme.Length > 32
                || GuestJson.HasControl(scheme)))
        {
            throw new ArgumentException("External handoff scheme is invalid.", nameof(request));
        }
        if (request.Arguments is { } arguments)
        {
            if (arguments.Count > 256)
                throw new ArgumentException("Too many external handoff arguments.", nameof(request));
            foreach (var argument in arguments)
            {
                if (argument is null
                    || argument.Length > 4096
                    || GuestJson.HasControl(argument))
                {
                    throw new ArgumentException("An external handoff argument is invalid.", nameof(request));
                }
            }
        }
    }
}

/// <summary>Host-proxied process query. The synchronous interface blocks a thread-pool thread on
/// the bounded host call; there is no in-process process inspection fallback.</summary>
internal sealed class GuestProcessQuery(GuestHostCaller caller) : IProcessQuery
{
    private const int MaxNames = 128;
    private const int MaxCommandLines = 64;
    private const int MaxArguments = 256;

    public ProcessQueryResult Find(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName) || processName.Length > 512 || GuestJson.HasControl(processName))
            throw new ArgumentException("Process name is empty, too long or contains control characters.", nameof(processName));
        return Find(new ProcessQuerySpec([processName]));
    }

    public ProcessQueryResult Find(ProcessQuerySpec query)
    {
        ArgumentNullException.ThrowIfNull(query);
        Validate(query);
        return caller.CallValueSync<ProcessQueryResult>(
            "process.query", null, query);
    }

    private static void Validate(ProcessQuerySpec query)
    {
        if (query.Names is null || query.Names.Count > MaxNames)
            throw new ArgumentException("Process query names are missing or exceed the bound.", nameof(query));
        foreach (var name in query.Names)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 512 || GuestJson.HasControl(name))
                throw new ArgumentException("Process query contains an invalid name.", nameof(query));
        }

        if (query.CommandLines is null)
            return;
        if (query.CommandLines.Count > MaxCommandLines)
            throw new ArgumentException("Process query has too many command-line matchers.", nameof(query));
        foreach (var matcher in query.CommandLines)
        {
            if (matcher is null
                || matcher.ProcessNames is null
                || matcher.ProcessNames.Count > MaxNames
                || matcher.Arguments is null
                || matcher.Arguments.Count > MaxArguments)
            {
                throw new ArgumentException("Process query contains an invalid command-line matcher.", nameof(query));
            }

            foreach (var name in matcher.ProcessNames)
            {
                if (string.IsNullOrWhiteSpace(name) || name.Length > 512 || GuestJson.HasControl(name))
                    throw new ArgumentException("Process query contains an invalid process name.", nameof(query));
            }

            foreach (var argument in matcher.Arguments)
            {
                if (argument is null || argument.Length > 4096 || GuestJson.HasControl(argument))
                    throw new ArgumentException("Process query contains an invalid argument.", nameof(query));
            }
        }
    }
}

/// <summary>Host-proxied Java runtime probe: <c>java.inspect</c> for granted executables and
/// <c>java.inspect-home</c> for an explicit host-selected Java home or managed runtime.</summary>
internal sealed class GuestJavaRuntimeProbe(GuestHostCaller caller)
    : IJavaRuntimeProbe, IJavaHomeProbe
{
    public async Task<JavaRuntimeInfo> InspectAsync(
        string executable,
        int minimumMajor,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(executable) || executable.Length > 4096 || GuestJson.HasControl(executable))
            throw new ArgumentException("Java executable path is invalid.", nameof(executable));
        if (minimumMajor <= 0)
            throw new ArgumentOutOfRangeException(nameof(minimumMajor));
        return await caller.CallValueAsync<JavaRuntimeInfo>(
            "java.inspect", null, new { executable, minimumMajor }, ct).ConfigureAwait(false);
    }

    public async Task<JavaRuntimeInfo?> InspectHomeAsync(
        string home,
        int minimumMajor,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(home)
            || home.Length > 4096
            || GuestJson.HasControl(home)
            || !Path.IsPathFullyQualified(home))
        {
            throw new ArgumentException("Java home path is invalid.", nameof(home));
        }
        if (minimumMajor <= 0)
            throw new ArgumentOutOfRangeException(nameof(minimumMajor));
        return await caller.CallOptionalValueAsync<JavaRuntimeInfo>(
            "java.inspect-home", null, new { home, minimumMajor }, ct).ConfigureAwait(false);
    }
}

/// <summary>Host-proxied account directory: <c>account.*</c> metadata operations.</summary>
internal sealed class GuestAccountDirectory(GuestHostCaller caller) : IAccountDirectory
{
    public async Task<Account?> GetAsync(string accountId, CancellationToken ct = default)
    {
        Validate(accountId, nameof(accountId));
        return await caller.CallOptionalValueAsync<Account>(
            "account.get", null, new { accountId }, ct).ConfigureAwait(false);
    }

    public async Task<Account?> ResolveAsync(string reference, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reference) || reference.Length > 512 || GuestJson.HasControl(reference))
            throw new ArgumentException("Account reference is invalid.", nameof(reference));
        return await caller.CallOptionalValueAsync<Account>(
            "account.resolve", null, new { reference }, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Account>> ListAsync(CancellationToken ct = default) =>
        await caller.CallValueAsync<List<Account>>(
            "account.list", null, new { }, ct).ConfigureAwait(false);

    public async Task<Account?> GetSelectedAsync(
        string consumerId = "default",
        CancellationToken ct = default)
    {
        Validate(consumerId, nameof(consumerId));
        return await caller.CallOptionalValueAsync<Account>(
            "account.selected", null, new { consumerId }, ct).ConfigureAwait(false);
    }

    public async Task SelectAsync(
        string accountId,
        string consumerId = "default",
        CancellationToken ct = default)
    {
        Validate(accountId, nameof(accountId));
        Validate(consumerId, nameof(consumerId));
        await caller.CallDiscardAsync(
            "account.select", null, new { accountId, consumerId }, ct).ConfigureAwait(false);
    }

    public async Task<AccountBinding?> GetBindingAsync(
        string consumerId,
        CancellationToken ct = default)
    {
        Validate(consumerId, nameof(consumerId));
        return await caller.CallOptionalValueAsync<AccountBinding>(
            "account.binding", null, new { consumerId }, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AccountBinding>> ListBindingsAsync(CancellationToken ct = default) =>
        await caller.CallValueAsync<List<AccountBinding>>(
            "account.bindings", null, new { }, ct).ConfigureAwait(false);

    private static void Validate(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256 || GuestJson.HasControl(value))
            throw new ArgumentException($"The {label} is invalid.", label);
    }
}

/// <summary>Partial account session broker. <see cref="Supports"/> and <see cref="GetHealth"/>
/// are host-proxied; credential material never crosses this guest seam, so operations that must
/// return a live <see cref="AccountSession"/> or <see cref="AccountSessionLease"/> fail clearly.</summary>
internal sealed class GuestAccountSessionBroker(GuestHostCaller caller) : IAccountSessionBroker
{
    private const string UnavailableMessage =
        "Credential sessions are not available in the guest sandbox; IAccountSessionBroker "
        + "Supports/GetHealth are host-proxied, but material and token operations stay host-side.";

    public Task<AccountSession> AcquireAsync(
        Account account,
        IReadOnlyCollection<string> capabilities,
        CancellationToken ct = default) =>
        Task.FromException<AccountSession>(Unavailable());

    public Task<AccountSession> AcquireAsync(
        Account account,
        string capability,
        CancellationToken ct = default) =>
        Task.FromException<AccountSession>(Unavailable());

    public bool Supports(Account account, string capability)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (string.IsNullOrWhiteSpace(capability) || capability.Length > 128 || GuestJson.HasControl(capability))
            throw new ArgumentException("Capability is invalid.", nameof(capability));
        return caller.CallValueSync<bool>(
            "account.session.supports", null, new { account, capability });
    }

    public async Task<Account?> GetSelectedForCapabilityAsync(
        string capability,
        string? preferredConsumerId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(capability) || capability.Length > 128 || GuestJson.HasControl(capability))
            throw new ArgumentException("Capability is invalid.", nameof(capability));
        if (preferredConsumerId is not null
            && (string.IsNullOrWhiteSpace(preferredConsumerId)
                || preferredConsumerId.Length > 256
                || GuestJson.HasControl(preferredConsumerId)))
        {
            throw new ArgumentException(
                "The preferred consumer id is invalid.",
                nameof(preferredConsumerId));
        }

        return await caller.CallOptionalValueAsync<Account>(
            "account.session.selected",
            null,
            new { capability, preferredConsumerId },
            ct).ConfigureAwait(false);
    }

    public Task<string> ReadAccessTokenAsync(
        AccountSession session,
        CancellationToken ct = default) =>
        Task.FromException<string>(Unavailable());

    public Task<AccountSessionLease> AcquireMaterialAsync(
        Account account,
        string capability,
        IReadOnlyDictionary<string, string>? parameters = null,
        CancellationToken ct = default) =>
        Task.FromException<AccountSessionLease>(Unavailable());

    public AccountHealth GetHealth(Account account, string? capability = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (capability is not null && (capability.Length > 128 || GuestJson.HasControl(capability)))
            throw new ArgumentException("Capability is invalid.", nameof(capability));
        return caller.CallValueSync<AccountHealth>(
            "account.session.health", null, new { account, capability });
    }

    private static NotSupportedException Unavailable() => new(UnavailableMessage);
}
