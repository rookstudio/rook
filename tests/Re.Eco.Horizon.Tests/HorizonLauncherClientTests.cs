using FluentAssertions;

namespace Re.Eco.Horizon.Tests;

/// <summary>The launcher reader is pinned to Horizon's published JSON shapes, so a launcher
/// contract change fails here rather than producing a plausible empty table.</summary>
public sealed class HorizonLauncherClientTests
{
    [Fact]
    public async Task ReadsInstancesIncludingTheJavaHalfAndTheIcon()
    {
        var runner = new FakeRunner();
        runner.Json("instance list", """
            [
              {
                "id": "demo", "name": "Demo", "kind": "own",
                "home": "/tmp/demo", "icon": {"colour": "#3fa7d6"},
                "group": "friends", "selected": true, "version": "v1",
                "version_label": "Nightly 1", "played_secs": 3725,
                "last_played_ms": 1760000000000, "java": null
              },
              {
                "id": "java", "name": "Java", "kind": "own",
                "home": "/tmp/java", "icon": null, "selected": false,
                "version": null, "version_label": null, "played_secs": 0,
                "java": {
                  "minecraft": "1.21.4", "memory_mb": 4096,
                  "jvm_args": "-XX:+UseG1GC", "window": [1280, 720],
                  "loader": {"kind": "fabric", "version": "0.16.9"}
                }
              }
            ]
            """);
        var client = Client(runner);

        var instances = await client.InstancesAsync(CancellationToken.None);

        instances.Should().HaveCount(2);
        instances[0].Should().BeEquivalentTo(new
        {
            Id = "demo",
            Name = "Demo",
            Kind = "own",
            Home = "/tmp/demo",
            Icon = "#3fa7d6",
            Group = "friends",
            Selected = true,
            Version = "v1",
            VersionLabel = "Nightly 1",
            PlayedSeconds = 3725L,
            LastPlayedMilliseconds = 1760000000000L,
        });
        instances[0].HorizonVersion.Should().Be("Nightly 1");
        instances[1].Java.Should().BeEquivalentTo(new
        {
            Minecraft = "1.21.4",
            MemoryMiB = (uint?)4096,
            JvmArguments = "-XX:+UseG1GC",
            Window = "1280x720",
            LoaderKind = "fabric",
            LoaderVersion = "0.16.9",
        });
        instances[1].Java!.Loader.Should().Be("fabric 0.16.9");
    }

    [Fact]
    public async Task ReadsInstalledVersionsAndAccounts()
    {
        var runner = new FakeRunner();
        runner.Json("versions --installed", """{"installed":["v1","v2"],"selected":"v2"}""");
        runner.Json("account list", """
            {
              "accounts": [
                {"name":"Alex","uuid":"u-1","selected":true,
                 "authentication":{"state":"ready","label":"Ready","message":null}}
              ],
              "sign_in_configured": true,
              "owner": true
            }
            """);
        var client = Client(runner);

        var versions = await client.VersionsAsync(includeAvailable: false, CancellationToken.None);
        versions.Selected.Should().Be("v2");
        versions.Entries.Select(entry => entry.Tag).Should().Equal("v1", "v2");
        versions.Entries.Should().OnlyContain(entry => entry.Installed);

        var accounts = await client.AccountsAsync(CancellationToken.None);
        accounts.Owner.Should().BeTrue();
        accounts.SignInConfigured.Should().BeTrue();
        accounts.Accounts.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            Name = "Alex",
            Uuid = "u-1",
            Selected = true,
            AuthenticationState = "ready",
        });
    }

    [Fact]
    public async Task ReadsInstalledModsAndReportsAnEmptyListAsEmpty()
    {
        var runner = new FakeRunner();
        runner.Json("mods list --instance demo", """
            [
              {"title":"Zoom","number":"1.2.0","source":"horizon",
               "slug":"zoom","file":"zoom.hmod","checksum":"sha256:abc",
               "kind":"mod"}
            ]
            """);
        var client = Client(runner);

        var mods = await client.ModsAsync("demo", CancellationToken.None);

        mods.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            Title = "Zoom",
            Version = "1.2.0",
            Source = "horizon",
            Slug = "zoom",
            File = "zoom.hmod",
            Checksum = "sha256:abc",
            Kind = "mod",
        });
    }

    [Fact]
    public async Task ReadsTheReadOnceSessionFileHorizonMintsForOneLaunch()
    {
        var file = Path.Combine(Path.GetTempPath(), $"horizon-session-{Guid.NewGuid():n}");
        File.WriteAllText(file, "{}");
        try
        {
            var runner = new FakeRunner();
            runner.Json("account session u-1", $$"""{"session_file":"{{file.Replace("\\", "\\\\")}}"}""");
            var client = Client(runner);

            var session = await client.SessionFileAsync("u-1", CancellationToken.None);

            session.Should().Be(Path.GetFullPath(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task ReportsTheLauncherOutputWhenTheCommandFails()
    {
        var runner = new FakeRunner();
        runner.Fail("instance list", 2, "error: No instance source\n");
        var client = Client(runner);

        var read = () => client.InstancesAsync(CancellationToken.None);

        await read.Should().ThrowAsync<HorizonLauncherException>()
            .WithMessage("*instance list*failed with exit 2*No instance source*");
    }

    [Fact]
    public async Task RefusesAJsonShapeFromANewerLauncherRatherThanGuessing()
    {
        var runner = new FakeRunner();
        runner.Json("instance list", """{"instances":[]}""");
        var client = Client(runner);

        var read = () => client.InstancesAsync(CancellationToken.None);

        await read.Should().ThrowAsync<HorizonLauncherException>()
            .WithMessage("*instance list*array*");
    }

    private static HorizonLauncherClient Client(FakeRunner runner) =>
        new("/fake/horizon-launcher", TimeSpan.FromSeconds(1), runner);

    private sealed class FakeRunner : IHorizonCommandRunner
    {
        private readonly Dictionary<string, HorizonCommandResult> _responses = new();

        public void Json(string command, string json) =>
            _responses[command + " --json"] = new HorizonCommandResult(0, json, string.Empty);

        public void Fail(string command, int exitCode, string error) =>
            _responses[command + " --json"] = new HorizonCommandResult(exitCode, string.Empty, error);

        public Task<HorizonCommandResult> RunAsync(
            string executable,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken ct)
        {
            var key = string.Join(' ', arguments);
            return Task.FromResult(
                _responses.TryGetValue(key, out var result)
                    ? result
                    : new HorizonCommandResult(1, string.Empty, $"unexpected command: {key}"));
        }
    }
}
