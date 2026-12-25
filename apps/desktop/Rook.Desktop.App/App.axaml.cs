using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Re.Daemon.Protocol;
using Rook.Desktop.App.Composition;
using Rook.Desktop.App.Views;
using Rook.Desktop.Core.Errors;

namespace Rook.Desktop.App;

/// <summary>Application object. Production desktop startup creates the composition only for the
/// classic desktop lifetime; headless tests attach their own composition and windows.</summary>
public partial class App : Application
{
    private static DesktopComposition? _composition;
    private static Task? _initialization;
    private static CancellationTokenSource? _initializationCts;
    private static readonly object CompositionGate = new();

    /// <summary>The live desktop composition, when started through the classic desktop lifetime.</summary>
    internal static DesktopComposition? Composition
    {
        get
        {
            lock (CompositionGate)
                return _composition;
        }
    }

    /// <summary>Disposes the live desktop composition once, awaiting the shell's ordered shutdown.</summary>
    internal static async Task DisposeCompositionAsync()
    {
        DesktopComposition? composition;
        Task? initialization;
        CancellationTokenSource? initializationCts;
        lock (CompositionGate)
        {
            composition = _composition;
            initialization = _initialization;
            initializationCts = _initializationCts;
            _composition = null;
            _initialization = null;
            _initializationCts = null;
        }
        if (initializationCts is not null)
        {
            try
            {
                initializationCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
        // Program.Main blocks the UI thread after the classic lifetime exits. Complete any
        // Avalonia-bound cleanup synchronously on this thread before the remaining disposal can
        // resume on the thread pool without a pumping dispatcher.
        composition?.DisposeUiSynchronouslyIfOnUiThread();
        if (initialization is not null)
        {
            try
            {
                await initialization.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
            }
        }
        initializationCts?.Dispose();
        if (composition is not null)
            await composition.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Builds the production composition, routing malformed startup arguments and other
    /// creation failures into the same typed startup failure presentation as later failures.</summary>
    internal static DesktopComposition? TryCreateComposition(
        string[] args,
        out PresentedError? failure)
    {
        try
        {
            failure = null;
            return DesktopComposition.CreateDefault(args);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            failure = ErrorPresenter.Present(exception);
            return null;
        }
    }

    /// <summary>Registers a startup graph for the shutdown regression tests.</summary>
    internal static void RegisterStartupForTests(
        DesktopComposition composition,
        Task initialization,
        CancellationTokenSource initializationCts)
    {
        ArgumentNullException.ThrowIfNull(composition);
        ArgumentNullException.ThrowIfNull(initialization);
        ArgumentNullException.ThrowIfNull(initializationCts);
        lock (CompositionGate)
        {
            _composition = composition;
            _initialization = initialization;
            _initializationCts = initializationCts;
        }
    }

    /// <inheritdoc />
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <inheritdoc />
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            StartDesktop(desktop);
        base.OnFrameworkInitializationCompleted();
    }

    private static void StartDesktop(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var composition = TryCreateComposition(desktop.Args ?? [], out var createFailure);
        if (composition is null)
        {
            var failed = BuildStartupFailureWindow(createFailure!);
            desktop.MainWindow = failed;
            failed.Show();
            return;
        }
        var cts = new CancellationTokenSource();
        var preferences = composition.LoadWindowPreferencesAsync(cts.Token);
        var supervised = Environment.GetEnvironmentVariable("ROOK_DEV_WAIT_FOR_HOST") == "1";
        if (supervised)
            Environment.SetEnvironmentVariable("ROOK_DEV_WAIT_FOR_HOST", null);
        // Let Avalonia, the daemon and the first call's JSON metadata initialize
        // concurrently. Neither task needs a mapped window or a pumping dispatcher.
        var protocol = Task.Run(() =>
        {
            _ = DaemonProtocolJsonContext.Default.DaemonCall;
            _ = DaemonProtocolJsonContext.Default.DaemonReply;
        }, cts.Token);
        var backend = Task.WhenAll(protocol, Task.Run(async () =>
        {
            int? expectedPid = supervised ? await ReadHostPidAsync(cts.Token).ConfigureAwait(false) : null;
            await preferences.ConfigureAwait(false);
            await composition.InitializeAsync(cts.Token, expectedPid).ConfigureAwait(false);
            await composition.PrepareFirstFrameAsync(cts.Token).ConfigureAwait(false);
        }, cts.Token));
        var window = new MainWindow();
        lock (CompositionGate)
        {
            _composition = composition;
            _initializationCts = cts;
            _initialization = null;
        }
        desktop.ShutdownRequested += (_, _) => cts.Cancel();
        desktop.Exit += (_, _) => cts.Cancel();
        var initialization = InitializeDesktopAsync(desktop, composition, window, preferences, backend, supervised, cts);
        lock (CompositionGate)
            _initialization = initialization;
    }

    private static async Task<int> ReadHostPidAsync(CancellationToken ct)
    {
        // Unix console reads may block synchronously. Closing the window must
        // release shutdown even when the parent hasn't signalled yet.
        var signal = await Task.Run(() =>
        {
            using var input = new StreamReader(Console.OpenStandardInput());
            return input.ReadLine();
        }, ct).WaitAsync(ct).ConfigureAwait(false);
        return int.TryParse(signal, out var pid) && pid > 0
            ? pid
            : throw new InvalidOperationException("The development host stopped during startup.");
    }

    private static Window BuildStartupFailureWindow(PresentedError presented) => new()
    {
        Title = "Rook — startup failed",
        Width = 560,
        Height = 260,
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = "The Rook desktop shell could not start.",
                    FontWeight = FontWeight.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                },
                new TextBlock
                {
                    Text = presented.Message,
                    TextWrapping = TextWrapping.Wrap,
                },
            },
        },
    };

    private static async Task InitializeDesktopAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        DesktopComposition composition,
        MainWindow window,
        Task preferences,
        Task backend,
        bool supervised,
        CancellationTokenSource cts)
    {
        var ct = cts.Token;
        void OnStartupClosed(object? sender, EventArgs args) => cts.Cancel();
        window.Closed += OnStartupClosed;
        try
        {
            // Keep one native window and swap the root content in one UI turn.
            // A second native window can obscure the splash before its first paint.
            var workspace = window.Content;
            var startup = new StartupView();
            if (supervised)
                startup.SetStatus("Starting services…");
            window.Content = startup;
            await preferences.ConfigureAwait(false);
            await RunOnUiThreadAsync(() =>
            {
                desktop.MainWindow = window;
                window.ShowStartup(composition.Preferences);
            }, ct).ConfigureAwait(false);
            await backend.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await RunOnUiThreadAsync(
                () =>
                {
                    ct.ThrowIfCancellationRequested();
                    window.OpenWorkspace(composition.CreateShellWindowViewModel(), workspace);
                },
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (ct.IsCancellationRequested)
                return;
            try
            {
                await RunOnUiThreadAsync(
                    () =>
                    {
                        if (ct.IsCancellationRequested)
                            return;
                        var failed = BuildStartupFailureWindow(ErrorPresenter.Present(exception));
                        desktop.MainWindow = failed;
                        failed.Show();
                        window.Closed -= OnStartupClosed;
                        window.Close();
                    },
                    ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
        }
        finally
        {
            // Also join when cancellation interrupted the window handoff first.
            if (!backend.IsCompleted)
            {
                await cts.CancelAsync().ConfigureAwait(false);
                await backend.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            window.Closed -= OnStartupClosed;
        }
    }

    private static async Task RunOnUiThreadAsync(Action action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var dispatcher = Dispatcher.UIThread;
        if (dispatcher.CheckAccess())
        {
            action();
            return;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = ct.Register(() => completion.TrySetCanceled(ct));
        dispatcher.Post(
            () =>
            {
                if (ct.IsCancellationRequested)
                {
                    completion.TrySetCanceled(ct);
                    return;
                }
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
}
