using System.Globalization;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Core.Preferences;

namespace Rook.Desktop.Gallery;

internal static class Program
{
    private const string Usage =
        """
        Usage: Rook.Desktop.Gallery --out DIR [--themes light,dark] [--only name1,name2]
                                    [--size WIDTHxHEIGHT] [--scale 1|1.25|1.5|2]
               Rook.Desktop.Gallery --list

        Renders deterministic Avalonia screen stories with Skia headless rendering.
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
        if (options.Output is null)
        {
            Console.Error.WriteLine("--out DIR is required unless --list is used.");
            return 2;
        }

        try
        {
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
        var output = Path.GetFullPath(options.Output!);
        Directory.CreateDirectory(output);
        var stories = BuildStories();
        if (options.Only.Count > 0)
        {
            stories = stories
                .Where(story => options.Only.Contains(story.Name, StringComparer.Ordinal))
                .ToList();
            if (stories.Count == 0)
                throw new InvalidOperationException("No gallery stories matched --only.");
        }

        foreach (var story in stories)
        {
            foreach (var theme in options.Themes)
            {
                var path = Path.Combine(output, $"{story.Name}-{theme}.png");
                await CaptureAsync(story, theme, path, options).ConfigureAwait(true);
                Console.WriteLine($"wrote {path}");
            }
        }
    }

    private static async Task CaptureAsync(
        GalleryStory story,
        string theme,
        string path,
        GalleryOptions options)
    {
        var api = new ScriptedApplicationApi();
        story.Configure(api);
        using var temp = new TempDirectory();
        var preferences = new DesktopPreferences { ThemeId = theme };
        if (options.Size is { } size)
            preferences = preferences with { WindowWidth = size.Width, WindowHeight = size.Height };
        var store = new JsonDesktopPreferencesStore(temp.File("desktop.json"));
        await store.SaveAsync(preferences).ConfigureAwait(true);
        await using var host = await UiTestHost.CreateAsync(api, temp: temp, preferencesPath: store.FilePath)
            .ConfigureAwait(true);
        var window = host.Window
            ?? throw new InvalidOperationException($"Story {story.Name} did not create a window.");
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
        using var frame = window.CaptureRenderedFrame()
            ?? throw new InvalidOperationException($"Story {story.Name} produced no rendered frame.");
        var expected = PixelSize.FromSize(new Size(preferences.WindowWidth, preferences.WindowHeight), options.Scale);
        if (frame.PixelSize != expected)
            throw new InvalidOperationException($"{story.Name}: expected {expected} pixels, captured {frame.PixelSize}.");
        frame.Save(path, PngBitmapEncoderOptions.Default);
        Console.WriteLine($"rendered {story.Name} ({theme}) {frame.PixelSize.Width}x{frame.PixelSize.Height}");
    }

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
                    ]);
                var draft = WorkspaceTestData.Card(
                    "eco:example-draft",
                    displayName: "Example Draft",
                    ready: false,
                    installState: "missing",
                    steps: [new GameReadinessStep("Setup", false)]);
                api.GetOverview = (_, _) => Task.FromResult(
                    WorkspaceTestData.Snapshot(
                        [ready, draft],
                        accounts: [WorkspaceTestData.Account("acct-1", selected: true)],
                        selectedAccountId: "acct-1"));
            },
            static async host =>
            {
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
        var help = false;
        for (var index = 0; index < args.Length; index++)
        {
            var arg = args[index];
            switch (arg)
            {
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
        options = new GalleryOptions(output, themes, only, size, scale, list, help);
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
        bool ShowHelp);

    private sealed record GalleryStory(
        string Name,
        Action<ScriptedApplicationApi> Configure,
        Func<UiTestHost, Task>? Activate = null);

    private sealed class DispatcherSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) =>
            Dispatcher.UIThread.Post(() => d(state));
    }
}
