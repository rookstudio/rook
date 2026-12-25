using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Product.Sharing;
using Re.Testing;

namespace Re.Sharing.Tests;

/// <summary>A deterministic fake game: one local target, one config attachment, no network. The
/// adapter records apply calls so the manager's consent, drift and feed rules are testable without
/// a real game install.</summary>
internal sealed class FakeShareGame :
    IShareGame, IShareGamePayloadContract, IShareGameLocalAdditions
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private string _fingerprint = "initial";

    public FakeShareGame(string gameId = "eco:fake", string displayName = "Fake Game")
    {
        GameId = gameId;
        DisplayName = displayName;
    }

    public SharePayloadContract PayloadContract => SharePayloadContract.Normalized;

    public bool SupportsLocalAdditions { get; set; } = true;

    public bool PreserveConflict { get; set; }

    public bool PreserveApplyConflict { get; set; }

    public bool FingerprintUnknown { get; set; }

    public List<string> LocalExtras { get; } = [];

    public SharePreviewRequest? LastPreview { get; private set; }

    public string GameId { get; }

    public string DisplayName { get; }

    public int ApplyCount { get; private set; }

    public ShareApplyRequest? LastApply { get; private set; }

    public ShareStagePlan? StagePlan { get; set; }

    public bool FailApply { get; set; }

    public string? CaptureWarning { get; set; }

    public List<ShareSource> Sources { get; } =
    [
        new ShareSource("net", "https://example.invalid/", "fake downloads"),
    ];

    public void AddSource(string prefix) =>
        Sources.Add(new ShareSource("net", prefix, "fake downloads"));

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
            Sources.ToArray(),
            ApproximateBytes: 4096,
            Warning: CaptureWarning)
        {
            Manifest = new ShareContentManifest(
            [
                new ShareContentEntry(
                    "mods/a.jar", "a.jar", ShareContentKinds.Mod,
                    Version: "1.0", Provider: "fake", Sha256: new string('a', 64),
                    Size: 4096, Required: true),
                new ShareContentEntry(
                    "mods/b.jar", "b.jar", ShareContentKinds.Mod,
                    Version: "1.0", Provider: "fake", Sha256: new string('b', 64),
                    Size: 1024, Required: false),
            ]),
        });
    }

    public Task<SharePreview> PreviewAsync(
        SharePreviewRequest request, CancellationToken ct = default)
    {
        LastPreview = request;
        var conflict = request.PreserveLocalAdditions && PreserveConflict;
        var files = request.Profile.Manifest?.Entries.Select(entry => new ShareFileChange(
            entry.Id, ShareFileChanges.Add, entry.Name, entry.Version, entry.Size,
            entry.Required, Trusted: entry.Sha256 is not null)).ToArray() ?? [];
        if (request.PreserveLocalAdditions)
        {
            files =
            [
                .. files,
                .. LocalExtras.Select(extra => new ShareFileChange(
                    extra,
                    ShareFileChanges.Preserve,
                    extra,
                    "1.0",
                    1024,
                    false,
                    false,
                    "local addition kept")),
            ];
        }
        return Task.FromResult(new SharePreview(
            CanApply: !conflict,
            conflict
                ? "Preserving local additions stopped on a conflict."
                : $"Would materialize {request.Profile.Name} r{request.Profile.Revision}",
            ["create local target", "write config"],
            request.Profile.Sources,
            DownloadBytes: 4096,
            Conflicts: conflict
                ? ["Managed config was changed locally; refusing to preserve local additions."]
                : [],
            Warnings: [])
        {
            Files = files,
            Stage = StagePlan,
            PreserveLocalAdditionsSupported = SupportsLocalAdditions,
            RefusalCode = conflict ? ShareCodes.PreserveConflict : null,
        });
    }

    public Task<ShareApplyResult> ApplyAsync(
        ShareApplyRequest request, CancellationToken ct = default)
    {
        ApplyCount++;
        LastApply = request;
        if (FailApply)
        {
            return Task.FromResult(new ShareApplyResult(
                false,
                request.LocalTargetId,
                "the fake adapter refused the write",
                [],
                []));
        }
        if (request.PreserveLocalAdditions && PreserveApplyConflict)
        {
            throw new ShareException(
                ShareCodes.PreserveConflict,
                "local additions conflict at apply time");
        }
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
        Task.FromResult<string?>(FingerprintUnknown ? null : _fingerprint);

    public void MutateLocalState() => _fingerprint = "changed-" + Guid.NewGuid().ToString("N");
}
