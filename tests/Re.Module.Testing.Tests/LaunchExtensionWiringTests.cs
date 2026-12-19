using FluentAssertions;
using Re.Abi;
using Re.Application.Launching;
using Re.Kernel.Contracts;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Testing.Tests;

/// <summary>A module's <c>AddLaunchExtension</c> contribution lands in the registry shared by the
/// service bag and the launch workflow, and its transformation is visible in a launch preview.</summary>
public sealed class LaunchExtensionWiringTests
{
    private const string Kind = "eco:test/launch";

    [Fact]
    public async Task ModuleLaunchExtensionReachesTheSharedWorkflowRegistry()
    {
        var extension = new FakeExtension();
        await using var host = await ModuleTestHost.StartAsync(new ExtensionModule(extension));

        host.Services.Require<LaunchExtensionRegistry>()
            .Should().BeSameAs(host.LaunchExtensions);
        host.LaunchExtensions.List().Should().ContainSingle()
            .Which.Should().BeSameAs(extension);

        var result = await host.Launch.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("subject", Kind)));

        result.Approved.Should().BeFalse();
        result.Preview.Should().NotBeNull();
        result.Preview!.Description.Arguments.Should().Equal("base", "extended");
        result.Consent.Should().Contain("ext.test");
        extension.PrepareCalls.Should().Be(0);
    }

    private sealed class ExtensionModule(FakeExtension extension) : ILauncherModule
    {
        public string Id => "launch-extension-module";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            builder.AddLaunchExtension(extension);
            builder.AddPlugin(new PluginId("test.launch"), new ExtensionLaunchPlugin());
        }
    }

    private sealed class FakeExtension : ILaunchExtension
    {
        public string Id => "ext.test";

        public int PrepareCalls { get; private set; }

        public Task<LaunchDescription> ExtendAsync(
            LaunchExtensionContext context,
            LaunchDescription description,
            CancellationToken ct = default) =>
            Task.FromResult(description with
            {
                Arguments = [.. description.Arguments, "extended"],
            });

        public Task PrepareAsync(
            LaunchExtensionContext context,
            LaunchDescription approved,
            CancellationToken ct = default)
        {
            PrepareCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class ExtensionLaunchPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(Kind, [Aspects.Launchable], "Launch extension test"));
            builder.Export<ILaunchable>(_ => new ExtensionLaunch());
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

    private sealed class ExtensionLaunch : ILaunchable
    {
        public Task<LaunchDescription> DescribeAsync(
            EntityRef subject,
            LaunchRequest request,
            CancellationToken ct) =>
            Task.FromResult(new LaunchDescription(
                "test-executable",
                ["base"],
                subject.Id,
                new Dictionary<string, string>(StringComparer.Ordinal),
                new Dictionary<string, SecretRef>(StringComparer.Ordinal),
                ProcessOwnership.Platform,
                null));

        public Task<ProcessOutcome> StartAsync(
            EntityRef subject,
            LaunchRequest request,
            LaunchDescription approved,
            IProcessStarter starter,
            CancellationToken ct) =>
            throw new NotSupportedException("this test only previews the launch");
    }
}
