using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Cli.Commands;
using Re.Contracts.Commands;
using Re.Host;
using Re.Sample.Mods;
using Re.Vocab.Core;
using CompletionDirectives = Respect.CommandLine.CompletionDirectives;
using CompletionProtocol = Respect.CommandLine.CompletionProtocol;

namespace Re.Cli.Tests;

/// <summary>Completion driven as a shell drives it: a whole line through <c>completion complete</c>,
/// where any seam mismatch yields an empty candidate list and no diagnostic.</summary>
public class CompletionTests
{
    [Fact]
    public async Task Complete_HandsTheSourceItsSiblingValuesAndItsConfig()
    {
        SurfaceFixture.DisabledModsSource.Captured = null;
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));

        var captured = await harness.RunAsync(
            ["completion", "complete", "rl-test mod enable --mods x st"]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("stonecutter", "the argument's provider was asked");

        var seen = SurfaceFixture.DisabledModsSource.Captured;
        seen.Should().NotBeNull("a key only one side knows completes to nothing, silently");

        // Sibling values arrive as typed text; a half-finished line need not convert.
        seen!.Value.SiblingValues.Should().ContainKey("mods").WhoseValue.Should().Be("x");

        // Declared on the parameter, resolved by the host — the surface never sees the source type.
        seen.Value.Config.Should().Be(SurfaceFixture.EnabledFilter.Disabled);
    }

    [Fact]
    public async Task Complete_UndeclaredSiblings_DoNotReachTheSource()
    {
        SurfaceFixture.DisabledModsSource.Captured = null;
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));

        await harness.RunAsync(["completion", "complete", "rl-test mod enable --mods x st"]);

        // Only declared siblings reach the source, or the dependency list stops meaning anything.
        SurfaceFixture.DisabledModsSource.Captured!.Value.SiblingValues.Keys.Should().Equal("mods");
    }

    [Fact]
    public async Task Complete_FiltersByTheSiblingValueTypedOnTheLine()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (ModsPlugin.Id, new ModsPlugin(), TrustLevel.Signed));

        var all = await harness.RunAsync(["completion", "complete", "rl-test mods enable "]);
        all.Written.Should().Contain("sodium").And.Contain("iris").And.Contain("jei");

        var performance = await harness.RunAsync(
            ["completion", "complete", "rl-test mods enable --category performance "]);
        performance.Exit.Should().Be(0);
        performance.Written.Should().Contain("sodium").And.Contain("lithium");
        performance.Written.Should().NotContain("iris").And.NotContain("jei");
    }

    [Fact]
    public async Task Complete_FiltersByPrefixAndSiblingTogether()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (ModsPlugin.Id, new ModsPlugin(), TrustLevel.Signed));

        // Attached form: both spellings are one option only if the parser says so.
        var captured = await harness.RunAsync(
            ["completion", "complete", "rl-test mods enable --category=graphics i"]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("iris");
        captured.Written.Should().NotContain("sodium").And.NotContain("jei");
    }

    [Fact]
    public async Task Complete_EnumOption_OffersItsLowercaseTokens_WithoutAProvider()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));

        // The enum carries no completion provider; its closed set travels on the declaration as
        // lowercase tokens and Respect offers them straight from AllowedValues — no network, no source.
        var all = await harness.RunAsync(["completion", "complete", "rl-test bind t --mode "]);

        all.Exit.Should().Be(0);
        all.Written.Should().Contain("fast").And.Contain("careful");
    }

    [Fact]
    public async Task Complete_EnumOption_FiltersByPrefix_CaseSensitiveOnTheLowercaseSet()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));

        // Respect's Matching is ordinal StartsWith, so the lowercase 'c' selects careful and only it.
        var captured = await harness.RunAsync(["completion", "complete", "rl-test bind t --mode c"]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("careful").And.NotContain("fast");
    }

    [Fact]
    public async Task Complete_FileAndDirectoryControlsBecomeRespectCompletionDirectives()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir(),
            (PathPlugin.Id, new PathPlugin(), TrustLevel.Trusted));

        var directory = CompletionProtocol.Read((await harness.RunAsync(
            ["completion", "complete", "rl-test scan "])).Written);
        directory.Directives.HasFlag(CompletionDirectives.Directories).Should().BeTrue();
        directory.Directives.HasFlag(CompletionDirectives.Files).Should().BeFalse();

        var file = CompletionProtocol.Read((await harness.RunAsync(
            ["completion", "complete", "rl-test scan . --file "])).Written);
        file.Directives.HasFlag(CompletionDirectives.Files).Should().BeTrue();
    }

    [Fact]
    public async Task Complete_UnknownCommand_OffersNothingAndStillSucceeds()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());

        var captured = await harness.RunAsync(["completion", "complete", "rl-test nope "]);

        // A keypress must not raise: empty candidates, exit zero, the line left alone.
        captured.Exit.Should().Be(0);
        captured.Error.Should().NotContain("RCL1001");
    }
}

/// <summary>A plugin whose parameters use host-level path controls.</summary>
public sealed class PathPlugin : IPlugin
{
    public static readonly PluginId Id = new("test.paths");

    public void Configure(IPluginBuilder builder) =>
        builder.AddCommand<PathScanCommand, PathScanInput, PathScanOutput>();

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

[Command("test.paths/scan", Summary = "Scan a path")]
public sealed class PathScanCommand : ICommand<PathScanInput, PathScanOutput>
{
    public Task<PathScanOutput> HandleAsync(PathScanInput input, IExecutionContext context, CancellationToken ct)
        => Task.FromResult(new PathScanOutput(input.Directory));
}

public sealed record PathScanInput(
    [property: Argument("directory", Control = ParamControl.Directory)] string Directory,
    [property: Option("--file", Control = ParamControl.File)] string? File = null);

public sealed record PathScanOutput(string Directory);

/// <summary>The two aspect-specific <c>--kind</c> completers, driven as a shell drives them, over a
/// multi-ecosystem host: <c>plan</c> must offer only reconcilable kinds and <c>launch</c> only
/// launchable ones, or a launch-only kind is offered where nothing could plan it. A kind claiming
/// both aspects belongs on both surfaces; the prefix narrows within a surface; the display name rides
/// along as the menu gloss.</summary>
public class KindCompletionTests
{
    /// <summary>Contributes one subject kind with the given aspects — enough for completion, which
    /// reads the registry and never resolves a planner or runner.</summary>
    private sealed class KindEcosystem(PluginId id, string kind, string displayName, AspectId[] aspects)
        : IPlugin
    {
        public PluginId Id => id;

        public void Configure(IPluginBuilder builder) =>
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(kind, aspects, displayName));

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private static readonly KindEcosystem PlanOnly =
        new(new PluginId("eco.plan-only"), "demo:plan-only", "Plan-only kind", [Aspects.Reconcilable]);

    private static readonly KindEcosystem RunOnly =
        new(new PluginId("eco.run-only"), "demo:run-only", "Run-only kind", [Aspects.Launchable]);

    private static readonly KindEcosystem Both = new(
        new PluginId("eco.both"), "demo:both", "Both kind",
        [Aspects.Reconcilable, Aspects.Launchable, Aspects.Snapshotable, Aspects.Presentable]);

    private static readonly KindEcosystem SnapshotOnly = new(
        new PluginId("eco.snapshot-only"), "demo:snapshot-only", "Snapshot-only kind",
        [Aspects.Snapshotable]);

    private static readonly KindEcosystem PresentOnly = new(
        new PluginId("eco.present-only"), "demo:present-only", "Present-only kind",
        [Aspects.Presentable]);

    private static Task<SurfaceFixture.CliHarness> HarnessAsync() =>
        SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted),
            (PlanOnly.Id, PlanOnly, TrustLevel.Signed),
            (RunOnly.Id, RunOnly, TrustLevel.Signed),
            (Both.Id, Both, TrustLevel.Signed),
            (SnapshotOnly.Id, SnapshotOnly, TrustLevel.Signed),
            (PresentOnly.Id, PresentOnly, TrustLevel.Signed));

    [Fact]
    public async Task PlanKind_OffersReconcilableKindsAndNeverALaunchOnlyOne()
    {
        var harness = await HarnessAsync();

        var captured = await harness.RunAsync(["completion", "complete", "rl-test plan show --kind "]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("demo:plan-only", "plan claims the reconcilable kind");
        captured.Written.Should().Contain("demo:both", "a dual-aspect kind is reconcilable too");
        captured.Written.Should().NotContain(
            "demo:run-only", "a launch-only kind can never be planned, so it is never offered");
    }

    [Fact]
    public async Task PlanApplyKind_NarrowsTheSameWayAsPlanShow()
    {
        var harness = await HarnessAsync();

        var captured = await harness.RunAsync(["completion", "complete", "rl-test plan apply --kind "]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("demo:plan-only").And.Contain("demo:both");
        captured.Written.Should().NotContain("demo:run-only");
    }

    [Fact]
    public async Task LaunchKind_OffersLaunchableKindsAndNeverAReconcileOnlyOne()
    {
        var harness = await HarnessAsync();

        var captured = await harness.RunAsync(["completion", "complete", "rl-test launch --kind "]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("demo:run-only", "launch claims the launchable kind");
        captured.Written.Should().Contain("demo:both", "a dual-aspect kind is launchable too");
        captured.Written.Should().NotContain(
            "demo:plan-only", "a reconcile-only kind can never be started, so it is never offered");
    }

    [Fact]
    public async Task PresentKind_OffersPresentableKindsOnly()
    {
        var harness = await HarnessAsync();

        var captured = await harness.RunAsync(["completion", "complete", "rl-test present --kind "]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("demo:present-only").And.Contain("demo:both");
        captured.Written.Should().NotContain("demo:plan-only");
        captured.Written.Should().NotContain("demo:snapshot-only");
    }

    [Fact]
    public async Task ContainKind_OffersEveryRegisteredKindBecauseContainmentIsAService()
    {
        var harness = await HarnessAsync();

        var captured = await harness.RunAsync(["completion", "complete", "rl-test contain --kind "]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("demo:plan-only")
            .And.Contain("demo:run-only")
            .And.Contain("demo:snapshot-only")
            .And.Contain("demo:present-only");
    }

    [Fact]
    public async Task Kind_FiltersByThePrefixWithinTheSurface()
    {
        var harness = await HarnessAsync();

        // "demo:b" selects the dual-aspect kind out of the two reconcilable kinds.
        var captured = await harness.RunAsync(
            ["completion", "complete", "rl-test plan show --kind demo:b"]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("demo:both");
        captured.Written.Should().NotContain("demo:plan-only");
    }

    [Fact]
    public async Task Completer_CarriesTheDisplayNameAsTheMenuGloss()
    {
        // The shell-facing render need not print a description, so assert it on the completer directly:
        // the candidate a shell that supports glosses (zsh, fish) would show carries the display name.
        var host = await SurfaceFixture.BuildHostAsync(
            (PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted),
            (PlanOnly.Id, PlanOnly, TrustLevel.Signed),
            (RunOnly.Id, RunOnly, TrustLevel.Signed),
            (Both.Id, Both, TrustLevel.Signed),
            (SnapshotOnly.Id, SnapshotOnly, TrustLevel.Signed),
            (PresentOnly.Id, PresentOnly, TrustLevel.Signed));

        var listing = new HostKindListing(host);
        var reconcilable = new ReconcilableKindCompleter(listing);
        var launchable = new LaunchableKindCompleter(listing);
        var snapshotable = new SnapshotableKindCompleter(listing);
        var presentable = new PresentableKindCompleter(listing);
        var known = new KnownKindCompleter(listing);
        var empty = new Dictionary<string, object?>();

        var planned = await reconcilable.CompleteAsync(new CompletionRequest("", empty, null), default);
        var launched = await launchable.CompleteAsync(new CompletionRequest("", empty, null), default);
        var snapshotted = await snapshotable.CompleteAsync(
            new CompletionRequest("", empty, null), default);
        var presented = await presentable.CompleteAsync(
            new CompletionRequest("", empty, null), default);
        var every = await known.CompleteAsync(new CompletionRequest("", empty, null), default);

        planned.Should().Contain(c => c.Value == "demo:plan-only" && c.Description == "Plan-only kind");
        planned.Should().Contain(c => c.Value == "demo:both" && c.Description == "Both kind");
        planned.Should().NotContain(c => c.Value == "demo:run-only");

        launched.Should().Contain(c => c.Value == "demo:run-only" && c.Description == "Run-only kind");
        launched.Should().Contain(c => c.Value == "demo:both" && c.Description == "Both kind");
        launched.Should().NotContain(c => c.Value == "demo:plan-only");

        snapshotted.Should().Contain(c => c.Value == "demo:snapshot-only"
            && c.Description == "Snapshot-only kind");
        snapshotted.Should().Contain(c => c.Value == "demo:both");
        snapshotted.Should().NotContain(c => c.Value == "demo:plan-only");
        snapshotted.Should().NotContain(c => c.Value == "demo:run-only");

        presented.Should().Contain(c => c.Value == "demo:present-only"
            && c.Description == "Present-only kind");
        presented.Should().Contain(c => c.Value == "demo:both");
        presented.Should().NotContain(c => c.Value == "demo:plan-only");

        every.Select(c => c.Value).Should().BeEquivalentTo(
        [
            "demo:plan-only",
            "demo:run-only",
            "demo:both",
            "demo:snapshot-only",
            "demo:present-only",
        ]);
    }
}
