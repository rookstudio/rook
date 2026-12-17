using Re.Daemon.Protocol;
using Re.Product;

namespace Re.Daemon.Client;

/// <summary>Configuration for one <see cref="DaemonClient"/>. Endpoint paths come from the shared
/// <see cref="DaemonEndpointPathInfo"/> resolver; the client never re-parses environment variables
/// itself. The module contract version is required so a version skew is explicit at composition.</summary>
public sealed record DaemonClientOptions
{
    /// <summary>Endpoint, token, pid and lock layout shared with the daemon process.</summary>
    public required DaemonEndpointPathInfo Paths { get; init; }

    /// <summary>Stable client identity sent in the handshake.</summary>
    public string ClientId { get; init; } = "re.daemon.client";

    /// <summary>Client build version sent in the handshake for status diagnostics.</summary>
    public string ClientVersion { get; init; } =
        typeof(DaemonClient).Assembly.GetName().Version?.ToString() ?? "0.0.0";

    /// <summary>Compiled module contract version the daemon must match exactly.</summary>
    public required string ModuleContractVersion { get; init; }

    /// <summary>Capability bits the daemon must advertise; the handshake refuses otherwise.</summary>
    public DaemonCapabilities RequiredCapabilities { get; init; } = DaemonCapabilities.None;

    /// <summary>Deadline for establishing the transport connection.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Deadline for the Hello exchange on a new connection.</summary>
    public TimeSpan HandshakeTimeout { get; init; } = DaemonLimits.HandshakeTimeout;

    /// <summary>Default deadline for one unary call. Outcome reads wait without this deadline so a
    /// live operation can complete; their caller token controls cancellation.</summary>
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Optional process launcher used by explicit start and autostart.</summary>
    public IDaemonProcessLauncher? Launcher { get; init; }

    /// <summary>When true, a connection failure tries the launcher once per client lifetime.</summary>
    public bool AutoStart { get; init; }

    /// <summary>Deadline for autostart/start readiness polling and graceful stop polling.</summary>
    public TimeSpan AutoStartTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Maximum reconnect attempts after a connection loss or stream reopen.</summary>
    public int ReconnectAttempts { get; init; } = 5;

    /// <summary>Initial reconnect backoff delay; doubles per attempt up to <see cref="ReconnectMaxDelay"/>.</summary>
    public TimeSpan ReconnectBaseDelay { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>Upper bound for reconnect backoff delay.</summary>
    public TimeSpan ReconnectMaxDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Optional expected catalog generation; a mismatch sets the client resync state
    /// instead of refusing the handshake.</summary>
    public string? ExpectedCatalogGeneration { get; init; }

    /// <summary>Optional expected catalog digest; a mismatch sets the client resync state.</summary>
    public string? ExpectedCatalogDigest { get; init; }

    /// <summary>Optional expected trust mode; a mismatch sets the client resync state.</summary>
    public string? ExpectedTrustMode { get; init; }

    /// <summary>Test seam replacing the default Unix socket / Windows loopback transport.</summary>
    internal IDaemonTransport? Transport { get; init; }
}
