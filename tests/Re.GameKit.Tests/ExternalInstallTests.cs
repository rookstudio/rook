using Re.GameKit.Installs;
using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class ExternalInstallTests
{
    [Fact]
    public void KeepsProviderOrderAndDeduplicatesGameTrees()
    {
        using var tree = new TempTree();
        var game = tree.PathOf("game");
        Directory.CreateDirectory(game);
        var first = new FakeProvider("official", "Official", [
            Candidate("official", "Official", "one", game),
        ]);
        var second = new FakeProvider("hyprism", "HyPrism", [
            Candidate("hyprism", "HyPrism", "two", game),
            Candidate("hyprism", "HyPrism", "three", tree.PathOf("other")),
        ]);

        var report = ExternalInstallDiscovery.Discover(
            [first, second], Context(tree));

        report.Candidates.Select(item => item.InstallId).Should().Equal("one", "three");
        report.Failures.Should().BeEmpty();
        report.Searched.Should().Equal("official-root", "hyprism-root");
    }

    [Fact]
    public void IsolatesAProviderFailureAndKeepsTheRest()
    {
        var healthy = new FakeProvider("official", "Official", [
            Candidate("official", "Official", "one", "/tmp/game"),
        ]);
        var broken = new ThrowingProvider();

        var report = ExternalInstallDiscovery.Discover(
            [broken, healthy], Context());

        report.Candidates.Should().ContainSingle();
        report.Failures.Should().ContainSingle();
        report.Failures[0].ProviderId.Should().Be("broken");
    }

    [Fact]
    public void PropagatesCancellationInsteadOfReportingAFailure()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => ExternalInstallDiscovery.Discover(
            [new FakeProvider("official", "Official", [])], Context(), cts.Token);

        act.Should().Throw<OperationCanceledException>();
    }

    private static ExternalInstallContext Context(TempTree? tree = null) =>
        new("hytale", tree?.PathOf("home") ?? "/tmp/home", "/tmp/data");

    private static ExternalInstallCandidate Candidate(
        string providerId, string providerName, string installId, string gameDirectory) =>
        new(
            providerId,
            providerName,
            "hytale",
            installId,
            installId,
            Path.GetDirectoryName(gameDirectory) ?? gameDirectory,
            gameDirectory);

    private sealed class FakeProvider(
        string id,
        string name,
        IReadOnlyList<ExternalInstallCandidate> candidates) : IExternalInstallProvider
    {
        public string Id => id;
        public string DisplayName => name;

        public ExternalInstallProviderResult Discover(
            ExternalInstallContext context, CancellationToken ct = default) =>
            new(candidates, [id + "-root"]);
    }

    private sealed class ThrowingProvider : IExternalInstallProvider
    {
        public string Id => "broken";
        public string DisplayName => "Broken";

        public ExternalInstallProviderResult Discover(
            ExternalInstallContext context, CancellationToken ct = default) =>
            throw new InvalidOperationException("cannot read");
    }
}
