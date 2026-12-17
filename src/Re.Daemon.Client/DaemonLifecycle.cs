namespace Re.Daemon.Client;

/// <summary>Outcome of a daemon lifecycle operation so a surface can report exactly what changed.</summary>
public enum DaemonLifecycle
{
    /// <summary>A start found the typed daemon already accepting connections; nothing was spawned.</summary>
    AlreadyRunning,

    /// <summary>A start spawned the daemon and observed a typed handshake.</summary>
    Started,

    /// <summary>A start spawned the daemon but it did not become ready within the timeout.</summary>
    StartTimedOut,

    /// <summary>No daemon was running.</summary>
    NotRunning,

    /// <summary>A stop asked the daemon to shut down and observed the endpoint stop answering.</summary>
    Stopped,

    /// <summary>A stop signalled a verified pid after the endpoint did not answer.</summary>
    Signalled,

    /// <summary>A stop refused to signal because the recorded pid is not the launcher's process.</summary>
    StalePid,

    /// <summary>The endpoint answers with an incompatible or pre-typed protocol; restart it manually.</summary>
    RestartRequired,
}
