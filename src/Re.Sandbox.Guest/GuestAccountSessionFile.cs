using System.Text.Json.Serialization;
using Re.Accounts;

namespace Re.Sandbox.Guest;

/// <summary>Strict reply shape for the <c>account.session-file.materialize</c> host operation.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestAccountSessionFileMaterialization(string Id, string Path);

/// <summary>Host-proxied session file projection: <c>account.session-file.reserve</c>,
/// <c>account.session-file.materialize</c>, <c>account.session-file.release</c> and
/// <c>account.session-file.delete</c>. The host owns every path and file; the guest receives only
/// the reservation path, the lease id and the materialized path, and deletion stays host-side.</summary>
internal sealed class GuestAccountSessionFileProjection(GuestHostCaller caller)
    : IAccountSessionFileProjection
{
    private const int MaxPathLength = 4096;
    private const int MaxIdLength = 128;

    public async Task<AccountSessionFileReservation> ReserveAsync(
        Account account,
        AccountSessionFileRequest request,
        CancellationToken ct = default)
    {
        ValidateAccount(account);
        AccountSessionFileFormat.ValidateRequest(request);
        ct.ThrowIfCancellationRequested();

        var reservation = await caller.CallStrictValueAsync<AccountSessionFileReservation>(
            "account.session-file.reserve",
            null,
            new { account, request },
            ct).ConfigureAwait(false);
        ValidateHostPath(reservation.Path, "account.session-file.reserve");
        return reservation;
    }

    public async Task<AccountSessionFileLease> MaterializeAsync(
        Account account,
        AccountSessionFileReservation reservation,
        CancellationToken ct = default)
    {
        ValidateAccount(account);
        ArgumentNullException.ThrowIfNull(reservation);
        ValidateInputPath(reservation.Path, nameof(reservation));
        ct.ThrowIfCancellationRequested();

        const string operation = "account.session-file.materialize";
        var materialized = await caller.CallStrictValueAsync<GuestAccountSessionFileMaterialization>(
            operation,
            null,
            new { account, reservation },
            ct).ConfigureAwait(false);
        ValidateHostPath(materialized.Path, operation);
        if (!IsSamePath(materialized.Path, reservation.Path))
        {
            throw new GuestHostCallException(
                operation,
                "host.invalid-reply",
                "The host returned a session file path different from the reserved path.");
        }
        if (string.IsNullOrWhiteSpace(materialized.Id)
            || materialized.Id.Length > MaxIdLength
            || GuestJson.HasControl(materialized.Id))
        {
            throw new GuestHostCallException(
                operation,
                "host.invalid-reply",
                "The host returned an invalid session file lease id.");
        }

        var id = materialized.Id;
        return AccountSessionFileLease.Remote(
            materialized.Path,
            id,
            () => DeleteAsync(id));
    }

    public async Task ReleaseAsync(
        AccountSessionFileReservation reservation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        ValidateInputPath(reservation.Path, nameof(reservation));
        ct.ThrowIfCancellationRequested();

        await caller.CallDiscardAsync(
            "account.session-file.release",
            null,
            new { reservation },
            ct).ConfigureAwait(false);
    }

    private async ValueTask DeleteAsync(string id)
    {
        try
        {
            await caller.CallDiscardAsync(
                "account.session-file.delete",
                null,
                new { id },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (GuestHostCallException)
        {
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static void ValidateAccount(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentException.ThrowIfNullOrWhiteSpace(account.Id);
    }

    private static void ValidateInputPath(string path, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(path)
            || path.Length > MaxPathLength
            || GuestJson.HasControl(path)
            || !Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException(
                "A session file path must be absolute, bounded and contain no control characters.",
                parameterName);
        }
    }

    private static void ValidateHostPath(string? path, string operation)
    {
        if (string.IsNullOrWhiteSpace(path)
            || path.Length > MaxPathLength
            || GuestJson.HasControl(path)
            || !Path.IsPathFullyQualified(path))
        {
            throw new GuestHostCallException(
                operation,
                "host.invalid-reply",
                "The host returned an invalid session file path.");
        }
    }

    private static bool IsSamePath(string left, string right)
    {
        var leftFull = Path.GetFullPath(left);
        var rightFull = Path.GetFullPath(right);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(leftFull, rightFull, comparison);
    }
}
