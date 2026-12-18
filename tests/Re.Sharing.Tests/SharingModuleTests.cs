using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Module.Sdk;
using Re.Module.Sharing;
using Re.Module.Testing;
using Re.Platform.Local;
using Re.Product.Sharing;
using Re.Testing;

namespace Re.Sharing.Tests;

public sealed class SharingModuleTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-sharing-module-tests", Guid.NewGuid().ToString("n"));

    public SharingModuleTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            TestDirectory.Delete(_root);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void ConformancePassesAndDeclaresEveryShareCommand()
    {
        var services = Services("conformance");
        services.Provide<IStore>(new InMemoryStore());

        var report = ModuleConformance.Inspect(new SharingModule(), services);

        report.IsValid.Should().BeTrue(
            string.Join("; ", report.Issues.Select(issue => issue.Message)));
        report.Commands.Select(command => command.Name)
            .Should().BeEquivalentTo(
            [
                "ShareListCommand",
                "ShareTargetsCommand",
                "ShareShowCommand",
                "ShareCreateCommand",
                "ShareCodeCommand",
                "SharePreviewCommand",
                "ShareImportCommand",
                "ShareUpdateCommand",
                "ShareSyncCommand",
                "SharePolicyCommand",
                "ShareRollbackCommand",
                "SharePublishCommand",
                "ShareRefreshCommand",
                "ShareRemoveCommand",
            ]);
    }

    [Fact]
    public async Task CommandsCreatePreviewImportAndRemoveThroughTheRealSurface()
    {
        await using var owner = await ModuleTestHost.StartAsync(
            new SharingModule(),
            new ModuleTestHostOptions
            {
                Services = Services(
                    "owner",
                    new FakeShareGame { CaptureWarning = "capture warning: file list truncated" }),
            });
        await using var follower = await ModuleTestHost.StartAsync(
            new SharingModule(),
            new ModuleTestHostOptions { Services = Services("follower") });

        var targets = await follower.RunAsync("--json", "share", "targets");
        targets.Succeeded.Should().BeTrue(targets.StandardError);
        Payload(targets.StandardOutput).GetProperty("targets").GetArrayLength()
            .Should().Be(1);

        var create = await owner.RunAsync(
            "--json", "share", "create", "demo", "--game", "eco:fake", "--name", "Coop");
        create.Succeeded.Should().BeTrue(create.StandardError);
        var created = Payload(create.StandardOutput);
        created.GetProperty("name").GetString().Should().Be("Coop");
        created.GetProperty("captureWarning").GetString()
            .Should().Be("capture warning: file list truncated");

        var shown = await owner.RunAsync("--json", "share", "show", "Coop");
        shown.Succeeded.Should().BeTrue(shown.StandardError);
        Payload(shown.StandardOutput).GetProperty("captureWarning").GetString()
            .Should().Be("capture warning: file list truncated");

        var code = await owner.RunAsync("--json", "share", "code", "Coop");
        code.Succeeded.Should().BeTrue(code.StandardError);
        var codePayload = Payload(code.StandardOutput);
        var shareCode = codePayload.GetProperty("code").GetString();
        shareCode.Should().NotBeNull().And.StartWith(ShareCodec.Prefix);

        var preview = await follower.RunAsync("--json", "share", "preview", shareCode!);
        preview.Succeeded.Should().BeTrue(preview.StandardError);
        var previewPayload = Payload(preview.StandardOutput);
        previewPayload.GetProperty("canApply").GetBoolean().Should().BeTrue();
        var planId = previewPayload.GetProperty("planId").GetString();
        planId.Should().NotBeNullOrEmpty();

        var imported = await follower.RunAsync(
            "--json", "share", "import", shareCode!,
            "--yes", "--allow-sources", "https://example.invalid/",
            "--expect-plan", planId!);
        imported.Succeeded.Should().BeTrue(imported.StandardError);
        var profile = Payload(imported.StandardOutput).GetProperty("profile");
        profile.GetProperty("role").GetString().Should().Be("followed");
        profile.GetProperty("localTarget").GetString().Should().Be("demo");

        var sync = await follower.RunAsync("--json", "share", "sync", "--check");
        sync.Succeeded.Should().BeTrue(sync.StandardError);
        Payload(sync.StandardOutput).GetProperty("items")[0]
            .GetProperty("status").GetString().Should().Be(ShareStatuses.Pinned);

        var remove = await follower.RunAsync("--json", "share", "remove", "Coop", "--yes");
        remove.Succeeded.Should().BeTrue(remove.StandardError);
        var list = await follower.RunAsync("--json", "share", "list");
        list.Succeeded.Should().BeTrue(list.StandardError);
        Payload(list.StandardOutput).GetProperty("profiles").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task PublishBindsTheDestinationAsAnOption()
    {
        await using var owner = await ModuleTestHost.StartAsync(
            new SharingModule(),
            new ModuleTestHostOptions { Services = Services("publish") });

        var create = await owner.RunAsync(
            "--json", "share", "create", "demo", "--game", "eco:fake", "--name", "Coop");
        create.Succeeded.Should().BeTrue(create.StandardError);

        // The declared example shape: profile positional, destination behind --to.
        var destination = Path.Combine(_root, "feed", "coop.rlshare");
        var publish = await owner.RunAsync(
            "--json", "share", "publish", "Coop", "--to", destination);
        publish.Succeeded.Should().BeTrue(publish.StandardError);
        File.Exists(destination).Should().BeTrue();
        var payload = Payload(publish.StandardOutput);
        payload.GetProperty("path").GetString().Should().Be(destination);
        payload.GetProperty("refreshed").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task PolicyAndRollbackCommandsUseTheStoredGeneration()
    {
        await using var owner = await ModuleTestHost.StartAsync(
            new SharingModule(),
            new ModuleTestHostOptions { Services = Services("policy-owner") });
        await using var follower = await ModuleTestHost.StartAsync(
            new SharingModule(),
            new ModuleTestHostOptions { Services = Services("policy-follower") });

        var feed = Path.Combine(_root, "policy-feed", "coop.rlshare");
        var create = await owner.RunAsync(
            "--json", "share", "create", "demo", "--game", "eco:fake", "--name", "Coop");
        create.Succeeded.Should().BeTrue(create.StandardError);
        var publish = await owner.RunAsync("--json", "share", "publish", "Coop", "--to", feed);
        publish.Succeeded.Should().BeTrue(publish.StandardError);
        var import = await follower.RunAsync(
            "--json", "share", "import", feed, "--yes", "--allow-sources", "all",
            "--follow", "--auto-apply");
        import.Succeeded.Should().BeTrue(import.StandardError);
        Payload(import.StandardOutput).GetProperty("profile")
            .GetProperty("autoApply").GetBoolean().Should().BeTrue();

        var policy = await follower.RunAsync(
            "--json", "share", "policy", "Coop", "--no-auto-apply");
        policy.Succeeded.Should().BeTrue(policy.StandardError);
        Payload(policy.StandardOutput).GetProperty("autoApply").GetBoolean().Should().BeFalse();

        var blocked = await follower.RunAsync(
            "--json", "share", "policy", "Coop", "--auto-apply");
        blocked.Succeeded.Should().BeFalse();
        blocked.StandardError.Should().Contain("global state");

        await owner.RunAsync("share", "refresh", "Coop");
        await owner.RunAsync("share", "publish", "Coop", "--to", feed);
        var firstUpdate = await follower.RunAsync("--json", "share", "update", "Coop");
        firstUpdate.Succeeded.Should().BeTrue(firstUpdate.StandardError);

        await owner.RunAsync("share", "refresh", "Coop");
        await owner.RunAsync("share", "publish", "Coop", "--to", feed);
        var secondUpdate = await follower.RunAsync("--json", "share", "update", "Coop");
        secondUpdate.Succeeded.Should().BeTrue(secondUpdate.StandardError);

        var previous = await follower.RunAsync(
            "--json", "share", "rollback", "Coop", "--yes");
        previous.Succeeded.Should().BeTrue(previous.StandardError);
        Payload(previous.StandardOutput).GetProperty("toRevision").GetInt32().Should().Be(2);

        var rollback = await follower.RunAsync(
            "--json", "share", "rollback", "Coop", "--revision", "1", "--yes");
        rollback.Succeeded.Should().BeTrue(rollback.StandardError);
        var rollbackPayload = Payload(rollback.StandardOutput);
        rollbackPayload.GetProperty("toRevision").GetInt32().Should().Be(1);
        rollbackPayload.GetProperty("profile").GetProperty("autoApply").GetBoolean()
            .Should().BeFalse();
    }

    [Fact]
    public async Task CodeWritesOnlyTheBareCodeWhenStdoutIsRedirectedOrOutIsDash()
    {
        var console = new RecordingShareConsole { IsStdoutRedirected = true };
        await using var owner = await ModuleTestHost.StartAsync(
            new SharingModule(),
            new ModuleTestHostOptions { Services = Services("code", console: console) });

        var create = await owner.RunAsync(
            "--json", "share", "create", "demo", "--game", "eco:fake", "--name", "Coop");
        create.Succeeded.Should().BeTrue(create.StandardError);

        var redirected = await owner.RunAsync("share", "code", "Coop");
        redirected.ExitCode.Should().Be(0, redirected.StandardError);
        redirected.StandardOutput.Should().BeEmpty();
        var bare = console.Stdout.ToString();
        bare.Should().StartWith(ShareCodec.Prefix).And.EndWith(Environment.NewLine);
        bare.TrimEnd('\r', '\n').Should().NotContain("\n");
        console.Stderr.ToString().Should().Contain("Profile: Coop");

        console.Stdout.Clear();
        console.Stderr.Clear();
        console.IsStdoutRedirected = false;
        var dash = await owner.RunAsync("share", "code", "Coop", "--out", "-");
        dash.ExitCode.Should().Be(0, dash.StandardError);
        dash.StandardOutput.Should().BeEmpty();
        console.Stdout.ToString().Should().Be(bare);

        console.Stdout.Clear();
        console.Stderr.Clear();
        var panel = await owner.RunAsync("share", "code", "Coop");
        panel.ExitCode.Should().Be(0, panel.StandardError);
        panel.StandardOutput.Should().Contain("Share code");
        console.Stdout.Length.Should().Be(0);
    }

    [Fact]
    public async Task CheckModesExitZeroForOutcomesAndOnlyAnUnreadableFeedFails()
    {
        var followerGame = new FakeShareGame();
        await using var owner = await ModuleTestHost.StartAsync(
            new SharingModule(),
            new ModuleTestHostOptions { Services = Services("check-owner") });
        await using var follower = await ModuleTestHost.StartAsync(
            new SharingModule(),
            new ModuleTestHostOptions { Services = Services("check-follower", followerGame) });

        var feed = Path.Combine(_root, "check-feed", "coop.rlshare");
        var create = await owner.RunAsync(
            "--json", "share", "create", "demo", "--game", "eco:fake", "--name", "Coop");
        create.Succeeded.Should().BeTrue(create.StandardError);
        var publish = await owner.RunAsync("--json", "share", "publish", "Coop", "--to", feed);
        publish.Succeeded.Should().BeTrue(publish.StandardError);

        var import = await follower.RunAsync(
            "--json", "share", "import", feed, "--yes", "--allow-sources", "all", "--follow");
        import.Succeeded.Should().BeTrue(import.StandardError);

        // A newer revision is a reported outcome, not a failure.
        var refresh = await owner.RunAsync("--json", "share", "refresh", "Coop");
        refresh.Succeeded.Should().BeTrue(refresh.StandardError);
        var republish = await owner.RunAsync("--json", "share", "publish", "Coop", "--to", feed);
        republish.Succeeded.Should().BeTrue(republish.StandardError);

        var update = await follower.RunAsync("--json", "share", "update", "Coop", "--check");
        update.ExitCode.Should().Be(0, update.StandardError);
        Payload(update.StandardOutput).GetProperty("status").GetString()
            .Should().Be(ShareStatuses.UpdateAvailable);

        // Local edits are also an outcome both check paths report with exit 0.
        followerGame.MutateLocalState();
        var sync = await follower.RunAsync("--json", "share", "sync", "--check");
        sync.ExitCode.Should().Be(0, sync.StandardError);
        Payload(sync.StandardOutput).GetProperty("items")[0]
            .GetProperty("status").GetString().Should().Be(ShareStatuses.LocalChanges);

        var localUpdate = await follower.RunAsync("--json", "share", "update", "Coop", "--check");
        localUpdate.ExitCode.Should().Be(0, localUpdate.StandardError);
        Payload(localUpdate.StandardOutput).GetProperty("status").GetString()
            .Should().Be(ShareStatuses.LocalChanges);

        // An unreadable feed is the real failure; both paths exit 1.
        File.Delete(feed);
        var brokenSync = await follower.RunAsync("--json", "share", "sync", "--check");
        brokenSync.ExitCode.Should().Be(1);
        Payload(brokenSync.StandardOutput).GetProperty("items")[0]
            .GetProperty("status").GetString().Should().Be(ShareStatuses.Failed);
        var brokenUpdate = await follower.RunAsync("--json", "share", "update", "Coop", "--check");
        brokenUpdate.ExitCode.Should().Be(1);
    }

    [Fact]
    public async Task UpdateReturnsTheOriginalFeedRefusalCode()
    {
        await using var owner = await ModuleTestHost.StartAsync(
            new SharingModule(),
            new ModuleTestHostOptions { Services = Services("update-code-owner") });
        await using var follower = await ModuleTestHost.StartAsync(
            new SharingModule(),
            new ModuleTestHostOptions { Services = Services("update-code-follower") });

        var feed = Path.Combine(_root, "update-code-feed", "coop.rlshare");
        var create = await owner.RunAsync(
            "--json", "share", "create", "demo", "--game", "eco:fake", "--name", "Coop");
        create.Succeeded.Should().BeTrue(create.StandardError);
        var publish = await owner.RunAsync("--json", "share", "publish", "Coop", "--to", feed);
        publish.Succeeded.Should().BeTrue(publish.StandardError);
        var import = await follower.RunAsync(
            "--json", "share", "import", feed, "--yes", "--allow-sources", "all", "--follow");
        import.Succeeded.Should().BeTrue(import.StandardError);

        File.Delete(feed);
        var update = await follower.RunAsync("--json", "share", "update", "Coop");

        update.ExitCode.Should().Be(1);
        using var document = JsonDocument.Parse(update.StandardOutput);
        document.RootElement.GetProperty("diagnostics").EnumerateArray().First()
            .GetProperty("code").GetString().Should().Be(ShareCodes.FeedUnreachable);
    }

    private ModuleServices Services(
        string name, FakeShareGame? game = null, RecordingShareConsole? console = null)
    {
        var registry = new ShareGameRegistry();
        registry.Add(game ?? new FakeShareGame());
        var services = new ModuleServices();
        services.Provide(registry);
        services.Provide<IShareConsole>(console ?? new RecordingShareConsole());
        services.Provide(new ProductPaths(
            Path.Combine(_root, name, "data"),
            Path.Combine(_root, name, "config"),
            Path.Combine(_root, name, "cache")));
        services.Provide(new HttpClient(new NoNetworkHandler()));
        services.Provide(new ModuleOptions(false, null,
            new Dictionary<string, string>(StringComparer.Ordinal)));
        return services;
    }

    /// <summary>Records what the sharing surface writes, and decides what "redirected" means for
    /// the test instead of inheriting the test runner's own stdout.</summary>
    internal sealed class RecordingShareConsole : IShareConsole
    {
        public bool IsStdoutRedirected { get; set; }

        public StringBuilder Stdout { get; } = new();

        public StringBuilder Stderr { get; } = new();

        public void WriteStdout(string text) => Stdout.Append(text);

        public void WriteStderr(string text) => Stderr.Append(text);
    }

    private static JsonElement Payload(string output)
    {
        using var document = JsonDocument.Parse(output);
        return document.RootElement.GetProperty("data").Clone();
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.BadGateway));
    }
}
