using FluentAssertions;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Sdk.Tests;

public sealed class LaunchExtensionConformanceTests
{
    [Fact]
    public void ConformanceReportsAndRejectsDuplicateOrBlankLaunchExtensionIds()
    {
        var report = ModuleConformance.Inspect(new ExtensionModule());

        report.LaunchExtensions.Should().Equal("ext.one", "ext.one", " ");
        report.Issues.Select(issue => issue.Code).Should().Contain(
            "launch-extension.duplicate",
            "launch-extension.id-empty");
    }

    private sealed class ExtensionModule : ILauncherModule
    {
        public string Id => "extension-conformance";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            builder.AddLaunchExtension(new Extension("ext.one"));
            builder.AddLaunchExtension(new Extension("ext.one"));
            builder.AddLaunchExtension(new Extension(" "));
        }
    }

    private sealed class Extension(string id) : ILaunchExtension
    {
        public string Id => id;

        public Task<LaunchDescription> ExtendAsync(
            LaunchExtensionContext context,
            LaunchDescription description,
            CancellationToken ct = default) =>
            Task.FromResult(description);
    }
}
