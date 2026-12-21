using System.Text.Json.Serialization;
using Re.Kernel.Contracts;
using Re.Platform;

namespace Re.Sandbox.Guest;

/// <summary>Guest proxy for the host-owned process-session seam. Starting a process is an explicit
/// host call; the guest receives only an opaque session id and bounded status/output.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestProcessSessionSnapshot(
    string Id,
    int? ProcessId,
    bool HasExited,
    int? ExitCode);

/// <summary>Host-brokered process sessions. The module never receives an OS process handle; every
/// operation is an owner-scoped host call.</summary>
internal sealed class GuestProcessSessions(GuestHostCaller caller) : IProcessSessions
{
    public async Task<IProcessSession> StartAsync(
        ProcessSessionSpec spec,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (GuestPluginExportValidation.ValidateProcessSessionSpec(spec) is { } error)
            throw new ArgumentException(error, nameof(spec));
        var snapshot = await caller.CallStrictValueAsync<GuestProcessSessionSnapshot>(
                "process-session.start", null, spec, ct)
            .ConfigureAwait(false);
        if (!IsSessionId(snapshot.Id))
        {
            throw new GuestHostCallException(
                "process-session.start",
                "host.invalid-reply",
                "The host returned an invalid process session id.");
        }

        return new GuestProcessSession(caller, snapshot);
    }

    public IReadOnlyList<IProcessSession> List()
    {
        var snapshots = Task.Run(async () =>
                await caller.CallValueAsync<List<GuestProcessSessionSnapshot>>(
                        "process-session.list", null, new { }, CancellationToken.None)
                    .ConfigureAwait(false))
            .GetAwaiter()
            .GetResult();
        return snapshots
            .Select(snapshot => (IProcessSession)new GuestProcessSession(caller, snapshot))
            .ToArray();
    }

    public IProcessSession? Find(string id)
    {
        if (!IsSessionId(id))
            return null;
        var snapshot = Task.Run(async () =>
                await caller.CallOptionalValueAsync<GuestProcessSessionSnapshot>(
                        "process-session.find", null, new { sessionId = id }, CancellationToken.None)
                    .ConfigureAwait(false))
            .GetAwaiter()
            .GetResult();
        return snapshot is null ? null : new GuestProcessSession(caller, snapshot);
    }

    internal static bool IsSessionId(string? id) =>
        id is { Length: > 0 and <= 128 }
        && id.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}

/// <summary>Guest-side proxy for the host-issued, one-shot process starter handed to a guest
/// <see cref="Re.Vocab.Core.ILaunchable.StartAsync"/> implementation. The token is opaque and never
/// resolves to a host object inside the worker.</summary>
internal sealed class GuestProcessStarter(GuestHostCaller caller, string token) : IProcessStarter
{
    public async Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (!GuestHostReplyCodec.IsValidToken(token, 128))
        {
            throw new InvalidOperationException(
                "The guest process starter token is empty, too long or contains control characters.");
        }
        if (GuestPluginExportValidation.ValidateProcessSpec(spec) is { } error)
            throw new ArgumentException(error, nameof(spec));
        var outcome = await caller.CallStrictValueAsync<ProcessOutcome>(
                "launchable.process-start", token, spec, ct)
            .ConfigureAwait(false);
        if (GuestPluginExportValidation.ValidateProcessOutcome(outcome) is { } outcomeError)
        {
            throw new GuestHostCallException(
                "launchable.process-start",
                "host.invalid-reply",
                outcomeError);
        }

        return outcome;
    }
}

internal sealed class GuestProcessSession(
    GuestHostCaller caller,
    GuestProcessSessionSnapshot snapshot) : IProcessSession
{
    private GuestProcessSessionSnapshot _snapshot = snapshot;

    public string Id => _snapshot.Id;

    public int? ProcessId => _snapshot.ProcessId;

    public bool HasExited => Refresh().HasExited;

    public int? ExitCode => Refresh().ExitCode;

    public string? OutputPath => null;

    public async Task<ProcessSessionResult> WaitAsync(CancellationToken ct = default)
    {
        var result = await caller.CallValueAsync<ProcessSessionResult>(
                "process-session.wait", null, new { sessionId = Id }, ct)
            .ConfigureAwait(false);
        _snapshot = _snapshot with { HasExited = true, ExitCode = result.ExitCode };
        return result;
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        await caller.CallDiscardAsync(
                "process-session.stop", null, new { sessionId = Id }, ct)
            .ConfigureAwait(false);
        _snapshot = _snapshot with { HasExited = true };
    }

    public Task<string> ReadOutputAsync(int maxChars = 64 * 1024, CancellationToken ct = default)
    {
        if (maxChars is <= 0 or > 64 * 1024)
            throw new ArgumentOutOfRangeException(nameof(maxChars));
        return caller.CallValueAsync<string>(
                "process-session.read-output",
                null,
                new { sessionId = Id, maxChars },
                ct)
            .AsTask();
    }

    public async ValueTask DisposeAsync()
    {
        if (_snapshot.HasExited)
            return;
        try
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (GuestHostCallException)
        {
        }
        catch (OperationCanceledException)
        {
        }
    }

    private GuestProcessSessionSnapshot Refresh()
    {
        if (_snapshot.HasExited)
            return _snapshot;
        _snapshot = Task.Run(async () =>
                await caller.CallValueAsync<GuestProcessSessionSnapshot>(
                        "process-session.status", null, new { sessionId = Id }, CancellationToken.None)
                    .ConfigureAwait(false))
            .GetAwaiter()
            .GetResult();
        return _snapshot;
    }
}
