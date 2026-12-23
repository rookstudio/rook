using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Client;

/// <summary>Typed error construction for the client. Every refusal is a sealed
/// <see cref="ApiException"/> carrying a stable code from <see cref="DaemonErrorCodes"/> or a
/// domain <c>ApiErrorCodes</c> identity; no client exception subclass exists.</summary>
internal static class DaemonErrors
{
    internal static ApiException From(ApiError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new ApiException(ApiRedaction.Redact(error));
    }

    internal static ApiException Unavailable(
        string message,
        IReadOnlyDictionary<string, string>? details = null) =>
        From(new ApiError(DaemonErrorCodes.Unavailable, message, details));

    internal static ApiException Unauthorized(
        string message,
        IReadOnlyDictionary<string, string>? details = null) =>
        From(new ApiError(DaemonErrorCodes.Unauthorized, message, details));

    internal static ApiException ConnectionClosed(
        string message,
        IReadOnlyDictionary<string, string>? details = null) =>
        From(new ApiError(DaemonErrorCodes.ConnectionClosed, message, details));

    internal static ApiException ProtocolMismatch(
        string message,
        IReadOnlyDictionary<string, string>? details = null) =>
        From(new ApiError(DaemonErrorCodes.ProtocolMismatch, message, details));

    internal static ApiException Overloaded(
        string message,
        IReadOnlyDictionary<string, string>? details = null) =>
        From(new ApiError(DaemonErrorCodes.Overloaded, message, details));

    internal static ApiException Cancelled(
        string message,
        IReadOnlyDictionary<string, string>? details = null) =>
        From(new ApiError(DaemonErrorCodes.Cancelled, message, details));

    internal static ApiException RestartRequired(
        string message,
        IReadOnlyDictionary<string, string>? details = null) =>
        From(new ApiError(DaemonErrorCodes.RestartRequired, message, details));

    internal static ApiException CapabilityUnsupported(
        string message,
        IReadOnlyDictionary<string, string>? details = null) =>
        From(new ApiError(DaemonErrorCodes.CapabilityUnsupported, message, details));

    internal static ApiException ReloadRequired(
        string message,
        IReadOnlyDictionary<string, string>? details = null) =>
        From(new ApiError(DaemonErrorCodes.ReloadRequired, message, details));
}
