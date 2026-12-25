using System.Globalization;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Composition;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.Views;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Preferences;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.Gallery;

internal static class Program
{
    private const string Usage =
        """
        Usage: Rook.Desktop.Gallery --out DIR [--themes light,dark] [--only name1,name2]
                                    [--size WIDTHxHEIGHT] [--scale 1|1.25|1.5|2]
               Rook.Desktop.Gallery --preview [--only story] [--themes dark|light] [--size WIDTHxHEIGHT]
               Rook.Desktop.Gallery --list

        Renders deterministic Avalonia screen stories with Skia headless rendering.
        --preview opens a native window using temporary data. Default: library-grid, dark.
        --size uses logical DIPs (minimum 900x600); --scale selects the DPI scale.
        """;

    [STAThread]
    private static int Main(string[] args)
    {
        if (!TryParse(args, out var options, out var error))
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine(Usage);
            return 2;
        }
        if (options.ShowHelp)
        {
            Console.WriteLine(Usage);
            return 0;
        }
        if (options.List)
        {
            foreach (var story in BuildStories())
                Console.WriteLine(story.Name);
            return 0;
        }
        if (options.Output is null && !options.Preview)
        {
            Console.Error.WriteLine("--out DIR is required unless --list is used.");
            return 2;
        }

        try
        {
            if (options.Preview)
            {
                // No classic application lifetime: the production app must not start a daemon.
                Rook.Desktop.App.Program.BuildAvaloniaApp().SetupWithoutStarting();
                using var lifetime = new CancellationTokenSource();
                var preview = RunAsync(options);
                preview.GetAwaiter().OnCompleted(lifetime.Cancel);
                Dispatcher.UIThread.MainLoop(lifetime.Token);
                preview.GetAwaiter().GetResult();
                return 0;
            }
            AppBuilder.Configure<Rook.Desktop.App.App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());

            var work = RunAsync(options);
            while (!work.IsCompleted)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(1);
            }
            work.GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static async Task RunAsync(GalleryOptions options)
    {
        using var assets = new TempDirectory();
        var concept = new Lazy<ConceptLibrary>(() => new(assets));
        var stories = BuildStories();
        if (options.Only.Count > 0)
        {
            stories = stories
                .Where(story => options.Only.Contains(story.Name, StringComparer.Ordinal))
                .ToList();
            if (stories.Count == 0)
                throw new InvalidOperationException("No gallery stories matched --only.");
        }

        if (options.Preview)
        {
            var story = options.Only.Count == 0 ? ShelfStory("grid") : stories.Single();
            await ShowAsync(story, options.Themes.Single(), null, options, concept).ConfigureAwait(true);
            return;
        }

        var output = Path.GetFullPath(options.Output!);
        Directory.CreateDirectory(output);
        foreach (var story in stories)
        {
            foreach (var theme in options.Themes)
            {
                var path = Path.Combine(output, $"{story.Name}-{theme}.png");
                await ShowAsync(story, theme, path, options, concept).ConfigureAwait(true);
                Console.WriteLine($"wrote {path}");
            }
        }
    }

    private static async Task ShowAsync(
        GalleryStory story,
        string theme,
        string? path,
        GalleryOptions options,
        Lazy<ConceptLibrary> concept)
    {
        var api = new ScriptedApplicationApi();
        story.Configure?.Invoke(api);
        using var temp = new TempDirectory();
        var preferences = new DesktopPreferences { ThemeId = theme };
        if (story.Mode is { } mode)
        {
            var configured = concept.Value.Configure(api, mode);
            preferences = preferences with { Library = configured.Library, Layout = configured.Layout };
        }
        if (options.Size is { } size)
            preferences = preferences with { WindowWidth = size.Width, WindowHeight = size.Height };
        var store = new JsonDesktopPreferencesStore(temp.File("desktop.json"));
        await store.SaveAsync(preferences).ConfigureAwait(true);
        await using var host = await UiTestHost.CreateAsync(api, temp: temp, preferencesPath: store.FilePath,
            links: new RecordingExternalLinkService(),
            options: story.Companion is null ? null : new DesktopCompositionOptions { DesktopSurfaces = [story.Companion] })
            .ConfigureAwait(true);
        var window = host.Window
            ?? throw new InvalidOperationException($"Story {story.Name} did not create a window.");
        if (path is null)
        {
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            window.Title = "Rook — Design preview";
            window.Classes.Add("motion");
            if (story.Activate is not null)
                await story.Activate(host).ConfigureAwait(true);
            await closed.Task.ConfigureAwait(true);
            return;
        }
        var face = new Typeface(window.FontFamily).GlyphTypeface;
        if (face.FamilyName != "Inter")
            throw new InvalidOperationException($"Expected Inter for reproducible screenshots, resolved {face.FamilyName}.");
        if (options.Scale != 1d)
        {
            window.SetRenderScaling(options.Scale);
            await host.PumpAsync().ConfigureAwait(true);
        }
        if (story.Activate is not null)
            await story.Activate(host).ConfigureAwait(true);
        await host.PumpAsync().ConfigureAwait(true);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        if (story.Mode is not null)
        {
            // Wait for the real asynchronous image decoder, not a timing-dependent frame count.
            await host.PumpUntilAsync(() => window.GetVisualDescendants().OfType<GameArtwork>()
                .All(art => !art.IsEffectivelyVisible || art.HasImage)).ConfigureAwait(true);
        }
        using var frame = window.CaptureRenderedFrame()
            ?? throw new InvalidOperationException($"Story {story.Name} produced no rendered frame.");
        var expected = PixelSize.FromSize(new Size(preferences.WindowWidth, preferences.WindowHeight), options.Scale);
        if (frame.PixelSize != expected)
            throw new InvalidOperationException($"{story.Name}: expected {expected} pixels, captured {frame.PixelSize}.");
        frame.Save(path, PngBitmapEncoderOptions.Default);
        Console.WriteLine($"rendered {story.Name} ({theme}) {frame.PixelSize.Width}x{frame.PixelSize.Height}");
    }

    private static GalleryStory ShelfStory(string mode) => new(
        "library-" + mode, null,
        static host => host.AwaitProjectedAsync(host.Shell.LastLibraryActivation, () => host.ViewModel.Library.HasLoaded),
        mode);

    private static IReadOnlyList<GalleryStory> BuildStories() =>
    [
        new(
            "overview",
            static api =>
            {
                var ready = WorkspaceTestData.Card(
                    "eco:example",
                    displayName: "Example Game",
                    instances:
                    [
                        new LauncherInstanceView(
                            Id: "main",
                            Name: "Main",
                            GameId: "eco:example",
                            GameVersion: "1.0",
                            Selected: true,
                            Installed: true,
                            PendingInstall: false,
                            AccountId: null)
                        {
                            Facts = new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["loader"] = "standard",
                                ["memory"] = "512-4096 MiB",
                            },
                        },
                    ]) with { Summary = "Ready to launch." };
                var draft = WorkspaceTestData.Card(
                    "eco:example-draft",
                    displayName: "Example Draft",
                    ready: false,
                    installState: "missing",
                    steps: [new GameReadinessStep("Setup", false)]) with { Summary = "Finish setup before launching." };
                api.GetOverview = (_, _) => Task.FromResult(
                    WorkspaceTestData.Snapshot(
                        [ready, draft],
                        accounts: [WorkspaceTestData.Account("acct-1", selected: true)],
                        selectedAccountId: "acct-1"));
            },
            static async host =>
            {
                host.ViewModel.NavigateOverviewCommand.Execute(null);
                await host.PumpUntilAsync(() =>
                    host.ViewModel.Overview.HasLoaded && host.ViewModel.Overview.Games.Count == 2);
            }),
        new(
            "game-workspace",
            static api =>
            {
                UiTestHost.ConfigureWorkspace(api, "eco:example");
                var card = WorkspaceTestData.Card("eco:example", displayName: "Example Game");
                api.GetOverview = (_, _) => Task.FromResult(
                    WorkspaceTestData.Snapshot(
                        [card],
                        accounts: [WorkspaceTestData.Account("acct-1", selected: true)],
                        selectedAccountId: "acct-1"));
                api.GetGame = (id, _) => Task.FromResult(card with { GameId = id });
                api.GetLastInstanceDiagnostics = static (_, _, _) =>
                    Task.FromResult<InstanceDiagnosticsReport?>(null);
                api.QueryInstanceDiagnostics = static (_, _) => Task.FromResult(
                    new InstanceDiagnosticsReport(
                        "eco:example",
                        "default",
                        WorkspaceTestData.At,
                        [new InstanceDiagnosticSource("log", "session-log", "latest.log")],
                        [],
                        [],
                        false,
                        false,
                        false,
                        null,
                        null,
                        null,
                        null,
                        "gen-1",
                        0,
                        "epoch-1"));
            },
            static async host =>
            {
                host.ViewModel.NavigateOverviewCommand.Execute(null);
                await host.PumpUntilAsync(() =>
                    host.ViewModel.Overview.HasLoaded && host.ViewModel.Overview.Games.Count == 1);
                host.ViewModel.Overview.Games[0].OpenCommand.Execute(null);
                await host.AwaitProjectedAsync(
                    host.Shell.LastGameActivation,
                    () => host.ViewModel.IsGameActive
                        && host.ViewModel.Workspace.HasLoadedWorkspace);
            }),
        new(
            "modules",
            static _ => { },
            static async host =>
            {
                host.ViewModel.NavigateModulesCommand.Execute(null);
                await host.AwaitProjectedAsync(
                    host.Shell.LastModulesActivation,
                    () => host.ViewModel.IsModulesActive
                        && host.ViewModel.Modules.HasLoadedInstalled);
            }),
        new(
            "operations",
            static _ => { },
            static async host =>
            {
                host.ViewModel.NavigateOperationsCommand.Execute(null);
                await host.AwaitProjectedAsync(
                    host.Shell.LastOperationsActivation,
                    () => host.ViewModel.IsOperationsActive
                        && host.ViewModel.Operations.HasLoaded);
            }),
        new(
            "settings",
            static _ => { },
            static async host =>
            {
                host.ViewModel.NavigateSettingsCommand.Execute(null);
                await host.AwaitProjectedAsync(
                    host.Shell.LastSettingsActivation,
                    () => host.ViewModel.IsSettingsActive
                        && host.ViewModel.Settings.HasLoaded);
            }),
        new(
            "doctor",
            static _ => { },
            static async host =>
            {
                host.ViewModel.NavigateDiagnosticsCommand.Execute(null);
                await host.AwaitProjectedAsync(
                    host.Shell.LastDiagnosticsActivation,
                    () => host.ViewModel.IsDiagnosticsActive
                        && host.ViewModel.Doctor.HasLoaded);
            }),
        new(
            "library",
            static api =>
            {
                var primary = WorkspaceTestData.Card(
                    "eco:example",
                    displayName: "Example Game",
                    instances:
                    [
                        new LauncherInstanceView(
                            Id: "main",
                            Name: "Main",
                            GameId: "eco:example",
                            GameVersion: "1.0",
                            Selected: true,
                            Installed: true,
                            PendingInstall: false,
                            AccountId: null),
                    ]) with
                {
                    Summary = "Installed example game.",
                };
                var secondary = WorkspaceTestData.Card(
                    "eco:sandbox",
                    displayName: "Example Sandbox") with
                {
                    Summary = "Installed example sandbox.",
                };
                api.GetOverview = (_, _) => Task.FromResult(
                    WorkspaceTestData.Snapshot(
                        [primary, secondary],
                        accounts: [WorkspaceTestData.Account("acct-1", selected: true)],
                        selectedAccountId: "acct-1"));
            },
            static async host =>
            {
                host.ViewModel.NavigateLibraryCommand.Execute(null);
                await host.AwaitProjectedAsync(
                    host.Shell.LastLibraryActivation,
                    () => host.ViewModel.IsLibraryActive
                        && host.ViewModel.Library.HasLoaded
                        && host.ViewModel.Library.InstalledGames.Count == 2);
            }),
        new("desktop-queues", static api =>
        {
            var queues = new ModuleSurface("sample.queues", "Queues",
            [
                new("sample.today", "Today", [new("a", "Artwork"), new("b", "Translations"), new("c", "Soundtrack")]),
                new("sample.later", "Later", [new("d", "High resolution textures")]),
                new("sample.done", "Completed", [new("e", "Fonts"), new("f", "Subtitles")]),
            ]);
            api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [queues]));
        }, static async host =>
        {
            await host.PumpUntilAsync(() => host.ViewModel.SurfaceScreens.Count == 1);
            host.ViewModel.SurfaceScreens.Single().Open.Execute(null);
            await host.PumpUntilAsync(() => host.ViewModel.HasNativeSurface);
        }, Companion: new Sample.Shelf.Queues()),
        ShelfStory("grid"),
        ShelfStory("portrait"),
        ShelfStory("below"),
        ShelfStory("flat"),
        ShelfStory("list"),
        ShelfStory("table"),
        new("play", null, static async host =>
        {
            host.ViewModel.NavigatePlayCommand.Execute(null);
            await host.AwaitProjectedAsync(host.Shell.LastLibraryActivation,
                () => host.ViewModel.IsPlayMode
                    && host.ViewModel.IsPlayActive
                    && host.ViewModel.Library.HasLoaded);
        }, "grid"),
        new("extensions", null, static async host =>
        {
            host.ViewModel.NavigateLibraryCommand.Execute(null);
            await host.AwaitProjectedAsync(
                host.Shell.LastLibraryActivation,
                () => host.ViewModel.Library.HasLoaded
                    && host.Shell.Library.Surfaces.Any(surface => surface.Id == "gallery.extensions"));
            host.ViewModel.Navigate(new SurfaceRoute("gallery.extensions"));
            await host.AwaitProjectedAsync(
                host.Shell.LastSurfaceActivation,
                () => host.ViewModel.IsSurfaceActive
                    && host.ViewModel.Surface.SurfaceId == "gallery.extensions"
                    && host.ViewModel.Surface.Sections.Count > 0);
        }, "extensions"),
        new("discover", null, static async host =>
        {
            host.ViewModel.NavigateDiscoverCommand.Execute(null);
            await host.AwaitProjectedAsync(host.Shell.LastDiscoverActivation,
                () => host.ViewModel.IsDiscoverActive && host.ViewModel.Discover.HasLoaded);
        }, "discover"),
        new(
            "library-empty",
            static api =>
            {
                api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([]));
            },
            static async host =>
            {
                host.ViewModel.NavigateLibraryCommand.Execute(null);
                await host.AwaitProjectedAsync(
                    host.Shell.LastLibraryActivation,
                    () => host.ViewModel.IsLibraryActive
                        && host.ViewModel.Library.HasLoaded
                        && host.ViewModel.Library.IsEmpty);
            }),
    ];

    private static bool TryParse(
        string[] args,
        out GalleryOptions options,
        out string error)
    {
        options = new GalleryOptions(null, ["light", "dark"], [], null, 1d, false, false);
        error = string.Empty;
        string? output = null;
        var themes = new List<string>();
        var only = new List<string>();
        GallerySize? size = null;
        var scale = 1d;
        var list = false;
        var preview = false;
        var help = false;
        for (var index = 0; index < args.Length; index++)
        {
            var arg = args[index];
            switch (arg)
            {
                case "--preview":
                    preview = true;
                    break;
                case "--out":
                    if (++index >= args.Length)
                    {
                        error = "--out needs a directory.";
                        return false;
                    }
                    output = args[index];
                    break;
                case "--themes":
                    if (++index >= args.Length)
                    {
                        error = "--themes needs a comma-separated list.";
                        return false;
                    }
                    themes.Clear();
                    themes.AddRange(args[index].Split(',', StringSplitOptions.RemoveEmptyEntries));
                    break;
                case "--only":
                    if (++index >= args.Length)
                    {
                        error = "--only needs a comma-separated list.";
                        return false;
                    }
                    only.Clear();
                    only.AddRange(args[index].Split(',', StringSplitOptions.RemoveEmptyEntries));
                    break;
                case "--size":
                    if (++index >= args.Length)
                    {
                        error = "--size needs WIDTHxHEIGHT.";
                        return false;
                    }
                    if (!TryParseSize(args[index], out var width, out var height))
                    {
                        error = $"--size must be WIDTHxHEIGHT in DIPs (minimum 900x600): {args[index]}";
                        return false;
                    }
                    size = new GallerySize(width, height);
                    break;
                case "--scale":
                    if (++index >= args.Length)
                    {
                        error = "--scale needs a DPI scale.";
                        return false;
                    }
                    if (!TryParseScale(args[index], out scale))
                    {
                        error = $"--scale must be one of 1, 1.25, 1.5 or 2: {args[index]}";
                        return false;
                    }
                    break;
                case "--list":
                    list = true;
                    break;
                case "--help":
                case "-h":
                    help = true;
                    break;
                default:
                    error = $"Unknown argument: {arg}";
                    return false;
            }
        }
        if (preview && (output is not null || scale != 1 || only.Count > 1 || themes.Count > 1))
        {
            error = "--preview accepts one story and one theme, without --out or --scale.";
            return false;
        }
        if (preview && themes.Count == 0)
            themes.Add("dark");
        if (themes.Count == 0)
            themes.AddRange(["light", "dark"]);
        foreach (var theme in themes)
        {
            if (theme is not ("light" or "dark"))
            {
                error = $"Unknown theme: {theme}";
                return false;
            }
        }
        options = new GalleryOptions(output, themes, only, size, scale, list, help, preview);
        return true;
    }

    private static bool TryParseSize(string value, out int width, out int height)
    {
        width = 0;
        height = 0;
        var parts = value.Split('x');
        return parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out width)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out height)
            && width is >= 900 and <= 10000
            && height is >= 600 and <= 10000;
    }

    private static bool TryParseScale(string value, out double scale)
    {
        if (double.TryParse(
                value,
                NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out var parsed)
            && (parsed == 1d || parsed == 1.25d || parsed == 1.5d || parsed == 2d))
        {
            scale = parsed;
            return true;
        }
        scale = 1d;
        return false;
    }

    private sealed record GallerySize(int Width, int Height);

    private sealed record GalleryOptions(
        string? Output,
        IReadOnlyList<string> Themes,
        IReadOnlyList<string> Only,
        GallerySize? Size,
        double Scale,
        bool List,
        bool ShowHelp,
        bool Preview = false);

    private sealed record GalleryStory(
        string Name,
        Action<ScriptedApplicationApi>? Configure,
        Func<UiTestHost, Task>? Activate = null,
        string? Mode = null,
        IDesktopSurface? Companion = null);

    private sealed class DispatcherSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) =>
            Dispatcher.UIThread.Post(() => d(state));
    }
}
