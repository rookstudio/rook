using System.Text.Json;
using FluentAssertions;
using Re.Application;

namespace Re.Acceptance.Tests.Product;

public sealed class SecretContainmentTests
{
    private const string AccessToken = "acceptance-access-token-sentinel-7f5d";
    private const string RefreshToken = "acceptance-refresh-token-sentinel-4ac9";
    private static readonly string[] Sentinels = [AccessToken, RefreshToken];

    [Fact]
    public async Task OnlineLaunchKeepsCredentialBytesOutOfEveryRuntimeArtifactAndDiagnostic()
    {
        await using var fixture = await SecretContainmentFixture.StartAsync();
        await fixture.SeedAccountAsync(AccessToken, RefreshToken);
        WriteRuntimeArtifactRoots(fixture);
        const string instance = "secret-containment";
        await fixture.PrepareInstanceAsync(instance);

        var plan = await fixture.RunAsync("--json", "minecraft", "instance", "plan", instance);
        var dryRunUses = fixture.Vault.Uses;
        var dryRun = await fixture.RunAsync("--json", "minecraft", "instance", "launch", instance);

        dryRun.Exit.Should().Be(0, dryRun.Output + dryRun.Error);
        fixture.Vault.Uses.Should().Be(
            dryRunUses, "an unapproved launch must not read credentials");
        fixture.Java.Ran.Should().BeFalse();

        var launched = await fixture.RunAsync(
            "--json", "minecraft", "instance", "launch", instance, "--allow-launch");

        launched.Exit.Should().Be(0, launched.Output + launched.Error);
        fixture.Java.Ran.Should().BeTrue();
        File.ReadAllText(fixture.Java.Record).Should().Be("launched\n")
            .And.NotContain(AccessToken)
            .And.NotContain(RefreshToken);
        fixture.Vault.Uses.Should().Be(dryRunUses + 1);
        fixture.Vault.ActiveCallbacks.Should().Be(0);

        var journal = await fixture.ReadJournalDiagnosticsAsync();
        var serializedPlan = JsonSerializer.Serialize(new
        {
            plan.Exit,
            plan.Output,
            plan.Error,
        });
        var serializedResult = JsonSerializer.Serialize(new
        {
            launched.Exit,
            launched.Output,
            launched.Error,
        });
        fixture.AssertNoSentinels(
            Sentinels,
            ("plan diagnostics", serializedPlan),
            ("result diagnostics", serializedResult),
            ("stdout", plan.Output + dryRun.Output + launched.Output),
            ("stderr", plan.Error + dryRun.Error + launched.Error),
            ("json", serializedPlan + serializedResult),
            ("journal diagnostics", string.Join('\n', journal)));
    }

    [Fact]
    public async Task VaultFailureAndCanceledLaunchDoNotExposeCredentialBytes()
    {
        await using var fixture = await SecretContainmentFixture.StartAsync();
        await fixture.SeedAccountAsync(AccessToken, RefreshToken);
        WriteRuntimeArtifactRoots(fixture);
        const string instance = "secret-failure";
        await fixture.PrepareInstanceAsync(instance);
        fixture.Vault.ThrowFromUse = true;

        var failed = await fixture.RunAsync(
            "--json", "minecraft", "instance", "launch", instance, "--allow-launch");

        failed.Exit.Should().Be(1);
        failed.Output.Should().Contain("process.start-failed");
        fixture.Vault.ActiveCallbacks.Should().Be(0);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var canceled = await fixture.RunAsync(
            ["--json", "minecraft", "instance", "launch", instance, "--allow-launch"],
            cancellation.Token);

        canceled.Exit.Should().NotBe(0);
        fixture.AssertNoSentinels(
            Sentinels,
            ("failure stdout", failed.Output),
            ("failure stderr", failed.Error),
            ("failure json", JsonSerializer.Serialize(failed)),
            ("cancellation stdout", canceled.Output),
            ("cancellation stderr", canceled.Error),
            ("cancellation json", JsonSerializer.Serialize(canceled)),
            ("operation diagnostics", JsonSerializer.Serialize(new OperationDiagnostic(
                OperationDiagnosticSeverity.Error,
                "launch.failed",
                failed.Output + failed.Error))));
    }

    private static void WriteRuntimeArtifactRoots(SecretContainmentFixture fixture)
    {
        Directory.CreateDirectory(fixture.Paths.Config);
        Directory.CreateDirectory(fixture.Paths.Cache);
        Directory.CreateDirectory(fixture.Workspace.World);
        Directory.CreateDirectory(fixture.Workspace.Stage);
        Directory.CreateDirectory(fixture.Workspace.Store);
        File.WriteAllBytes(Path.Combine(fixture.Paths.Config, "settings.bin"), [0, 255, 1, 254]);
        File.WriteAllBytes(Path.Combine(fixture.Paths.Cache, "cache.bin"), [255, 0, 254, 1]);
    }
}
