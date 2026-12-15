using FluentAssertions;
using Re.Product.Sharing;
using Re.Testing;

namespace Re.Sharing.Tests;

public sealed class ShareAdapterBoundaryTests
{
    [Fact]
    public async Task NullTargetListsDoNotHideAnotherAdapter()
    {
        var registry = new ShareGameRegistry();
        var targetGame = new TargetGame();
        registry.Add(new NullListGame());
        registry.Add(targetGame);

        var found = await registry.FindByTargetAsync("demo");

        found.Should().BeSameAs(targetGame);
    }

    [Fact]
    public async Task ThrowingTargetListDoesNotHideAnotherAdapter()
    {
        var registry = new ShareGameRegistry();
        var targetGame = new TargetGame();
        registry.Add(new ThrowingListGame());
        registry.Add(targetGame);

        var found = await registry.FindByTargetAsync("demo");

        found.Should().BeSameAs(targetGame);
    }

    [Fact]
    public async Task NullCaptureIsARefusalNotANullReference()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-sharing-boundary", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var registry = new ShareGameRegistry();
            registry.Add(new NullCaptureGame());
            var manager = new ShareManager(
                registry, new InMemoryStore(), root, new HttpClient());

            var create = () => manager.CreateAsync(
                "eco:null-capture", "demo", "Name", null, null, false);

            var error = await create.Should().ThrowAsync<ShareException>();
            error.Which.Code.Should().Be(ShareCodes.InvalidProfile);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CaptureRequiresADeclaredPayloadContract()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-sharing-boundary", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var registry = new ShareGameRegistry();
            registry.Add(new NoContractGame());
            var manager = new ShareManager(
                registry, new InMemoryStore(), root, new HttpClient());

            var action = () => manager.CreateAsync(
                "eco:no-contract", "demo", "Name", null, null, false);

            var error = await action.Should().ThrowAsync<ShareException>();
            error.Which.Code.Should().Be(ShareCodes.InvalidProfile);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private class BaseGame : IShareGame, IShareGamePayloadContract
    {
        public virtual SharePayloadContract PayloadContract => SharePayloadContract.Normalized;

        public virtual string GameId => "eco:base";
        public virtual string DisplayName => "Base";

        public virtual Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ShareLocalTarget>>(
            [
                new ShareLocalTarget(GameId, DisplayName, "demo", "Demo", "1.0", "demo", 0),
            ]);

        public virtual Task<ShareCapture> CaptureAsync(
            ShareCaptureRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public virtual Task<SharePreview> PreviewAsync(
            SharePreviewRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public virtual Task<ShareApplyResult> ApplyAsync(
            ShareApplyRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public virtual Task<string?> FingerprintAsync(
            string localTargetId, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }

    private sealed class NullListGame : BaseGame
    {
        public override string GameId => "eco:null-list";
        public override string DisplayName => "Null list";

        public override Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ShareLocalTarget>>(null!);
    }

    private sealed class ThrowingListGame : BaseGame
    {
        public override string GameId => "eco:throwing-list";
        public override string DisplayName => "Throwing list";

        public override Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
            CancellationToken ct = default) =>
            throw new InvalidOperationException("list exploded");
    }

    private sealed class TargetGame : BaseGame
    {
        public override string GameId => "eco:target";
        public override string DisplayName => "Target";
    }

    private sealed class NullCaptureGame : BaseGame
    {
        public override string GameId => "eco:null-capture";
        public override string DisplayName => "Null capture";

        public override Task<ShareCapture> CaptureAsync(
            ShareCaptureRequest request, CancellationToken ct = default) =>
            Task.FromResult<ShareCapture>(null!);
    }

    private sealed class NoContractGame : IShareGame
    {
        public string GameId => "eco:no-contract";
        public string DisplayName => "No contract";

        public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ShareLocalTarget>>(
            [
                new ShareLocalTarget(GameId, DisplayName, "demo", "Demo", "1.0", "demo", 0),
            ]);

        public Task<ShareCapture> CaptureAsync(
            ShareCaptureRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SharePreview> PreviewAsync(
            SharePreviewRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ShareApplyResult> ApplyAsync(
            ShareApplyRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<string?> FingerprintAsync(
            string localTargetId, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }
}
