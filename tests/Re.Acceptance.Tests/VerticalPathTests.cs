using FluentAssertions;
using Re.Accounts.Minecraft;

namespace Re.Acceptance.Tests;

/// <summary>The MVP contract of <c>docs/mvp.md</c>, executed.
///
/// <para>Every other suite in this repository proves one layer against stubs of its neighbours.
/// This one proves the claim a person can check: an empty workspace, two command lines, a running
/// game - and the exit codes a script would branch on. It is deliberately the only place that sees
/// the surface, the kernel and the ecosystem at once, and it is deliberately hermetic: Mojang's
/// availability is not part of the claim, and a suite that needed the network could not be a
/// gate.</para></summary>
public class VerticalPathTests
{
    private const string Kind = "eco:minecraft/instance";
    private const string Identity = "Test_Player";

    /// <summary>The whole promise, in the order a person meets it: plan, apply, apply again, refuse
    /// the launch, allow it, and read the exit code.
    ///
    /// <para>One test rather than six because the steps are not independent - each one's precondition
    /// is the previous one's effect, and six tests would each have to re-drive the ones before it
    /// through a real filesystem, a real journal and a real process. The assertions are named in
    /// the failure messages, so a break still says which link gave way.</para></summary>
    [Fact]
    public async Task EmptyWorkspaceBecomesARunningGame()
    {
        await using var rl = await Launcher.StartAsync();

        // 1. The plan is a claim about content, and it says so before anything is written.
        var planned = await rl.RunAsync("plan", "show", Vanilla.Version, "--kind", Kind);

        planned.Exit.Should().Be(0, "showing a plan writes nothing and cannot fail");
        rl.Transport.Requested.Should().Contain(
            Vanilla.AssetIndexUrl,
            "the asset index is metadata a plan has to read to name the objects in it");
        File.Exists(rl.WorldPath(Vanilla.ClientTarget)).Should().BeFalse(
            "a dry run places no content; that the realm creates its own empty roots is bookkeeping,"
            + " not a write to the world");

        // 2. Applying it converges the workspace. This is the first command of docs/mvp.md.
        var applied = await rl.RunAsync(
            "plan", "apply", Vanilla.Version, "--kind", Kind, "--allow-sources", "all");

        applied.Exit.Should().Be(0, "a clean install is a success and a script must see one");
        applied.Output.Should().NotContain("Failed", "nothing in this fixture can fail to arrive");

        foreach (var target in Vanilla.Targets)
        {
            File.Exists(rl.WorldPath(target)).Should().BeTrue(
                $"'{target}' is named by the plan and promised by a publisher digest");
        }

        File.ReadAllBytes(rl.WorldPath(Vanilla.ClientTarget)).Should().Equal(
            Vanilla.ClientJar, "content is admitted under the digest that names it");
        File.ReadAllBytes(rl.WorldPath(Vanilla.SoundTarget)).Should().Equal(
            Vanilla.AssetSound, "an asset object is addressed by its own SHA-1");

        // 3. The natives are a derived tree, not a download: one immutable generation holding the
        //    selected entries and nothing else.
        var natives = NativeGeneration(rl);

        Directory.GetFiles(natives).Select(Path.GetFileName).Should().BeEquivalentTo(
            [Vanilla.NativeFile],
            "the projection selects by suffix, so the manifest beside it must not be extracted");
        File.ReadAllBytes(Path.Combine(natives, Vanilla.NativeFile)).Should().Equal(
            Vanilla.NativeContent, "an extracted entry is published whole or not at all");

        // 4. Convergence is idempotent: the second run is a no-op that reaches for nothing.
        rl.Transport.Requested.Clear();
        var again = await rl.RunAsync(
            "plan", "apply", Vanilla.Version, "--kind", Kind, "--allow-sources", "all");

        again.Exit.Should().Be(0, "a satisfied subject is a success, not a failure");
        rl.Transport.Requested.Should().NotContain(
            Vanilla.ClientUrl,
            "content already satisfying its promise is skipped rather than fetched again");

        // 5. Launching is irreversible, so it does not happen until it is allowed.
        var declined = await rl.RunAsync(
            "launch", Vanilla.Version, "--kind", Kind, "--identity", Identity);

        declined.Exit.Should().Be(
            0, "a consent gate refusing is the gate working, not the command failing");
        rl.Java.Ran.Should().BeFalse("nothing may start before --allow-launch is explicit");

        // 6. The second command of docs/mvp.md: a real supervised process, started by the kernel,
        //    from the command line ReLib assembled.
        var launched = await rl.RunAsync(
            "launch", Vanilla.Version, "--kind", Kind, "--allow-launch", "--identity", Identity);

        launched.Exit.Should().Be(0, "the game ran and exited cleanly");
        rl.Java.Ran.Should().BeTrue("the launch reached the process boundary");
        rl.Java.Arguments.Should().Contain(
            Vanilla.MainClass, "ReLib assembles the command line and the kernel starts exactly it");
        rl.Java.Arguments.Should().Contain(
            argument => argument.Contains(Identity, StringComparison.Ordinal),
            "the offline identity is explicit input, passed through ReLib's placeholders");

        var classpath = rl.Java.Arguments
            .SkipWhile(argument => argument is not "-cp" and not "-classpath")
            .Skip(1)
            .FirstOrDefault();

        classpath.Should().NotBeNull("a vanilla launch is a classpath launch");
        classpath.Should().Contain(
            rl.WorldPath(Vanilla.ClientTarget),
            "the JVM is pointed at the client jar the realm materialized, not at a plan address");
        classpath.Should().Contain(
            rl.WorldPath(Vanilla.LwjglTarget),
            "every library the profile lists is on the classpath at its materialized path");
        rl.Java.Arguments.Should().Contain(
            argument => argument.Contains(natives, StringComparison.Ordinal),
            "the natives generation is what ${re_natives} resolves to");
    }

    /// <summary>A launch against a workspace nothing was installed into must be refused, and the
    /// refusal must be a non-zero exit: a script that reads 0 here starts a JVM on a missing
    /// jar.</summary>
    [Fact]
    public async Task LaunchingWhatWasNeverInstalledIsRefused()
    {
        await using var rl = await Launcher.StartAsync();

        var launched = await rl.RunAsync(
            "launch", Vanilla.Version, "--kind", Kind, "--allow-launch", "--identity", Identity);

        launched.Exit.Should().NotBe(
            0, "an uninstalled subject cannot be launched and the caller has to hear so");
        rl.Java.Ran.Should().BeFalse("nothing may be started before the install is satisfied");
        (launched.Output + launched.Error).Should().Contain(
            "plan apply", "a refusal names the command that would fix it");
    }

    [Fact]
    public async Task ProductLaunchUsesSelectedOfflineAccountAndSameSupervisedRelibPath()
    {
        await using var rl = await Launcher.StartAsync();
        var loggedIn = await rl.RunAsync(
            "minecraft", "account", "login", "offline", "--name", Identity);
        loggedIn.Exit.Should().Be(0);
        var account = AccountId(loggedIn);
        (await rl.RunAsync("minecraft", "account", "use", account)).Exit.Should().Be(0);
        var instance = "product-vanilla";
        (await rl.RunAsync(
            "minecraft", "instance", "create", instance, "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);
        var installed = await rl.RunAsync(
            "minecraft", "instance", "install", instance, "--allow-sources", "all");
        installed.Exit.Should().Be(0, installed.Output + installed.Error);

        var declined = await rl.RunAsync("minecraft", "instance", "launch", instance);
        declined.Exit.Should().Be(0);
        rl.Java.Ran.Should().BeFalse();

        var launched = await rl.RunAsync(
            "minecraft", "instance", "launch", instance, "--allow-launch");

        launched.Exit.Should().Be(0);
        rl.Java.Ran.Should().BeTrue();
        rl.Java.Arguments.Should().Contain(Vanilla.MainClass);
        rl.Java.Arguments.Should().Contain(
            argument => argument.Contains(Identity, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ProductLaunchProjectsOnlyMicrosoftAccessTokenAtProcessBoundary()
    {
        const string access = "online-access-secret-sentinel";
        const string refresh = "online-refresh-secret-sentinel";
        await using var rl = await Launcher.StartAsync();
        var credential = await rl.AccountSecrets.StoreAsync(
            MinecraftCredentialBundleCodec.Serialize(new MinecraftCredentialBundle
            {
                AccessToken = access,
                RefreshToken = refresh,
            }));
        var account = new MinecraftAccount
        {
            Id = "microsoft:550e8400-e29b-41d4-a716-446655440000",
            Provider = MinecraftAccountProviders.Microsoft,
            ProfileId = "550e8400-e29b-41d4-a716-446655440000",
            Username = "OnlinePlayer",
            ExpiryUtc = DateTimeOffset.UtcNow.AddHours(1),
            CredentialHandle = credential.Value,
        };
        await rl.Accounts.SaveAsync(account);
        await rl.Accounts.SelectAsync(account.Id);
        const string instance = "online-vanilla";
        (await rl.RunAsync(
            "minecraft", "instance", "create", instance, "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);
        var installed = await rl.RunAsync(
            "minecraft", "instance", "install", instance, "--allow-sources", "all");
        installed.Exit.Should().Be(0, installed.Output + installed.Error);

        var dryRun = await rl.RunAsync("minecraft", "instance", "launch", instance);
        dryRun.Exit.Should().Be(0);
        rl.Java.Ran.Should().BeFalse();

        var launched = await rl.RunAsync(
            "minecraft", "instance", "launch", instance, "--allow-launch");

        launched.Exit.Should().Be(0, launched.Output + launched.Error);
        rl.Java.Ran.Should().BeTrue();
        rl.Java.Arguments.Should().Contain(access)
            .And.NotContain(refresh)
            .And.NotContain("${re_minecraft_access_token}");
        var visible = launched.Output + launched.Error;
        visible.Should().NotContain(access).And.NotContain(refresh);
    }

    [Fact]
    public async Task ProductLaunchWithoutAnAccountRefusesBeforeTheProcessBoundary()
    {
        await using var rl = await Launcher.StartAsync();
        var instance = "no-account";
        (await rl.RunAsync(
            "minecraft", "instance", "create", instance, "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);
        var installed = await rl.RunAsync(
            "minecraft", "instance", "install", instance, "--allow-sources", "all");
        installed.Exit.Should().Be(0, installed.Output + installed.Error);

        var launched = await rl.RunAsync(
            "minecraft", "instance", "launch", instance, "--allow-launch");

        launched.Exit.Should().NotBe(0);
        rl.Java.Ran.Should().BeFalse();
        launched.Output.Should().Contain("No Minecraft account is selected");
    }

    [Fact]
    public async Task ExplicitLaunchAccountOverridesInstanceAndGlobalSelections()
    {
        await using var rl = await Launcher.StartAsync();
        var global = AccountId(await rl.RunAsync(
            "minecraft", "account", "login", "offline", "--name", "Global_User"));
        var instanceAccount = AccountId(await rl.RunAsync(
            "minecraft", "account", "login", "offline", "--name", "Instance_User"));
        var explicitAccount = AccountId(await rl.RunAsync(
            "minecraft", "account", "login", "offline", "--name", "Explicit_User"));
        (await rl.RunAsync("minecraft", "account", "use", global)).Exit.Should().Be(0);
        var instance = "account-precedence";
        (await rl.RunAsync(
            "minecraft", "instance", "create", instance, "--game-version", Vanilla.Version,
            "--account", instanceAccount)).Exit.Should().Be(0);
        var installed = await rl.RunAsync(
            "minecraft", "instance", "install", instance, "--allow-sources", "all");
        installed.Exit.Should().Be(0, installed.Output + installed.Error);

        var launched = await rl.RunAsync(
            "minecraft", "instance", "launch", instance, "--account", explicitAccount, "--allow-launch");

        launched.Exit.Should().Be(0);
        rl.Java.Arguments.Should().Contain(
            argument => argument.Contains("Explicit_User", StringComparison.Ordinal));
        rl.Java.Arguments.Should().NotContain(
            argument => argument.Contains("Instance_User", StringComparison.Ordinal)
                || argument.Contains("Global_User", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MissingExplicitAccountDoesNotFallBackToSelectedAccount()
    {
        await using var rl = await Launcher.StartAsync();
        var selected = AccountId(await rl.RunAsync(
            "minecraft", "account", "login", "offline", "--name", Identity));
        (await rl.RunAsync("minecraft", "account", "use", selected)).Exit.Should().Be(0);
        var instance = "broken-explicit";
        (await rl.RunAsync(
            "minecraft", "instance", "create", instance, "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);
        var installed = await rl.RunAsync(
            "minecraft", "instance", "install", instance, "--allow-sources", "all");
        installed.Exit.Should().Be(0, installed.Output + installed.Error);

        var launched = await rl.RunAsync(
            "minecraft", "instance", "launch", instance, "--account", "offline:missing", "--allow-launch");

        launched.Exit.Should().NotBe(0);
        launched.Output.Should().Contain("explicit launch").And.Contain("does not exist");
        rl.Java.Ran.Should().BeFalse();
    }

    [Fact]
    public async Task MissingInstanceAccountDoesNotFallBackToSelectedAccount()
    {
        await using var rl = await Launcher.StartAsync();
        var instanceAccount = AccountId(await rl.RunAsync(
            "minecraft", "account", "login", "offline", "--name", "Removed_User"));
        var global = AccountId(await rl.RunAsync(
            "minecraft", "account", "login", "offline", "--name", "Global_User"));
        (await rl.RunAsync("minecraft", "account", "use", global)).Exit.Should().Be(0);
        var instance = "broken-instance-account";
        (await rl.RunAsync(
            "minecraft", "instance", "create", instance, "--game-version", Vanilla.Version,
            "--account", instanceAccount)).Exit.Should().Be(0);
        (await rl.RunAsync("minecraft", "account", "logout", instanceAccount)).Exit.Should().Be(0);
        var installed = await rl.RunAsync(
            "minecraft", "instance", "install", instance, "--allow-sources", "all");
        installed.Exit.Should().Be(0, installed.Output + installed.Error);

        var launched = await rl.RunAsync(
            "minecraft", "instance", "launch", instance, "--allow-launch");

        launched.Exit.Should().NotBe(0);
        launched.Output.Should().Contain("instance-selected").And.Contain("does not exist");
        rl.Java.Ran.Should().BeFalse();
    }

    [Fact]
    public async Task AnOverlongArtifactIsRejectedBeforeItCanReachTheWorld()
    {
        var transport = Vanilla.Transport().Replace(
            Vanilla.ClientUrl, [.. Vanilla.ClientJar, 0xff]);
        await using var rl = await Launcher.StartAsync(transport);

        var applied = await rl.RunAsync(
            "plan", "apply", Vanilla.Version, "--kind", Kind, "--allow-sources", "all");

        applied.Exit.Should().NotBe(0, "the response exceeded its publisher-declared size");
        File.Exists(rl.WorldPath(Vanilla.ClientTarget)).Should().BeFalse(
            "an oversized response stays in staging and is never installed");
        applied.Output.Should().Contain(Vanilla.ClientTarget).And.Contain("step.failed");
    }

    /// <summary>A game that crashes is a failure, and the launcher's exit code has to say so.
    /// Everything else in this file would pass with an exit code that is always zero.</summary>
    [Fact]
    public async Task AGameThatExitsNonZeroIsAFailedLaunch()
    {
        await using var rl = await Launcher.StartAsync();

        (await rl.RunAsync(
            "plan", "apply", Vanilla.Version, "--kind", Kind, "--allow-sources", "all"))
            .Exit.Should().Be(0);

        rl.Java.Rewrite(exitCode: 1);
        var launched = await rl.RunAsync(
            "launch", Vanilla.Version, "--kind", Kind, "--allow-launch", "--identity", Identity);

        rl.Java.Ran.Should().BeTrue("the process started; it is its result that is bad");
        launched.Exit.Should().NotBe(0, "a crashed game is not a successful launch");
    }

    /// <summary>An apply that cannot reach its sources has failed, whatever it printed. This is the
    /// second half of the exit-code claim: a refusal is not a success.</summary>
    [Fact]
    public async Task AnApplyWithoutSourceConsentIsAFailure()
    {
        await using var rl = await Launcher.StartAsync();

        var applied = await rl.RunAsync("plan", "apply", Vanilla.Version, "--kind", Kind);

        applied.Exit.Should().NotBe(
            0, "no source was consented to, so nothing could be installed");
        File.Exists(rl.WorldPath(Vanilla.ClientTarget)).Should().BeFalse(
            "an unconsented reach places no bytes");
    }

    private static string AccountId(Launcher.Run run)
    {
        run.Exit.Should().Be(0, run.Output + run.Error);
        return run.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .First(line => line.Contains("offline:", StringComparison.Ordinal))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Last();
    }

    /// <summary>The one generation directory under <c>natives/</c>, which is the projection's whole
    /// output. Its name is a digest of the recipe, so the test finds it rather than computing
    /// it: recomputing it here would agree with any change to the recipe.</summary>
    private static string NativeGeneration(Launcher rl)
    {
        var root = rl.WorldPath($"{Vanilla.Version}/natives");
        Directory.Exists(root).Should().BeTrue("the projection publishes one tree under natives/");

        var generations = Directory.GetDirectories(root);
        generations.Should().ContainSingle(
            "one profile is one recipe, and a recipe is one immutable generation");
        return generations[0];
    }
}
