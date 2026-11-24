using System.Text.Json;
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
    public async Task StartsTheGameBinaryNotAnotherLauncher()
    {
        var home = Path.Combine(
            Path.GetTempPath(), $"re-horizon-launch-{Guid.NewGuid():n}");
        Directory.CreateDirectory(home);
        try
        {
            var launcher = new FakeLauncher();
            launcher.Instances[1] = launcher.Instances[1] with { Home = home };
            var launch = new HorizonLaunch(
                launcher,
                new FakeGames(),
                new FakeSessions(new HorizonSession("Alex", "uuid-alex", "token")));
            var subject = new EntityRef(HorizonPlugin.Kind, "demo");

            var description = await launch.DescribeAsync(
                subject, new LaunchRequest(Identity: null), CancellationToken.None);
            description.Executable.Should().Be(
                "/games/horizon/versions/v2026.11.01/horizon-client");
            description.Arguments.Should().Equal(
                "--resources",
                "/games/horizon/versions/v2026.11.01/.local/horizon-client/26.3");
            description.WorkingArea.Should().Be(home);
            description.Caveat.Should().Contain("game binary directly");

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
            starter.Spec.Environment["HORIZON_SESSION_FILE"].Should().NotBeNullOrEmpty();
            starter.Spec.Environment.Should().NotContainKey("HORIZON_LAUNCHER_EXE");
            starter.Spec.Environment["HORIZON_HOME"].Should().Be(home);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public async Task UsesTheSelectedPlatformMicrosoftSessionWithoutHorizonsAccount()
    {
        var home = Path.Combine(
            Path.GetTempPath(), $"re-horizon-platform-{Guid.NewGuid():n}");
        Directory.CreateDirectory(home);
        try
        {
            var launcher = new FakeLauncher();
            launcher.Instances[1] = launcher.Instances[1] with { Home = home };
            launcher.Accounts = launcher.Accounts with { Owner = false };
            var sessions = new FakeSessions(new HorizonSession(
                "Alex", "069a79f4-44e9-4726-a5be-fca90e38aaf5", "minecraft-access-token"));
            var launch = new HorizonLaunch(launcher, new FakeGames(), sessions);
            var subject = new EntityRef(HorizonPlugin.Kind, "demo");

            var description = await launch.DescribeAsync(
                subject, new LaunchRequest(Identity: null), CancellationToken.None);
            var starter = new SessionCapturingStarter();
            var outcome = await launch.StartAsync(
                subject,
                new LaunchRequest(Identity: null),
                description,
                starter,
                CancellationToken.None);

            outcome.Successful.Should().BeTrue();
            starter.Spec!.Environment.Should().NotContainKey("HORIZON_LAUNCHER_EXE");
            using var session = JsonDocument.Parse(starter.SessionJson!);
            session.RootElement.GetProperty("name").GetString().Should().Be("Alex");
            session.RootElement.GetProperty("uuid").GetString()
                .Should().Be("069a79f4-44e9-4726-a5be-fca90e38aaf5");
            session.RootElement.GetProperty("access_token").GetString()
                .Should().Be("minecraft-access-token");
            session.RootElement.GetProperty("user_type").GetString().Should().Be("msa");
            if (!OperatingSystem.IsWindows())
            {
                starter.SessionMode.Should().Be(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite,
                    "the game refuses a session file other users can read");
            }
            File.Exists(starter.SessionPath).Should().BeFalse(
                "the read-once session must not outlive the launch");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public async Task StartsAnOfflineProfileWithoutAnyAccountSession()
    {
        var home = Path.Combine(
            Path.GetTempPath(), $"re-horizon-offline-{Guid.NewGuid():n}");
        Directory.CreateDirectory(home);
        try
        {
            var launcher = new FakeLauncher();
            launcher.Instances[1] = launcher.Instances[1] with { Home = home };
            launcher.Accounts = launcher.Accounts with { Owner = false };
            var launch = new HorizonLaunch(launcher, new FakeGames(), new FakeSessions(null));
            var subject = new EntityRef(HorizonPlugin.Kind, "demo");
            var request = new LaunchRequest(Identity: "OfflineAlex", Offline: true);

            var description = await launch.DescribeAsync(subject, request, CancellationToken.None);
            description.Caveat.Should().Contain("Offline");

            var starter = new RecordingStarter();
            var outcome = await launch.StartAsync(
                subject, request, description, starter, CancellationToken.None);

            outcome.Successful.Should().BeTrue();
            starter.Spec!.Environment["HORIZON_PLAYER_NAME"].Should().Be("OfflineAlex");
            starter.Spec.Environment.Should().NotContainKey("HORIZON_SESSION_FILE");
            starter.Spec.Environment.Should().NotContainKey("HORIZON_LAUNCHER_EXE");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public async Task ResolvesAnIdAndRefusesAnAmbiguousName()
    {
        var launcher = new FakeLauncher();
        launcher.Instances[1] = launcher.Instances[1] with { Id = "demo-one" };
        launcher.Instances.Add(new HorizonInstance(
            "demo-two", "Demo", "own", "/tmp/horizon/instances/demo-two",
            null, null, false, null, null, null, 0, null));

        var resolved = await HorizonResolver.ResolveAsync(
            launcher, "demo-one", CancellationToken.None);
        resolved.Id.Should().Be("demo-one");

        var ambiguous = () => HorizonResolver.ResolveAsync(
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
