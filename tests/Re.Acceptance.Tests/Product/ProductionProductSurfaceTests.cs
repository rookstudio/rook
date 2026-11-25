
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.Cli;
using Re.Cli.Commands.Product;
using Re.Eco.Minecraft;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;
using CliApp = Re.Cli.App;

namespace Re.Acceptance.Tests.Product;

public sealed class ProductionProductSurfaceTests
{
    private static readonly IReadOnlyDictionary<string, string[]> ExpectedCommands =
        new Dictionary<string, string[]>
        {
            ["play"] = [],
            ["instance"] =
            [
                "create", "list", "show", "use", "rename", "delete", "plan", "install",
                "launch", "repair", "configure",
            ],
            ["java"] = ["select", "doctor"],
        };

    [Fact]
    public async Task ShippingInstanceLaunchUsesJobsAndStableTypedOperationResult()
    {
        var store = new InMemoryStore();
        var jobs = new RecordingJobs();
        var host = new PluginHost(store, new InMemoryEvents(), jobs, new InMemorySecretVault());
        host.AddPlugin(
            PlatformVocabularyPlugin.PluginId,
            new PlatformVocabularyPlugin(),
            TrustLevel.Trusted);
        host.AddPlugin(LaunchProbePlugin.Id, new LaunchProbePlugin(), TrustLevel.Signed);
        var accounts = TestAccounts.Attach(host, store, new InMemorySecretVault());
        var launch = new LaunchWorkflow(
            host,
            new KernelWorkspace(Path.Combine(
                Path.GetTempPath(), $"re-product-operations-{Guid.NewGuid():N}")));
        host.AddPlugin(
            CliApp.MinecraftProductPlugin.Id,
            new CliApp.MinecraftProductPlugin(
                accounts.Repository,
                accounts.Service,
                launch: launch),
            TrustLevel.Signed);

        try
        {
            await host.BuildAsync();
            var accountId = (await accounts.LoginOfflineAsync("Stable_Player")).Id;
            var operations = (IInstanceOperations)host.Services(CliApp.MinecraftProductPlugin.Id)
                .GetService(typeof(IInstanceOperations))!;
            await operations.ExecuteAsync(
                "instance.create",
                new InstanceCreateInput("Stable Instance", "1.20.1"),
                new ExecutionContextStub(jobs),
                CancellationToken.None);

            var result = await operations.ExecuteAsync(
                "instance.launch",
                new InstanceLaunchInput("stable-instance", accountId),
                new ExecutionContextStub(jobs),
                CancellationToken.None);

            jobs.RunCount.Should().Be(1, string.Join("; ", result.Fields));
            result.Succeeded.Should().BeTrue(string.Join("; ", result.Fields));
            result.Fields.Should().Contain(new ResultField(
                "Operation", "instance:launch:stable-instance"));
        }
        finally
        {
            await host.DeactivateAsync();
        }
    }

    [Fact]
    public async Task ShippingProductPluginRegistersItsProductionCommandSurface()
    {
        var store = new InMemoryStore();
        var minecraft = new MinecraftPlugin();
        var host = new PluginHost(
            store, new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        var accounts = TestAccounts.Attach(host, store, new InMemorySecretVault());
        host.AddPlugin(
            CliApp.MinecraftProductPlugin.Id,
            new CliApp.MinecraftProductPlugin(
                accounts.Repository,
                accounts.Service,
                java: minecraft.JavaRuntimeFacade),
            TrustLevel.Signed);

        try
        {
            await host.BuildAsync();
            var app = ReCliApplication.Create(host);
            var catalog = await app.Registry.GetCatalogAsync();

            catalog.Diagnostics.Should().BeEmpty();
            catalog.TryGetRoot("minecraft", out var root).Should().BeTrue();
            root!.Children.Select(child => child.Name).Should().BeEquivalentTo(ExpectedCommands.Keys);

            host.CommandIds(CliApp.MinecraftProductPlugin.Id)
                .Select(command => command.Value)
                .Should().BeEquivalentTo(ExpectedCommands
                    .SelectMany(group => group.Value.Select(command =>
                        $"re.product/minecraft.{group.Key}.{command}"))
                    .Append("re.product/minecraft.play"));
        }
        finally
        {
            await host.DeactivateAsync();
        }
    }

    [Fact]
    public async Task ConfigureUpdatesOnlyTheGivenLaunchSettingsAndLeavesTheRest()
    {
        var store = new InMemoryStore();
        var jobs = new RecordingJobs();
        var host = new PluginHost(
            store, new InMemoryEvents(), jobs, new InMemorySecretVault());
        host.AddPlugin(
            PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted);
        var accounts = TestAccounts.Attach(host, store, new InMemorySecretVault());
        host.AddPlugin(
            CliApp.MinecraftProductPlugin.Id,
            new CliApp.MinecraftProductPlugin(accounts.Repository, accounts.Service),
            TrustLevel.Signed);

        try
        {
            await host.BuildAsync();
            var operations = (IInstanceOperations)host.Services(CliApp.MinecraftProductPlugin.Id)
                .GetService(typeof(IInstanceOperations))!;
            var context = new ExecutionContextStub(jobs);
            await operations.ExecuteAsync(
                "instance.create",
                new InstanceCreateInput("Tuned", "1.20.1"),
                context,
                CancellationToken.None);

            // Only max memory and the mode change; min memory and the window keep their defaults,
            // proving a single knob does not reset the others.
            var configured = await operations.ExecuteAsync(
                "instance.configure",
                new InstanceConfigureInput("tuned", MaxMemoryMiB: 8192, Fullscreen: true),
                context,
                CancellationToken.None);

            configured.Succeeded.Should().BeTrue(string.Join("; ", configured.Fields));
            configured.Fields.Should().Contain(new ResultField("Memory", "512-8192 MiB"));
            configured.Fields.Should().Contain(new ResultField("Window", "854x480 (fullscreen)"));
            configured.Fields.Should().Contain(new ResultField("Server", "none"));

            var reshown = await operations.ExecuteAsync(
                "instance.show",
                new InstanceShowInput("tuned"),
                context,
                CancellationToken.None);
            reshown.Fields.Should().Contain(new ResultField("Memory", "512-8192 MiB"));
        }
        finally
        {
            await host.DeactivateAsync();
        }
    }

    [Fact]
    public async Task ConfigureRecordsExtraJvmArgumentsAndEnvironment()
    {
        var store = new InMemoryStore();
        var jobs = new RecordingJobs();
        var host = new PluginHost(
            store, new InMemoryEvents(), jobs, new InMemorySecretVault());
        host.AddPlugin(
            PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted);
        var accounts = TestAccounts.Attach(host, store, new InMemorySecretVault());
        host.AddPlugin(
            CliApp.MinecraftProductPlugin.Id,
            new CliApp.MinecraftProductPlugin(accounts.Repository, accounts.Service),
            TrustLevel.Signed);

        try
        {
            await host.BuildAsync();
            var operations = (IInstanceOperations)host.Services(CliApp.MinecraftProductPlugin.Id)
                .GetService(typeof(IInstanceOperations))!;
            var context = new ExecutionContextStub(jobs);
            await operations.ExecuteAsync(
                "instance.create", new InstanceCreateInput("Tuned", "1.20.1"), context, CancellationToken.None);

            var configured = await operations.ExecuteAsync(
                "instance.configure",
                new InstanceConfigureInput(
                    "tuned",
                    JvmArgs: "-XX:+UseZGC -Dfoo=bar",
                    Env: "MESA_GL_VERSION_OVERRIDE=4.6, DRI_PRIME=1"),
                context,
                CancellationToken.None);

            configured.Succeeded.Should().BeTrue(string.Join("; ", configured.Fields));
            configured.Fields.Should().Contain(new ResultField("JVM args", "-XX:+UseZGC -Dfoo=bar"));
            configured.Fields.Should()
                .Contain(field => field.Label == "Environment"
                    && field.Value != null && field.Value.Contains("MESA_GL_VERSION_OVERRIDE=4.6"));

            // A malformed pair is rejected without touching the stored settings.
            var rejected = await operations.ExecuteAsync(
                "instance.configure",
                new InstanceConfigureInput("tuned", Env: "NOEQUALS"),
                context,
                CancellationToken.None);
            rejected.Succeeded.Should().BeFalse();

            var reshown = await operations.ExecuteAsync(
                "instance.show", new InstanceShowInput("tuned"), context, CancellationToken.None);
            reshown.Fields.Should().Contain(new ResultField("JVM args", "-XX:+UseZGC -Dfoo=bar"));
        }
        finally
        {
            await host.DeactivateAsync();
        }
    }

    [Fact]
    public async Task ConfigureRecordsAndClearsLaunchHooks()
    {
        var store = new InMemoryStore();
        var jobs = new RecordingJobs();
        var host = new PluginHost(
            store, new InMemoryEvents(), jobs, new InMemorySecretVault());
        host.AddPlugin(
            PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted);
        var accounts = TestAccounts.Attach(host, store, new InMemorySecretVault());
        host.AddPlugin(
            CliApp.MinecraftProductPlugin.Id,
            new CliApp.MinecraftProductPlugin(accounts.Repository, accounts.Service),
            TrustLevel.Signed);

        try
        {
            await host.BuildAsync();
            var operations = (IInstanceOperations)host.Services(CliApp.MinecraftProductPlugin.Id)
                .GetService(typeof(IInstanceOperations))!;
            var context = new ExecutionContextStub(jobs);
            await operations.ExecuteAsync(
                "instance.create", new InstanceCreateInput("Hooked", "1.20.1"), context, CancellationToken.None);

            var configured = await operations.ExecuteAsync(
                "instance.configure",
                new InstanceConfigureInput("hooked", PreLaunch: "echo before", PostExit: "echo after"),
                context,
                CancellationToken.None);

            configured.Succeeded.Should().BeTrue(string.Join("; ", configured.Fields));
            configured.Fields.Should().Contain(new ResultField("Pre-launch", "echo before"));
            configured.Fields.Should().Contain(new ResultField("Post-exit", "echo after"));

            // An omitted flag keeps the current hook; only the named one changes.
            var kept = await operations.ExecuteAsync(
                "instance.configure",
                new InstanceConfigureInput("hooked", PostExit: "echo later"),
                context,
                CancellationToken.None);
            kept.Fields.Should().Contain(new ResultField("Pre-launch", "echo before"));
            kept.Fields.Should().Contain(new ResultField("Post-exit", "echo later"));

            // An empty flag clears that hook.
            var cleared = await operations.ExecuteAsync(
                "instance.configure",
                new InstanceConfigureInput("hooked", PreLaunch: ""),
                context,
                CancellationToken.None);
            cleared.Fields.Should().Contain(new ResultField("Pre-launch", "none"));
            cleared.Fields.Should().Contain(new ResultField("Post-exit", "echo later"));
        }
        finally
        {
            await host.DeactivateAsync();
        }
    }

    private sealed class LaunchProbePlugin : IPlugin
    {
        public static readonly PluginId Id = new("test.product-launch");

        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(
                    MinecraftPlugin.Kind, [Aspects.Launchable], "Product launch probe"));
            builder.Export<ILaunchable>(_ => new LaunchProbe());
            builder.Export<IStorageBoundaryProvider>(_ => new LaunchProbeBoundaries());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class LaunchProbeBoundaries : IStorageBoundaryProvider
    {
        public Task<StorageBoundaryDeclaration> DescribeAsync(
            EntityRef subject,
            CancellationToken ct) => Task.FromResult(new StorageBoundaryDeclaration(
            [new WritableRootDeclaration("fs", subject.Id, Custody.Owned)], []));
    }

    private sealed class LaunchProbe : ILaunchable
    {
        public Task<LaunchDescription> DescribeAsync(
            EntityRef subject,
            LaunchRequest request,
            CancellationToken ct) => Task.FromResult(new LaunchDescription(
            "/bin/true",
            [],
            subject.Id,
            new Dictionary<string, string>(),
            new Dictionary<string, SecretRef>(),
            ProcessOwnership.Platform,
            null));

        public Task<ProcessOutcome> StartAsync(
            EntityRef subject,
            LaunchRequest request,
            LaunchDescription approved,
            IProcessStarter starter,
            CancellationToken ct) => throw new InvalidOperationException(
            "The operation result test must not approve process launch.");
    }

    private sealed class RecordingJobs : IJobs
    {
        public int RunCount { get; private set; }

        public Task<T> RunAsync<T>(
            string title,
            Func<IJobContext, CancellationToken, Task<T>> work,
            CancellationToken ct = default)
        {
            RunCount++;
            return work(new JobContextStub(), ct);
        }
    }

    private sealed class JobContextStub : IJobContext
    {
        public JobId Id { get; } = new("product-operation");
        public Microsoft.Extensions.Logging.ILogger Log { get; } =
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        public void Report(JobProgress progress) { }
        public IJobContext Child(string title, double weight = 1.0) => this;
    }

    private sealed class ExecutionContextStub(IJobs jobs) : IExecutionContext
    {
        public PluginId Caller { get; } = new("test.product-surface");
        public Microsoft.Extensions.Logging.ILogger Log { get; } =
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        public IJobs Jobs => jobs;
        public IPrompt Prompt => throw new NotSupportedException();
        public IServiceProvider Services => EmptyServices.Instance;
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public static readonly EmptyServices Instance = new();
        public object? GetService(Type serviceType) => null;
    }
}
