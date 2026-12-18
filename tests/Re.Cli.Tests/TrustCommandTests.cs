using System.Security.Cryptography;
using FluentAssertions;
using Re.Abi;
using Re.Cli.App;

namespace Re.Cli.Tests;

/// <summary>The trust surface stages a deployment rotation window without ever touching a private
/// key: a preview names the variables and writes nothing, and --yes materializes both anchors plus
/// rotation.env.</summary>
public sealed class TrustCommandTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"re-trust-cli-{Guid.NewGuid():N}");

    public TrustCommandTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            TestDirectory.Delete(_root);
    }

    [Fact]
    public async Task Preview_names_the_window_and_writes_nothing()
    {
        var (current, next) = Keys();
        var output = Path.Combine(_root, "rotation");
        var harness = await HarnessAsync();

        var run = await harness.RunAsync(
            ["trust", "rotate", current, next, "--role", "update", "--out", output]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("RL_UPDATE_TRUST_KEY")
            .And.Contain("RL_UPDATE_PREVIOUS_TRUST_KEY")
            .And.Contain("Consent");
        Directory.Exists(output).Should().BeFalse("a preview writes nothing");

        var json = await harness.RunAsync(
            ["--json", "trust", "rotate", current, next, "--role", "update", "--out", output]);
        json.Exit.Should().Be(0);
        using var document = System.Text.Json.JsonDocument.Parse(json.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("role").GetString().Should().Be("update");
        data.GetProperty("currentFingerprint").GetString().Should().NotBeNullOrWhiteSpace();
        data.GetProperty("nextFingerprint").GetString().Should().NotBeNullOrWhiteSpace();
        data.GetProperty("window").GetString().Should().Contain("RL_UPDATE_TRUST_KEY");
        data.GetProperty("consent").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Yes_writes_both_anchors_and_the_environment_file()
    {
        var (current, next) = Keys();
        var output = Path.Combine(_root, "rotation");
        var harness = await HarnessAsync();

        var run = await harness.RunAsync(
            ["trust", "rotate", current, next, "--role", "revocation", "--out", output, "--yes"]);

        run.Exit.Should().Be(0);
        var currentPath = Path.Combine(output, "current-public.pem");
        var nextPath = Path.Combine(output, "next-public.pem");
        File.Exists(currentPath).Should().BeTrue();
        File.Exists(nextPath).Should().BeTrue();
        File.ReadAllText(currentPath).Should().Be(
            File.ReadAllText(current).ReplaceLineEndings("\n"));
        var environment = File.ReadAllText(Path.Combine(output, "rotation.env"));
        environment.Should().Contain($"RL_REVOCATION_TRUST_KEY={nextPath}")
            .And.Contain($"RL_REVOCATION_PREVIOUS_TRUST_KEY={currentPath}");

        var json = await harness.RunAsync(
            ["--json", "trust", "rotate", current, next, "--role", "revocation", "--out", output, "--yes"]);
        json.Exit.Should().Be(0);
        using var document = System.Text.Json.JsonDocument.Parse(json.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("currentAnchor").GetString().Should().Be(currentPath);
        data.GetProperty("nextAnchor").GetString().Should().Be(nextPath);
        data.GetProperty("environment").GetString().Should().Be(
            Path.Combine(output, "rotation.env"));
    }

    [Fact]
    public async Task Module_role_writes_an_ordered_key_set()
    {
        var (current, next) = Keys();
        var output = Path.Combine(_root, "module-rotation");
        var harness = await HarnessAsync();

        var run = await harness.RunAsync(
            ["trust", "rotate", current, next, "--role", "module", "--out", output, "--yes"]);

        run.Exit.Should().Be(0);
        var environment = File.ReadAllText(Path.Combine(output, "rotation.env"));
        environment.Should().Contain(
            $"RL_MODULE_TRUST_KEYS=current={Path.Combine(output, "current-public.pem")};"
            + $"next={Path.Combine(output, "next-public.pem")}");
    }

    [Fact]
    public async Task A_private_key_is_refused_and_not_copied()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var privatePath = Path.Combine(_root, "private.pem");
        var nextPath = Path.Combine(_root, "next.pem");
        await File.WriteAllTextAsync(privatePath, key.ExportPkcs8PrivateKeyPem());
        await File.WriteAllTextAsync(nextPath, next.ExportSubjectPublicKeyInfoPem());
        var output = Path.Combine(_root, "rotation");
        var harness = await HarnessAsync();

        var run = await harness.RunAsync(
            ["trust", "rotate", privatePath, nextPath, "--out", output, "--yes"]);

        run.Exit.Should().Be(1);
        run.Written.Should().Contain("public anchors only");
        Directory.Exists(output).Should().BeFalse("validation happens before any write");
    }

    private async Task<SurfaceFixture.CliHarness> HarnessAsync() =>
        await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (TrustProductPlugin.Id, new TrustProductPlugin(), TrustLevel.Trusted));

    private (string Current, string Next) Keys()
    {
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var currentPath = Path.Combine(_root, "current.pem");
        var nextPath = Path.Combine(_root, "next.pem");
        File.WriteAllText(currentPath, current.ExportSubjectPublicKeyInfoPem());
        File.WriteAllText(nextPath, next.ExportSubjectPublicKeyInfoPem());
        return (currentPath, nextPath);
    }
}
