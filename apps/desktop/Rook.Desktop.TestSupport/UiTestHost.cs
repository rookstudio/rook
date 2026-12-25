using System.Diagnostics;
using Avalonia.Threading;
using Re.Application.Doctor;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Composition;
using Rook.Desktop.App.Platform;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.App.Views;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Preferences;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.App.Headless.Tests.Support;

/// <summary>Deterministic headless test host: a real App composition over scripted API/control
/// doubles, a real MainWindow, and dispatcher/await pump helpers.</summary>
internal sealed class UiTestHost : IAsyncDisposable
{
    private readonly TempDirectory? _ownedTemp;
    private readonly TempDirectory _temp;
    private int _disposed;

    private UiTestHost(
        TempDirectory ownedTemp,
        TempDirectory temp,
        DesktopComposition composition,
        ScriptedApplicationApi api,
        FakeDaemonControl control,
        StateFeed feed,
        ShellWindowViewModel viewModel,
        MainWindow? window,
        string preferencesPath)
    {
        _ownedTemp = ownedTemp;
        _temp = temp;
        Composition = composition;
        Api = api;
        Control = control;
        Feed = feed;
        ViewModel = viewModel;
        Window = window;
        PreferencesPath = preferencesPath;
    }

    /// <summary>Prepared temp directory root.</summary>
    public string TempRoot => _temp.Path;

    /// <summary>Preferences file path used by this host.</summary>
    public string PreferencesPath { get; }

    /// <summary>Live desktop composition.</summary>
    public DesktopComposition Composition { get; }

    /// <summary>Scripted API double configured on the composition.</summary>
    public ScriptedApplicationApi Api { get; }

    /// <summary>Scripted daemon control double.</summary>
    public FakeDaemonControl Control { get; }

    /// <summary>State event feed wired into the API.</summary>
    public StateFeed Feed { get; }

    /// <summary>Root UI-thread adapter view model.</summary>
    public ShellWindowViewModel ViewModel { get; }

    /// <summary>Shown main window when <c>showWindow</c> was true.</summary>
    public MainWindow? Window { get; }

    /// <summary>Core shell shortcut.</summary>
    public Rook.Desktop.Core.Navigation.ShellViewModel Shell => Composition.Shell!;

    /// <summary>Creates the host on the Avalonia UI thread and awaits composition initialization.</summary>
    public static async Task<UiTestHost> CreateAsync(
        ScriptedApplicationApi? api = null,
        FakeDaemonControl? control = null,
        TempDirectory? temp = null,
        string? preferencesPath = null,
        ExternalLinkService? links = null,
        DesktopCompositionOptions? options = null,
        bool showWindow = true)
    {
        var ownedTemp = temp is null ? new TempDirectory() : null;
        temp ??= ownedTemp!;
        api ??= new ScriptedApplicationApi();
        control ??= new FakeDaemonControl();
        var feed = new StateFeed();
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        ConfigureDefaults(api, control, feed, stamp);
        var resolvedPreferences = preferencesPath ?? temp.File("desktop.json");
        var compositionOptions = new DesktopCompositionOptions
        {
            PreferencesPath = resolvedPreferences,
            AutoStart = false,
        };
        if (options is not null)
        {
            compositionOptions = options with
            {
                PreferencesPath = options.PreferencesPath ?? resolvedPreferences,
            };
        }
        var composition = DesktopComposition.CreateForTests(api, control, compositionOptions);
        await composition.InitializeAsync().ConfigureAwait(true);
        var viewModel = composition.CreateShellWindowViewModel(links ?? new ExternalLinkService());
        MainWindow? window = null;
        if (showWindow)
        {
            window = new MainWindow { DataContext = viewModel };
            window.Show();
        }
        var host = new UiTestHost(
            ownedTemp!,
            temp,
            composition,
            api,
            control,
            feed,
            viewModel,
            window,
            resolvedPreferences);
        await host.PumpAsync().ConfigureAwait(true);
        return host;
    }

    /// <summary>Pumps queued dispatcher jobs and one layout pass.</summary>
    public Task PumpAsync()
    {
        Dispatcher.UIThread.RunJobs();
        Window?.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return Task.CompletedTask;
    }

    /// <summary>Opts this test host into the technical detailed review UI. Tests that assert
    /// detailed plan facts or grants call this explicitly; the default stays ordinary simple mode.</summary>
    public async Task EnableDetailedReviewAsync()
    {
        await ViewModel.SetDetailedReviewAsync(true).ConfigureAwait(true);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Pumps dispatcher jobs until a condition holds or fails after a deterministic timeout.</summary>
    public async Task PumpUntilAsync(Func<bool> condition, int timeoutMilliseconds = 8000)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
                break;
            if (clock.ElapsedMilliseconds > timeoutMilliseconds)
                throw new TimeoutException("The headless condition was not met before the timeout.");
            await Task.Delay(2).ConfigureAwait(true);
        }
        Dispatcher.UIThread.RunJobs();
        Window?.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Awaits a Core task while pumping the dispatcher until both the task and its UI
    /// projection settle.</summary>
    public async Task AwaitProjectedAsync(Task task, Func<bool>? projected = null, int timeoutMilliseconds = 8000)
    {
        await task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMilliseconds)).ConfigureAwait(true);
        await PumpUntilAsync(projected ?? (() => true), timeoutMilliseconds).ConfigureAwait(true);
    }

    /// <summary>Emits a state event and waits for the state coordinator stamp to advance.</summary>
    public async Task<StateStamp> EmitStateAndPumpAsync(StateEvent evt)
    {
        var observed = new TaskCompletionSource<StateStamp>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(StateStamp stamp) => observed.TrySetResult(stamp);
        var state = Composition.State;
        state.StampChanged += Handler;
        try
        {
            Feed.Emit(evt);
            var stamp = await observed.Task.WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(true);
            await PumpAsync().ConfigureAwait(true);
            return stamp;
        }
        finally
        {
            state.StampChanged -= Handler;
        }
    }

    /// <summary>Configures a full game workspace fixture on the scripted API and returns the card.</summary>
    public static GameCard ConfigureWorkspace(
        ScriptedApplicationApi api,
        string gameId,
        string targetId = "main",
        string instanceId = "default",
        Func<LaunchPlanView>? launchPlan = null)
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var card = WorkspaceTestData.Card(gameId, displayName: "Test Game");
        api.GetOverview = (_, _) => Task.FromResult(
            WorkspaceTestData.Snapshot([card], accounts: [WorkspaceTestData.Account("acct-1", selected: true)], selectedAccountId: "acct-1"));
        api.GetGame = (id, _) => Task.FromResult(card with { GameId = id });
        api.QueryTargets = (query, _) => Task.FromResult(WorkspaceTestData.Page(
            [WorkspaceTestData.Target(gameId, targetId, active: true)],
            null,
            stamp));
        api.QueryContentProfiles = (query, _) => Task.FromResult(WorkspaceTestData.Page(
            [WorkspaceTestData.Profile(gameId, instanceId)],
            null,
            stamp));
        api.QueryCheckpoints = (query, _) => Task.FromResult(WorkspaceTestData.Page(
            [WorkspaceTestData.Checkpoint(gameId, targetId, "ckpt-1")],
            null,
            stamp));
        api.QueryContentUpdates = (query, _) => Task.FromResult(WorkspaceTestData.Page(
            [WorkspaceTestData.UpdateStatus(gameId, instanceId)],
            null,
            stamp));
        api.GetDeploymentState = (query, _) => Task.FromResult(WorkspaceTestData.Deployment(query.InstanceId ?? instanceId));
        api.PreviewLaunch = (command, _) => Task.FromResult(
            (launchPlan ?? (() => WorkspaceTestData.LaunchPlan()))());
        return card;
    }

    /// <summary>Configures empty successful route loads for settings, operations, modules and doctor.</summary>
    public void ConfigureShellRoutes()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        Api.GetSettings ??= _ => Task.FromResult(
            new SettingsSnapshot([], stamp.CatalogGeneration, stamp.Revision)
            {
                DaemonEpoch = stamp.DaemonEpoch,
            });
        Api.GetLocalIdentity ??= _ => Task.FromResult<LocalIdentity?>(null);
        Api.GetDoctorReport ??= _ => Task.FromResult(new DoctorReport([], false));
        Api.QueryOperations ??= (_, _) => Task.FromResult(
            WorkspaceTestData.Page<OperationSummary>([], null, stamp));
        Api.WatchOperation ??= (_, _, _) => EmptyOperationEvents();
        Api.GetOperation ??= (_, _) => Task.FromResult<OperationSummary?>(null);
        Api.QueryModules ??= (_, _) => Task.FromResult(new ModulesPage(
            [], null, stamp.CatalogGeneration, stamp.Revision, stamp.DaemonEpoch,
            "permissive", "/tmp/modules", [], new ModuleAuditSummary(true, [], [], "none", "test", "/tmp/trust", 0),
            [], [], true, WorkspaceTestData.At));
    }

    private static async IAsyncEnumerable<OperationEvent> EmptyOperationEvents()
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }

    private static void ConfigureDefaults(
        ScriptedApplicationApi api,
        FakeDaemonControl control,
        StateFeed feed,
        StateStamp stamp)
    {
        api.WatchState ??= (_, _, ct) => feed.Watch(ct);
        api.GetOverview ??= (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([]));
        api.GetSettings ??= _ => Task.FromResult(
            new SettingsSnapshot([], stamp.CatalogGeneration, stamp.Revision)
            {
                DaemonEpoch = stamp.DaemonEpoch,
            });
        api.GetLocalIdentity ??= _ => Task.FromResult<LocalIdentity?>(null);
        api.GetDoctorReport ??= _ => Task.FromResult(new DoctorReport([], false));
        api.QueryOperations ??= (_, _) => Task.FromResult(
            WorkspaceTestData.Page<OperationSummary>([], null, stamp));
        api.WatchOperation ??= (_, _, _) => EmptyOperationEvents();
        api.GetOperation ??= (_, _) => Task.FromResult<OperationSummary?>(null);
        api.QueryModules ??= (_, _) => Task.FromResult(new ModulesPage(
            [], null, stamp.CatalogGeneration, stamp.Revision, stamp.DaemonEpoch,
            "permissive", "/tmp/modules", [], new ModuleAuditSummary(true, [], [], "none", "test", "/tmp/trust", 0),
            [], [], true, WorkspaceTestData.At));
        api.QueryModuleRegistry ??= (_, _) => Task.FromResult(new ModuleRegistryPage(
            [], null, stamp.CatalogGeneration, stamp.Revision, stamp.DaemonEpoch,
            "test", "Fixture Registry", WorkspaceTestData.At, WorkspaceTestData.At.AddDays(1),
            false, null, [], 0));
        control.GetStatus ??= _ => Task.FromResult(TestStatus.Running(moduleContractVersion: "5"));
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        if (Window is not null)
        {
            try
            {
                Window.Close();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
            }
        }
        Dispatcher.UIThread.RunJobs();
        await Composition.DisposeAsync().ConfigureAwait(true);
        Dispatcher.UIThread.RunJobs();
        _ownedTemp?.Dispose();
    }
}
