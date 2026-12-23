using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using FluentAssertions;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;

namespace Re.Daemon.Tests.Protocol;

public sealed class SurfaceProtocolTests
{
    [Fact]
    public void Overview_query_include_surfaces_defaults_false_and_roundtrips()
    {
        new OverviewQuery().IncludeSurfaces.Should().BeFalse();
        var absent = JsonSerializer.Deserialize(
            """{"includeAccounts":true,"includeStats":true}""",
            ApplicationApiJsonContext.Default.OverviewQuery);
        absent.Should().NotBeNull();
        absent!.IncludeSurfaces.Should().BeFalse();

        var requested = new OverviewQuery(IncludeAccounts: false, IncludeStats: true)
        {
            IncludeSurfaces = true,
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(
            requested, ApplicationApiJsonContext.Default.OverviewQuery);
        Encoding.UTF8.GetString(json).Should().Contain("\"includeSurfaces\":true");
        var decoded = JsonSerializer.Deserialize(
            json, ApplicationApiJsonContext.Default.OverviewQuery);
        decoded.Should().NotBeNull();
        decoded!.IncludeSurfaces.Should().BeTrue();
    }

    [Fact]
    public void Overview_surfaces_default_empty_for_legacy_payload_and_roundtrip()
    {
        var legacy = JsonSerializer.Deserialize(
            """
            {"games":[],"accounts":null,"selectedAccountId":null,"catalogGeneration":"gen-1",
             "stateRevision":3,"observedAt":"2026-12-17T10:00:00+00:00","diagnostics":[]}
            """,
            ApplicationApiJsonContext.Default.OverviewSnapshot);
        legacy.Should().NotBeNull();
        legacy!.Surfaces.Should().BeEmpty();

        var withSurface = new OverviewSnapshot(
            [],
            null,
            null,
            "gen-1",
            3,
            ProtocolTestData.At,
            [])
        {
            Surfaces = [ProtocolTestData.Surface()],
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(
            withSurface, ApplicationApiJsonContext.Default.OverviewSnapshot);
        var decoded = JsonSerializer.Deserialize(
            json, ApplicationApiJsonContext.Default.OverviewSnapshot);
        decoded.Should().NotBeNull();
        decoded!.Surfaces.Should().ContainSingle();
        decoded.Surfaces[0].Id.Should().Be("library.catalog");
        decoded.Surfaces[0].Catalog!.Collections
            .Should().ContainSingle(collection => collection.Name == "Favorites");
    }

    [Fact]
    public async Task Surface_install_request_remove_roundtrips_and_defaults_false()
    {
        var install = ProtocolTestData.SurfaceInstall();
        install.Remove.Should().BeFalse();
        var remove = install with { Remove = true };
        var json = JsonSerializer.SerializeToUtf8Bytes(
            remove, DaemonProtocolJsonContext.Default.SurfaceInstallRequest);
        Encoding.UTF8.GetString(json).Should().Contain("\"remove\":true");
        var decoded = JsonSerializer.Deserialize(
            json, DaemonProtocolJsonContext.Default.SurfaceInstallRequest);
        decoded.Should().NotBeNull();
        decoded!.Remove.Should().BeTrue();
        decoded.SurfaceId.Should().Be(remove.SurfaceId);
        decoded.ItemId.Should().Be(remove.ItemId);
        decoded.Revision.Should().Be(remove.Revision);

        var planCall = new PlanSurfaceInstallCall(remove);
        var (planFrame, planBody) = await RoundTripAsync(
            DaemonFrameKind.Call,
            25,
            planCall,
            DaemonProtocolJsonContext.Default.DaemonCall);
        var decodedPlan = planFrame.Payload.Should().BeOfType<PlanSurfaceInstallCall>().Which;
        decodedPlan.Request.Remove.Should().BeTrue();
        Encoding.UTF8.GetString(planBody).Should().Contain("\"remove\":true");

        var installCall = new InstallSurfacePackageCall(
            remove, new ConsentGrant(Granted: [EffectKind.Delete]), "idem-remove");
        var (installFrame, installBody) = await RoundTripAsync(
            DaemonFrameKind.Call,
            26,
            installCall,
            DaemonProtocolJsonContext.Default.DaemonCall);
        var decodedInstall = installFrame.Payload
            .Should().BeOfType<InstallSurfacePackageCall>().Which;
        decodedInstall.Request.Remove.Should().BeTrue();
        Encoding.UTF8.GetString(installBody).Should().Contain("\"remove\":true");

        var legacy = JsonSerializer.Deserialize(
            $$"""
              {"surfaceId":"{{remove.SurfaceId}}","itemId":"{{remove.ItemId}}","revision":"{{remove.Revision}}"}
              """,
            DaemonProtocolJsonContext.Default.SurfaceInstallRequest);
        legacy.Should().NotBeNull();
        legacy!.Remove.Should().BeFalse();
    }

    [Fact]
    public async Task Surface_reply_roundtrips_package_metadata_and_related_item()
    {
        var surface = ProtocolTestData.Surface();
        var (frame, body) = await RoundTripAsync(
            DaemonFrameKind.Reply,
            24,
            new SurfaceReply(surface),
            DaemonProtocolJsonContext.Default.DaemonReply);

        var decoded = frame.Payload.Should().BeOfType<SurfaceReply>().Which;
        decoded.Value.Should().BeEquivalentTo(surface);
        var item = decoded.Value.Sections[0].Items[0];
        item.RelatedItemId.Should().Be("item:terraria-tool");
        var package = item.Package!;
        package.Target.Should().Be("Rook");
        package.ReleaseTag.Should().Be("v2.1");
        package.UpdateFrom.Should().Be("2.0");
        package.CanRemove.Should().BeTrue();
        var json = Encoding.UTF8.GetString(body);
        json.Should().Contain("\"relatedItemId\":\"item:terraria-tool\"");
        json.Should().Contain("\"target\":\"Rook\"");
        json.Should().Contain("\"releaseTag\":\"v2.1\"");
        json.Should().Contain("\"updateFrom\":\"2.0\"");
        json.Should().Contain("\"canRemove\":true");
    }

    [Fact]
    public async Task Surface_edit_call_and_reply_roundtrip_all_edit_fields()
    {
        var edit = new SurfaceEdit("library.catalog", SurfaceEditKinds.RenameCollection)
        {
            ItemId = "entry:terraria",
            Collection = "Favorites",
            NewName = "Play Next",
            Value = true,
            Favorites = ["entry:terraria"],
            Collections = [new SurfaceCollection("Play Next", ["entry:terraria"])],
        };
        var call = new EditSurfaceCall(edit);
        var (callFrame, callBody) = await RoundTripAsync(
            DaemonFrameKind.Call, 21, call, DaemonProtocolJsonContext.Default.DaemonCall);
        var decodedCall = callFrame.Payload.Should().BeOfType<EditSurfaceCall>().Which;
        decodedCall.Edit.Should().BeEquivalentTo(edit);
        var callJson = Encoding.UTF8.GetString(callBody);
        callJson.Should().Contain("\"type\":\"edit-surface\"");
        callJson.Should().Contain("\"kind\":\"rename-collection\"");
        callJson.Should().Contain("\"newName\":\"Play Next\"");

        var reply = new SurfaceReply(ProtocolTestData.Surface());
        var (replyFrame, replyBody) = await RoundTripAsync(
            DaemonFrameKind.Reply, 22, reply, DaemonProtocolJsonContext.Default.DaemonReply);
        var decodedReply = replyFrame.Payload.Should().BeOfType<SurfaceReply>().Which;
        decodedReply.Value.Should().BeEquivalentTo(ProtocolTestData.Surface());
        var replyJson = Encoding.UTF8.GetString(replyBody);
        replyJson.Should().Contain("\"type\":\"surface\"");
        replyJson.Should().Contain("\"value\":{");
        replyJson.Should().Contain("\"catalog\":{");
    }

    [Fact]
    public async Task Surface_reply_roundtrips_mounts_and_glyph()
    {
        var surface = new ModuleSurface(
            "library.screen",
            "Library",
            [new SurfaceSection("shelf", "Shelf", [new SurfaceItem("item:a", "Game A", "Sub", "eco:test")])])
        {
            Mounts =
            [
                new SurfaceMount("nav.sidebar", SurfaceSlots.Sidebar)
                {
                    SectionId = "shelf",
                    Title = "Library",
                    Glyph = new SurfaceGlyph("Layers")
                    {
                        Outline = "M12 2 L22 8 L12 14 L2 8 Z",
                        Detail = "M2 13 L12 19 L22 13",
                        Rotation = 180,
                        Lift = 2,
                        DetailRotation = -90,
                    },
                    Order = 120,
                    HiddenByDefault = true,
                },
            ],
        };
        var (frame, body) = await RoundTripAsync(
            DaemonFrameKind.Reply,
            23,
            new SurfaceReply(surface),
            DaemonProtocolJsonContext.Default.DaemonReply);

        var decoded = frame.Payload.Should().BeOfType<SurfaceReply>().Which;
        decoded.Value.Should().BeEquivalentTo(surface);
        decoded.Value.Mounts.Should().NotBeNull();
        var mount = decoded.Value.Mounts!.Should().ContainSingle().Which;
        mount.Id.Should().Be("nav.sidebar");
        mount.Slot.Should().Be(SurfaceSlots.Sidebar);
        mount.SectionId.Should().Be("shelf");
        mount.Title.Should().Be("Library");
        mount.Order.Should().Be(120);
        mount.HiddenByDefault.Should().BeTrue();
        mount.Glyph.Should().NotBeNull();
        var glyph = mount.Glyph!;
        glyph.Outline.Should().Be("M12 2 L22 8 L12 14 L2 8 Z");
        glyph.Detail.Should().Be("M2 13 L12 19 L22 13");
        glyph.Rotation.Should().Be(180);
        glyph.Lift.Should().Be(2);
        glyph.DetailRotation.Should().Be(-90);
        var json = Encoding.UTF8.GetString(body);
        json.Should().Contain("\"mounts\":[");
        json.Should().Contain("\"slot\":\"sidebar\"");
        json.Should().Contain("\"glyph\":{");
        json.Should().Contain("\"detailRotation\":-90");
    }

    [Fact]
    public void Surface_edit_call_requires_an_edit_payload()
    {
        Action missing = () => JsonSerializer.Deserialize(
            """{"type":"edit-surface"}""",
            DaemonProtocolJsonContext.Default.DaemonCall);
        missing.Should().Throw<JsonException>();
    }

    [Fact]
    public void Surface_redaction_preserves_routing_keys_and_redacts_display_text()
    {
        var surface = new ModuleSurface(
            "library.catalog",
            "Catalog token=surface-secret",
            [
                new SurfaceSection(
                    "section",
                    "Bearer section-token",
                    [new SurfaceItem(
                        "item:token-keep",
                        "Title password=hunter2",
                        "Subtitle api_key=abc",
                        "eco:token-keep")
                    {
                        RelatedItemId = "item:related-keep",
                        Package = new SurfacePackage(
                            "1.0",
                            "proton",
                            "stable",
                            "x86_64",
                            1024,
                            new string('a', 128),
                            Compatible: true,
                            Installed: true)
                        {
                            Target = "Rook token=target-secret",
                            ReleaseTag = "v1.0.0",
                            UpdateFrom = "old secret=source-secret",
                            CanRemove = true,
                        },
                    }]),
            ])
        {
            Version = 1,
            Catalog = new SurfaceCatalog(
                [
                    new SurfaceGame(
                        "entry:token-keep",
                        "eco:token-keep",
                        "Game secret=game-secret",
                        Favorite: true,
                        Hidden: false)
                    {
                        Aliases = ["alias:token-keep"],
                        Image = new ImageRef(ImageRole.Generic, "/art/token=secret.png"),
                        Branding = new GameBranding
                        {
                            Logo = new ImageRef(ImageRole.Emblem, "/art/logo.png"),
                            Lettering = "Bearer lettering-token",
                        },
                    },
                ],
                [new SurfaceCollection("Collection token=keep-name", ["entry:token-keep"])]),
        };

        var redacted = ApiRedaction.Redact(surface);

        redacted.Id.Should().Be("library.catalog");
        redacted.Title.Should().NotContain("surface-secret").And.Contain("***");
        redacted.Sections[0].Id.Should().Be("section");
        redacted.Sections[0].Title.Should().NotContain("section-token");
        var item = redacted.Sections[0].Items[0];
        item.Id.Should().Be("item:token-keep");
        item.GameId.Should().Be("eco:token-keep");
        item.Title.Should().NotContain("hunter2");
        item.Subtitle.Should().NotContain("abc");
        item.RelatedItemId.Should().Be("item:related-keep");
        item.Package!.Target.Should().NotContain("target-secret").And.Contain("***");
        item.Package.UpdateFrom.Should().NotContain("source-secret").And.Contain("***");
        item.Package.ReleaseTag.Should().Be("v1.0.0");
        item.Package.CanRemove.Should().BeTrue();
        var game = redacted.Catalog!.Games[0];
        game.Id.Should().Be("entry:token-keep");
        game.GameId.Should().Be("eco:token-keep");
        game.Aliases.Should().Equal("alias:token-keep");
        game.Title.Should().NotContain("game-secret");
        game.Image!.Source.Should().Be("/art/token=***");
        game.Branding!.Lettering!.Should().NotContain("lettering-token");
        var collection = redacted.Catalog!.Collections[0];
        collection.Name.Should().Be("Collection token=keep-name");
        collection.Members.Should().Equal("entry:token-keep");
    }

    private static async Task<(DaemonFrame<TPayload> Frame, byte[] Body)> RoundTripAsync<TPayload>(
        DaemonFrameKind kind,
        uint correlationId,
        object payload,
        JsonTypeInfo<TPayload> typeInfo)
        where TPayload : notnull
    {
        using var stream = new MemoryStream();
        await DaemonFrameCodec.WriteFrameAsync(stream, kind, correlationId, payload);
        var bytes = stream.ToArray();
        var body = bytes.AsSpan(DaemonFrameHeader.Size).ToArray();
        stream.Position = 0;
        var frame = await DaemonFrameCodec.ReadFrameAsync(stream, kind, typeInfo);
        frame.Should().NotBeNull();
        return (frame!, body);
    }
}
