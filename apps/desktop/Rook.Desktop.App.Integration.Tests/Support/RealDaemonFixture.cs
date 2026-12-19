using System.Diagnostics;
using System.Text;
using Re.Daemon.Client;
using Re.Module.Accounts;
using Re.Module.Sdk;
using Re.Product;

namespace Rook.Desktop.App.Integration.Tests.Support;

/// <summary>Contained real <c>rl daemon run</c> process over an isolated profile and module root.
/// The fixture seeds the optional accounts module plus the small prompt-provider fixture module,
/// starts the real CLI daemon, and stops/restarts it cleanly between assertions.</summary>
internal sealed class RealDaemonFixture : IAsyncDisposable
{
    private readonly StringBuilder _output = new();
    private StagedDaemonLauncher? _launcher;
    private DaemonClient? _controlClient;
    private string? _cliDir;
    private int _disposed;

    private RealDaemonFixture(string root, string modulesRoot, string rlPath, DaemonEndpointPathInfo endpoints)
    {
        Root = root;
        ModulesRoot = modulesRoot;
        RlPath = rlPath;
        Endpoints = endpoints;
        SyncDirectory = Path.Combine(root, "fixture-sync");
    }

    public string Root { get; }

    public string ModulesRoot { get; }

    public string RlPath { get; }

    public DaemonEndpointPathInfo Endpoints { get; }

    public string SyncDirectory { get; }

    /// <summary>Writes a test-controlled synchronization marker consumed by the fixture module.</summary>
    public void SignalFixture(string gate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gate);
        Directory.CreateDirectory(SyncDirectory);
        File.WriteAllText(Path.Combine(SyncDirectory, gate), "1");
    }

    public string Logs
    {
        get
        {
            lock (_output)
                return _output.ToString();
        }
    }

    public static RealDaemonFixture Create()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "rook-desktop-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var modulesRoot = Path.Combine(root, "modules");
        Directory.CreateDirectory(modulesRoot);
        SeedModule(
            modulesRoot,
            "accounts",
            typeof(AccountsModule).Assembly.Location,
            FindRepoFile("modules/Re.Module.Accounts/module.json"));
        SeedModule(
            modulesRoot,
            "desktop-fixture-provider",
            typeof(Rook.Desktop.App.Integration.Tests.FixtureModule.PromptProviderModule).Assembly.Location,
            FindRepoFile("apps/desktop/Rook.Desktop.App.Integration.Tests/FixtureModule/module.json"));
        var endpoints = DaemonEndpointPaths.ResolveFromEnvironment(
            profileRoot: root,
            readEnvironment: _ => null);
        var rlPath = FindRlBinary();
        return new RealDaemonFixture(root, modulesRoot, rlPath, endpoints);
    }

    /// <summary>Locates the built <c>rl</c> executable for contained process tests.</summary>
    public static string LocateRlBinary() => FindRlBinary();

    /// <summary>Starts the real daemon process with the seeded module root and waits for status.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        if (_launcher?.Process is { HasExited: false })
            return;
        WaitForPreviousStop();
        _cliDir ??= StageDevelopmentCli();
        _launcher ??= new StagedDaemonLauncher(
            ResolveDotnetHost(),
            _cliDir,
            Root,
            ModulesRoot,
            SyncDirectory,
            Append);
        _controlClient ??= new DaemonClient(new DaemonClientOptions
        {
            Paths = Endpoints,
            ClientId = "rook.desktop.integration.fixture",
            ClientVersion = "0.0.0",
            ModuleContractVersion = ModuleContract.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Launcher = _launcher,
            AutoStart = false,
            ConnectTimeout = TimeSpan.FromSeconds(2),
            HandshakeTimeout = TimeSpan.FromSeconds(2),
            CallTimeout = TimeSpan.FromSeconds(10),
            AutoStartTimeout = TimeSpan.FromSeconds(20),
        });
        var lifecycle = await _controlClient.StartAsync(ct).ConfigureAwait(false);
        if (lifecycle == DaemonLifecycle.RestartRequired)
        {
            // A freshly spawned daemon can briefly accept a socket before its handshake loop is
            // ready; re-probe the now-listening endpoint once before declaring incompatibility.
            var status = await _controlClient.GetStatusAsync(ct).ConfigureAwait(false);
            if (status.Running)
                lifecycle = DaemonLifecycle.AlreadyRunning;
            else
                throw new InvalidOperationException(
                    $"The real daemon did not become ready (lifecycle={lifecycle}, "
                    + $"incompatible={status.IncompatibleReason}, listening={status.Listening}).\n{Logs}");
        }
        if (lifecycle is not (DaemonLifecycle.Started or DaemonLifecycle.AlreadyRunning))
        {
            throw new InvalidOperationException(
                $"The real daemon did not become ready (lifecycle={lifecycle}).\n{Logs}");
        }
    }

    /// <summary>Stops the daemon through the typed control surface, falling back to process kill.</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        var process = _launcher?.Process;
        if (process is null || process.HasExited)
        {
            _launcher?.ClearProcess();
            return;
        }
        if (_controlClient is not null)
        {
            try
            {
                var lifecycle = await _controlClient.StopAsync(0, cancelActive: true, ct).ConfigureAwait(false);
                if (lifecycle is DaemonLifecycle.Stopped or DaemonLifecycle.Signalled or DaemonLifecycle.StalePid)
                {
                    await WaitForExitAsync(process, ct).ConfigureAwait(false);
                    _launcher?.ClearProcess();
                    return;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Append("stop error: " + exception.Message);
            }
        }
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await WaitForExitAsync(process, ct).ConfigureAwait(false);
            }
        }
        catch (InvalidOperationException)
        {
        }
        _launcher?.ClearProcess();
    }

    /// <summary>Creates a real DaemonClient configured for this fixture endpoint.</summary>
    public DaemonClient CreateClient(
        string moduleContractVersion = "5",
        IDaemonProcessLauncher? launcher = null,
        bool autoStart = false)
    {
        var options = new DaemonClientOptions
        {
            Paths = Endpoints,
            ClientId = "rook.desktop.integration",
            ClientVersion = "0.0.0",
            ModuleContractVersion = moduleContractVersion,
            RequiredCapabilities = Re.Daemon.Protocol.DaemonCapabilities.Queries
                | Re.Daemon.Protocol.DaemonCapabilities.Plans
                | Re.Daemon.Protocol.DaemonCapabilities.Operations
                | Re.Daemon.Protocol.DaemonCapabilities.Prompts
                | Re.Daemon.Protocol.DaemonCapabilities.Cancel
                | Re.Daemon.Protocol.DaemonCapabilities.StateWatch
                | Re.Daemon.Protocol.DaemonCapabilities.OperationWatch
                | Re.Daemon.Protocol.DaemonCapabilities.DaemonControl
                | Re.Daemon.Protocol.DaemonCapabilities.Reload
                | Re.Daemon.Protocol.DaemonCapabilities.Drain
                | Re.Daemon.Protocol.DaemonCapabilities.Diagnostics,
            Launcher = launcher,
            AutoStart = autoStart,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            HandshakeTimeout = TimeSpan.FromSeconds(3),
            CallTimeout = TimeSpan.FromSeconds(15),
            AutoStartTimeout = TimeSpan.FromSeconds(15),
            ReconnectAttempts = 3,
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(50),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(200),
        };
        return new DaemonClient(options);
    }

    private async Task WaitForExitAsync(Process process, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
    }

    private void WaitForPreviousStop()
    {
        var process = _launcher?.Process;
        if (process is null || process.HasExited)
        {
            _launcher?.ClearProcess();
            return;
        }
        process.WaitForExit(5000);
        _launcher?.ClearProcess();
    }

    private void Append(string line)
    {
        lock (_output)
            _output.AppendLine(line);
    }

    private string StageDevelopmentCli()
    {
        var source = Path.GetDirectoryName(RlPath)
            ?? throw new InvalidOperationException("The built rl executable has no directory.");
        var staged = Path.Combine(Root, "cli");
        Directory.CreateDirectory(staged);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            if (name is "rl" or "rl.dll" or "rl.pdb" or "rl.xml")
                continue;
            File.Copy(file, Path.Combine(staged, name), overwrite: true);
        }
        File.Copy(
            Path.Combine(source, "rl.dll"),
            Path.Combine(staged, "rl-daemon.dll"),
            overwrite: true);
        var runtimes = Path.Combine(source, "runtimes");
        if (Directory.Exists(runtimes))
        {
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(staged, "runtimes"), runtimes);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                CopyDirectory(runtimes, Path.Combine(staged, "runtimes"));
            }
        }
        return staged;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, directory);
            Directory.CreateDirectory(Path.Combine(destination, relative));
        }
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            File.Copy(file, Path.Combine(destination, relative), overwrite: true);
        }
    }

    private static string ResolveDotnetHost()
    {
        var configured = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return configured;
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath)
            && Path.GetFileNameWithoutExtension(processPath).Equals(
                "dotnet",
                StringComparison.OrdinalIgnoreCase))
        {
            return processPath;
        }
        return "dotnet";
    }

    private static void SeedModule(
        string modulesRoot,
        string directoryName,
        string assemblyPath,
        string manifestPath)
    {
        var directory = Path.Combine(modulesRoot, directoryName);
        Directory.CreateDirectory(directory);
        var assemblyFile = Path.GetFileName(assemblyPath);
        File.Copy(assemblyPath, Path.Combine(directory, assemblyFile), overwrite: true);
        var deps = Path.ChangeExtension(assemblyPath, ".deps.json");
        if (File.Exists(deps))
            File.Copy(deps, Path.Combine(directory, Path.GetFileName(deps)), overwrite: true);
        File.Copy(manifestPath, Path.Combine(directory, "module.json"), overwrite: true);
    }

    private sealed class StagedDaemonLauncher : IDaemonProcessLauncher, IDisposable
    {
        private readonly string _dotnetHost;
        private readonly string _cliDir;
        private readonly string _root;
        private readonly string _modulesRoot;
        private readonly string _syncDirectory;
        private readonly Action<string> _append;

        public StagedDaemonLauncher(
            string dotnetHost,
            string cliDir,
            string root,
            string modulesRoot,
            string syncDirectory,
            Action<string> append)
        {
            _dotnetHost = dotnetHost;
            _cliDir = cliDir;
            _root = root;
            _modulesRoot = modulesRoot;
            _syncDirectory = syncDirectory;
            _append = append;
        }

        public Process? Process { get; private set; }

        public Task<int?> StartAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(_dotnetHost)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = false,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("exec");
            start.ArgumentList.Add("--runtimeconfig");
            start.ArgumentList.Add(Path.Combine(_cliDir, "rl.runtimeconfig.json"));
            start.ArgumentList.Add("--depsfile");
            start.ArgumentList.Add(Path.Combine(_cliDir, "rl.deps.json"));
            start.ArgumentList.Add(Path.Combine(_cliDir, "rl-daemon.dll"));
            start.ArgumentList.Add("--profile");
            start.ArgumentList.Add(_root);
            start.ArgumentList.Add("daemon");
            start.ArgumentList.Add("run");
            start.Environment["RL_MODULES"] = _modulesRoot;
            start.Environment["RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY"] = "1";
            start.Environment["ROOK_DESKTOP_FIXTURE_SYNC_DIR"] = _syncDirectory;
            var process = Process.Start(start)
                ?? throw new InvalidOperationException("The real rl daemon process could not be started.");
            Process = process;
            process.OutputDataReceived += (_, args) =>
            {
                if (args.Data is not null)
                    _append(args.Data);
            };
            process.ErrorDataReceived += (_, args) =>
            {
                if (args.Data is not null)
                    _append(args.Data);
            };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return Task.FromResult<int?>(process.Id);
        }

        public void ClearProcess()
        {
            Process?.Dispose();
            Process = null;
        }

        public void Dispose() => ClearProcess();
    }

    private static string FindRepoFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "rook.slnx")))
                return Path.Combine(directory.FullName, relativePath);
            directory = directory.Parent;
        }
        throw new InvalidOperationException("The repository root could not be located from the test output.");
    }

    private static string FindRlBinary()
    {
        var root = Path.GetDirectoryName(FindRepoFile("rook.slnx"))!;
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name ?? "Debug";
        if (configuration is not ("Debug" or "Release"))
            configuration = "Debug";
        var candidates = new[]
        {
            Path.Combine(root, "src", "Re.Cli.App", "bin", configuration, "net10.0", "rl"),
            Path.Combine(root, "src", "Re.Cli.App", "bin", "Debug", "net10.0", "rl"),
            Path.Combine(root, "src", "Re.Cli.App", "bin", "Release", "net10.0", "rl"),
            Path.Combine(root, "artifacts", "rl-publish", "rl"),
        };
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }
        throw new InvalidOperationException(
            "The built rl executable could not be found. Build the solution before running integration tests.");
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
        if (_controlClient is not null)
        {
            try
            {
                await _controlClient.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
            }
            _controlClient = null;
        }
        _launcher?.Dispose();
        _launcher = null;
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
