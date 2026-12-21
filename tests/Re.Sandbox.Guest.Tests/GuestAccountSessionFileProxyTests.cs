using System.Text.Json;
using FluentAssertions;
using Re.Accounts;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestAccountSessionFileProxyTests
{
    private static Account NewAccount() => new()
    {
        Id = "acct-1",
        Provider = "fixture",
        Username = "Player",
    };

    private static AccountSessionFileRequest NewRequest() => new(
        "game-session",
        [new AccountSessionFileField("username", "username")]);

    [Fact]
    public async Task SelectedForCapability_CallsHostOperationAndMapsAccountOrNull()
    {
        var transport = new FakeHostTransport()
            .Reply(
                "account.session.selected",
                """{"id":"acct-1","provider":"fixture","username":"Player"}""");
        var broker = new GuestAccountSessionBroker(new GuestHostCaller(transport));

        var selected = await broker.GetSelectedForCapabilityAsync("game-session", "game");

        selected.Should().NotBeNull();
        selected!.Id.Should().Be("acct-1");
        selected.Provider.Should().Be("fixture");
        selected.Username.Should().Be("Player");

        var call = transport.Calls.Should().ContainSingle().Subject;
        call.Operation.Should().Be("account.session.selected");
        call.ResourceId.Should().BeNull();
        using (var arguments = JsonDocument.Parse(call.Arguments))
        {
            arguments.RootElement.GetProperty("capability").GetString().Should().Be("game-session");
            arguments.RootElement.GetProperty("preferredConsumerId").GetString().Should().Be("game");
        }

        var noneTransport = new FakeHostTransport()
            .Reply("account.session.selected", "null");
        var noneBroker = new GuestAccountSessionBroker(new GuestHostCaller(noneTransport));

        var none = await noneBroker.GetSelectedForCapabilityAsync("game-session");

        none.Should().BeNull();
        var noneCall = noneTransport.Calls.Should().ContainSingle().Subject;
        noneCall.Operation.Should().Be("account.session.selected");
        using var noneArguments = JsonDocument.Parse(noneCall.Arguments);
        noneArguments.RootElement.GetProperty("capability").GetString().Should().Be("game-session");
        noneArguments.RootElement.GetProperty("preferredConsumerId").ValueKind
            .Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task SelectedForCapability_RejectsInvalidHostReply()
    {
        var transport = new FakeHostTransport()
            .Reply("account.session.selected", "42");
        var broker = new GuestAccountSessionBroker(new GuestHostCaller(transport));

        var failure = await FluentActions.Awaiting(
                () => broker.GetSelectedForCapabilityAsync("game-session"))
            .Should().ThrowAsync<GuestHostCallException>();
        failure.Which.Operation.Should().Be("account.session.selected");
        failure.Which.ErrorCode.Should().Be("host.invalid-reply");
    }

    [Fact]
    public async Task SelectedForCapability_RejectsInvalidArgumentsBeforeHostCall()
    {
        var transport = new FakeHostTransport();
        var broker = new GuestAccountSessionBroker(new GuestHostCaller(transport));

        var capabilities = new[]
        {
            string.Empty,
            "   ",
            new string('c', 129),
            "bad\u0001capability",
        };
        foreach (var capability in capabilities)
        {
            await FluentActions.Awaiting(
                    () => broker.GetSelectedForCapabilityAsync(capability))
                .Should().ThrowAsync<ArgumentException>();
        }

        var consumers = new[]
        {
            string.Empty,
            "   ",
            new string('u', 257),
            "bad\u0001consumer",
        };
        foreach (var consumer in consumers)
        {
            await FluentActions.Awaiting(
                    () => broker.GetSelectedForCapabilityAsync("game-session", consumer))
                .Should().ThrowAsync<ArgumentException>();
        }

        transport.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ReserveMaterializeReleaseAndDelete_UseHostOperationsAndPayloads()
    {
        using var temp = new TempRoot();
        var reservationPath = Path.Combine(temp.Root, "reserved.json");
        var transport = new FakeHostTransport()
            .Reply(
                "account.session-file.reserve",
                JsonSerializer.Serialize(new { path = reservationPath }))
            .Reply(
                "account.session-file.materialize",
                JsonSerializer.Serialize(new { id = "lease-id", path = reservationPath }))
            .Reply("account.session-file.release", "null")
            .Reply("account.session-file.delete", "null");
        var projection = new GuestAccountSessionFileProjection(new GuestHostCaller(transport));
        var account = NewAccount();
        var request = NewRequest();

        var reservation = await projection.ReserveAsync(account, request);

        reservation.Path.Should().Be(reservationPath);

        var lease = await projection.MaterializeAsync(account, reservation);

        lease.Path.Should().Be(reservationPath);
        lease.Id.Should().Be("lease-id");
        lease.Disposed.Should().BeFalse();

        await projection.ReleaseAsync(reservation);
        await lease.DisposeAsync();
        lease.Disposed.Should().BeTrue();
        await lease.DisposeAsync();

        transport.Calls.Select(call => call.Operation).Should().Equal(
            "account.session-file.reserve",
            "account.session-file.materialize",
            "account.session-file.release",
            "account.session-file.delete");

        using var reserveArgs = JsonDocument.Parse(transport.Calls[0].Arguments);
        reserveArgs.RootElement.GetProperty("account").GetProperty("id").GetString()
            .Should().Be("acct-1");
        reserveArgs.RootElement.GetProperty("account").GetProperty("provider").GetString()
            .Should().Be("fixture");
        reserveArgs.RootElement.GetProperty("request").GetProperty("capability").GetString()
            .Should().Be("game-session");
        reserveArgs.RootElement.GetProperty("request").GetProperty("fields")[0]
            .GetProperty("materialName").GetString().Should().Be("username");
        reserveArgs.RootElement.GetProperty("request").GetProperty("fields")[0]
            .GetProperty("propertyName").GetString().Should().Be("username");

        using var materializeArgs = JsonDocument.Parse(transport.Calls[1].Arguments);
        materializeArgs.RootElement.GetProperty("account").GetProperty("id").GetString()
            .Should().Be("acct-1");
        materializeArgs.RootElement.GetProperty("reservation").GetProperty("path").GetString()
            .Should().Be(reservationPath);

        using var releaseArgs = JsonDocument.Parse(transport.Calls[2].Arguments);
        releaseArgs.RootElement.GetProperty("reservation").GetProperty("path").GetString()
            .Should().Be(reservationPath);

        using var deleteArgs = JsonDocument.Parse(transport.Calls[3].Arguments);
        deleteArgs.RootElement.GetProperty("id").GetString().Should().Be("lease-id");
        transport.Calls[3].ResourceId.Should().BeNull();
    }

    [Fact]
    public async Task LeaseDisposal_SwallowsHostFailureAndCallsDeleteOnce()
    {
        using var temp = new TempRoot();
        var reservationPath = Path.Combine(temp.Root, "reserved.json");
        var transport = new FakeHostTransport()
            .Reply(
                "account.session-file.materialize",
                JsonSerializer.Serialize(new { id = "lease-id", path = reservationPath }))
            .Fail("account.session-file.delete", "host.operation-failed", "delete failed");
        var projection = new GuestAccountSessionFileProjection(new GuestHostCaller(transport));

        var lease = await projection.MaterializeAsync(
            NewAccount(),
            new AccountSessionFileReservation(reservationPath));

        await FluentActions.Awaiting(() => lease.DisposeAsync().AsTask()).Should().NotThrowAsync();
        lease.Disposed.Should().BeTrue();
        await lease.DisposeAsync();

        transport.Calls.Where(call => call.Operation == "account.session-file.delete")
            .Should().ContainSingle();
    }

    [Fact]
    public async Task InvalidClientArguments_AreRejectedBeforeHostCall()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        var projection = new GuestAccountSessionFileProjection(new GuestHostCaller(transport));
        var account = NewAccount();

        await FluentActions.Awaiting(() => projection.ReserveAsync(null!, NewRequest()))
            .Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(
                () => projection.ReserveAsync(
                    account,
                    new AccountSessionFileRequest(
                        string.Empty,
                        [new AccountSessionFileField("username", "username")])))
            .Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(
                () => projection.ReserveAsync(
                    new Account { Id = string.Empty, Provider = "fixture", Username = "Player" },
                    NewRequest()))
            .Should().ThrowAsync<ArgumentException>();

        var invalidPaths = new[]
        {
            "relative/session.json",
            Path.Combine(temp.Root, "bad\u0001.json"),
            Path.Combine(temp.Root, new string('a', 4097)),
        };
        foreach (var path in invalidPaths)
        {
            var reservation = new AccountSessionFileReservation(path);
            await FluentActions.Awaiting(
                    () => projection.MaterializeAsync(account, reservation))
                .Should().ThrowAsync<ArgumentException>();
            await FluentActions.Awaiting(() => projection.ReleaseAsync(reservation))
                .Should().ThrowAsync<ArgumentException>();
        }

        await FluentActions.Awaiting(() => projection.MaterializeAsync(account, null!))
            .Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => projection.ReleaseAsync(null!))
            .Should().ThrowAsync<ArgumentNullException>();

        transport.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Reserve_RejectsInvalidHostPathReply()
    {
        using var temp = new TempRoot();
        var invalidPaths = new[]
        {
            "relative/session.json",
            Path.Combine(temp.Root, "bad\u0001.json"),
            Path.Combine(temp.Root, new string('a', 4097)),
        };
        foreach (var path in invalidPaths)
        {
            var transport = new FakeHostTransport()
                .Reply("account.session-file.reserve", JsonSerializer.Serialize(new { path }));
            var projection = new GuestAccountSessionFileProjection(new GuestHostCaller(transport));

            var failure = await FluentActions.Awaiting(
                    () => projection.ReserveAsync(NewAccount(), NewRequest()))
                .Should().ThrowAsync<GuestHostCallException>();
            failure.Which.Operation.Should().Be("account.session-file.reserve");
            failure.Which.ErrorCode.Should().Be("host.invalid-reply");
        }
    }

    [Fact]
    public async Task Materialize_RejectsInvalidHostReply()
    {
        using var temp = new TempRoot();
        var reservationPath = Path.Combine(temp.Root, "reserved.json");
        var reservation = new AccountSessionFileReservation(reservationPath);
        var replies = new[]
        {
            JsonSerializer.Serialize(new { id = string.Empty, path = reservationPath }),
            JsonSerializer.Serialize(new { id = new string('i', 129), path = reservationPath }),
            JsonSerializer.Serialize(new { id = "bad\u0001id", path = reservationPath }),
            JsonSerializer.Serialize(new { id = "lease-id", path = "relative/session.json" }),
            JsonSerializer.Serialize(
                new { id = "lease-id", path = Path.Combine(temp.Root, "bad\u0001.json") }),
            JsonSerializer.Serialize(
                new { id = "lease-id", path = Path.Combine(temp.Root, "other.json") }),
        };
        foreach (var reply in replies)
        {
            var transport = new FakeHostTransport()
                .Reply("account.session-file.materialize", reply);
            var projection = new GuestAccountSessionFileProjection(new GuestHostCaller(transport));

            var failure = await FluentActions.Awaiting(
                    () => projection.MaterializeAsync(NewAccount(), reservation))
                .Should().ThrowAsync<GuestHostCallException>();
            failure.Which.Operation.Should().Be("account.session-file.materialize");
            failure.Which.ErrorCode.Should().Be("host.invalid-reply");
        }
    }

    [Fact]
    public async Task Materialize_RejectsUnknownHostReplyMembers()
    {
        using var temp = new TempRoot();
        var reservationPath = Path.Combine(temp.Root, "reserved.json");
        var transport = new FakeHostTransport()
            .Reply(
                "account.session-file.materialize",
                JsonSerializer.Serialize(new
                {
                    id = "lease-id",
                    path = reservationPath,
                    extra = true,
                }));
        var projection = new GuestAccountSessionFileProjection(new GuestHostCaller(transport));

        var failure = await FluentActions.Awaiting(
                () => projection.MaterializeAsync(
                    NewAccount(),
                    new AccountSessionFileReservation(reservationPath)))
            .Should().ThrowAsync<GuestHostCallException>();
        failure.Which.ErrorCode.Should().Be("host.invalid-reply");
    }

    [Fact]
    public async Task RawSessionMaterialOperations_RemainRefusedInGuest()
    {
        var transport = new FakeHostTransport();
        var broker = new GuestAccountSessionBroker(new GuestHostCaller(transport));
        var account = NewAccount();

        await FluentActions.Awaiting(() => broker.AcquireAsync(account, "game-session"))
            .Should().ThrowAsync<NotSupportedException>();
        await FluentActions.Awaiting(
                () => broker.AcquireAsync(account, new[] { "game-session" }))
            .Should().ThrowAsync<NotSupportedException>();
        await FluentActions.Awaiting(() => broker.ReadAccessTokenAsync(null!))
            .Should().ThrowAsync<NotSupportedException>();
        await FluentActions.Awaiting(() => broker.AcquireMaterialAsync(account, "game-session"))
            .Should().ThrowAsync<NotSupportedException>();

        transport.Calls.Should().BeEmpty();
    }
}
