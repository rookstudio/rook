using Re.Kernel.Contracts;

namespace Re.Platform.Local;

/// <summary>Exposes the durable process session ledger as the kernel's domain-agnostic managed
/// host. It adds no state of its own: the session directory is the record, so a second process sees
/// the same sessions.</summary>
public sealed class ManagedProcessHost : IManagedProcessHost
{
    private readonly LocalProcessSessions _sessions;

    /// <summary>Creates the host over one shared session ledger.</summary>
    public ManagedProcessHost(LocalProcessSessions sessions)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
    }

    /// <inheritdoc />
    public Task<ManagedProcessStatus> StartAsync(
        ManagedProcessSpec spec, CancellationToken ct = default) =>
        _sessions.StartManagedAsync(spec, ct);

    /// <inheritdoc />
    public IReadOnlyList<ManagedProcessStatus> List() => _sessions.ListStatuses();

    /// <inheritdoc />
    public ManagedProcessStatus? Find(string id) => _sessions.FindStatus(id);

    /// <inheritdoc />
    public Task StopAsync(string id, CancellationToken ct = default) =>
        _sessions.StopManagedAsync(id, ct);

    /// <inheritdoc />
    public Task<string> ReadOutputAsync(
        string id, int maxChars = 64 * 1024, CancellationToken ct = default) =>
        _sessions.ReadManagedOutputAsync(id, maxChars, ct);
}
