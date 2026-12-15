using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Product;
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
    public void ReferencesRoundTripInCanonicalIdOrder()
    {
        var document = SampleWithReferences(
        [
            Reference("mods/z.jar", new string('b', 64), 20),
            Reference("mods/a.jar", new string('a', 64), 10),
        ]);

        var code = ShareCodec.Encode(document);
        var decoded = ShareCodec.Decode(code);

        decoded.Payload.References!.Select(reference => reference.Id)
            .Should().Equal("mods/a.jar", "mods/z.jar");
        decoded.RevisionId.Should().Be(document.RevisionId);
        var first = decoded.Payload.References![0];
        first.Provider.Should().Be("fake");
        first.InstallHint.Should().Be("mods/a.jar");
        first.Size.Should().Be(10);
    }

    [Fact]
    public void ReferenceDeclarationOrderDoesNotChangeTheRevisionId()
    {
        var first = Reference("mods/a.jar", new string('a', 64), 10);
        var second = Reference("mods/z.jar", new string('b', 64), 20);
        var left = SampleWithReferences([first, second]);
        var right = SampleWithReferences([second, first]);

        left.RevisionId.Should().Be(right.RevisionId);
        ShareCodec.Sort(left).Payload.References!.Select(reference => reference.Id)
            .Should().Equal("mods/a.jar", "mods/z.jar");
    }

    [Fact]
    public void LegacyDocumentsWithoutReferencesSerializeWithNoReferencesField()
    {
        var document = Sample();
        document.Payload.References.Should().BeNull();
        var decoded = ShareCodec.Decode(ShareCodec.Encode(document));

        decoded.Payload.References.Should().BeNull();
        decoded.RevisionId.Should().Be(document.RevisionId);
        var json = JsonSerializer.Serialize(
            document.Payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        json.Should().NotContain("references");
    }

    [Fact]
    public void MalformedReferencesAreRefusedWithInvalidProfile()
    {
        var valid = Reference("mods/a.jar", new string('a', 64), 10);
        var malformed = new (ShareContentEntry[] References, string Label)[]
        {
            ([valid, valid with { Name = "dup.jar" }], "duplicate"),
            ([valid with { Id = " " }], "empty id"),
            ([valid with { Provider = " " }], "empty provider"),
            ([valid with { Provider = "bad\nprovider" }], "control provider"),
            ([valid with { Sha256 = "abc" }], "bad hash"),
            ([valid with { Size = -1 }], "negative size"),
            ([valid with { InstallHint = "line1\nline2" }], "multiline hint"),
            ([valid with { InstallHint = new string('x', 513) }], "long hint"),
            ([valid, null!], "null entry"),
        };

        foreach (var (references, label) in malformed)
        {
            var document = SampleWithReferences(references);
            var action = () => ShareCodec.Encode(document);
            action.Should().Throw<ShareException>(label)
                .Which.Code.Should().Be(ShareCodes.InvalidProfile);
        }
    }

    private static ShareContentEntry Reference(string id, string sha256, long size) =>
        new(
            id,
            Path.GetFileName(id),
            ShareContentKinds.Mod,
            Version: "1.0",
            Provider: "fake",
            Sha256: sha256,
            Size: size,
            Required: false)
        {
            InstallHint = id,
        };

    private static ShareProfileDocument SampleWithReferences(
        IReadOnlyList<ShareContentEntry> references)
    {
        var baseDocument = Sample();
        var document = baseDocument with
        {
            RevisionId = string.Empty,
            Payload = baseDocument.Payload with { References = references },
        };
        return document with { RevisionId = ShareCodec.ComputeRevisionId(document) };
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

    [Fact]
    public void AttachmentPathsMustUseCanonicalForwardSlashes()
    {
        var bytes = Encoding.UTF8.GetBytes("abc");
        var document = Sample() with
        {
            Attachments =
            [
                new ShareAttachment(
                    "config\\a.txt",
                    Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)),
                    bytes.LongLength,
                    Convert.ToBase64String(bytes)),
            ],
        };

        var action = () => ShareCodec.Validate(document, requireAttachmentData: true);

        action.Should().Throw<ShareException>()
            .Which.Code.Should().Be(ShareCodes.InvalidProfile);
    }

    [Fact]
    public void AttachmentPathsRefuseControlCharacters()
    {
        var bytes = Encoding.UTF8.GetBytes("abc");
        var document = Sample() with
        {
            Attachments =
            [
                new ShareAttachment(
                    "config/a\n.txt",
                    Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)),
                    bytes.LongLength,
                    Convert.ToBase64String(bytes)),
            ],
        };

        var action = () => ShareCodec.Validate(document, requireAttachmentData: true);

        action.Should().Throw<ShareException>()
            .Which.Code.Should().Be(ShareCodes.InvalidProfile);
    }

    [Fact]
    public void ValidationRefusesControlCharactersInProfileSourceAndManifestFields()
    {
        var sample = Sample();
        var entry = sample.Manifest!.Entries[0];
        var source = sample.Sources[0];
        var invalid = new (ShareProfileDocument Document, string Label)[]
        {
            (sample with { ProfileId = "bad\nid" }, "profile id"),
            (sample with { Name = "bad\tname" }, "name"),
            (sample with { GameId = "eco\nfake" }, "game id"),
            (sample with { GameName = "Fake\u007fGame" }, "game name"),
            (sample with { Payload = sample.Payload with { Kind = "bad\nkind" } }, "payload kind"),
            (sample with { Sources = [source with { Kind = "net\n" }] }, "source kind"),
            (sample with { Sources = [source with { Prefix = "https://bad\n/" }] }, "source prefix"),
            (sample with { Sources = [source with { Purpose = "bad\npurpose" }] }, "source purpose"),
            (sample with
            {
                Manifest = sample.Manifest with { Policy = "exact\n" },
            }, "manifest policy"),
            (sample with
            {
                Manifest = sample.Manifest with { GameVersion = "1.0\n" },
            }, "manifest game version"),
            (sample with
            {
                Manifest = sample.Manifest with { Loader = "loader\n" },
            }, "manifest loader"),
            (sample with
            {
                Manifest = sample.Manifest with
                {
                    Entries = [entry with { Id = "mods/a\n.jar" }],
                },
            }, "entry id"),
            (sample with
            {
                Manifest = sample.Manifest with
                {
                    Entries = [entry with { Name = "a\n.jar" }],
                },
            }, "entry name"),
            (sample with
            {
                Manifest = sample.Manifest with
                {
                    Entries = [entry with { Kind = "mod\n" }],
                },
            }, "entry kind"),
            (sample with
            {
                Manifest = sample.Manifest with
                {
                    Entries = [entry with { Provider = "fake\n" }],
                },
            }, "entry provider"),
        };

        foreach (var (document, label) in invalid)
        {
            var action = () => ShareCodec.Validate(document, requireAttachmentData: false);
            action.Should().Throw<ShareException>(label)
                .Which.Code.Should().Be(ShareCodes.InvalidProfile);
        }
    }

    [Fact]
    public void ManifestInstallHintsAreValidatedLikeReferences()
    {
        var sample = Sample();
        var entry = sample.Manifest!.Entries[0];
        var invalid = new[]
        {
            " ",
            "line1\nline2",
            new string('x', 513),
        };

        foreach (var hint in invalid)
        {
            var document = sample with
            {
                Manifest = sample.Manifest with
                {
                    Entries = [entry with { InstallHint = hint }],
                },
            };
            var action = () => ShareCodec.Validate(document, requireAttachmentData: false);
            action.Should().Throw<ShareException>()
                .Which.Code.Should().Be(ShareCodes.InvalidProfile);
        }
    }

    [Fact]
    public void ValidationRefusesUnboundedAttachmentAndSourceCounts()
    {
        var sample = Sample();
        var tooManyAttachments = sample with
        {
            Attachments = Enumerable.Repeat(
                sample.Attachments[0], ShareCodec.MaximumManifestEntries + 1).ToArray(),
        };
        var tooManySources = sample with
        {
            Sources = Enumerable.Repeat(
                sample.Sources[0], ShareCodec.MaximumManifestEntries + 1).ToArray(),
        };

        var attachments = () => ShareCodec.Validate(tooManyAttachments, requireAttachmentData: false);
        var sources = () => ShareCodec.Validate(tooManySources, requireAttachmentData: false);

        attachments.Should().Throw<ShareException>()
            .Which.Code.Should().Be(ShareCodes.InvalidProfile);
        sources.Should().Throw<ShareException>()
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
            TestDirectory.Delete(_root);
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
            new ShareImportOptions(AllowWrite: true, Sources: ShareSourceConsent.All, Follow: false));
        imported.Record.Role.Should().Be(ShareRole.Followed);
        imported.Record.Policy.Should().Be(PolicyNames.Pinned);
        imported.Record.Document.Revision.Should().Be(1);

        // The same code fills the same local record instead of creating a twin.
        var again = await follower.ImportAsync(
            code.Code,
            new ShareImportOptions(AllowWrite: true, Sources: ShareSourceConsent.All));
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
            new ShareImportOptions(AllowWrite: true, Sources: ShareSourceConsent.All, Follow: true));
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
        followerGame.LastApply!.Force.Should().BeTrue(
            "a forced sync must reach the adapter's overwrite policy");
        (await follower.RequireAsync(imported.Record.Id)).Document.Revision.Should().Be(3);
    }

    [Fact]
    public async Task PublishRefreshesTheCurrentTargetInsteadOfReusingAStaleRevision()
    {
        var feed = Path.Combine(_root, "feed-publish-current");
        Directory.CreateDirectory(feed);
        var ownerGame = new FakeShareGame();
        var owner = Manager("owner", ownerGame);
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);

        var first = await owner.PublishAsync(created.Id, feed);
        first.Refreshed.Should().BeFalse();
        first.Record.Document.Revision.Should().Be(1);

        ownerGame.MutateLocalState();
        var second = await owner.PublishAsync(created.Id, feed);
        second.Refreshed.Should().BeTrue();
        second.Record.Document.Revision.Should().Be(2);
        var code = await owner.CodeAsync(created.Id);
        ShareCodec.Decode(code.Code).Revision.Should().Be(2);
        second.Record.PublishedRevisionId.Should().Be(second.Record.Document.RevisionId);

        var third = await owner.PublishAsync(created.Id, feed);
        third.Refreshed.Should().BeFalse();
        third.Record.Document.Revision.Should().Be(2);
    }

    [Fact]
    public async Task AutoApplyIsOptInAndTheBackgroundPathKeepsItCheckOnly()
    {
        var feed = Path.Combine(_root, "feed-auto");
        Directory.CreateDirectory(feed);
        var owner = Manager("owner", new FakeShareGame());
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        await owner.PublishAsync(created.Id, feed);

        var followerGame = new FakeShareGame();
        var follower = Manager("follower", followerGame);
        var imported = await follower.ImportAsync(
            feed,
            new ShareImportOptions(AllowWrite: true, Sources: ShareSourceConsent.All, Follow: true));
        imported.Record.AutoApply.Should().BeFalse();

        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feed);
        var checkedOnly = await follower.SyncAsync(autoApplyOnly: true);
        checkedOnly.Items.Should().ContainSingle()
            .Which.Status.Should().Be(ShareStatuses.CheckOnly);
        followerGame.ApplyCount.Should().Be(1);

        var manual = await follower.SyncAsync();
        manual.Items.Should().ContainSingle()
            .Which.Status.Should().Be(ShareStatuses.Updated);
        followerGame.ApplyCount.Should().Be(2);

        var enabled = await follower.SetAutoApplyAsync(imported.Record.Id, true);
        enabled.AutoApply.Should().BeTrue();
        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feed);
        var automatic = await follower.SyncAsync(autoApplyOnly: true);
        automatic.Items.Should().ContainSingle()
            .Which.Status.Should().Be(ShareStatuses.Updated);
        (await follower.RequireAsync(imported.Record.Id)).Document.Revision.Should().Be(3);
    }

    [Fact]
    public async Task AutoApplyCannotBeEnabledWithoutAFeed()
    {
        var owner = Manager("owner", new FakeShareGame());
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        var code = (await owner.CodeAsync(created.Id)).Code;
        var follower = Manager("follower", new FakeShareGame());

        var action = () => follower.ImportAsync(
            code,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                AutoApply: true));

        await action.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.NoFeed);
    }

    [Fact]
    public async Task RollbackRestoresAStoredGenerationAndStopsFutureAutomaticApplies()
    {
        var feed = Path.Combine(_root, "feed-rollback");
        Directory.CreateDirectory(feed);
        var owner = Manager("owner", new FakeShareGame());
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        await owner.PublishAsync(created.Id, feed);

        var followerGame = new FakeShareGame();
        var follower = Manager("follower", followerGame);
        var imported = await follower.ImportAsync(
            feed,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Follow: true,
                AutoApply: true));

        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feed);
        await follower.SyncAsync();
        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feed);
        await follower.SyncAsync();
        (await follower.RequireAsync(imported.Record.Id)).Document.Revision.Should().Be(3);

        var rolledBack = await follower.RollbackAsync(imported.Record.Id);
        rolledBack.FromRevision.Should().Be(3);
        rolledBack.ToRevision.Should().Be(2);
        rolledBack.Record.Document.Revision.Should().Be(2);
        rolledBack.Record.AutoApply.Should().BeFalse();

        var older = await follower.RollbackAsync(imported.Record.Id, revision: 1);
        older.FromRevision.Should().Be(2);
        older.ToRevision.Should().Be(1);
        older.Record.Document.Revision.Should().Be(1);
        followerGame.ApplyCount.Should().Be(5);

        var active = () => follower.RollbackAsync(imported.Record.Id, revision: 1);
        await active.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.RollbackUnavailable);
    }

    [Fact]
    public async Task ImportRequiresThePreviewedPlanAndRevision()
    {
        var owner = Manager("owner", new FakeShareGame());
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        var code = (await owner.CodeAsync(created.Id)).Code;
        var follower = Manager("follower", new FakeShareGame());
        var preview = await follower.PreviewAsync(code);
        preview.PlanId.Should().StartWith("sha256:");
        (await follower.ListAsync()).Should().BeEmpty();

        var wrongPlan = () => follower.ImportAsync(
            code,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                ExpectedPlanId: "sha256:deadbeef"));
        await wrongPlan.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.PlanChanged);

        var wrongRevision = () => follower.ImportAsync(
            code,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                ExpectedRevisionId: "sha256:deadbeef"));
        await wrongRevision.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.PlanChanged);

        var imported = await follower.ImportAsync(
            code,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                ExpectedPlanId: preview.PlanId));
        imported.Record.Document.Revision.Should().Be(1);
    }

    [Fact]
    public async Task PreviewSelectionIsPartOfThePlanIdentity()
    {
        var owner = Manager("owner", new FakeShareGame());
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        var code = (await owner.CodeAsync(created.Id)).Code;
        var follower = Manager("follower", new FakeShareGame());
        var preview = await follower.PreviewAsync(
            code,
            new SharePreviewOptions(Replace: false) { Exclude = ["mods/b.jar"] });
        preview.Preview.Files.Should().HaveCount(2,
            "a surface must be able to re-enable a skipped row");

        var imported = await follower.ImportAsync(
            code,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Exclude: ["mods/b.jar"],
                ExpectedPlanId: preview.PlanId));

        imported.Record.Exclude.Should().Equal("mods/b.jar");

        var changed = () => follower.ImportAsync(
            code,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                ExpectedPlanId: preview.PlanId));
        await changed.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.PlanChanged);
    }

    [Fact]
    public async Task FirstImportCreatesAndKeepsTheAdapterStagingTarget()
    {
        var owner = Manager("owner", new FakeShareGame());
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        var code = (await owner.CodeAsync(created.Id)).Code;
        var targets = new FakeTargets();
        var game = new FakeShareGame
        {
            StagePlan = new ShareStagePlan(
                GameTargetKind.Instance,
                "staged",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["version"] = "1.0" }),
        };
        var follower = Manager("staged", game, targets);

        var imported = await follower.ImportAsync(
            code,
            new ShareImportOptions(AllowWrite: true, Sources: ShareSourceConsent.All));

        targets.Created.Should().Equal("staged");
        targets.Deleted.Should().BeEmpty();
        game.LastApply!.LocalTargetId.Should().Be("staged");
        imported.Record.LocalTarget.Should().Be("staged");
        imported.Record.TargetKind.Should().Be("instance");
    }

    [Fact]
    public async Task AStagingTargetIsRemovedWhenTheAdapterRefuses()
    {
        var owner = Manager("owner", new FakeShareGame());
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        var code = (await owner.CodeAsync(created.Id)).Code;
        var targets = new FakeTargets();
        var game = new FakeShareGame
        {
            FailApply = true,
            StagePlan = new ShareStagePlan(GameTargetKind.Instance, "staged"),
        };
        var follower = Manager("staged-failure", game, targets);

        var action = () => follower.ImportAsync(
            code,
            new ShareImportOptions(AllowWrite: true, Sources: ShareSourceConsent.All));

        await action.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.ApplyFailed);
        targets.Deleted.Should().Equal("staged");
        (await follower.ListAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task AFeedServingAnotherGameIsRefusedBeforeApply()
    {
        var feed = Path.Combine(_root, "feed-identity");
        Directory.CreateDirectory(feed);
        var owner = Manager("owner", new FakeShareGame());
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        await owner.PublishAsync(created.Id, feed);
        var follower = Manager("follower", new FakeShareGame());
        await follower.ImportAsync(
            feed,
            new ShareImportOptions(
                AllowWrite: true, Sources: ShareSourceConsent.All, Follow: true));

        var document = ShareCodec.Decode((await owner.CodeAsync(created.Id)).Code) with
        {
            GameId = "eco:other",
            GameName = "Other Game",
        };
        document = ShareCodec.Sort(document);
        document = document with { RevisionId = ShareCodec.ComputeRevisionId(document) };
        await File.WriteAllTextAsync(
            Path.Combine(feed, "coop.rlshare"), ShareCodec.Encode(document));

        var action = () => follower.CheckAsync(created.Id);

        await action.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.FeedIdentityChanged);
    }

    [Fact]
    public async Task AFeedCannotMoveARecordToAnotherTargetKind()
    {
        var feed = Path.Combine(_root, "feed-target-kind");
        Directory.CreateDirectory(feed);
        var owner = Manager("owner", new FakeShareGame());
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        await owner.PublishAsync(created.Id, feed);
        var targets = new FakeTargets();
        var follower = Manager(
            "follower", new FakeShareGame(), targets, new FakeCheckpoints());
        var imported = await follower.ImportAsync(
            feed,
            new ShareImportOptions(
                AllowWrite: true, Sources: ShareSourceConsent.All, Follow: true));
        imported.Record.TargetKind.Should().Be("profile");

        targets.SetKind(GameTargetKind.Instance);

        var action = () => follower.CheckAsync(imported.Record.Id);

        await action.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.FeedIdentityChanged);
    }

    [Fact]
    public async Task PreviewFromBeforeAFeedChangeIsRefused()
    {
        var feed = Path.Combine(_root, "feed-plan");
        Directory.CreateDirectory(feed);
        var owner = Manager("owner", new FakeShareGame());
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        await owner.PublishAsync(created.Id, feed);
        var follower = Manager("follower", new FakeShareGame());
        var preview = await follower.PreviewAsync(feed);

        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feed);

        var changed = () => follower.ImportAsync(
            feed,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                ExpectedPlanId: preview.PlanId));
        await changed.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.PlanChanged);

        var imported = await follower.ImportAsync(
            feed,
            new ShareImportOptions(AllowWrite: true, Sources: ShareSourceConsent.All));
        imported.Record.Document.Revision.Should().Be(2);
    }

    [Fact]
    public async Task SourceConsentIsExactAndANewPrefixNeedsANewGrant()
    {
        var feed = Path.Combine(_root, "feed-consent");
        Directory.CreateDirectory(feed);
        var ownerGame = new FakeShareGame();
        var owner = Manager("owner", ownerGame);
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        await owner.PublishAsync(created.Id, feed);

        var followerGame = new FakeShareGame();
        var follower = Manager("follower", followerGame);
        var imported = await follower.ImportAsync(
            feed,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: new ShareSourceConsent(false, ["https://example.invalid/"]),
                Follow: true));
        imported.Record.ConsentSourcePrefixes.Should()
            .Equal("https://example.invalid/");

        ownerGame.AddSource("https://other.invalid/");
        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feed);

        var check = await follower.CheckAsync(imported.Record.Id);
        check.Status.Should().Be(ShareStatuses.ConsentRequired);

        var blocked = await follower.SyncAsync();
        blocked.Items.Should().ContainSingle()
            .Which.Status.Should().Be(ShareStatuses.ConsentRequired);
        followerGame.ApplyCount.Should().Be(1);

        var granted = await follower.ImportAsync(
            feed,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: new ShareSourceConsent(false, ["https://other.invalid/"]),
                Follow: true));
        granted.Record.ConsentSourcePrefixes.Should().BeEquivalentTo(
            "https://example.invalid/", "https://other.invalid/");
        followerGame.ApplyCount.Should().Be(2);
    }

    [Fact]
    public async Task FollowForceDoesNotGrantFutureLocalOverwrites()
    {
        var feed = Path.Combine(_root, "feed-force");
        Directory.CreateDirectory(feed);
        var owner = Manager("owner", new FakeShareGame());
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        await owner.PublishAsync(created.Id, feed);
        var followerGame = new FakeShareGame();
        var follower = Manager("follower", followerGame);
        await follower.ImportAsync(
            feed,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Follow: true,
                Force: true));

        followerGame.MutateLocalState();
        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feed);

        var blocked = await follower.SyncAsync();
        blocked.Items.Should().ContainSingle()
            .Which.Status.Should().Be(ShareStatuses.LocalChanges);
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
                AllowWrite: true, Sources: ShareSourceConsent.All, Include: ["mods/a.jar"]));
        followerGame.LastApply!.Include.Should().Equal("mods/a.jar");
        imported.Record.Include.Should().Equal("mods/a.jar");

        var unknown = () => follower.ImportAsync(
            code,
            new ShareImportOptions(
                AllowWrite: true, Sources: ShareSourceConsent.All, Include: ["mods/missing.jar"]));
        await unknown.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.InvalidProfile);
    }

    [Fact]
    public async Task FeedRedirectToUnsupportedSchemeIsRefused()
    {
        var registry = new ShareGameRegistry();
        registry.Add(new FakeShareGame());
        var root = Path.Combine(_root, "redirect");
        Directory.CreateDirectory(root);
        var manager = new ShareManager(
            registry,
            new InMemoryStore(),
            root,
            new HttpClient(new RedirectHandler()));

        var action = () => manager.ReadSourceAsync("https://example.invalid/profile");

        await action.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.FeedUnreachable);
    }

    [Fact]
    public async Task RequiredManifestEntriesCannotBeSkipped()
    {
        var owner = Manager("owner", new FakeShareGame());
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        var code = (await owner.CodeAsync(created.Id)).Code;
        var follower = Manager("follower", new FakeShareGame());

        var action = () => follower.ImportAsync(
            code,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Exclude: ["mods/a.jar"]));

        await action.Should().ThrowAsync<ShareException>()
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
            new ShareImportOptions(AllowWrite: true, Sources: ShareSourceConsent.All, Follow: true));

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
            new ShareImportOptions(AllowWrite: true, Sources: ShareSourceConsent.All, Follow: true));
        var otherCode = (await owner.CodeAsync(second.Id)).Code;
        await File.WriteAllTextAsync(
            Path.Combine(feed, "one.rlshare"), otherCode);

        var action = () => follower.CheckAsync(imported.Record.Id);

        await action.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.InvalidProfile);
    }

    [Fact]
    public async Task ImportTakesACheckpointBeforeWritingATarget()
    {
        var owner = Manager("owner", new FakeShareGame());
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        var code = (await owner.CodeAsync(created.Id)).Code;
        var checkpoints = new FakeCheckpoints();
        var follower = Manager(
            "follower",
            new FakeShareGame(),
            new FakeTargets(),
            checkpoints);

        var imported = await follower.ImportAsync(
            code,
            new ShareImportOptions(AllowWrite: true, Sources: ShareSourceConsent.All));

        checkpoints.Created.Should().Be("demo");
        imported.Record.History.Should().ContainSingle()
            .Which.CheckpointId.Should().NotBeNull();
    }

    [Fact]
    public async Task RemoveForgetsTheRecordOnly()
    {
        var manager = Manager("owner", new FakeShareGame());
        var created = await manager.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        var removed = await manager.RemoveAsync(created.Id);
        removed.Id.Should().Be(created.Id);
        (await manager.ListAsync()).Should().BeEmpty();
        Directory.GetFiles(
                Path.Combine(_root, "owner", "sharing", "blobs"), "*.blob")
            .Should().BeEmpty();
    }

    private ShareManager Manager(
        string name,
        FakeShareGame game,
        IGameTargetRegistry? targets = null,
        IGameTargetCheckpoints? checkpoints = null)
    {
        var registry = new ShareGameRegistry();
        registry.Add(game);
        var root = Path.Combine(_root, name);
        Directory.CreateDirectory(root);
        return new ShareManager(
            registry,
            new InMemoryStore(),
            root,
            new HttpClient(new NoNetworkHandler()),
            targets: targets,
            checkpoints: checkpoints);
    }

    private sealed class FakeTargets : IGameTargetRegistry
    {
        private readonly List<GameTarget> _targets = [];

        public FakeTargets() => _targets.Add(Demo());

        public List<string> Created { get; } = [];

        public List<string> Deleted { get; } = [];

        public void SetKind(GameTargetKind kind) =>
            _targets[0] = _targets[0] with { Kind = kind };

        public Task<IReadOnlyList<GameTarget>> ListAsync(
            string? gameId = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameTarget>>(_targets.ToArray());

        public Task<GameTarget?> FindAsync(
            string gameId, string targetId, CancellationToken ct = default) =>
            Task.FromResult<GameTarget?>(_targets.FirstOrDefault(target => string.Equals(
                target.Id, targetId, StringComparison.Ordinal)));

        public Task<GameTarget> SelectAsync(
            string gameId, string targetId, CancellationToken ct = default) =>
            Task.FromResult(_targets.First(target => string.Equals(
                target.Id, targetId, StringComparison.Ordinal)));

        public Task<GameTarget> CreateAsync(
            string gameId, GameTargetCreateRequest request, CancellationToken ct = default)
        {
            Created.Add(request.Name);
            var target = Demo();
            target = target with
            {
                Id = request.Name,
                Name = request.Name,
                Kind = request.Kind,
                Rules = new GameTargetRules(CanSelect: true, CanCreate: true),
            };
            _targets.Add(target);
            return Task.FromResult(target);
        }

        public Task DeleteAsync(
            string gameId, string targetId, CancellationToken ct = default)
        {
            Deleted.Add(targetId);
            _targets.RemoveAll(target => string.Equals(
                target.Id, targetId, StringComparison.Ordinal));
            return Task.CompletedTask;
        }

        private static GameTarget Demo() => new(
            "eco:fake", "Fake Game", "demo", "Demo Target",
            GameTargetKind.Profile, GameTargetIsolation.Switched,
            "1.0", 3, Active: true)
        {
            Capabilities =
            [
                GameTargetCapabilities.Share,
                GameTargetCapabilities.Backup,
            ],
            Rules = new GameTargetRules(CanSelect: true),
        };
    }

    private sealed class FakeCheckpoints : IGameTargetCheckpoints
    {
        public string? Created { get; private set; }
        private readonly List<GameTargetCheckpoint> _items = [];

        public Task<IReadOnlyList<GameTargetCheckpoint>> ListAsync(
            string? gameId = null, string? targetId = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameTargetCheckpoint>>(_items);

        public Task<GameTargetCheckpoint> CreateAsync(
            string gameId, string targetId, string reason, CancellationToken ct = default)
        {
            Created = targetId;
            var item = new GameTargetCheckpoint(
                "cp-" + _items.Count, gameId, "Fake Game", targetId, "Demo Target",
                DateTimeOffset.UtcNow, reason, 1, 1, []);
            _items.Add(item);
            return Task.FromResult(item);
        }

        public Task<GameTargetCheckpointRestore> RestoreAsync(
            string checkpointId, CancellationToken ct = default) =>
            Task.FromResult(new GameTargetCheckpointRestore(checkpointId, 1, 1, [], []));

        public Task<bool> RemoveAsync(string checkpointId, CancellationToken ct = default) =>
            Task.FromResult(false);
    }

    private sealed class RedirectHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("file:///tmp/profile.rlshare");
            return Task.FromResult(response);
        }
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
    }
}
