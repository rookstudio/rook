using System.Text.Json;

namespace Re.Sandbox.Guest;

/// <summary>Shared guest-side host-call client. Serializes bounded arguments, validates the strict
/// reply envelope and exposes typed value/optional helpers used by the service proxies.</summary>
internal sealed class GuestHostCaller(IGuestHostTransport transport)
{
    private readonly IGuestHostTransport _transport =
        transport ?? throw new ArgumentNullException(nameof(transport));

    public async ValueTask<JsonElement?> CallAsync(
        string operation,
        string? resourceId,
        object? arguments,
        CancellationToken ct)
    {
        if (!GuestHostReplyCodec.IsValidToken(operation, GuestHostReplyCodec.MaxTokenBytes))
            throw new GuestHostCallException(
                operation ?? string.Empty,
                "request.invalid",
                "The host operation token is empty, too long or contains control characters.");
        if (resourceId is not null
            && !GuestHostReplyCodec.IsValidToken(resourceId, GuestHostReplyCodec.MaxTokenBytes))
        {
            throw new GuestHostCallException(
                operation,
                "request.invalid",
                "The host resource id is empty, too long or contains control characters.");
        }

        var json = arguments is null
            ? "{}"
            : JsonSerializer.Serialize(arguments, GuestJson.Options);
        if (!GuestJson.TryGetUtf8ByteCount(json, out var bytes)
            || bytes > GuestHostReplyCodec.MaxRequestBytes)
        {
            throw new GuestHostCallException(
                operation,
                "request.too-large",
                $"Host call arguments exceed {GuestHostReplyCodec.MaxRequestBytes} bytes.");
        }

        var raw = await _transport.CallAsync(operation, resourceId, json, ct).ConfigureAwait(false);
        GuestHostCallReply reply;
        try
        {
            reply = GuestHostReplyCodec.Parse(raw);
        }
        catch (GuestHostProtocolException exception)
        {
            throw new GuestHostCallException(
                operation, "host.invalid-reply", exception.Message, exception);
        }

        if (!reply.Ok)
        {
            throw new GuestHostCallException(
                operation,
                reply.ErrorCode ?? "host.refused",
                reply.ErrorMessage ?? "The host refused the operation.");
        }

        return reply.Value;
    }

    public async ValueTask<T> CallValueAsync<T>(
        string operation,
        string? resourceId,
        object? arguments,
        CancellationToken ct)
    {
        var value = await CallAsync(operation, resourceId, arguments, ct).ConfigureAwait(false);
        if (value is null)
        {
            throw new GuestHostCallException(
                operation, "host.invalid-reply", "The host returned no value.");
        }

        try
        {
            var result = JsonSerializer.Deserialize<T>(value.Value, GuestJson.Options);
            if (result is null)
            {
                throw new GuestHostCallException(
                    operation, "host.invalid-reply", "The host returned a null value.");
            }

            return result;
        }
        catch (JsonException exception)
        {
            throw new GuestHostCallException(
                operation,
                "host.invalid-reply",
                $"The host value is not a valid {typeof(T).Name}.",
                exception);
        }
    }

    public async ValueTask<T> CallStrictValueAsync<T>(
        string operation,
        string? resourceId,
        object? arguments,
        CancellationToken ct)
    {
        var value = await CallAsync(operation, resourceId, arguments, ct).ConfigureAwait(false);
        if (value is null)
        {
            throw new GuestHostCallException(
                operation, "host.invalid-reply", "The host returned no value.");
        }

        try
        {
            var result = JsonSerializer.Deserialize<T>(value.Value, GuestJson.StrictOptions);
            if (result is null)
            {
                throw new GuestHostCallException(
                    operation, "host.invalid-reply", "The host returned a null value.");
            }

            return result;
        }
        catch (JsonException exception)
        {
            throw new GuestHostCallException(
                operation,
                "host.invalid-reply",
                $"The host value is not a valid {typeof(T).Name}.",
                exception);
        }
    }

    public async ValueTask<T?> CallOptionalValueAsync<T>(
        string operation,
        string? resourceId,
        object? arguments,
        CancellationToken ct)
        where T : class
    {
        var value = await CallAsync(operation, resourceId, arguments, ct).ConfigureAwait(false);
        if (value is null)
            return null;
        try
        {
            return JsonSerializer.Deserialize<T>(value.Value, GuestJson.Options);
        }
        catch (JsonException exception)
        {
            throw new GuestHostCallException(
                operation,
                "host.invalid-reply",
                $"The host value is not a valid {typeof(T).Name}.",
                exception);
        }
    }

    public async ValueTask<string?> CallOptionalStringAsync(
        string operation,
        string? resourceId,
        object? arguments,
        CancellationToken ct)
    {
        var value = await CallAsync(operation, resourceId, arguments, ct).ConfigureAwait(false);
        if (value is null)
            return null;
        if (value.Value.ValueKind != JsonValueKind.String)
        {
            throw new GuestHostCallException(
                operation, "host.invalid-reply", "The host value is not a string.");
        }

        return value.Value.GetString();
    }

    public async ValueTask<int?> CallOptionalIntAsync(
        string operation,
        string? resourceId,
        object? arguments,
        CancellationToken ct)
    {
        var value = await CallAsync(operation, resourceId, arguments, ct).ConfigureAwait(false);
        if (value is null)
            return null;
        if (value.Value.ValueKind != JsonValueKind.Number || !value.Value.TryGetInt32(out var result))
        {
            throw new GuestHostCallException(
                operation, "host.invalid-reply", "The host value is not an integer.");
        }

        return result;
    }

    public async ValueTask CallDiscardAsync(
        string operation,
        string? resourceId,
        object? arguments,
        CancellationToken ct) =>
        _ = await CallAsync(operation, resourceId, arguments, ct).ConfigureAwait(false);

    /// <summary>Runs an async host call to completion on the thread pool. Used only by synchronous
    /// contracts (<c>IProcessQuery</c>, parts of <c>IAccountSessionBroker</c>) where no async
    /// alternative exists; running on the pool keeps a captured synchronization context from
    /// deadlocking the caller.</summary>
    public T CallValueSync<T>(
        string operation,
        string? resourceId,
        object? arguments) =>
        Task.Run(async () =>
            await CallValueAsync<T>(
                operation, resourceId, arguments, CancellationToken.None).ConfigureAwait(false))
            .GetAwaiter()
            .GetResult();
}
