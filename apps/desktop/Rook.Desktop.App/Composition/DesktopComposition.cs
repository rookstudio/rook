using System.Globalization;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Platform;
using Rook.Desktop.App.Theme;
using Rook.Desktop.App.Threading;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Preferences;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Composition;

/// <summary>Owns the desktop object graph and its explicit lifecycle. Production composition builds
/// exactly one <see cref="DaemonClient"/> and exposes it as both <see cref="IApplicationApi"/> and
/// <see cref="IDaemonControl"/>; there is no fake backend fallback when the bundled launcher or
/// daemon is missing. All async resources are disposed in the documented order and shutdown never
/// requests cancellation of hosted operations.</summary>
public sealed class DesktopComposition : IAsyncDisposable
{
    private readonly DesktopCompositionOptions _options;
    private readonly string _preferencesPath;
    private readonly object _disposeGate = new();
    private ServiceProvider? _services;
    private ShellWindowViewModel? _shellWindow;
    private ShellWindowViewModel? _uiFlushWindow;
    private Task? _disposeTask;
    private int _uiShutdown;
    private int _initialized;
    private bool _preferencesLoaded;
    private int _disposed;

    private DesktopComposition(
        DesktopCompositionOptions options,
        DaemonEndpointPathInfo endpointPaths,
        string preferencesPath,
        TimeProvider timeProvider,
        IApplicationApi api,
        IDaemonControl control,
        DaemonClient? client,
        DaemonClientOptions? clientOptions,
        bool sessionAutoStart,
        bool isTestComposition,
        IReadOnlyList<IDesktopSurface> desktopSurfaces)
    {
        _options = options;
        _preferencesPath = preferencesPath;
        EndpointPaths = endpointPaths;
        TimeProvider = timeProvider;
        Api = api;
        Control = control;
        Client = client;
        ClientOptions = clientOptions;
        IsTestComposition = isTestComposition;
        DesktopSurfaces = desktopSurfaces;
        PreferencesStore = new JsonDesktopPreferencesStore(preferencesPath);
        Theme = new ThemeService();
        State = new ApplicationStateCoordinator(
            api,
            control,
            new ApplicationStateCoordinatorOptions { TimeProvider = timeProvider });
        Board = new OperationBoard(
            api,
            new OperationBoardOptions { TimeProvider = timeProvider });
        Consent = new PlanConsentCoordinator(State);
        Session = new DaemonSessionCoordinator(
            api,
            control,
            State,
            new DaemonSessionOptions
            {
                AutoStart = sessionAutoStart,
                TimeProvider = timeProvider,
            });
        Navigation = new NavigationCoordinator(
            PreferencesStore,
            State,
            initialRoute: new LibraryRoute());

        var services = new ServiceCollection();
        services.AddSingleton(options);
        services.AddSingleton(timeProvider);
        services.AddSingleton(endpointPaths);
        services.AddSingleton<IDesktopPreferencesStore>(PreferencesStore);
        services.AddSingleton(PreferencesStore);
        services.AddSingleton(State);
        services.AddSingleton(Board);
        services.AddSingleton(Consent);
        services.AddSingleton(Session);
        services.AddSingleton(Navigation);
        services.AddSingleton(Theme);
        services.AddSingleton(api);
        services.AddSingleton(control);
        if (client is not null)
        {
            services.AddSingleton(client);
            services.AddSingleton(clientOptions!);
        }
        services.AddSingleton(_ => Shell
            ?? throw new InvalidOperationException("The desktop shell is created during InitializeAsync."));
        _services = services.BuildServiceProvider();
    }

    /// <summary>Whether this graph was built for tests over injected fakes.</summary>
    public bool IsTestComposition { get; }

    /// <summary>Trusted native surface factories available to this composition.</summary>
    public IReadOnlyList<IDesktopSurface> DesktopSurfaces { get; }

    /// <summary>Resolved shared daemon endpoint layout.</summary>
    public DaemonEndpointPathInfo EndpointPaths { get; }

    /// <summary>Clock injected into coordinators.</summary>
    public TimeProvider TimeProvider { get; }

    /// <summary>Application API peer used by Core surfaces.</summary>
    public IApplicationApi Api { get; }

    /// <summary>Daemon control peer used by session and state coordination.</summary>
    public IDaemonControl Control { get; }

    /// <summary>The single real daemon client, or null for an injected test graph.</summary>
    public DaemonClient? Client { get; }

    /// <summary>Options passed to the real daemon client, or null for an injected test graph.</summary>
    public DaemonClientOptions? ClientOptions { get; }

    /// <summary>Local preferences store.</summary>
    public JsonDesktopPreferencesStore PreferencesStore { get; }

    /// <summary>Preferences loaded during initialization.</summary>
    public DesktopPreferences Preferences { get; private set; } = new();

    /// <summary>Theme application service.</summary>
    public ThemeService Theme { get; }

    /// <summary>Shared state watch coordinator.</summary>
    public ApplicationStateCoordinator State { get; }

    /// <summary>Shared operation board and prompt queue.</summary>
    public OperationBoard Board { get; }

    /// <summary>Plan/consent coordinator bound to state.</summary>
    public PlanConsentCoordinator Consent { get; }

    /// <summary>Daemon session coordinator.</summary>
    public DaemonSessionCoordinator Session { get; }

    /// <summary>Navigation coordinator with route persistence.</summary>
    public NavigationCoordinator Navigation { get; }

    /// <summary>Toolkit-neutral shell constructed after connect and route restore.</summary>
    public ShellViewModel? Shell { get; private set; }

    /// <summary>UI-thread adapter root, created for a UI host.</summary>
    public ShellWindowViewModel? ShellWindow => _shellWindow;

    /// <summary>Dependency injection view over the already-owned instances.</summary>
    public IServiceProvider Services =>
        _services ?? throw new ObjectDisposedException(nameof(DesktopComposition));

    /// <summary>Whether initialization completed.</summary>
    public bool IsInitialized => Volatile.Read(ref _initialized) != 0;

    /// <summary>Builds production composition around one real daemon client. Injected fake API or
    /// control instances are refused; tests use <see cref="CreateForTests"/> for those.</summary>
    public static DesktopComposition CreateDefault(
        string[] args,
        DesktopCompositionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        options ??= new DesktopCompositionOptions();
        if (options.ApplicationApi is not null || options.DaemonControl is not null)
        {
            throw new InvalidOperationException(
                "Production composition always creates its own DaemonClient; fake API or control instances are test-only.");
        }
        var startup = DesktopStartupOptions.Parse(options.StartupArgs ?? args);
        var endpointPaths = options.EndpointPaths
            ?? DaemonEndpointPaths.ResolveFromEnvironment(
                profileRoot: startup.ProfileRoot,
                portableRoot: startup.PortableRoot);
        var preferencesPath = options.PreferencesPath
            ?? PlatformPaths.PreferencesFilePath(startup.ProfileRoot);
        var timeProvider = options.TimeProvider ?? TimeProvider.System;
        var launcher = options.Launcher;
        if (launcher is null)
        {
            var launcherPath = options.BundledLauncherPath ?? PlatformPaths.BundledLauncherPath();
            if (File.Exists(launcherPath))
            {
                launcher = new DaemonProcessLauncher(
                    launcherPath,
                    PlatformPaths.DaemonLogPath(endpointPaths),
                    startup.PortableRoot,
                    startup.ProfileRoot);
            }
        }
        var autoStart = options.AutoStart && launcher is not null;
        var clientOptions = new DaemonClientOptions
        {
            Paths = endpointPaths,
            ClientId = "rook.desktop",
            ClientVersion = typeof(DesktopComposition).Assembly.GetName().Version?.ToString()
                ?? "0.0.0",
            ModuleContractVersion = ModuleContract.Version.ToString(CultureInfo.InvariantCulture),
            RequiredCapabilities = DaemonCapabilities.Queries
                | DaemonCapabilities.Plans
                | DaemonCapabilities.Operations
                | DaemonCapabilities.Prompts
                | DaemonCapabilities.Cancel
                | DaemonCapabilities.StateWatch
                | DaemonCapabilities.OperationWatch
                | DaemonCapabilities.DaemonControl
                | DaemonCapabilities.Reload
                | DaemonCapabilities.Drain
                | DaemonCapabilities.Diagnostics,
            Launcher = launcher,
            AutoStart = autoStart,
        };
        var client = new DaemonClient(clientOptions);
        return new DesktopComposition(
            options,
            endpointPaths,
            preferencesPath,
            timeProvider,
            api: client,
            control: client,
            client,
            clientOptions,
            sessionAutoStart: autoStart,
            isTestComposition: false,
            desktopSurfaces: options.DesktopSurfaces ?? BundledDesktopSurfaces.Create());
    }

    /// <summary>Builds a test graph over an injected API/control pair with the same coordinators
    /// and shell as production. The injected pair is never used by production composition.</summary>
    public static DesktopComposition CreateForTests(
        IApplicationApi api,
        IDaemonControl control,
        DesktopCompositionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(control);
        options ??= new DesktopCompositionOptions();
        var startup = DesktopStartupOptions.Parse(options.StartupArgs);
        var endpointPaths = options.EndpointPaths
            ?? DaemonEndpointPaths.Resolve(
                OperatingSystem.IsWindows(),
                profileRoot: Path.Combine(
                    Path.GetTempPath(),
                    "rook-desktop-test-" + Guid.NewGuid().ToString("N")),
                portableRoot: null,
                socketOverride: null,
                xdgRuntimeDir: null,
                xdgDataHome: null,
                home: null,
                localAppData: null);
        var preferencesPath = options.PreferencesPath
            ?? Path.Combine(endpointPaths.RuntimeRoot, "desktop.json");
        var timeProvider = options.TimeProvider ?? TimeProvider.System;
        return new DesktopComposition(
            options with
            {
                StartupArgs = null,
                ApplicationApi = api,
                DaemonControl = control,
            },
            endpointPaths,
            preferencesPath,
            timeProvider,
            api,
            control,
            client: null,
            clientOptions: null,
            sessionAutoStart: options.AutoStart,
            isTestComposition: true,
            desktopSurfaces: options.DesktopSurfaces ?? BundledDesktopSurfaces.Create());
    }

    internal async Task LoadWindowPreferencesAsync(CancellationToken ct)
    {
        if (_preferencesLoaded) return;
        Preferences = await PreferencesStore.LoadAsync(ct).ConfigureAwait(false);
        _preferencesLoaded = true;
    }

    /// <summary>Loads preferences, probes/connects the daemon, restores the saved route and only
    /// then constructs the shell so its constructor-time route activation runs against the
    /// established session and stamp. Unavailable and restart-required endpoints still produce a
    /// shell with visible typed errors and explicit Start/Retry actions.</summary>
    public Task InitializeAsync(CancellationToken ct = default) => InitializeAsync(ct, null);

    internal async Task InitializeAsync(CancellationToken ct, int? expectedHostPid)
    {
        if (Interlocked.Exchange(ref _initialized, 1) != 0)
            return;
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await LoadWindowPreferencesAsync(ct).ConfigureAwait(false);
        var legacyPlayPreference = string.Equals(Preferences.LastRoute, "play", StringComparison.Ordinal);
        Theme.Apply(Preferences.ThemeId, Avalonia.Application.Current);
        PresentedError? connectFailure = null;
        try
        {
            await Session.ConnectAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            connectFailure = ErrorPresenter.Present(exception);
        }
        if (expectedHostPid is { } pid &&
            (Session.Status is not { Running: true, PidAlive: true, Snapshot: { } snapshot } status
             || status.Pid != pid || snapshot.Pid != pid
             || snapshot.WireVersion != DaemonWire.WireVersion
             || snapshot.ModuleContractVersion != ModuleContract.Version.ToString(CultureInfo.InvariantCulture)))
        {
            throw new InvalidOperationException("The development daemon did not match the supervised host.");
        }
        try
        {
            await Navigation.RestoreAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            connectFailure ??= ErrorPresenter.Present(exception);
        }
        if (legacyPlayPreference)
        {
            Preferences = Preferences with
            {
                LastRoute = ShellRouteCodec.ToToken(new LibraryRoute()),
                PresentationMode = ShellPresentationModes.Play,
            };
        }
        var shell = new ShellViewModel(Session, Board, Navigation, Consent, State);
        if (connectFailure is not null)
            shell.ShowError(connectFailure);
        else if (Navigation.LastError is { } navigationError)
            shell.ShowError(navigationError);
        Shell = shell;
    }

    // Restored game and settings routes need the module rail too. Wait for the
    // local overview or a typed failure, never for Discover's network I/O.
    internal async Task PrepareFirstFrameAsync(CancellationToken ct)
    {
        if (Session.State is not (DaemonConnectionState.Ready or DaemonConnectionState.Draining))
            return;
        var library = Shell!.Library;
        if (library.HasLoaded || library.Error is not null) return;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Observe()
        {
            if (library.HasLoaded || !library.IsLoading)
                ready.TrySetResult();
        }
        library.Changed += Observe;
        try
        {
            if (!library.IsLoading && !library.HasLoaded && library.Error is null)
                _ = library.EnsureLoadedAsync(ct);
            Observe();
            await ready.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            library.Changed -= Observe;
        }
    }

    /// <summary>Creates the UI-thread adapter root over the initialized shell. Must be called on
    /// the UI thread; headless tests call it from an Avalonia test thread.</summary>
    public ShellWindowViewModel CreateShellWindowViewModel(ExternalLinkService? externalLinks = null)
    {
        if (Shell is null)
            throw new InvalidOperationException("InitializeAsync must complete before creating the window view model.");
        if (_shellWindow is not null)
            return _shellWindow;
        var gate = new UiThreadGate();
        var window = new ShellWindowViewModel(
            Shell,
            PreferencesStore,
            Preferences,
            Theme,
            gate,
            externalLinks ?? new ExternalLinkService(),
            DesktopSurfaces);
        _shellWindow = window;
        return window;
    }

    /// <summary>Awaits any pending preference write started by window close or theme change.</summary>
    public Task FlushPreferencesAsync() =>
        (_shellWindow ?? _uiFlushWindow)?.FlushPreferencesAsync() ?? Task.CompletedTask;

    /// <summary>Disposes Avalonia-bound projections synchronously when the caller is already on
    /// the UI thread. Production shutdown calls this before blocking the UI thread on the
    /// composition's remaining asynchronous disposal.</summary>
    internal void DisposeUiSynchronouslyIfOnUiThread()
    {
        if (!Dispatcher.UIThread.CheckAccess())
            return;
        if (_shellWindow is null)
            return;
        ShutdownUiCore();
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Task task;
        TaskCompletionSource? owner = null;
        lock (_disposeGate)
        {
            if (_disposeTask is null)
            {
                owner = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _disposeTask = owner.Task;
            }
            task = _disposeTask;
        }
        if (owner is not null)
            _ = DisposeOwnedAsync(owner);
        return new ValueTask(task);
    }

    private async Task DisposeOwnedAsync(TaskCompletionSource completion)
    {
        try
        {
            await DisposeCoreAsync().ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
    }

    private async Task DisposeCoreAsync()
    {
        Volatile.Write(ref _disposed, 1);
        if (Volatile.Read(ref _uiShutdown) == 0)
        {
            if (_shellWindow is null)
            {
                // No Avalonia-bound projections exist; Shell and Navigation are toolkit-neutral.
                ShutdownUiCore();
            }
            else if (Dispatcher.UIThread.CheckAccess())
            {
                ShutdownUiCore();
            }
            else
            {
                await RunOnUiThreadAsync(ShutdownUiCore).ConfigureAwait(false);
            }
        }
        var window = Interlocked.Exchange(ref _uiFlushWindow, null);
        if (window is not null)
        {
            try
            {
                await window.FlushPreferencesAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
            }
        }
        await Board.DisposeAsync().ConfigureAwait(false);
        await State.DisposeAsync().ConfigureAwait(false);
        if (Client is not null)
            await Client.DisposeAsync().ConfigureAwait(false);
        _services = null;
    }

    private void ShutdownUiCore()
    {
        if (Interlocked.Exchange(ref _uiShutdown, 1) != 0)
            return;
        var window = _shellWindow;
        _shellWindow = null;
        _uiFlushWindow = window;
        var shell = Shell;
        Shell = null;
        window?.Dispose();
        shell?.Dispose();
        Navigation.Dispose();
    }

    private static async Task RunOnUiThreadAsync(Action action)
    {
        var dispatcher = Dispatcher.UIThread;
        if (dispatcher.CheckAccess())
        {
            action();
            return;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.Post(
            () =>
            {
                try
                {
                    action();
                    completion.TrySetResult();
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            },
            DispatcherPriority.Normal);
        await completion.Task.ConfigureAwait(false);
    }

    /// <summary>The preferences path this composition reads and writes.</summary>
    public string PreferencesPath => _preferencesPath;
}
