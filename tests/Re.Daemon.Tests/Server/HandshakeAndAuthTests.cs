using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Client;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Server;

public sealed class HandshakeAndAuthTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static ConsentGrant WriteGrant => new(Granted: [EffectKind.Write]);

    [Fact]
    public async Task Handshake_rejects_bad_missing_and_short_tokens_without_leaking_them()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var token = RawDaemonClient.ReadToken(fixture.EndpointPaths);
        var wrong = new string('b', 64);
        wrong.Should().NotBe(token);

        await using (var bad = await RawDaemonClient.ConnectAsync(
                         fixture.EndpointPaths,
                         RawDaemonClient.DefaultHello(wrong)).WaitAsync(Timeout))
        {
            bad.Hello.Should().BeNull();
            bad.HelloError.Should().NotBeNull();
            bad.HelloError!.Code.Should().Be(DaemonErrorCodes.Unauthorized);
            bad.HelloError.Details.Should().BeNull();
            bad.HelloError.Message.Should().NotContain(token);
            bad.HelloError.Message.Should().NotContain(wrong);
        }

        foreach (var badToken in new[] { string.Empty, "short", new string('g', 64) })
        {
            await using var bad = await RawDaemonClient.ConnectAsync(
                fixture.EndpointPaths,
                RawDaemonClient.DefaultHello(badToken)).WaitAsync(Timeout);
            bad.Hello.Should().BeNull();
            bad.HelloError.Should().NotBeNull();
            bad.HelloError!.Code.Should().Be(DaemonErrorCodes.Unauthorized);
            bad.HelloError.Details.Should().BeNull();
        }

        await using var good = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths)
            .WaitAsync(Timeout);
        good.Hello.Should().NotBeNull();
        good.HelloError.Should().BeNull();
        good.Hello!.WireVersion.Should().Be(DaemonWire.WireVersion);
        good.Hello.ApiMajor.Should().Be(ApplicationApiVersion.Major);
        good.Hello.ApiMinor.Should().Be(ApplicationApiVersion.Minor);
        good.Hello.NegotiatedApiMinor.Should().Be(ApplicationApiVersion.Minor);
        good.Hello.ModuleContractVersion.Should().Be(
            ModuleContract.Version.ToString(CultureInfo.InvariantCulture));
        good.Hello.Capabilities.Should().Be(DaemonProcess.Capabilities);
        good.Hello.MaxEventHistory.Should().Be(DaemonLimits.MaxEventHistory);
        good.Hello.MaxRetainedOperations.Should().Be(DaemonLimits.MaxRetainedOperations);
        good.Hello.MaxInFlightCalls.Should().Be(DaemonLimits.MaxConcurrentCallsPerConnection);
        good.Hello.MaxStreamsPerConnection.Should().Be(DaemonLimits.MaxStreamsPerConnection);
        good.Hello.MaxFrameBytes.Should().Be(DaemonLimits.MaxFrameBytes);
    }

    [Fact]
    public async Task Handshake_rejects_a_legacy_raw_token_without_client_proof()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var token = RawDaemonClient.ReadToken(fixture.EndpointPaths);
        var legacy = new HelloRequest(
            token,
            DaemonWire.WireVersion,
            ApplicationApiVersion.Major,
            ApplicationApiVersion.Minor,
            "legacy-client",
            "1.0.0",
            ModuleContract.Version.ToString(CultureInfo.InvariantCulture));

        await using var raw = await RawDaemonClient.ConnectAsync(
                fixture.EndpointPaths, legacy)
            .WaitAsync(Timeout);

        raw.Hello.Should().BeNull();
        raw.HelloError.Should().NotBeNull();
        raw.HelloError!.Code.Should().Be(DaemonErrorCodes.Unauthorized);
        raw.HelloError.Details.Should().BeNull();
    }

    [Fact]
    public async Task Handshake_version_module_and_capability_mismatches_return_typed_errors()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var token = RawDaemonClient.ReadToken(fixture.EndpointPaths);
        var contract = ModuleContract.Version.ToString(CultureInfo.InvariantCulture);

        async Task<ApiError> RefuseAsync(HelloRequest request)
        {
            await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths, request)
                .WaitAsync(Timeout);
            raw.Hello.Should().BeNull();
            raw.HelloError.Should().NotBeNull();
            return raw.HelloError!;
        }

        var wire = await RefuseAsync(RawDaemonClient.DefaultHello(token, wireVersion: 2));
        wire.Code.Should().Be(DaemonErrorCodes.ProtocolMismatch);
        wire.Details!["expected"].Should().Be("1");
        wire.Details!["actual"].Should().Be("2");

        var invalidMajor = ApplicationApiVersion.Major + 1;
        var api = await RefuseAsync(RawDaemonClient.DefaultHello(token, apiMajor: invalidMajor));
        api.Code.Should().Be(DaemonErrorCodes.ApiIncompatible);
        api.Details!["expected"].Should().Be(
            ApplicationApiVersion.Major.ToString(CultureInfo.InvariantCulture));
        api.Details!["actual"].Should().Be(
            invalidMajor.ToString(CultureInfo.InvariantCulture));

        var module = await RefuseAsync(
            RawDaemonClient.DefaultHello(token, moduleContractVersion: "3"));
        module.Code.Should().Be(DaemonErrorCodes.ModuleContractMismatch);
        module.Details!["expected"].Should().Be(contract);
        module.Details!["actual"].Should().Be("3");

        await using var diagnosticsRequired = await RawDaemonClient.ConnectAsync(
                fixture.EndpointPaths,
                RawDaemonClient.DefaultHello(
                    token, required: DaemonCapabilities.Diagnostics))
            .WaitAsync(Timeout);
        diagnosticsRequired.Hello.Should().NotBeNull();
        diagnosticsRequired.HelloError.Should().BeNull();

        var capability = await RefuseAsync(
            RawDaemonClient.DefaultHello(token, required: (DaemonCapabilities)(1u << 31)));
        capability.Code.Should().Be(DaemonErrorCodes.CapabilityUnsupported);
        capability.Details!["unsupported"].Should().NotBeNullOrWhiteSpace();
        capability.Details!["required"].Should().NotBeNullOrWhiteSpace();

        var negative = await RefuseAsync(RawDaemonClient.DefaultHello(token, apiMinor: -1));
        negative.Code.Should().Be(DaemonErrorCodes.ProtocolMismatch);

        // Token validation runs before version disclosure so an unauthenticated caller cannot
        // distinguish version skew.
        var unauthorized = await RefuseAsync(
            RawDaemonClient.DefaultHello(new string('c', 64), wireVersion: 9, apiMajor: 9));
        unauthorized.Code.Should().Be(DaemonErrorCodes.Unauthorized);
        unauthorized.Details.Should().BeNull();
    }

    [Fact]
    public async Task Handshake_minor_negotiates_down_and_catalog_expectations_never_refuse()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var token = RawDaemonClient.ReadToken(fixture.EndpointPaths);

        var clientMinor = ApplicationApiVersion.Minor - 1;
        var ahead = RawDaemonClient.DefaultHello(token, apiMinor: clientMinor);
        await using (var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths, ahead)
                         .WaitAsync(Timeout))
        {
            raw.HelloError.Should().BeNull();
            raw.Hello.Should().NotBeNull();
            raw.Hello!.NegotiatedApiMinor.Should().Be(clientMinor);
            raw.Hello.ApiMinor.Should().Be(ApplicationApiVersion.Minor);
        }

        await using var statusClient = fixture.CreateClient();
        var status = await statusClient.GetStatusAsync().WaitAsync(Timeout);
        var snapshot = status.Snapshot!;

        var expectation = RawDaemonClient.DefaultHello(token) with
        {
            ExpectedCatalogGeneration = "different-generation",
            ExpectedCatalogDigest = "different-digest",
            ExpectedTrustMode = "pinned",
            ResumeDaemonEpoch = "old-epoch",
        };
        await using var mismatch = await RawDaemonClient.ConnectAsync(
            fixture.EndpointPaths, expectation).WaitAsync(Timeout);
        mismatch.HelloError.Should().BeNull();
        mismatch.Hello.Should().NotBeNull();
        mismatch.Hello!.CatalogGeneration.Should().Be(snapshot.CatalogGeneration);
        mismatch.Hello.CatalogDigest.Should().Be(snapshot.CatalogDigest);
        mismatch.Hello.TrustMode.Should().Be(snapshot.TrustMode);
        mismatch.Hello.DaemonEpoch.Should().Be(snapshot.DaemonEpoch);
    }

    [Fact]
    public async Task Handshake_rejects_non_hello_first_frames_header_skew_oversize_and_timeout()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();

        // A valid Call frame as the first frame is refused and the connection closes.
        await using (var raw = await RawDaemonClient.ConnectSilentAsync(fixture.EndpointPaths))
        {
            await raw.WriteFrameAsync(DaemonFrameKind.Call, 1, new GetSettingsCall());
            var header = await raw.ReadHeaderAsync().WaitAsync(Timeout);
            header.Should().NotBeNull();
            header!.Value.Kind.Should().Be(DaemonFrameKind.Error);
            header.Value.CorrelationId.Should().Be(0);
            var error = await raw.ReadErrorAsync(header.Value);
            error.Code.Should().Be(DaemonErrorCodes.ProtocolMismatch);
            await AssertClosedAsync(raw);
        }

        // A header with an unsupported wire version in the binary header is refused and closed.
        await using (var raw = await RawDaemonClient.ConnectSilentAsync(fixture.EndpointPaths))
        {
            var headerBytes = new byte[DaemonFrameHeader.Size];
            "RKD1"u8.CopyTo(headerBytes);
            headerBytes[4] = 2;
            headerBytes[5] = (byte)DaemonFrameKind.Hello;
            BinaryPrimitives.WriteUInt32LittleEndian(headerBytes.AsSpan(8, 4), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(headerBytes.AsSpan(12, 4), 2);
            await raw.WriteRawAsync([.. headerBytes, (byte)'{', (byte)'}']);
            var header = await raw.ReadHeaderAsync().WaitAsync(Timeout);
            header.Should().NotBeNull();
            header!.Value.Kind.Should().Be(DaemonFrameKind.Error);
            var error = await raw.ReadErrorAsync(header.Value);
            error.Code.Should().Be(DaemonErrorCodes.ProtocolMismatch);
            error.Details!["expected"].Should().Be("1");
            error.Details!["actual"].Should().Be("2");
            await AssertClosedAsync(raw);
        }

        // A Hello header above the 64 KiB control budget is rejected before any body allocation.
        await using (var raw = await RawDaemonClient.ConnectSilentAsync(fixture.EndpointPaths))
        {
            var headerBytes = new byte[DaemonFrameHeader.Size];
            "RKD1"u8.CopyTo(headerBytes);
            headerBytes[4] = (byte)DaemonWire.WireVersion;
            headerBytes[5] = (byte)DaemonFrameKind.Hello;
            BinaryPrimitives.WriteUInt32LittleEndian(headerBytes.AsSpan(8, 4), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(
                headerBytes.AsSpan(12, 4), (uint)(DaemonLimits.MaxControlFrameBytes + 1));
            await raw.WriteRawAsync(headerBytes);
            var header = await raw.ReadHeaderAsync().WaitAsync(Timeout);
            header.Should().NotBeNull();
            header!.Value.Kind.Should().Be(DaemonFrameKind.Error);
            var error = await raw.ReadErrorAsync(header.Value);
            error.Code.Should().Be(DaemonErrorCodes.FrameTooLarge);
            await AssertClosedAsync(raw);
        }
    }

    [Fact]
    public async Task Handshake_timeout_closes_an_abandoned_connection_and_releases_its_slot()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync(options: new DaemonProcessOptions
        {
            HandshakeTimeout = TimeSpan.FromMilliseconds(200),
            ShutdownGrace = TimeSpan.FromSeconds(1),
            SignalGrace = TimeSpan.FromSeconds(1),
            SessionCloseWait = TimeSpan.FromMilliseconds(250),
            ReplyFlushTimeout = TimeSpan.FromSeconds(1),
        });
        await using (var silent = await RawDaemonClient.ConnectSilentAsync(
                         fixture.EndpointPaths, CancellationToken.None))
        {
            using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            DaemonFrameHeader? header = null;
            try
            {
                header = await silent.ReadHeaderAsync(readCts.Token);
            }
            catch (Exception exception) when (
                exception is IOException or SocketException)
            {
            }
            header.Should().BeNull();
        }
        await WaitUntilAsync(() => fixture.Server!.ActiveConnections == 0, Timeout);
    }

    [Fact]
    public async Task Client_expected_catalog_mismatch_requires_resync_before_mutations()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient(options => options with
        {
            ExpectedCatalogGeneration = "stale-generation",
            ExpectedCatalogDigest = "stale-digest",
            ExpectedTrustMode = "pinned",
        });

        var settings = await client.GetSettingsAsync().WaitAsync(Timeout);
        settings.CatalogGeneration.Should().NotBe("stale-generation");
        client.RequiresResync.Should().BeTrue();

        var refused = await ClientTestData.CaptureApiExceptionAsync(
            () => client.SetSettingAsync(ProductSettingKeys.UpdateChannel, "beta", WriteGrant)
                .WaitAsync(Timeout));
        refused.Error.Code.Should().Be(DaemonErrorCodes.ReloadRequired);
        refused.Error.Details.Should().ContainKey("actualCatalogGeneration");
        refused.Error.Details!["expectedCatalogGeneration"].Should().Be("stale-generation");

        var status = await client.GetStatusAsync().WaitAsync(Timeout);
        var snapshot = status.Snapshot!;
        var cursor = new StateCursor(
            snapshot.StateRevision, snapshot.CatalogGeneration, snapshot.DaemonEpoch);
        using var watchCts = new CancellationTokenSource();
        var enumerator = client.WatchStateAsync(cursor, ct: watchCts.Token)
            .GetAsyncEnumerator(watchCts.Token);
        try
        {
            var next = enumerator.MoveNextAsync().AsTask();
            await WaitUntilAsync(() => !client.RequiresResync, Timeout);
            watchCts.Cancel();
            try
            {
                await next.WaitAsync(Timeout);
            }
            catch (OperationCanceledException)
            {
            }
        }
        finally
        {
            await enumerator.DisposeAsync();
        }
        client.RequiresResync.Should().BeFalse();
        var updated = await client.SetSettingAsync(
                ProductSettingKeys.UpdateChannel, "beta", WriteGrant)
            .WaitAsync(Timeout);
        updated.Value.Should().Be("beta");
    }

    [Fact]
    public void Peer_identity_requires_matching_user_ids()
    {
        DaemonPeerIdentity.IsSameUser(1000, 1000).Should().BeTrue();
        DaemonPeerIdentity.IsSameUser(1000, 1001).Should().BeFalse();
        DaemonPeerIdentity.IsSameUser(0, 0).Should().BeTrue();
        DaemonPeerIdentity.IsSameUser(uint.MaxValue, 1000).Should().BeFalse();
    }

    [Fact]
    public void Peer_identity_never_rejects_a_same_user_unix_socket_pair()
    {
        if (OperatingSystem.IsWindows())
            return;
        var path = Path.Combine(
            Path.GetTempPath(), "rook-daemon-peer-" + Guid.NewGuid().ToString("N"));
        using var listener = new Socket(
            AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen(1);
            using var client = new Socket(
                AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            client.Connect(new UnixDomainSocketEndPoint(path));
            using var accepted = listener.Accept();
            var result = DaemonPeerIdentity.Verify(accepted);
            result.Should().BeOneOf(PeerIdentityResult.Allowed, PeerIdentityResult.Unavailable);
            result.Should().NotBe(PeerIdentityResult.Rejected);
        }
        finally
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static async Task AssertClosedAsync(RawDaemonClient raw)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var header = await raw.ReadHeaderAsync(cts.Token);
            header.Should().BeNull();
        }
        catch (Exception exception) when (
            exception is IOException
                or SocketException
                or ObjectDisposedException
                or EndOfStreamException)
        {
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The condition was not reached in time.");
            await Task.Delay(10);
        }
    }
}
