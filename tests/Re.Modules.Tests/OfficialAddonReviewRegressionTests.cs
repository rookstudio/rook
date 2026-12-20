using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Modules;

namespace Re.Modules.Tests;

public sealed class OfficialAddonReviewRegressionTests : IDisposable
{
    private readonly OfficialAddonTestSupport _support = new();

    public void Dispose() => _support.Dispose();

    [Fact]
    public void DefaultInventoryUrlBindsValidatedChannelAndHostRid()
    {
        OfficialAddonEnvironment.DefaultInventoryUrl("stable", OfficialAddonHost.Rid)
            .Should().Be(
                "https://raw.githubusercontent.com/rookstudio/rook-registry/registry/"
                + $"official-addons/stable/{OfficialAddonHost.Rid}/inventory.v1.json");
        Action badRid = () => OfficialAddonEnvironment.DefaultInventoryUrl("stable", "../escape");
        badRid.Should().Throw<ArgumentException>().WithParameterName("rid");
        Action badChannel = () => OfficialAddonEnvironment.DefaultInventoryUrl("bad/channel", "linux-x64");
        badChannel.Should().Throw<ArgumentException>().WithParameterName("channel");
    }

    [Fact]
    public void InventoryAcceptsBundledHostDependencyWithContextAndRejectsUnknownPinWithoutThrowing()
    {
        var hostPackage = _support.CreatePackage(
            "settings-probe",
            moduleType: typeof(Re.Sample.DynamicModule.SettingsProbeModule));
        var releaseRoot = Path.Combine(_support.BaseRoot, "release", "modules");
        Directory.CreateDirectory(releaseRoot);
        OfficialAddonTestSupport.CopyDirectory(hostPackage, Path.Combine(releaseRoot, "settings-probe"));
        var releaseInventory = ModuleReleaseInventory.Generate(
            releaseRoot,
            "release-test",
            OfficialAddonHost.Rid);
        var hostIds = releaseInventory.Entries.Select(entry => entry.Id)
            .ToHashSet(StringComparer.Ordinal);

        var alpha = _support.CreatePackage(
            "external-sample",
            requires: [("settings-probe", "*", false)]);
        var inventory = _support.CreateInventory([alpha], hostReleaseInventory: releaseInventory);
        var alphaEntry = inventory.FindEntry("external-sample")!;
        alphaEntry.Dependencies.Should().ContainSingle(pin => pin.StartsWith("settings-probe@", StringComparison.Ordinal));
        var path = Path.Combine(_support.BaseRoot, "bundled-dependency.json");
        inventory.Write(path);

        // Without host context the absent pin is unknown rather than throwing KeyNotFound.
        OfficialAddonInventory.TryRead(path, out _, out var unknownContextError)
            .Should().BeFalse();
        unknownContextError.Should().Contain("host release");
        OfficialAddonInventory.TryRead(path, hostIds, out var parsed, out var hostContextError)
            .Should().BeTrue(hostContextError);
        parsed!.Digest.Should().Be(inventory.Digest);

        // A syntactically valid pin to an id that is neither listed nor a known host release id
        // is refused without leaking KeyNotFoundException.
        var ghostInventory = inventory with
        {
            Entries =
            [
                alphaEntry with
                {
                    Dependencies = ["ghost@1.0.0#" + new string('a', 64)],
                },
            ],
        };
        ghostInventory.Write(path);
        OfficialAddonInventory.TryRead(path, hostIds, out _, out var ghostError)
            .Should().BeFalse();
        ghostError.Should().Contain("does not match a listed entry");
        OfficialAddonInventory.TryRead(path, out _, out _).Should().BeFalse();

        // The snapshot with an exact bundled release pin loads beside the host release member.
        inventory.Write(path);
        var userRoot = Path.Combine(_support.BaseRoot, "bundled-user-modules");
        _support.InstallIntoStore(userRoot, [alpha], inventory);
        var authority = _support.CreateAuthority(inventory, userRoot, reservedIds: hostIds);
        var releaseInventoryPath = Path.Combine(_support.BaseRoot, "release-inventory.json");
        releaseInventory.Write(releaseInventoryPath);
        ModuleReleaseAuthority.TryLoad(
                releaseInventoryPath,
                releaseRoot,
                out var releaseAuthority,
                out var releaseError)
            .Should().BeTrue(releaseError);

        var services = new ModuleServices();
        services.Provide(new DynamicCommandSourceRegistry());
        services.Provide(new ModuleOptions(
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal)));
        using var loaded = LauncherModuleLoader.Load(
            [releaseRoot, userRoot],
            services,
            authority: releaseAuthority,
            trustPolicy: _support.Policy,
            officialAddonAuthority: authority);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.OfficialAddonRefusals.Should().BeEmpty();
        loaded.Modules.Select(module => module.Module.Id)
            .Should().Equal("settings-probe", "external-sample");
    }

    [Fact]
    public void MalformedInventoryJsonIsRejectedWithoutThrowingAndCacheFailsClosed()
    {
        var malformed = Encoding.UTF8.GetBytes("{not-json");
        OfficialAddonInventory.TryRead(malformed, out _, out var bytesError)
            .Should().BeFalse();
        bytesError.Should().NotBeNullOrWhiteSpace();
        var path = Path.Combine(_support.BaseRoot, "malformed.json");
        File.WriteAllBytes(path, malformed);
        OfficialAddonInventory.TryRead(path, out _, out var pathError)
            .Should().BeFalse();
        pathError.Should().NotBeNullOrWhiteSpace();

        var now = DateTimeOffset.UtcNow;
        var accepted = OfficialAddonCache.Accept(
            _support.BaseRoot,
            "stable",
            malformed,
            null,
            null,
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        accepted.Success.Should().BeFalse();
        accepted.Error.Should().Contain("invalid");

        var paths = OfficialAddonCachePaths.ForDataRoot(_support.BaseRoot, "stable");
        Directory.CreateDirectory(paths.Directory);
        File.WriteAllBytes(paths.SnapshotPath, malformed);
        File.WriteAllBytes(paths.PrimarySignaturePath, _support.SignInventory(_support.CreateInventory([])));
        OfficialAddonWatermark.TryWrite(
                paths.WatermarkPath,
                new OfficialAddonWatermark("stable", 1, new string('a', 64)),
                out var watermarkError)
            .Should().BeTrue(watermarkError);
        var read = OfficialAddonCache.ReadCached(
            _support.BaseRoot,
            "stable",
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        read.State.Should().Be(OfficialAddonCacheState.Invalid);
        read.Error.Should().Contain("invalid");
    }

    [Fact]
    public void CacheRefusesOverwriteWhenSnapshotExistsWithoutWatermark()
    {
        var alpha = _support.CreatePackage("alpha");
        var now = DateTimeOffset.UtcNow;
        var gen1 = _support.CreateInventory([alpha], generation: 1);
        var gen2 = _support.CreateInventory([alpha], generation: 2);
        var gen2Conflict = _support.CreateInventory(
            [alpha],
            generation: 2,
            issuedAt: now.AddHours(-2));
        var paths = OfficialAddonCachePaths.ForDataRoot(_support.BaseRoot, "stable");
        Directory.CreateDirectory(paths.Directory);
        gen2.Write(paths.SnapshotPath);
        File.WriteAllBytes(paths.PrimarySignaturePath, _support.SignInventory(gen2));
        var gen2Snapshot = File.ReadAllBytes(paths.SnapshotPath);
        var gen2Signature = File.ReadAllBytes(paths.PrimarySignaturePath);

        var older = OfficialAddonCache.Accept(
            _support.BaseRoot,
            "stable",
            gen1.WriteBytes(),
            _support.SignInventory(gen1),
            null,
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        older.Success.Should().BeFalse();
        older.Error.Should().Contain("without a watermark");
        File.ReadAllBytes(paths.SnapshotPath).Should().Equal(gen2Snapshot);
        File.ReadAllBytes(paths.PrimarySignaturePath).Should().Equal(gen2Signature);
        File.Exists(paths.WatermarkPath).Should().BeFalse();

        var conflict = OfficialAddonCache.Accept(
            _support.BaseRoot,
            "stable",
            gen2Conflict.WriteBytes(),
            _support.SignInventory(gen2Conflict),
            null,
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        conflict.Success.Should().BeFalse();
        conflict.Error.Should().Contain("without a watermark");
        File.ReadAllBytes(paths.SnapshotPath).Should().Equal(gen2Snapshot);
        File.ReadAllBytes(paths.PrimarySignaturePath).Should().Equal(gen2Signature);
        File.Exists(paths.WatermarkPath).Should().BeFalse();
    }

    [Fact]
    public async Task RefreshTimeoutAndMalformedRedirectReturnFailedResults()
    {
        var now = DateTimeOffset.UtcNow;
        var timeout = new OfficialAddonRefreshService(
            Path.Combine(_support.BaseRoot, "timeout-cache"),
            "stable",
            "https://example.invalid/official-addons/stable/inventory.v1.json",
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            http: new HttpClient(new DelegateHandler((_, _) =>
                Task.FromException<HttpResponseMessage>(
                    new TaskCanceledException("simulated timeout")))),
            clock: () => now);
        using (timeout)
        {
            var result = await timeout.RefreshAsync();
            result.Success.Should().BeFalse();
            result.Error.Should().Contain("could not be fetched");
            result.Error.Should().Contain("simulated timeout");
        }

        var redirect = new OfficialAddonRefreshService(
            Path.Combine(_support.BaseRoot, "redirect-cache"),
            "stable",
            "https://example.invalid/official-addons/stable/inventory.v1.json",
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            http: new HttpClient(new DelegateHandler((_, _) =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.TryAddWithoutValidation("Location", "http://[::1");
                return Task.FromResult(response);
            })),
            clock: () => now);
        using (redirect)
        {
            var result = await redirect.RefreshAsync();
            result.Success.Should().BeFalse();
            result.Error.Should().Contain("redirect Location");
        }
    }

    private sealed class DelegateHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
