using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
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
        var startup = CreateStartupWindow();
        var cts = new CancellationTokenSource();
        lock (CompositionGate)
        {
            _composition = composition;
            _initializationCts = cts;
            _initialization = null;
        }
        desktop.ShutdownRequested += (_, _) => cts.Cancel();
        desktop.Exit += (_, _) => cts.Cancel();
        desktop.MainWindow = startup;
        startup.Show();
        var initialization = InitializeDesktopAsync(desktop, composition, startup, cts);
        lock (CompositionGate)
            _initialization = initialization;
    }

    private static Window CreateStartupWindow() => new()
    {
        Title = "Rook",
        Width = 420,
        Height = 180,
        Content = new TextBlock
        {
            Text = "Starting the Rook desktop shell...",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brushes.LightGray,
        },
    };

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
        Window startup,
        CancellationTokenSource cts)
    {
        var ct = cts.Token;
        var startupReplaced = false;
        void OnStartupClosed(object? sender, EventArgs args)
        {
            if (!startupReplaced)
                cts.Cancel();
        }
        startup.Closed += OnStartupClosed;
        try
        {
            await composition.InitializeAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await RunOnUiThreadAsync(
                () =>
                {
                    ct.ThrowIfCancellationRequested();
                    var windowViewModel = composition.CreateShellWindowViewModel();
                    var window = new MainWindow
                    {
                        DataContext = windowViewModel,
                    };
                    windowViewModel.AttachTopLevel(window);
                    desktop.MainWindow = window;
                    window.Show();
                    startupReplaced = true;
                    startup.Close();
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
                        startupReplaced = true;
                        startup.Close();
                    },
                    ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
        }
        finally
        {
            startup.Closed -= OnStartupClosed;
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
