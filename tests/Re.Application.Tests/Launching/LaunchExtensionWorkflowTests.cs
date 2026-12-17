using FluentAssertions;
using Re.Abi;
using Re.Application.Launching;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Product;
using Re.Product.Api;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Application.Tests.Launching;

public sealed class LaunchExtensionWorkflowTests
{
    private const string Kind = "eco:test/launch";

    [Fact]
    public async Task ExtensionChangesPreviewAndApprovedProcessWhileGameReResolutionStillPasses()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-launch-extension-{Guid.NewGuid():N}");
        try
        {
            var executable = TestProcess.Executable(
                Path.Combine(root, "fixture"),
                "arg 0",
                "env RE_EXT_ENV");
            var runner = new ExtensionLaunch(
                executable,
                ["original-arg"],
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["RE_EXT_ENV"] = "original",
                });
            var extension = new TestExtension("ext.transform")
            {
                Extend = (_, description) => description with
                {
                    Arguments = ["patched-arg"],
                    Environment = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["RE_EXT_ENV"] = "extended",
                    },
                },
            };
            var registry = new LaunchExtensionRegistry();
            registry.Add(extension);
            var store = new LaunchSessionOutputStore(Path.Combine(root, "outputs"));
            var (workflow, _) = await CreateAsync(runner, registry, sessionOutputs: store);

            var preview = await workflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind)));

            preview.Approved.Should().BeFalse();
            preview.Preview.Should().NotBeNull();
            preview.Preview!.Description.Arguments.Should().Equal("patched-arg");
            preview.Preview.Description.Environment["RE_EXT_ENV"].Should().Be("extended");
            preview.Consent.Should().Contain("ext.transform");
            extension.Prepared.Should().BeEmpty();
            runner.Starts.Should().Be(0);

            var approved = await workflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind), AllowLaunch: true));

            approved.Succeeded.Should().BeTrue(
                approved.Refusal?.Message ?? approved.Error ?? string.Empty);
            approved.Preview!.Description.Arguments.Should().Equal("patched-arg");
            runner.Starts.Should().Be(1);
            runner.Approved.Should().NotBeNull();
            runner.Approved!.Executable.Should().Be(executable);
            runner.Approved.Arguments.Should().Equal("original-arg");
            runner.Approved.Environment["RE_EXT_ENV"].Should().Be("original");
            extension.Prepared.Should().ContainSingle();

            var latest = await store.LatestAsync("eco:test", "subject");
            latest.Should().NotBeNull();
            var log = await File.ReadAllTextAsync(latest!.Path);
            log.Should().Contain("patched-arg");
            log.Should().Contain("RE_EXT_ENV=extended");
            log.Should().NotContain("original-arg");
            log.Should().NotContain("RE_EXT_ENV=original");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task PrepareRunsOnlyOnApprovedLaunchAndFailureAbortsBeforeMainProcess()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-launch-extension-{Guid.NewGuid():N}");
        try
        {
            var executable = TestProcess.Executable(
                Path.Combine(root, "fixture"),
                "exit 0");
            var patched = Path.Combine(root, "patched.txt");
            var prepareCalls = 0;
            var extension = new TestExtension("ext.prepare")
            {
                Prepare = (_, _) =>
                {
                    prepareCalls++;
                    File.WriteAllText(patched, "patched");
                    return Task.CompletedTask;
                },
            };
            var registry = new LaunchExtensionRegistry();
            registry.Add(extension);
            var runner = new ExtensionLaunch(
                executable,
                [],
                new Dictionary<string, string>(StringComparer.Ordinal));
            var (workflow, _) = await CreateAsync(runner, registry);

            var preview = await workflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind)));

            preview.Approved.Should().BeFalse();
            prepareCalls.Should().Be(0);
            File.Exists(patched).Should().BeFalse();
            runner.Starts.Should().Be(0);

            var approved = await workflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind), AllowLaunch: true));

            approved.Succeeded.Should().BeTrue(
                approved.Refusal?.Message ?? approved.Error ?? string.Empty);
            prepareCalls.Should().Be(1);
            File.Exists(patched).Should().BeTrue();
            runner.Starts.Should().Be(1);

            var failingExtension = new TestExtension("ext.fail")
            {
                Prepare = (_, _) =>
                    Task.FromException(new InvalidOperationException("patch failed")),
            };
            var failingRegistry = new LaunchExtensionRegistry();
            failingRegistry.Add(failingExtension);
            var secondRunner = new ExtensionLaunch(
                executable,
                [],
                new Dictionary<string, string>(StringComparer.Ordinal));
            var (failingWorkflow, _) = await CreateAsync(secondRunner, failingRegistry);

            var failed = await failingWorkflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind), AllowLaunch: true));

            failed.Approved.Should().BeFalse();
            failed.Started.Should().BeFalse();
            failed.Refusal.Should().NotBeNull();
            failed.Refusal!.Code.Should().Be("launch.extension-failed");
            failed.Refusal.Message.Should().Contain("ext.fail");
            secondRunner.Starts.Should().Be(0);
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void RegistryRejectsBlankOrDuplicateIdsAndOrdersById()
    {
        var registry = new LaunchExtensionRegistry();
        var second = new TestExtension("ext.b");
        var first = new TestExtension("ext.a");

        registry.Add(second);
        registry.Add(first);

        registry.List().Select(extension => extension.Id).Should().Equal("ext.a", "ext.b");
        registry.Snapshot().Should().Equal(first, second);
        registry.Find("ext.a").Should().BeSameAs(first);

        Action blank = () => registry.Add(new TestExtension(" "));
        Action missing = () => registry.Add(null!);
        Action duplicate = () => registry.Add(new TestExtension("ext.a"));

        blank.Should().Throw<ArgumentException>();
        missing.Should().Throw<ArgumentNullException>();
        duplicate.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task ExtensionsRunInIdOrderAndCannotOverrideSecretsOrOwnership()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-launch-extension-{Guid.NewGuid():N}");
        try
        {
            var executable = TestProcess.Executable(
                Path.Combine(root, "fixture"),
                "exit 0");
            var calls = new List<string>();
            var registry = new LaunchExtensionRegistry();
            registry.Add(new TestExtension("ext.b")
            {
                Extend = (_, description) =>
                {
                    calls.Add("ext.b");
                    return description with { Caveat = "second" };
                },
            });
            registry.Add(new TestExtension("ext.a")
            {
                Extend = (_, description) =>
                {
                    calls.Add("ext.a");
                    return description with
                    {
                        Caveat = "first",
                        Ownership = ProcessOwnership.Detached,
                        Secrets = new Dictionary<string, SecretRef>(StringComparer.Ordinal)
                        {
                            ["${unapproved}"] = new SecretRef("test/unapproved"),
                        },
                    };
                },
            });
            var runner = new ExtensionLaunch(
                executable,
                [],
                new Dictionary<string, string>(StringComparer.Ordinal));
            var (workflow, _) = await CreateAsync(runner, registry);

            var preview = await workflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind)));

            calls.Should().Equal("ext.a", "ext.b");
            preview.Preview!.Description.Ownership.Should().Be(ProcessOwnership.Platform);
            preview.Preview.Description.Secrets.Should().BeEmpty();
            preview.Preview.Description.Caveat.Should().Be("second");

            var approved = await workflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind), AllowLaunch: true));

            approved.Succeeded.Should().BeTrue(
                approved.Refusal?.Message ?? approved.Error ?? string.Empty);
            approved.Detached.Should().BeFalse();
            runner.Approved!.Ownership.Should().Be(ProcessOwnership.Platform);
            runner.Approved.Secrets.Should().BeEmpty();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task ThrowingExtensionIsARefusalBeforeAnyProcessStarts()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-launch-extension-{Guid.NewGuid():N}");
        try
        {
            var executable = TestProcess.Executable(
                Path.Combine(root, "fixture"),
                "exit 0");
            var registry = new LaunchExtensionRegistry();
            registry.Add(new TestExtension("ext.throw")
            {
                Extend = (_, _) => throw new InvalidOperationException("extension boom"),
            });
            var runner = new ExtensionLaunch(
                executable,
                [],
                new Dictionary<string, string>(StringComparer.Ordinal));
            var (workflow, _) = await CreateAsync(runner, registry);

            var result = await workflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind), AllowLaunch: true));

            result.Approved.Should().BeFalse();
            result.Started.Should().BeFalse();
            result.Refusal.Should().NotBeNull();
            result.Refusal!.Code.Should().Be("launch.extension-failed");
            result.Refusal.Message.Should().Contain("ext.throw");
            runner.Starts.Should().Be(0);
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task Host_authorization_refuses_extension_before_extend_or_prepare_runs()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-launch-extension-{Guid.NewGuid():N}");
        try
        {
            var executable = TestProcess.Executable(
                Path.Combine(root, "fixture"),
                "exit 0");
            var extension = new TestExtension("ext.isolated");
            var registry = new LaunchExtensionRegistry();
            registry.Add(extension);
            var runner = new ExtensionLaunch(
                executable,
                [],
                new Dictionary<string, string>(StringComparer.Ordinal));
            var (workflow, _) = await CreateAsync(runner, registry);
            workflow.ConfigureExtensionAuthorization((_, operation) =>
                throw new ApiException(new ApiError(
                    "sandbox.unavailable",
                    $"isolated extension refused for {operation}")));

            var preview = () => workflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind)));

            var refusal = (await preview.Should().ThrowAsync<ApiException>()).Which;
            refusal.Error.Code.Should().Be("sandbox.unavailable");
            extension.ExtendCalls.Should().Be(0);
            extension.Prepared.Should().BeEmpty();
            runner.Starts.Should().Be(0);

            var launch = () => workflow.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget("subject", Kind), AllowLaunch: true));
            (await launch.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be("sandbox.unavailable");
            extension.ExtendCalls.Should().Be(0);
            extension.Prepared.Should().BeEmpty();
            runner.Starts.Should().Be(0);
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    private static async Task<(LaunchWorkflow Workflow, KernelWorkspace Workspace)> CreateAsync(
        ILaunchable runner,
        LaunchExtensionRegistry? extensions = null,
        LaunchSessionOutputStore? sessionOutputs = null)
    {
        var host = new PluginHost(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault());
        host.AddPlugin(
            new PluginId("test.vocabulary"),
            new VocabularyPlugin(),
            TrustLevel.Trusted);
        host.AddPlugin(
            new PluginId("test.launch"),
            new LaunchPlugin(runner),
            TrustLevel.Signed);
        await host.BuildAsync();
        var workspace = new KernelWorkspace(Path.Combine(
            Path.GetTempPath(),
            $"re-application-launch-extension-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(Path.Combine(workspace.World, "subject"));
        return (new LaunchWorkflow(
            host,
            workspace,
            playTracker: null,
            sessionOutputs: sessionOutputs,
            extensions: extensions), workspace);
    }

    private sealed class VocabularyPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            var policy = new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                TrustLevel.Signed,
                WireMode.Serializable);
            builder.DefineExtensionPoint<SubjectKindDeclaration>(
                VocabularyPoints.SubjectKinds, policy);
            builder.DefineExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources, policy);
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class LaunchPlugin(ILaunchable runner) : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(Kind, [Aspects.Launchable], "Launch extension test"));
            builder.Export<ILaunchable>(_ => runner);
            builder.Export<IStorageBoundaryProvider>(_ => new Boundaries());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Boundaries : IStorageBoundaryProvider
    {
        public Task<StorageBoundaryDeclaration> DescribeAsync(EntityRef subject, CancellationToken ct) =>
            Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", subject.Id, Custody.Owned)], []));
    }

    private sealed class TestExtension : ILaunchExtension
    {
        public TestExtension(string id) => Id = id;

        public string Id { get; }

        public Func<LaunchExtensionContext, LaunchDescription, LaunchDescription> Extend
        { get; init; } = (_, description) => description;

        public Func<LaunchExtensionContext, LaunchDescription, Task>? Prepare { get; init; }

        public List<LaunchDescription> Prepared { get; } = [];

        public int ExtendCalls { get; private set; }

        public Task<LaunchDescription> ExtendAsync(
            LaunchExtensionContext context,
            LaunchDescription description,
            CancellationToken ct = default)
        {
            ExtendCalls++;
            return Task.FromResult(Extend(context, description));
        }

        public Task PrepareAsync(
            LaunchExtensionContext context,
            LaunchDescription approved,
            CancellationToken ct = default)
        {
            Prepared.Add(approved);
            return Prepare?.Invoke(context, approved) ?? Task.CompletedTask;
        }
    }

    /// <summary>A launchable that re-resolves its original invocation and refuses a changed
    /// description, like an ecosystem guarding approval against an instance change.</summary>
    private sealed class ExtensionLaunch(
        string executable,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string> environment) : ILaunchable
    {
        public int Starts { get; private set; }

        public LaunchDescription? Approved { get; private set; }

        public Task<LaunchDescription> DescribeAsync(
            EntityRef subject,
            LaunchRequest request,
            CancellationToken ct) =>
            Task.FromResult(new LaunchDescription(
                executable,
                [.. arguments],
                subject.Id,
                new Dictionary<string, string>(StringComparer.Ordinal),
                new Dictionary<string, SecretRef>(StringComparer.Ordinal),
                ProcessOwnership.Platform,
                "extension test caveat")
            {
                Environment = new Dictionary<string, string>(environment, StringComparer.Ordinal),
            });

        public async Task<ProcessOutcome> StartAsync(
            EntityRef subject,
            LaunchRequest request,
            LaunchDescription approved,
            IProcessStarter starter,
            CancellationToken ct)
        {
            Starts++;
            Approved = approved;

            // The game's own re-resolution check: the description handed to it must still match
            // what it would resolve now, even when an extension changed the approved process.
            if (!string.Equals(approved.Executable, executable, StringComparison.Ordinal)
                || !approved.Arguments.SequenceEqual(arguments, StringComparer.Ordinal))
            {
                throw new InvalidOperationException(
                    "the launch command changed after approval; preview again");
            }

            var spec = new ProcessSpec(
                approved.Executable,
                approved.Arguments,
                approved.WorkingArea,
                approved.Areas,
                approved.Environment,
                new Dictionary<string, SecretRef>(approved.Secrets, StringComparer.Ordinal),
                WaitForExit: true,
                new Dictionary<string, string>(StringComparer.Ordinal),
                approved.Ownership);
            return await starter.StartAsync(spec, ct);
        }
    }
}
