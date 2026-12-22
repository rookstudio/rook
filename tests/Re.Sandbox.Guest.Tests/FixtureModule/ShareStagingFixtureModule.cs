using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Re.Abi;
using Re.Module.Sdk;
using Re.Platform;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Sandbox.Guest.Fixture;

/// <summary>A share-only fixture module used to validate large staged share documents and
/// approved share-apply handoff consent through the real guest runtime.</summary>
public sealed class ShareStagingFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-share-staging";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddShareGame(new ShareStagingFixtureShareGame(
            builder.Services.Find<IExternalHandoff>()));
    }
}

internal sealed class ShareStagingFixtureShareGame(IExternalHandoff? handoff)
    : IShareGame, IShareGamePayloadContract
{
    internal const string GameIdentifier = "eco:fixture-share-staging";
    internal const string LargeCaptureName = "large";
    internal const string OrdinaryCaptureName = "ordinary";
    internal const string HandoffApplyName = "handoff";
    internal const int LargeAttachmentBytes = 160 * 1024;

    private static readonly ShareSource SteamSource = new(
        "steam",
        "steam://",
        "Fixture store handoff source");

    public string GameId => GameIdentifier;

    public string DisplayName => "Fixture Share Staging";

    public SharePayloadContract PayloadContract => SharePayloadContract.Normalized;

    public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<ShareLocalTarget>>(
        [
            new ShareLocalTarget(
                GameId,
                DisplayName,
                "fixture-target",
                "Fixture Target",
                "1.0",
                "fixture detail",
                1),
        ]);
    }

    public Task<ShareCapture> CaptureAsync(
        ShareCaptureRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (string.Equals(request.Name, "throw", StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.SourcesNotAllowed,
                "fixture capture refused");
        }

        var large = string.Equals(request.Name, LargeCaptureName, StringComparison.Ordinal);
        byte[] data;
        if (large)
        {
            data = new byte[LargeAttachmentBytes];
            for (var index = 0; index < data.Length; index++)
                data[index] = (byte)(index % 251);
        }
        else
        {
            data = Encoding.UTF8.GetBytes("fixture-small-attachment");
        }
        var path = large ? "fixture/large.dat" : "fixture/small.json";
        var attachment = new ShareAttachment(
            path,
            Convert.ToHexStringLower(SHA256.HashData(data)),
            data.LongLength,
            Convert.ToBase64String(data));
        var manifest = new ShareContentManifest(
        [
            new ShareContentEntry(
                "entry-1",
                "Fixture Entry",
                ShareContentKinds.File,
                Size: data.LongLength,
                Sha256: attachment.Sha256),
        ]);
        return Task.FromResult(new ShareCapture(
            new ShareGamePayload(
                "fixture.share-staging",
                $"{{\"name\":\"{request.Name}\",\"bytes\":{data.LongLength.ToString(CultureInfo.InvariantCulture)}}}"),
            [attachment],
            large ? [SteamSource] : [],
            data.LongLength)
        {
            Manifest = manifest,
        });
    }

    public async Task<SharePreview> PreviewAsync(
        SharePreviewRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (request.Profile is null)
            throw new ShareException(ShareCodes.InvalidProfile, "fixture profile is missing");
        if (string.Equals(request.Profile.Name, "throw", StringComparison.Ordinal))
        {
            throw new ShareException(ShareCodes.InvalidProfile, "fixture preview refused");
        }

        var attachmentSummary = SummarizeAttachments(request.Profile);
        var summary = $"attachments={attachmentSummary};payload={request.Profile.Payload.Json.Length.ToString(CultureInfo.InvariantCulture)}";
        if (string.Equals(request.Profile.Name, "handoff-preview", StringComparison.Ordinal)
            && handoff is not null)
        {
            try
            {
                await handoff.HandoffAsync(
                    new ExternalHandoffRequest(
                        "steam://run/4000",
                        Scheme: "steam",
                        Name: "fixture-uri"),
                    ct).ConfigureAwait(false);
                summary += ";handoff-allowed";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                summary += ";handoff-denied";
            }
        }
        return new SharePreview(
            true,
            summary,
            ["fixture-preview"],
            request.Profile.Sources,
            0,
            [],
            []);
    }

    public async Task<ShareApplyResult> ApplyAsync(
        ShareApplyRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (string.Equals(request.LocalTargetId, "throw", StringComparison.Ordinal))
        {
            throw new ShareException(ShareCodes.ApplyFailed, "fixture apply refused");
        }

        if (string.Equals(request.Profile.Name, HandoffApplyName, StringComparison.Ordinal))
        {
            if (handoff is null)
                return new ShareApplyResult(false, null, "fixture handoff unavailable", [], []);
            try
            {
                var result = await handoff.HandoffAsync(
                    new ExternalHandoffRequest(
                        "fixture-store",
                        Arguments: ["--workshop", "42"],
                        Name: "fixture-store"),
                    ct).ConfigureAwait(false);
                return result.Started
                    ? new ShareApplyResult(true, "fixture-target", "handoff-ok", ["handoff"], [])
                    : new ShareApplyResult(
                        false,
                        null,
                        $"handoff-refused:{result.ErrorCode ?? "unknown"}",
                        [],
                        []);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return new ShareApplyResult(false, null, $"handoff-error:{exception.Message}", [], []);
            }
        }

        var summary = SummarizeAttachments(request.Profile);
        return new ShareApplyResult(
            true,
            request.LocalTargetId ?? "fixture-target",
            $"attachments={summary};payload={request.Profile.Payload.Json.Length.ToString(CultureInfo.InvariantCulture)}",
            ["entry-1"],
            []);
    }

    public Task<string?> FingerprintAsync(
        string localTargetId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(localTargetId);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<string?>(
            string.Equals(localTargetId, "missing", StringComparison.Ordinal)
                ? null
                : "fixture-fp:" + localTargetId);
    }

    private static string SummarizeAttachments(ShareProfileDocument profile)
    {
        if (profile.Attachments is null || profile.Attachments.Count == 0)
            return "none";
        var parts = new List<string>(profile.Attachments.Count);
        foreach (var attachment in profile.Attachments)
        {
            if (attachment is null)
            {
                parts.Add("null");
                continue;
            }
            if (attachment.Data is null)
            {
                parts.Add("staged-null");
                continue;
            }
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(attachment.Data);
            }
            catch (FormatException)
            {
                parts.Add("invalid-base64");
                continue;
            }
            var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
            parts.Add($"{attachment.Path}:{bytes.LongLength.ToString(CultureInfo.InvariantCulture)}:{sha[..12]}");
        }
        return string.Join(',', parts);
    }
}
