using System.Text.Json;
using Re.Application;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Preferences;
using Rook.Desktop.Core.State;

// Native AOT probe for Rook.Desktop.Core. gate.sh publishes this project with PublishAot=true: any
// hidden reflection/trim dependency in Core or its typed API/daemon-client contract path fails
// here. The probe exercises source-generated JSON, preferences, routing, reducer, consent and the
// lazy daemon status path without needing a running daemon.

var profileRoot = Path.Combine(
    Path.GetTempPath(),
    "rook-desktop-core-aot-probe-" + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
var preferencePath = Path.Combine(profileRoot, "preferences.json");
try
{
    var preferences = new DesktopPreferences
    {
        WindowWidth = 1440,
        WindowHeight = 900,
        WindowState = "normal",
        LastRoute = ShellRouteCodec.ToToken(new GameRoute("eco:test")),
        ThemeId = "dark",
        Locale = "en",
    };
    var store = new JsonDesktopPreferencesStore(preferencePath);
    await store.SaveAsync(preferences);
    var loaded = await store.LoadAsync();
    if (loaded != preferences)
    {
        Console.Error.WriteLine("desktop-core-aot-probe: preferences source-generated JSON round-trip failed");
        return 1;
    }
}
finally
{
    try
    {
        if (Directory.Exists(profileRoot))
            Directory.Delete(profileRoot, recursive: true);
    }
    catch (IOException)
    {
    }
    catch (UnauthorizedAccessException)
    {
    }
}

if (!ShellRouteCodec.TryParse("game-content:eco%3Atest:main", out var route)
    || route != new GameContentRoute("eco:test", "main"))
{
    Console.Error.WriteLine("desktop-core-aot-probe: route codec round-trip failed");
    return 1;
}

var cursor = new StateCursor(3, "gen-1", "epoch-1");
var cursorJson = JsonSerializer.Serialize(cursor, ApplicationApiJsonContext.Default.StateCursor);
var decoded = JsonSerializer.Deserialize(cursorJson, ApplicationApiJsonContext.Default.StateCursor);
if (decoded is null || decoded != cursor)
{
    Console.Error.WriteLine("desktop-core-aot-probe: API state cursor source-generated JSON round-trip failed");
    return 1;
}

var stamp = StateStamp.From(cursor);
if (stamp != new StateStamp("gen-1", 3, "epoch-1") || !stamp.SameEpoch(stamp))
{
    Console.Error.WriteLine("desktop-core-aot-probe: state stamp construction failed");
    return 1;
}

var at = new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
var state = OperationEventReducer.Initial("op-probe");
var progress = new OperationProgress("op-probe", OperationStatus.Running, "stage", "Stage", 0.5, 1, 2, 1, 2);
(state, var apply) = OperationEventReducer.Reduce(
    state,
    new OperationProgressEvent("op-probe", 1, at, progress));
if (apply != OperationApplyStatus.Applied)
{
    Console.Error.WriteLine("desktop-core-aot-probe: reducer rejected progress event");
    return 1;
}
(state, apply) = OperationEventReducer.Reduce(
    state,
    new OperationPromptEvent(
        "op-probe",
        2,
        at,
        new OperationPrompt("p1", PromptKind.Confirm, "Proceed?", RequiresAnswer: true)));
if (apply != OperationApplyStatus.Applied || state.PendingPrompts.Count != 1)
{
    Console.Error.WriteLine("desktop-core-aot-probe: reducer prompt handling failed");
    return 1;
}
(state, apply) = OperationEventReducer.Reduce(
    state,
    new OperationFinishedEvent("op-probe", 3, at, OperationStatus.Succeeded, "done", null, null, []));
if (apply != OperationApplyStatus.Applied || !state.Finished || state.PendingPrompts.Count != 0)
{
    Console.Error.WriteLine("desktop-core-aot-probe: reducer terminal handling failed");
    return 1;
}

var presented = ErrorPresenter.Present(new ApiError(
    DaemonErrorCodes.Unavailable,
    "daemon missing"));
if (presented.Code != DaemonErrorCodes.Unavailable
    || !presented.SuggestedActions.Any(action => action.Kind == PresentedActionKinds.StartDaemon))
{
    Console.Error.WriteLine("desktop-core-aot-probe: error presenter mapping failed");
    return 1;
}

var coordinator = new PlanConsentCoordinator();
var plan = new EffectPlanView(
    "plan-1",
    "hash-1",
    true,
    [new Effect(EffectKind.Write, "state")],
    [EffectKind.Write],
    []);
var review = await coordinator.ReviewAsync(_ => Task.FromResult(plan));
ConsentGrant? captured = null;
var handle = await coordinator.ApplyAsync(
    review,
    PlanApproval.Confirm(review.Plan),
    (_, grant, _, _) =>
    {
        captured = grant;
        return Task.FromResult(new OperationHandle<int>(
            "op-probe",
            alreadyRunning: false,
            _ => Task.FromException<OperationOutcome<int>>(
                new InvalidOperationException("WaitAsync must stay lazy.")),
            (_, _) => NoOperationEvents()));
    });
if (handle.OperationId != "op-probe"
    || captured is null
    || captured.PlanId != "plan-1"
    || captured.PlanHash != "hash-1"
    || captured.Granted is null
    || captured.Granted.Count != 1
    || captured.Granted[0] != EffectKind.Write
    || review.Phase != PlanConsentPhase.Running)
{
    Console.Error.WriteLine("desktop-core-aot-probe: plan consent flow failed");
    return 1;
}

var endpoint = DaemonEndpointPaths.Resolve(
    windows: OperatingSystem.IsWindows(),
    profileRoot: Path.Combine(
        Path.GetTempPath(),
        "rook-desktop-core-daemon-probe-" + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
    portableRoot: null,
    socketOverride: null,
    xdgRuntimeDir: null,
    xdgDataHome: null,
    home: null,
    localAppData: null);
await using var client = new DaemonClient(new DaemonClientOptions
{
    Paths = endpoint,
    ClientId = "desktop-core-aot-probe",
    ClientVersion = "probe",
    ModuleContractVersion = "4",
    RequiredCapabilities = DaemonCapabilities.None,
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
    Console.Error.WriteLine("desktop-core-aot-probe: a daemon answered on an unused probe profile");
    return 1;
}

Console.WriteLine("desktop-core-aot-probe ok");
return 0;

static async IAsyncEnumerable<OperationEvent> NoOperationEvents()
{
    await Task.CompletedTask.ConfigureAwait(false);
    yield break;
}
