using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Product.Sharing;
using Re.Testing;

namespace Re.Sharing.Tests;

public sealed class ShareCodecTests
{
    [Fact]
    public void RoundTripPreservesTheDocumentAndRevision()
    {
        var document = Sample();

        var code = ShareCodec.Encode(document);
        var decoded = ShareCodec.Decode(code);

        code.Should().StartWith(ShareCodec.Prefix);
        decoded.ProfileId.Should().Be(document.ProfileId);
        decoded.RevisionId.Should().Be(document.RevisionId);
        decoded.Attachments.Should().ContainSingle()
            .Which.Data.Should().Be(document.Attachments[0].Data);
        decoded.Manifest!.Entries.Should().ContainSingle()
            .Which.Id.Should().Be("mods/a.jar");
        var persisted = decoded with
        {
            Attachments = decoded.Attachments
                .Select(attachment => attachment with { Data = null })
                .ToArray(),
        };
        ShareCodec.ComputeRevisionId(persisted).Should().Be(decoded.RevisionId);
    }

    [Fact]
    public void OldSchemaIsRefused()
    {
        var document = Sample() with { SchemaVersion = 1 };
        document = ShareCodec.Sort(document);
        document = document with { RevisionId = ShareCodec.ComputeRevisionId(document) };

        var action = () => ShareCodec.Encode(document);

        action.Should().Throw<ShareException>()
            .Which.Code.Should().Be(ShareCodes.InvalidProfile);
    }

    [Fact]
    public void EncodeRefusesAnAttachmentWhoseDigestDoesNotMatch()
    {
        var document = Sample() with
        {
            Attachments =
            [
                new ShareAttachment(
                    "config/a.txt",
                    new string('0', 64),
                    3,
                    Convert.ToBase64String(Encoding.UTF8.GetBytes("abc"))),
            ],
        };

        var action = () => ShareCodec.Encode(document);

        action.Should().Throw<ShareException>()
            .Which.Code.Should().Be(ShareCodes.InvalidProfile);
    }

    [Fact]
    public void EncodeRefusesALoaderOrExecutableAttachment()
    {
        var bytes = Encoding.UTF8.GetBytes("abc");
        var document = Sample() with
        {
            Attachments =
            [
                new ShareAttachment(
                    "BepInEx/core/BepInEx.dll",
                    Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)),
                    bytes.Length,
                    Convert.ToBase64String(bytes)),
            ],
        };

        var action = () => ShareCodec.Encode(document);

        action.Should().Throw<ShareException>()
            .Which.Code.Should().Be(ShareCodes.InvalidProfile);
    }

    [Fact]
    public void DecodeRefusesATamperedCode()
    {
        var code = ShareCodec.Encode(Sample());
        var index = ShareCodec.Prefix.Length + (code.Length - ShareCodec.Prefix.Length) / 2;
        var marker = code[index];
        var replacement = marker == 'A' ? 'B' : 'A';
        var tampered = code[..index] + replacement + code[(index + 1)..];

        var action = () => ShareCodec.Decode(tampered);

        action.Should().Throw<ShareException>();
    }

    [Fact]
    public void DecodeRefusesAPathThatEscapesTheProfile()
    {
        var document = Sample() with
        {
            Attachments =
            [
                new ShareAttachment(
                    "../outside.txt",
                    Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                        Encoding.UTF8.GetBytes("abc"))),
                    3,
                    Convert.ToBase64String(Encoding.UTF8.GetBytes("abc"))),
            ],
        };

        var action = () => ShareCodec.Encode(document);

        action.Should().Throw<ShareException>()
            .Which.Code.Should().Be(ShareCodes.InvalidProfile);
    }

    private static ShareProfileDocument Sample()
    {
        var bytes = Encoding.UTF8.GetBytes("abc");
        var document = new ShareProfileDocument(
            ShareCodec.SchemaVersion,
            "0123456789abcdef0123456789abcdef",
            "Coop",
            "A test profile",
            "tester",
            "eco:fake",
            "Fake Game",
            1,
            string.Empty,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            new ShareGamePayload("fake/v1", """{"version":"1"}"""),
            [
                new ShareAttachment(
                    "config/a.txt",
                    Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)),
                    bytes.LongLength,
                    Convert.ToBase64String(bytes)),
            ],
            [new ShareSource("net", "https://example.invalid/", "downloads")],
            ApproximateBytes: 123)
        {
            Manifest = new ShareContentManifest(
            [
                new ShareContentEntry(
                    "mods/a.jar", "a.jar", ShareContentKinds.Mod,
                    Version: "1.0", Provider: "fake", Sha256: new string('a', 64),
                    Size: bytes.LongLength, Required: true),
            ]),
        };
        document = ShareCodec.Sort(document);
        return document with { RevisionId = ShareCodec.ComputeRevisionId(document) };
    }
}

public sealed class ShareManagerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-sharing-tests", Guid.NewGuid().ToString("n"));

    public ShareManagerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task CreateThenPreviewImportAndSyncKeepsTheFollowerCurrent()
    {
        var ownerGame = new FakeShareGame();
        var owner = Manager("owner", ownerGame);
        var created = await owner.CreateAsync(
            "eco:fake", "demo", "Coop", "description", "owner", false);
        var code = await owner.CodeAsync(created.Id);
        code.Code.Should().StartWith(ShareCodec.Prefix);

        var followerGame = new FakeShareGame();
        var follower = Manager("follower", followerGame);
        var preview = await follower.PreviewAsync(code.Code);
        preview.Preview.CanApply.Should().BeTrue();
        preview.Document.Revision.Should().Be(1);
        followerGame.ApplyCount.Should().Be(0);

        var refused = () => follower.ImportAsync(
            code.Code, new ShareImportOptions(AllowWrite: false));
        await refused.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.WriteNotAllowed);

        var refusedSources = () => follower.ImportAsync(
            code.Code, new ShareImportOptions(AllowWrite: true));
        await refusedSources.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.SourcesNotAllowed);

        var imported = await follower.ImportAsync(
            code.Code,
            new ShareImportOptions(AllowWrite: true, AllowSources: true, Follow: false));
        imported.Record.Role.Should().Be(ShareRole.Followed);
        imported.Record.Policy.Should().Be(PolicyNames.Pinned);
        imported.Record.Document.Revision.Should().Be(1);

        // The same code fills the same local record instead of creating a twin.
        var again = await follower.ImportAsync(
            code.Code,
            new ShareImportOptions(AllowWrite: true, AllowSources: true));
        again.Record.Id.Should().Be(imported.Record.Id);
        (await follower.ListAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task PublishFollowAndSyncApplyNewerRevisionsAndRefuseLocalEdits()
    {
        var feed = Path.Combine(_root, "feed");
        Directory.CreateDirectory(feed);
        var ownerGame = new FakeShareGame();
        var owner = Manager("owner", ownerGame);
        var created = await owner.CreateAsync(
            "eco:fake", "demo", "Coop", null, null, false);
        var published = await owner.PublishAsync(created.Id, feed);
        Path.GetFileName(published.Path).Should().Be("coop.rlshare");

        var followerGame = new FakeShareGame();
        var follower = Manager("follower", followerGame);
        var imported = await follower.ImportAsync(
            feed,
            new ShareImportOptions(AllowWrite: true, AllowSources: true, Follow: true));
        imported.Record.Policy.Should().Be(PolicyNames.Track);
        imported.Record.Feed.Should().Be(feed);
        imported.Record.Document.Revision.Should().Be(1);

        var current = await follower.SyncAsync();
        current.Succeeded.Should().BeTrue();
        current.Items.Should().ContainSingle()
            .Which.Status.Should().Be(ShareStatuses.Current);

        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feed);
        var updated = await follower.SyncAsync();
        updated.Succeeded.Should().BeTrue();
        updated.Items.Should().ContainSingle()
            .Which.Status.Should().Be(ShareStatuses.Updated);
        (await follower.RequireAsync(imported.Record.Id)).Document.Revision.Should().Be(2);

        followerGame.MutateLocalState();
        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feed);
        var blocked = await follower.SyncAsync();
        blocked.Items.Should().ContainSingle()
            .Which.Status.Should().Be(ShareStatuses.LocalChanges);
        (await follower.RequireAsync(imported.Record.Id)).Document.Revision.Should().Be(2);

        followerGame.MutateLocalState();
        var forced = await follower.SyncAsync(force: true);
        forced.Items.Should().ContainSingle()
            .Which.Status.Should().Be(ShareStatuses.Updated);
        (await follower.RequireAsync(imported.Record.Id)).Document.Revision.Should().Be(3);
    }

    [Fact]
    public async Task PerFileSelectionIsValidatedAndReachesTheAdapter()
    {
        var ownerGame = new FakeShareGame();
        var owner = Manager("owner", ownerGame);
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        var code = (await owner.CodeAsync(created.Id)).Code;

        var followerGame = new FakeShareGame();
        var follower = Manager("follower", followerGame);
        var imported = await follower.ImportAsync(
            code,
            new ShareImportOptions(
                AllowWrite: true, AllowSources: true, Include: ["mods/a.jar"]));
        followerGame.LastApply!.Include.Should().Equal("mods/a.jar");
        imported.Record.Include.Should().Equal("mods/a.jar");

        var unknown = () => follower.ImportAsync(
            code,
            new ShareImportOptions(
                AllowWrite: true, AllowSources: true, Include: ["mods/missing.jar"]));
        await unknown.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.InvalidProfile);
    }

    [Fact]
    public async Task FollowingAOneShotCodeIsRefusedWithAnActionableCode()
    {
        var manager = Manager("follower", new FakeShareGame());
        var owner = Manager("owner", new FakeShareGame());
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        var code = (await owner.CodeAsync(created.Id)).Code;

        var action = () => manager.ImportAsync(
            code,
            new ShareImportOptions(AllowWrite: true, AllowSources: true, Follow: true));

        await action.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.NoFeed);
    }

    [Fact]
    public async Task AFeedServingAnotherProfileIsRefused()
    {
        var feed = Path.Combine(_root, "feed");
        Directory.CreateDirectory(feed);
        var owner = Manager("owner", new FakeShareGame());
        var first = await owner.CreateAsync("eco:fake", "demo", "One", null, null, false);
        var second = await owner.CreateAsync("eco:fake", "demo", "Two", null, null, false);
        await owner.PublishAsync(first.Id, feed);
        var follower = Manager("follower", new FakeShareGame());
        var imported = await follower.ImportAsync(
            feed,
            new ShareImportOptions(AllowWrite: true, AllowSources: true, Follow: true));
        var otherCode = (await owner.CodeAsync(second.Id)).Code;
        await File.WriteAllTextAsync(
            Path.Combine(feed, "one.rlshare"), otherCode);

        var action = () => follower.CheckAsync(imported.Record.Id);

        await action.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.InvalidProfile);
    }

    [Fact]
    public async Task RemoveForgetsTheRecordOnly()
    {
        var manager = Manager("owner", new FakeShareGame());
        var created = await manager.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        var removed = await manager.RemoveAsync(created.Id);
        removed.Id.Should().Be(created.Id);
        (await manager.ListAsync()).Should().BeEmpty();
    }

    private ShareManager Manager(string name, FakeShareGame game)
    {
        var registry = new ShareGameRegistry();
        registry.Add(game);
        var root = Path.Combine(_root, name);
        Directory.CreateDirectory(root);
        return new ShareManager(
            registry,
            new InMemoryStore(),
            root,
            new HttpClient(new NoNetworkHandler()));
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
    }
}
