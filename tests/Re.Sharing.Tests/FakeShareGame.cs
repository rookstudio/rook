using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Product.Sharing;
using Re.Testing;

namespace Re.Sharing.Tests;

/// <summary>A deterministic fake game: one local target, one config attachment, no network. The
/// adapter records apply calls so the manager's consent, drift and feed rules are testable without
/// a real game install.</summary>
internal sealed class FakeShareGame : IShareGame
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private string _fingerprint = "initial";

    public string GameId => "eco:fake";

    public string DisplayName => "Fake Game";

    public int ApplyCount { get; private set; }

    public ShareApplyRequest? LastApply { get; private set; }

    public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ShareLocalTarget>>(
        [
            new ShareLocalTarget(
                GameId, DisplayName, "demo", "Demo Target", "1.0", "one fake instance", 3),
        ]);

    public Task<ShareCapture> CaptureAsync(
        ShareCaptureRequest request, CancellationToken ct = default)
    {
        var bytes = Encoding.UTF8.GetBytes("config contents " + request.Target.Id);
        var attachment = new ShareAttachment(
            "fake/config.txt",
            Convert.ToHexStringLower(SHA256.HashData(bytes)),
            bytes.LongLength,
            Convert.ToBase64String(bytes));
        var payload = JsonSerializer.Serialize(
            new { version = "1.0", target = request.Target.Id },
            Json);
        return Task.FromResult(new ShareCapture(
            new ShareGamePayload("fake/v1", payload),
            [attachment],
            [new ShareSource("net", "https://example.invalid/", "fake downloads")],
            ApproximateBytes: 4096));
    }

    public Task<SharePreview> PreviewAsync(
        SharePreviewRequest request, CancellationToken ct = default) =>
        Task.FromResult(new SharePreview(
            CanApply: true,
            $"Would materialize {request.Profile.Name} r{request.Profile.Revision}",
            ["create local target", "write config"],
            request.Profile.Sources,
            DownloadBytes: 4096,
            Conflicts: [],
            Warnings: []));

    public Task<ShareApplyResult> ApplyAsync(
        ShareApplyRequest request, CancellationToken ct = default)
    {
        ApplyCount++;
        LastApply = request;
        _fingerprint = request.Profile.RevisionId;
        return Task.FromResult(new ShareApplyResult(
            true,
            request.LocalTargetId ?? "demo",
            "materialized",
            ["wrote config"],
            []));
    }

    public Task<string?> FingerprintAsync(
        string localTargetId, CancellationToken ct = default) =>
        Task.FromResult<string?>(_fingerprint);

    public void MutateLocalState() => _fingerprint = "changed-" + Guid.NewGuid().ToString("N");
}
