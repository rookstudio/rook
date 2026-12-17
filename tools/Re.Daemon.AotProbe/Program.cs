using System.Text.Json;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product;

// Native AOT probe for the daemon protocol and typed client. gate.sh publishes this project with
// PublishAot=true: a trim or reflection dependency hidden by the JIT build fails here. Running the
// published binary also exercises source-generated metadata and the lazy client status path without
// needing a daemon. The Re.Daemon server is intentionally not referenced; its host/Application
// composition stays reflection based and is not an AOT target.

var endpoint = DaemonEndpointPaths.Resolve(
    windows: OperatingSystem.IsWindows(),
    profileRoot: Path.Combine(
        Path.GetTempPath(),
        "rook-daemon-aot-probe-" + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
    portableRoot: null,
    socketOverride: null,
    xdgRuntimeDir: null,
    xdgDataHome: null,
    home: null,
    localAppData: null);

var record = new DaemonEndpointRecord(41111, "probe-token", DaemonWire.WireVersion);
var encoded = JsonSerializer.Serialize(record, DaemonProtocolJsonContext.Default.DaemonEndpointRecord);
var decoded = JsonSerializer.Deserialize(
    encoded,
    DaemonProtocolJsonContext.Default.DaemonEndpointRecord);
if (decoded is null
    || decoded.Port != record.Port
    || !string.Equals(decoded.Token, record.Token, StringComparison.Ordinal)
    || decoded.WireVersion != record.WireVersion)
{
    Console.Error.WriteLine("daemon-aot-probe: endpoint record source-generated round-trip failed");
    return 1;
}

using var stream = new MemoryStream();
await DaemonFrameCodec.WriteFrameAsync(stream, DaemonFrameKind.Ping, 0, new PingCall(7));
stream.Position = 0;
var frame = await DaemonFrameCodec.ReadFrameAsync(
    stream,
    DaemonFrameKind.Ping,
    DaemonProtocolJsonContext.Default.PingCall);
if (frame is null || frame.Payload.Nonce != 7)
{
    Console.Error.WriteLine("daemon-aot-probe: framed ping round-trip failed");
    return 1;
}

await using var client = new DaemonClient(new DaemonClientOptions
{
    Paths = endpoint,
    ClientId = "daemon-aot-probe",
    ClientVersion = "probe",
    ModuleContractVersion = "4",
    RequiredCapabilities = DaemonCapabilities.Queries,
    AutoStart = false,
    ConnectTimeout = TimeSpan.FromMilliseconds(100),
    HandshakeTimeout = TimeSpan.FromMilliseconds(100),
    CallTimeout = TimeSpan.FromMilliseconds(200),
    ReconnectAttempts = 1,
    ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
    ReconnectMaxDelay = TimeSpan.FromMilliseconds(1),
});
var status = await client.GetStatusAsync();
if (status.Listening)
{
    Console.Error.WriteLine("daemon-aot-probe: a daemon answered on an unused probe profile");
    return 1;
}

Console.WriteLine("daemon-aot-probe ok");
return 0;
