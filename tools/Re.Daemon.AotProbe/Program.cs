using System.Text.Json;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;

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

var queryCall = new QueryModulesCall(new ModulesQuery(IncludeHealth: false));
var queryBytes = JsonSerializer.SerializeToUtf8Bytes(
    queryCall, DaemonProtocolJsonContext.Default.DaemonCall);
var decodedCall = JsonSerializer.Deserialize(
    queryBytes, DaemonProtocolJsonContext.Default.DaemonCall);
if (decodedCall is not QueryModulesCall { Query.IncludeHealth: false })
{
    Console.Error.WriteLine("daemon-aot-probe: module query round-trip failed");
    return 1;
}

var triggerCall = new QueryApplicationInstallTriggersCall(true);
var triggerCallBytes = JsonSerializer.SerializeToUtf8Bytes(
    triggerCall, DaemonProtocolJsonContext.Default.DaemonCall);
var decodedTriggerCall = JsonSerializer.Deserialize(
    triggerCallBytes, DaemonProtocolJsonContext.Default.DaemonCall);
if (decodedTriggerCall is not QueryApplicationInstallTriggersCall { Refresh: true })
{
    Console.Error.WriteLine("daemon-aot-probe: trigger query round-trip failed");
    return 1;
}

var triggerSnapshot = new ApplicationInstallTriggerSnapshot(
    ["app-installed:steam"], DateTimeOffset.UnixEpoch, FromCache: true);
var triggerReply = new ApplicationInstallTriggersReply(triggerSnapshot);
var triggerReplyBytes = JsonSerializer.SerializeToUtf8Bytes(
    triggerReply, DaemonProtocolJsonContext.Default.DaemonReply);
var decodedTriggerReply = JsonSerializer.Deserialize(
    triggerReplyBytes, DaemonProtocolJsonContext.Default.DaemonReply);
if (decodedTriggerReply is not ApplicationInstallTriggersReply
    {
        Value.Triggers: [var triggerId],
        Value.FromCache: true,
    }
    || triggerId != "app-installed:steam")
{
    Console.Error.WriteLine("daemon-aot-probe: trigger snapshot reply round-trip failed");
    return 1;
}

var ackCursor = new StateCursor(3, "catalog-1", "epoch-1");
var ackCall = new AcknowledgeResyncCall(ackCursor);
var ackCallBytes = JsonSerializer.SerializeToUtf8Bytes(
    ackCall, DaemonProtocolJsonContext.Default.DaemonCall);
var decodedAckCall = JsonSerializer.Deserialize(
    ackCallBytes, DaemonProtocolJsonContext.Default.DaemonCall);
if (decodedAckCall is not AcknowledgeResyncCall { Cursor: var decodedAckCursor }
    || decodedAckCursor != ackCursor)
{
    Console.Error.WriteLine("daemon-aot-probe: resync acknowledgement call round-trip failed");
    return 1;
}
var ackReply = new AcknowledgeResyncReply(ackCursor, "digest-1", "permissive");
var ackReplyBytes = JsonSerializer.SerializeToUtf8Bytes(
    ackReply, DaemonProtocolJsonContext.Default.DaemonReply);
var decodedAckReply = JsonSerializer.Deserialize(
    ackReplyBytes, DaemonProtocolJsonContext.Default.DaemonReply);
if (decodedAckReply is not AcknowledgeResyncReply
    {
        Cursor: var decodedReplyCursor,
        CatalogDigest: "digest-1",
        TrustMode: "permissive",
    }
    || decodedReplyCursor != ackCursor)
{
    Console.Error.WriteLine("daemon-aot-probe: resync acknowledgement reply round-trip failed");
    return 1;
}
var pendingSummary = new OperationSummary(
    "op-aot",
    "AOT operation",
    "test.aot",
    Re.Application.OperationStatus.Running,
    0.5,
    "Waiting",
    DateTimeOffset.UnixEpoch,
    null,
    2)
{
    PendingPrompts =
    [
        new OperationPrompt(
            "op-aot:p1", PromptKind.Confirm, "Proceed?", RequiresAnswer: true),
    ],
    PendingPromptsTruncated = true,
};
var summaryBytes = JsonSerializer.SerializeToUtf8Bytes(
    pendingSummary, DaemonProtocolJsonContext.Default.OperationSummary);
var decodedSummary = JsonSerializer.Deserialize(
    summaryBytes, DaemonProtocolJsonContext.Default.OperationSummary);
if (decodedSummary?.PendingPrompts is not { Count: 1 } prompts
    || prompts[0].PromptId != "op-aot:p1"
    || !decodedSummary.PendingPromptsTruncated)
{
    Console.Error.WriteLine("daemon-aot-probe: operation pending prompt round-trip failed");
    return 1;
}

var audit = new ModuleAuditSummary(
    true, [], [], "not-configured", "absent", "/modules/.trust/modules.json", 0);
var module = new ModuleInfo(
    "external-sample",
    "1.0.0",
    ModuleKinds.Extension,
    "bundled",
    "in-process",
    "user",
    "/modules",
    "/modules/external-sample",
    "External.Entry",
    "External.dll",
    Signed: false,
    Verification: "unsigned",
    Permissions: [],
    Settings: [],
    Capabilities: [],
    Games: [new ModuleGameContribution("eco:probe", "Probe Game")],
    Health: new ModuleHealthState(
        "external-sample",
        "loaded",
        [],
        new Dictionary<string, string>(StringComparer.Ordinal) { ["probe"] = "active" }));
var modulesSnapshot = new ModulesPage(
    [module],
    NextCursor: null,
    Generation: "catalog-1",
    StateRevision: 0,
    DaemonEpoch: "epoch-1",
    TrustMode: "permissive",
    Root: "/modules",
    BundledRoots: [],
    Audit: audit,
    Warnings: [],
    DuplicateIds: [],
    HealthAvailable: true,
    ObservedAt: DateTimeOffset.UnixEpoch);
var detail = new ModuleDetail(
    module, "permissive", audit, [], HealthAvailable: true, "catalog-1", 0);
var registry = new ModuleRegistryPage(
    Items:
    [
        new ModuleOffer(
            "external-sample",
            "2.0.0",
            ModuleKinds.Extension,
            "External Sample",
            "Probe offer.",
            Optional: false,
            Default: false,
            Group: null,
            Tags: [],
            Platforms: [],
            Dependencies: [new ModuleOfferDependency("re.base", "*")],
            PackageUrl: "https://example.invalid/external-sample-2.0.0.tar.gz",
            Sha256: new string('a', 64),
            License: null,
            Homepage: null,
            Source: null,
            Installed: true,
            InstalledVersion: "1.0.0",
            UpdateAvailable: true)
        {
            Triggers = ["app-installed:steam"],
        },
    ],
    NextCursor: null,
    Generation: "catalog-1",
    StateRevision: 0,
    DaemonEpoch: "epoch-1",
    Source: "https://example.invalid/registry.json",
    Name: "Probe Registry",
    IssuedAt: DateTimeOffset.UnixEpoch,
    ExpiresAt: DateTimeOffset.UnixEpoch.AddDays(1),
    Stale: false,
    Warning: null,
    Sources: [new ModuleRegistrySourceInfo("Probe Registry", "https://example.invalid/registry.json", false, null)],
    HiddenForPlatform: 0);

ModuleRegistryPage? decodedRegistry = null;
foreach (var reply in new DaemonReply[]
         {
             new ModulesReply(modulesSnapshot),
             new ModuleDetailReply(detail),
             new ModuleRegistryReply(registry),
         })
{
    var replyBytes = JsonSerializer.SerializeToUtf8Bytes(
        reply, DaemonProtocolJsonContext.Default.DaemonReply);
    var decodedReply = JsonSerializer.Deserialize(
        replyBytes, DaemonProtocolJsonContext.Default.DaemonReply);
    if (decodedReply is null || decodedReply.GetType() != reply.GetType())
    {
        Console.Error.WriteLine("daemon-aot-probe: module reply round-trip failed");
        return 1;
    }
    if (decodedReply is ModuleRegistryReply decodedModuleRegistry)
        decodedRegistry = decodedModuleRegistry.Value;
}
if (decodedRegistry?.Items.SingleOrDefault()?.Dependencies.SingleOrDefault()
    != new ModuleOfferDependency("re.base", "*"))
{
    Console.Error.WriteLine("daemon-aot-probe: module offer round-trip failed");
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
