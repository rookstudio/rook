using Re.Daemon.Protocol;
using Re.LauncherHost;
using Re.Modules;

namespace Re.Daemon;

/// <summary>Process-tuning knobs for <see cref="DaemonProcess"/>. Production uses the shared
/// <see cref="DaemonLimits"/> values; tests may lower deadlines and queue bounds to exercise
/// timeouts and backpressure deterministically without changing the wire protocol.</summary>
internal sealed record DaemonProcessOptions
{
    internal static DaemonProcessOptions Default { get; } = new();

    /// <summary>Deadline for the first Hello frame on a new connection.</summary>
    internal TimeSpan HandshakeTimeout { get; init; } = DaemonLimits.HandshakeTimeout;

    /// <summary>Deadline for writing one frame batch to a client socket.</summary>
    internal TimeSpan WriteTimeout { get; init; } = DaemonLimits.WriteTimeout;

    /// <summary>Bounded wait for one reply frame to reach the socket before a stop begins.</summary>
    internal TimeSpan ReplyFlushTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Maximum concurrent accepted connections.</summary>
    internal int MaxConnections { get; init; } = DaemonLimits.MaxConnections;

    /// <summary>Maximum in-flight unary calls on one connection.</summary>
    internal int MaxConcurrentCallsPerConnection { get; init; } =
        DaemonLimits.MaxConcurrentCallsPerConnection;

    /// <summary>Maximum live streams on one connection.</summary>
    internal int MaxStreamsPerConnection { get; init; } = DaemonLimits.MaxStreamsPerConnection;

    /// <summary>Maximum queued outbound frames for one stream.</summary>
    internal int MaxStreamQueueFrames { get; init; } = DaemonLimits.MaxStreamQueueFrames;

    /// <summary>Maximum queued outbound bytes for one stream.</summary>
    internal int MaxStreamQueueBytes { get; init; } = DaemonLimits.MaxStreamQueueBytes;

    /// <summary>Maximum queued outbound frames for one connection writer.</summary>
    internal int MaxConnectionWriteQueueFrames { get; init; } =
        DaemonLimits.MaxConnectionWriteQueueFrames;

    /// <summary>Maximum queued outbound bytes for one connection writer.</summary>
    internal int MaxConnectionWriteQueueBytes { get; init; } =
        DaemonLimits.MaxConnectionWriteQueueBytes;

    /// <summary>Maximum accepted resync acknowledgements per connection within
    /// <see cref="ResyncAcknowledgementWindow"/>.</summary>
    internal int MaxResyncAcknowledgementsPerWindow { get; init; } =
        DaemonLimits.MaxResyncAcknowledgementsPerWindow;

    /// <summary>Fixed rate-limit window for resync acknowledgements on one connection.</summary>
    internal TimeSpan ResyncAcknowledgementWindow { get; init; } =
        DaemonLimits.ResyncAcknowledgementWindow;

    /// <summary>Upper bound for graceful generation shutdown after a stop or drain deadline.</summary>
    internal TimeSpan ShutdownGrace { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Bounded wait for a session to flush shutdown error frames and close.</summary>
    internal TimeSpan SessionCloseWait { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Grace window applied to SIGTERM/Ctrl-C and external cancellation.</summary>
    internal TimeSpan SignalGrace { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Optional endpoint layout override in tests (for example loopback mode on Unix).</summary>
    internal DaemonEndpointPathInfo? EndpointPathsOverride { get; init; }

    /// <summary>Optional clock for deterministic generation timestamps in tests.</summary>
    internal TimeProvider? TimeProvider { get; init; }

    /// <summary>Retained operation events per operation (advertised in handshake/status).</summary>
    internal int EventHistoryLimit { get; init; } = DaemonLimits.MaxEventHistory;

    /// <summary>Retained terminal operations (advertised in handshake/status).</summary>
    internal int RetainedOperationLimit { get; init; } = DaemonLimits.MaxRetainedOperations;

    /// <summary>Optional external durable-revision probe override in tests.</summary>
    internal Func<long>? ExternalRevision { get; init; }

    /// <summary>Optional initial scheduler delay override in tests.</summary>
    internal TimeSpan? SchedulerInitialDelay { get; init; }

    /// <summary>Optional scheduler poll interval override in tests.</summary>
    internal TimeSpan? SchedulerPollInterval { get; init; }

    /// <summary>Optional deterministic generation factory in tests. Production leaves this null
    /// and uses the host's real module generation loader.</summary>
    internal Func<LauncherRuntime, ModuleTrustPolicy, CancellationToken, Task<PendingGeneration>>?
        GenerationLoader { get; init; }
}
