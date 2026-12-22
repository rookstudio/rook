using System.Net.Http;
using System.Runtime.Loader;
using Re.Abi;
using Re.Accounts;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Platform;
using Re.Product;
using Re.Vocab.Core;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Sandbox.Guest.Fixture;

/// <summary>A small real module assembly used by the guest runtime tests. It exercises the same
/// contract surface as a game module: Configure, AddGame, AddPlugin, commands, stores, settings
/// and the host-backed service proxies.</summary>
public sealed class FixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("fixture", "Fixture module commands", 50),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var store = services.Require<IStore>();
        var http = services.Require<HttpClient>();
        var options = services.Require<ModuleOptions>();
        var environment = services.Require<IPlatformEnvironment>();
        var paths = services.Require<IPlatformPaths>();
        var hostInfo = services.Require<IHostInfo>();
        var launchGate = services.Require<IGameLaunchGate>();
        var updateGate = services.Require<IGameUpdateGate>();
        var externalPlays = services.Require<IExternalPlaySessions>();
        var processQuery = services.Require<IProcessQuery>();
        var accounts = services.Require<IAccountDirectory>();
        var accountSessions = services.Require<IAccountSessionBroker>();
        var java = services.Require<IJavaRuntimeProbe>();
        var time = services.Require<TimeProvider>();

        builder.AddGame(new FixtureGameStatus(store, options), new PluginId("fixture.plugin"));
        builder.AddGame(new FixtureSecondaryGameStatus());
        builder.AddPlugin(
            new PluginId("fixture.plugin"),
            new FixturePlugin(
                store,
                http,
                options,
                environment,
                paths,
                hostInfo,
                launchGate,
                updateGate,
                externalPlays,
                processQuery,
                accounts,
                accountSessions,
                java,
                time));
        builder.AddAccountProvider(new FixtureAccountProvider());
        builder.AddDaemonHandler(
            "fixture.daemon",
            (_, _) => Task.FromException<Re.Application.Operations.SubmitResolution>(
                new NotSupportedException("Not executed in the guest.")));
    }
}

/// <summary>A dependency-free module used by in-process and typed-install placement tests. It
/// contributes no product service, so it loads in either placement without host-specific setup.</summary>
public sealed class InstallFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
    }
}

/// <summary>A valid entry type that does not implement <see cref="ILauncherModule"/>.</summary>
public sealed class NotAModule
{
}

/// <summary>A marker service no host seeds, used to prove missing-service failures are clear.</summary>
public interface IFixtureMissingService;

/// <summary>A module whose Configure requires a service the guest does not provide.</summary>
public sealed class MissingServiceModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-missing";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder) =>
        _ = builder.Services.Require<IFixtureMissingService>();
}

/// <summary>Durable value stored through <see cref="IStore"/>.</summary>
public sealed record FixtureValue(string Value);

/// <summary>Payload of the echo command.</summary>
public sealed record FixtureEchoPayload(string Message, string? Setting, int ConfigurationCount);

/// <summary>An enum used to exercise dynamic-command enum coercion.</summary>
public enum FixtureMode
{
    Fast,
    Safe,
}

/// <summary>Payload of the dynamic command-value binding exercise.</summary>
public sealed record FixtureBindPayload(
    string Target,
    string? GameDirectory,
    bool AllowLaunch,
    string Mode,
    string? Plugin,
    int Count,
    IReadOnlyList<string> Raw);

/// <summary>Payload of the HTTP command.</summary>
public sealed record FixtureHttpPayload(int Status, string Body, string? Header);

/// <summary>Payload of the store read command.</summary>
public sealed record FixtureReadPayload(string? Value);

/// <summary>Payload of the proxy exercise command.</summary>
public sealed record FixtureProxyPayload(
    bool LaunchAllowed,
    int LaunchWarningCount,
    bool UpdateSatisfied,
    string? InstalledVersion,
    bool ProcessRunning,
    int ProcessCount,
    bool JavaCompatible,
    int? JavaMajor,
    bool ExternalStopped,
    int AccountCount,
    bool SessionSupports,
    string? EnvironmentValue,
    string? UserProfileFolder,
    string HomePath,
    string HostExecutable,
    bool HostIsDaemon,
    bool TimeAvailable);

/// <summary>Payload of the context inspection command.</summary>
public sealed record FixtureContextPayload(string AssemblyName, string? LoadContextName, bool IsCollectible);

/// <summary>A non-product command result payload.</summary>
public sealed record FixtureValuePayload(string Text);

internal sealed class FixturePlugin(
    IStore store,
    HttpClient http,
    ModuleOptions options,
    IPlatformEnvironment environment,
    IPlatformPaths paths,
    IHostInfo hostInfo,
    IGameLaunchGate launchGate,
    IGameUpdateGate updateGate,
    IExternalPlaySessions externalPlays,
    IProcessQuery processQuery,
    IAccountDirectory accounts,
    IAccountSessionBroker accountSessions,
    IJavaRuntimeProbe java,
    TimeProvider time) : IPlugin
{
    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IStore>(_ => store);
        builder.Export<HttpClient>(_ => http);
        builder.Export<ModuleOptions>(_ => options);
        builder.Export<IPlatformEnvironment>(_ => environment);
        builder.Export<IPlatformPaths>(_ => paths);
        builder.Export<IHostInfo>(_ => hostInfo);
        builder.Export<IGameLaunchGate>(_ => launchGate);
        builder.Export<IGameUpdateGate>(_ => updateGate);
        builder.Export<IExternalPlaySessions>(_ => externalPlays);
        builder.Export<IProcessQuery>(_ => processQuery);
        builder.Export<IAccountDirectory>(_ => accounts);
        builder.Export<IAccountSessionBroker>(_ => accountSessions);
        builder.Export<IJavaRuntimeProbe>(_ => java);
        builder.Export<TimeProvider>(_ => time);

        builder.AddCommand<EchoCommand, EchoInput, ProductCommandResult>();
        builder.AddCommand<BindCommand, BindInput, ProductCommandResult>();
        builder.AddCommand<HttpCommand, HttpInput, ProductCommandResult>();
        builder.AddCommand<HttpPostCommand, HttpPostInput, ProductCommandResult>();
        builder.AddCommand<StoreWriteCommand, StoreWriteInput, ProductCommandResult>();
        builder.AddCommand<StoreReadCommand, StoreReadInput, ProductCommandResult>();
        builder.AddCommand<ProxyCommand, ProxyInput, ProductCommandResult>();
        builder.AddCommand<ThrowCommand, ThrowInput, ProductCommandResult>();
        builder.AddCommand<ContextCommand, ContextInput, ProductCommandResult>();
        builder.AddCommand<ValueCommand, ValueInput, FixtureValuePayload>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class FixtureGameStatus(IStore store, ModuleOptions options) : IGameStatus
{
    public string Id => "eco:fixture";

    public string DisplayName => "Fixture Game";

    public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        var stored = await store.GetAsync<FixtureValue>(
            new EntityRef("fixture", "status"), ct).ConfigureAwait(false);
        var setting = options.DeclaredSettings.Contains("fixture.greeting")
            ? options.Setting("fixture.greeting")
            : null;
        var summary = $"{stored?.Value ?? "ready"}:{setting ?? "none"}";
        return new GameStatus(
            Id,
            DisplayName,
            true,
            summary,
            [new ReadinessStep("Fixture loaded", true, null)],
            "rl fixture status")
        {
            Capabilities = new GameCapabilities
            {
                ContributesInstances = true,
                CanLaunch = true,
                RequiresCurrentVersion = true,
            },
            Instances =
            [
                new LauncherInstanceView(
                    "default",
                    "Fixture Instance",
                    Id,
                    "1.0",
                    Selected: true,
                    Installed: true,
                    PendingInstall: false,
                    AccountId: null),
            ],
            SelectedInstanceId = "default",
            InstallState = LauncherGameInstallState.Installed,
            Facts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["setting"] = setting ?? string.Empty,
            },
        };
    }
}

internal sealed class FixtureSecondaryGameStatus : IGameStatus
{
    public string Id => "eco:fixture-extra";

    public string DisplayName => "Fixture Extra";

    public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
        Task.FromResult(new GameStatus(
            Id,
            DisplayName,
            true,
            "extra",
            [new ReadinessStep("Extra loaded", true, null)]));
}

internal sealed class FixtureAccountProvider : IAccountProvider
{
    public string Id => "fixture.account";

    public string DisplayName => "Fixture Account";

    public IReadOnlyCollection<string> Capabilities => [];

    public Task<AccountLoginResult> LoginAsync(
        AccountLoginRequest request,
        CancellationToken ct = default) =>
        Task.FromException<AccountLoginResult>(new NotSupportedException());

    public Task<AccountLoginResult> RefreshAsync(
        Account account,
        AccountCredential current,
        CancellationToken ct = default) =>
        Task.FromException<AccountLoginResult>(new NotSupportedException());
}

public sealed record EchoInput(
    [property: Argument("message", help: "Text to echo")] string Message,
    [property: Flag("--fail", help: "Return a failed product result")] bool Fail = false,
    [property: Flag("--undeclared", help: "Read an undeclared setting")] bool ReadUndeclared = false);

[Command("re.product/fixture.echo", Summary = "Echo fixture input")]
internal sealed class EchoCommand(ModuleOptions options) : ICommand<EchoInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        EchoInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        if (input.ReadUndeclared)
            _ = options.Setting("fixture.undeclared");
        var setting = options.Setting("fixture.greeting");
        var payload = new FixtureEchoPayload(input.Message, setting, options.Configuration.Count);
        var fields = new List<ResultField>
        {
            new("Message", input.Message),
            new("Setting", setting),
        };
        if (input.Fail)
        {
            return Task.FromResult(new ProductCommandResult(false, fields, payload)
            {
                Error = new ProductError("fixture.failed", "Fixture failure requested."),
            });
        }

        return Task.FromResult(new ProductCommandResult(true, fields, payload));
    }
}

public sealed record BindInput(
    [property: Argument("target", required: false, help: "Optional target")] string Target = "default-target",
    [property: Option("--game-dir", help: "Optional install root")] string? GameDirectory = null,
    [property: Flag("--allow-launch", help: "Allow launch")] bool AllowLaunch = false,
    [property: Option("--mode", help: "Mode")] FixtureMode Mode = FixtureMode.Fast,
    [property: Option("--plugin", help: "Plugin id")] PluginId? Plugin = null,
    [property: Option("--count", help: "Count")] int Count = 1,
    [property: Passthrough] string[]? Raw = null);

[Command("re.product/fixture.bind", Summary = "Bind dynamic command values")]
internal sealed class BindCommand : ICommand<BindInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        BindInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        var payload = new FixtureBindPayload(
            input.Target,
            input.GameDirectory,
            input.AllowLaunch,
            input.Mode.ToString(),
            input.Plugin?.Value,
            input.Count,
            input.Raw ?? []);
        return Task.FromResult(new ProductCommandResult(
            true,
            [
                new ResultField("Target", input.Target),
                new ResultField("Game directory", input.GameDirectory ?? "none"),
                new ResultField("Allow launch", input.AllowLaunch ? "yes" : "no"),
            ],
            payload));
    }
}

public sealed record HttpInput(
    [property: Argument("url", help: "Absolute http/https URL")] string Url);

[Command("re.product/fixture.http", Summary = "Fetch through the host HTTP proxy")]
internal sealed class HttpCommand(HttpClient http) : ICommand<HttpInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        HttpInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        using var response = await http.GetAsync(input.Url, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var header = response.Headers.TryGetValues("X-Test", out var values)
            ? values.FirstOrDefault()
            : null;
        var status = (int)response.StatusCode;
        return new ProductCommandResult(
            response.IsSuccessStatusCode,
            [
                new ResultField("Status", status.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new ResultField("Body", body),
            ],
            new FixtureHttpPayload(status, body, header));
    }
}

public sealed record HttpPostInput(
    [property: Argument("url", help: "Absolute http/https URL")] string Url,
    [property: Argument("body", help: "Request body")] string Body);

[Command("re.product/fixture.http-post", Summary = "POST through the host HTTP proxy")]
internal sealed class HttpPostCommand(HttpClient http) : ICommand<HttpPostInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        HttpPostInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        using var content = new StringContent(
            input.Body, System.Text.Encoding.UTF8, "text/plain");
        using var response = await http.PostAsync(input.Url, content, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var status = (int)response.StatusCode;
        return new ProductCommandResult(
            response.IsSuccessStatusCode,
            [new ResultField("Status", status.ToString(System.Globalization.CultureInfo.InvariantCulture))],
            new FixtureHttpPayload(status, body, null));
    }
}

public sealed record StoreWriteInput(
    [property: Argument("key", help: "Entity id")] string Key,
    [property: Argument("value", help: "Stored value")] string Value);

[Command("re.product/fixture.store-write", Summary = "Write one fixture entity")]
internal sealed class StoreWriteCommand(IStore store) : ICommand<StoreWriteInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        StoreWriteInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        await store.SetAsync(
            new EntityRef("fixture", input.Key),
            new FixtureValue(input.Value),
            ct).ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [new ResultField("Key", input.Key), new ResultField("Value", input.Value)]);
    }
}

public sealed record StoreReadInput(
    [property: Argument("key", help: "Entity id")] string Key);

[Command("re.product/fixture.store-read", Summary = "Read one fixture entity")]
internal sealed class StoreReadCommand(IStore store) : ICommand<StoreReadInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        StoreReadInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        var found = await store.GetAsync<FixtureValue>(
            new EntityRef("fixture", input.Key), ct).ConfigureAwait(false);
        return new ProductCommandResult(
            found is not null,
            [new ResultField("Value", found?.Value ?? "missing")],
            new FixtureReadPayload(found?.Value));
    }
}

public sealed record ProxyInput();

[Command("re.product/fixture.proxies", Summary = "Exercise host service proxies")]
internal sealed class ProxyCommand(
    IPlatformEnvironment environment,
    IPlatformPaths paths,
    IHostInfo hostInfo,
    IGameLaunchGate launchGate,
    IGameUpdateGate updateGate,
    IExternalPlaySessions externalPlays,
    IProcessQuery processQuery,
    IAccountDirectory accounts,
    IAccountSessionBroker accountSessions,
    IJavaRuntimeProbe java,
    TimeProvider time) : ICommand<ProxyInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        ProxyInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        var launch = await launchGate.PrepareLaunchAsync("eco:fixture", "default", ct).ConfigureAwait(false);
        var update = await updateGate.PrepareLaunchAsync("eco:fixture", null, ct).ConfigureAwait(false);
        var process = processQuery.Find("fixture-game");
        var javaInfo = await java.InspectAsync("/usr/bin/java", 21, ct).ConfigureAwait(false);
        var stopped = await externalPlays.StopAsync("session-1", ct).ConfigureAwait(false);
        var accountsList = await accounts.ListAsync(ct).ConfigureAwait(false);
        var supports = accountSessions.Supports(
            new Account { Id = "fixture", Provider = "offline", Username = "fixture" },
            "fixture.cap");
        var payload = new FixtureProxyPayload(
            launch.Allowed,
            launch.Warnings.Count,
            update.Satisfied,
            update.InstalledVersion,
            process.Running,
            process.ProcessIds.Count,
            javaInfo.Compatible,
            javaInfo.Major,
            stopped,
            accountsList.Count,
            supports,
            environment.GetEnvironmentVariable("FIXTURE_ENV"),
            environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            paths.Home,
            hostInfo.Executable,
            hostInfo.IsDaemon,
            time.GetUtcNow() != default);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Launch allowed", launch.Allowed ? "yes" : "no"),
                new ResultField("Process running", process.Running ? "yes" : "no"),
            ],
            payload);
    }
}

public sealed record ThrowInput();

[Command("re.product/fixture.throw", Summary = "Throw a fixture error")]
internal sealed class ThrowCommand : ICommand<ThrowInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        ThrowInput input,
        IExecutionContext context,
        CancellationToken ct) =>
        throw new InvalidOperationException("fixture command boom");
}

public sealed record ContextInput();

[Command("re.product/fixture.context", Summary = "Report the module load context")]
internal sealed class ContextCommand : ICommand<ContextInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        ContextInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        var assembly = typeof(FixtureModule).Assembly;
        var loadContext = AssemblyLoadContext.GetLoadContext(assembly);
        var payload = new FixtureContextPayload(
            assembly.GetName().Name ?? string.Empty,
            loadContext?.Name,
            loadContext?.IsCollectible ?? false);
        return Task.FromResult(new ProductCommandResult(
            true,
            [new ResultField("Assembly", payload.AssemblyName)],
            payload));
    }
}

public sealed record ValueInput(
    [property: Argument("text", help: "Text value")] string Text);

[Command("re.product/fixture.value", Summary = "Return a non-product value result")]
internal sealed class ValueCommand : ICommand<ValueInput, FixtureValuePayload>
{
    public Task<FixtureValuePayload> HandleAsync(
        ValueInput input,
        IExecutionContext context,
        CancellationToken ct) =>
        Task.FromResult(new FixtureValuePayload(input.Text));
}
