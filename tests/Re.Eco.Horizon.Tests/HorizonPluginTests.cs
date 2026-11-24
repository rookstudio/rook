using FluentAssertions;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Eco.Horizon.Tests;

/// <summary>The second real ecosystem contributes exactly the verbs it can serve, describes its
/// instances without inventing Minecraft's settings and starts the launcher only through the
/// supplied process boundary.</summary>
public sealed class HorizonPluginTests
{
    [Fact]
    public async Task DeclaresOnlyTheVerbsItCanHonestlyServe()
    {
        var host = await TestHost.CreateBuilder()
            .AddPlugin(VocabularyPlugin.Id, new VocabularyPlugin(), TrustLevel.Trusted)
            .AddPlugin(HorizonPlugin.Id, new HorizonPlugin(new FakeLauncher()), TrustLevel.Signed)
            .BuildAsync();

        host.State(HorizonPlugin.Id).Should().Be(PluginState.Active);
        var kind = host.ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
            .Contributions
            .Should().ContainSingle(item => item.Value.Kind == HorizonPlugin.Kind).Which.Value;
        kind.Aspects.Should().BeEquivalentTo([Aspects.Presentable, Aspects.Launchable]);
        kind.DisplayName.Should().Be("Horizon instance");
    }

    [Fact]
    public async Task DescribesTheInstanceSettingsAsReadOnlyData()
    {
        var settings = new HorizonSettings(new FakeLauncher());

        var fields = await settings.DescribeAsync(
            new EntityRef(HorizonPlugin.Kind, "demo"), CancellationToken.None);

        fields.Should().Contain(field => field.Name == "name" && field.Default == "Demo");
        fields.Should().Contain(field =>
            field.Name == "horizonVersion" && field.Default == "Nightly 2026-11-01");
        fields.Should().Contain(field => field.Name == "selected" && field.Default == "false");
        fields.Should().OnlyContain(field => field.ReadOnly);
    }

    [Fact]
    public async Task DescribesTheStorageRootAndProtectsUserData()
    {
        var storage = new HorizonStorage(new FakeLauncher());

        var declaration = await storage.DescribeAsync(
            new EntityRef(HorizonPlugin.Kind, "demo"), CancellationToken.None);

        declaration.WritableRoots.Should().ContainSingle().Which.Target
            .Should().Be("/tmp/horizon/instances/demo");
        declaration.SealedSubtrees.Should().Contain(seal =>
            seal.Prefix == "/tmp/horizon/instances/demo/saves"
            && seal.Reason == "horizon-user-saves"
            && seal.Custody == Custody.Borrowed);
        declaration.SealedSubtrees.Should().Contain(seal =>
            seal.Prefix == "/tmp/horizon/instances/demo/horizon-mods");
    }

    [Fact]
    public async Task BuildsTheLauncherInvocationAndStartsOnlyTheApprovedProcess()
    {
        var launcher = new FakeLauncher();
        var launch = new HorizonLaunch(launcher);
        var subject = new EntityRef(HorizonPlugin.Kind, "demo");

        var description = await launch.DescribeAsync(
            subject, new LaunchRequest(Identity: null), CancellationToken.None);
        description.Executable.Should().Be("/fake/horizon-launcher");
        description.Arguments.Should().Equal("play", "--instance", "demo");
        description.WorkingArea.Should().Be("/tmp/horizon/instances/demo");
        description.Caveat.Should().Contain("Horizon's own launcher");

        var starter = new RecordingStarter();
        var outcome = await launch.StartAsync(
            subject,
            new LaunchRequest(Identity: null),
            description,
            starter,
            CancellationToken.None);

        outcome.Successful.Should().BeTrue();
        starter.Spec.Should().NotBeNull();
        starter.Spec!.Executable.Should().Be(description.Executable);
        starter.Spec.Arguments.Should().Equal(description.Arguments);
        starter.Spec.WaitForExit.Should().BeTrue();
        starter.Spec.Ownership.Should().Be(ProcessOwnership.Platform);
    }

    [Fact]
    public async Task ResolvesAnIdAndRefusesAnAmbiguousName()
    {
        var launcher = new FakeLauncher();
        launcher.Instances[1] = launcher.Instances[1] with { Id = "demo-one" };
        launcher.Instances.Add(new HorizonInstance(
            "demo-two", "Demo", "own", "/tmp/horizon/instances/demo-two",
            null, null, false, null, null, null, 0, null));

        var resolved = await HorizonLauncherClient.ResolveAsync(
            launcher, "demo-one", CancellationToken.None);
        resolved.Id.Should().Be("demo-one");

        var ambiguous = () => HorizonLauncherClient.ResolveAsync(
            launcher, "Demo", CancellationToken.None);
        await ambiguous.Should().ThrowAsync<HorizonInstanceAmbiguousException>()
            .WithMessage("*demo*");
    }

    [Fact]
    public async Task RefusesASubjectThatIsNotHorizons()
    {
        var settings = new HorizonSettings(new FakeLauncher());

        var describe = () => settings.DescribeAsync(
            new EntityRef("eco:minecraft/instance", "demo"), CancellationToken.None);

        await describe.Should().ThrowAsync<ArgumentException>();
    }
}
