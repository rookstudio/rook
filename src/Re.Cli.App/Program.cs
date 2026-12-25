using Re.Cli.App;
using Re.LauncherHost;

// Thin entrypoint: the composition root (bootstrap/passive router/active CLI/daemon run) lives in
// Re.LauncherHost. The CLI adapter contributes only its platform product plugin set below.
return await LauncherHost.RunAsync(args, LauncherHostOptions.Default with
{
    ConfigurePlatformPlugins = PlatformComposition.Register,
    ReadDaemonStatus = PlatformComposition.ReadDaemonStatusAsync,
    RunDaemon = PlatformComposition.RunDaemonAsync,
});
