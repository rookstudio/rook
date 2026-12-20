namespace Re.Host.Sandbox;

/// <summary>Closed set of frame kinds exchanged over one invocation channel.</summary>
internal enum SandboxFrameKind
{
    Hello,
    Ready,
    Invoke,
    Request,
    Response,
    Cancel,
    Result,
    Failure,
    Cancelled,
}

internal static class SandboxFrameKinds
{
    internal static bool TryParse(string? value, out SandboxFrameKind kind)
    {
        switch (value)
        {
            case "hello": kind = SandboxFrameKind.Hello; return true;
            case "ready": kind = SandboxFrameKind.Ready; return true;
            case "invoke": kind = SandboxFrameKind.Invoke; return true;
            case "request": kind = SandboxFrameKind.Request; return true;
            case "response": kind = SandboxFrameKind.Response; return true;
            case "cancel": kind = SandboxFrameKind.Cancel; return true;
            case "result": kind = SandboxFrameKind.Result; return true;
            case "failure": kind = SandboxFrameKind.Failure; return true;
            case "cancelled": kind = SandboxFrameKind.Cancelled; return true;
            default: kind = default; return false;
        }
    }

    internal static string ToWire(SandboxFrameKind kind) => kind switch
    {
        SandboxFrameKind.Hello => "hello",
        SandboxFrameKind.Ready => "ready",
        SandboxFrameKind.Invoke => "invoke",
        SandboxFrameKind.Request => "request",
        SandboxFrameKind.Response => "response",
        SandboxFrameKind.Cancel => "cancel",
        SandboxFrameKind.Result => "result",
        SandboxFrameKind.Failure => "failure",
        SandboxFrameKind.Cancelled => "cancelled",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unknown frame kind"),
    };

    internal static bool IsTerminal(SandboxFrameKind kind) =>
        kind is SandboxFrameKind.Result or SandboxFrameKind.Failure or SandboxFrameKind.Cancelled;

    internal static bool IsHostToGuest(SandboxFrameKind kind) =>
        kind is SandboxFrameKind.Hello or SandboxFrameKind.Invoke
            or SandboxFrameKind.Response or SandboxFrameKind.Cancel;

    internal static bool IsGuestToHost(SandboxFrameKind kind) =>
        kind is SandboxFrameKind.Ready or SandboxFrameKind.Request
            or SandboxFrameKind.Result or SandboxFrameKind.Failure or SandboxFrameKind.Cancelled;
}

/// <summary>Marker base for the closed, typed frame payloads.</summary>
internal abstract record SandboxFramePayload;

internal sealed record SandboxHelloPayload(
    string ProfileId,
    int ProfileVersion,
    string DescriptorDigest,
    string SessionId) : SandboxFramePayload;

internal sealed record SandboxReadyPayload(
    string ProfileId,
    int ProfileVersion,
    string DescriptorDigest,
    string SessionId) : SandboxFramePayload;

internal sealed record SandboxInvokePayload(string Operation) : SandboxFramePayload;

internal sealed record SandboxRequestPayload(
    string Operation,
    string? ResourceId,
    string Arguments) : SandboxFramePayload;

internal sealed record SandboxResponsePayload(string Value) : SandboxFramePayload;

internal sealed record SandboxCancelPayload(string Code) : SandboxFramePayload;

internal sealed record SandboxResultPayload(string Value) : SandboxFramePayload;

internal sealed record SandboxFailurePayload(string Code, string Message) : SandboxFramePayload;

internal sealed record SandboxCancelledPayload(string Code) : SandboxFramePayload;

/// <summary>One decoded frame: version, kind, per-direction sequence, bound invocation, optional
/// call id and a closed payload.</summary>
internal sealed record SandboxFrame(
    int Version,
    SandboxFrameKind Kind,
    long Sequence,
    string InvocationId,
    long? CallId,
    SandboxFramePayload Payload);

/// <summary>Convenience builders that stamp the protocol version and keep payload/kind pairs
/// closed at construction sites.</summary>
internal static class SandboxFrames
{
    internal static SandboxFrame Hello(SandboxHandshake handshake, long sequence = 1) =>
        new(
            SandboxProtocol.Version,
            SandboxFrameKind.Hello,
            sequence,
            handshake.InvocationId,
            null,
            new SandboxHelloPayload(
                handshake.ProfileId,
                handshake.ProfileVersion,
                handshake.DescriptorDigest,
                handshake.SessionId));

    internal static SandboxFrame Ready(SandboxHandshake handshake, long sequence = 1) =>
        new(
            SandboxProtocol.Version,
            SandboxFrameKind.Ready,
            sequence,
            handshake.InvocationId,
            null,
            new SandboxReadyPayload(
                handshake.ProfileId,
                handshake.ProfileVersion,
                handshake.DescriptorDigest,
                handshake.SessionId));

    internal static SandboxFrame Invoke(
        string invocationId,
        long callId,
        string operation,
        long sequence) =>
        new(
            SandboxProtocol.Version,
            SandboxFrameKind.Invoke,
            sequence,
            invocationId,
            callId,
            new SandboxInvokePayload(operation));

    internal static SandboxFrame Request(
        string invocationId,
        long callId,
        string operation,
        string? resourceId,
        string arguments,
        long sequence) =>
        new(
            SandboxProtocol.Version,
            SandboxFrameKind.Request,
            sequence,
            invocationId,
            callId,
            new SandboxRequestPayload(operation, resourceId, arguments));

    internal static SandboxFrame Response(
        string invocationId,
        long callId,
        string value,
        long sequence) =>
        new(
            SandboxProtocol.Version,
            SandboxFrameKind.Response,
            sequence,
            invocationId,
            callId,
            new SandboxResponsePayload(value));

    internal static SandboxFrame Cancel(
        string invocationId,
        long callId,
        string code,
        long sequence) =>
        new(
            SandboxProtocol.Version,
            SandboxFrameKind.Cancel,
            sequence,
            invocationId,
            callId,
            new SandboxCancelPayload(code));

    internal static SandboxFrame Result(
        string invocationId,
        long callId,
        string value,
        long sequence) =>
        new(
            SandboxProtocol.Version,
            SandboxFrameKind.Result,
            sequence,
            invocationId,
            callId,
            new SandboxResultPayload(value));

    internal static SandboxFrame Failure(
        string invocationId,
        long callId,
        string code,
        string message,
        long sequence) =>
        new(
            SandboxProtocol.Version,
            SandboxFrameKind.Failure,
            sequence,
            invocationId,
            callId,
            new SandboxFailurePayload(code, message));

    internal static SandboxFrame Cancelled(
        string invocationId,
        long callId,
        string code,
        long sequence) =>
        new(
            SandboxProtocol.Version,
            SandboxFrameKind.Cancelled,
            sequence,
            invocationId,
            callId,
            new SandboxCancelledPayload(code));
}

/// <summary>Validates version, bounded fields, call-id shape and closed payload membership for a
/// frame. Shared by reader, writer and stateful receiver so all three refuse identically.</summary>
internal static class SandboxFrameRules
{
    internal static SandboxChannelError? Validate(SandboxFrame? frame, SandboxChannelLimits limits)
    {
        var limitError = limits.Validate();
        if (limitError is not null)
            return limitError;
        if (frame is null)
            return new(SandboxChannelErrorReason.InvalidFrame, "frame is null");
        if (frame.Version != SandboxProtocol.Version)
            return new(SandboxChannelErrorReason.InvalidFrame, "protocol version is unsupported");
        if (frame.Sequence < 1)
            return new(SandboxChannelErrorReason.InvalidFrame, "sequence must be positive");

        var invocationError = ValidateField(frame.InvocationId, "invocation id", limits.MaxFieldBytes);
        if (invocationError is not null)
            return invocationError;

        if (frame.Kind is SandboxFrameKind.Hello or SandboxFrameKind.Ready)
        {
            if (frame.CallId is not null)
                return new(SandboxChannelErrorReason.InvalidFrame, "session frame must not carry a call id");
        }
        else if (frame.CallId is not > 0)
        {
            return new(SandboxChannelErrorReason.InvalidFrame, "call id must be positive");
        }

        return ValidatePayload(frame.Kind, frame.Payload, limits);
    }

    internal static SandboxChannelError? ValidateField(string? value, string name, int maxBytes)
    {
        if (string.IsNullOrEmpty(value) || !SandboxFieldValidation.HasFieldCharacters(value))
            return new(SandboxChannelErrorReason.InvalidFrame, $"{name} is invalid");
        if (!SandboxFieldValidation.TryGetByteCount(value, out var byteCount))
            return new(SandboxChannelErrorReason.InvalidFrame, $"{name} is not valid Unicode");
        if (byteCount > maxBytes)
            return new(SandboxChannelErrorReason.FieldTooLarge, $"{name} exceeds the field limit");
        return null;
    }

    internal static SandboxChannelError? ValidateDigest(string? value, string name, int maxBytes)
    {
        var fieldError = ValidateField(value, name, maxBytes);
        if (fieldError is not null)
            return fieldError;
        if (!SandboxFieldValidation.IsDigest(value))
            return new(SandboxChannelErrorReason.InvalidFrame, $"{name} is not a lowercase SHA-256 digest");
        return null;
    }

    internal static SandboxChannelError? ValidateBoundedString(string? value, string name, int maxBytes)
    {
        if (value is null)
            return new(SandboxChannelErrorReason.InvalidFrame, $"{name} is required");
        if (!SandboxFieldValidation.TryGetByteCount(value, out var byteCount))
            return new(SandboxChannelErrorReason.InvalidFrame, $"{name} is not valid Unicode");
        if (byteCount > maxBytes)
            return new(SandboxChannelErrorReason.StringTooLarge, $"{name} exceeds the string limit");
        return null;
    }

    private static SandboxChannelError? ValidatePayload(
        SandboxFrameKind kind,
        SandboxFramePayload? payload,
        SandboxChannelLimits limits)
    {
        switch (kind)
        {
            case SandboxFrameKind.Hello:
                return payload is SandboxHelloPayload hello
                    ? ValidateHandshakeFields(
                        hello.ProfileId,
                        hello.ProfileVersion,
                        hello.DescriptorDigest,
                        hello.SessionId,
                        limits)
                    : Mismatch();
            case SandboxFrameKind.Ready:
                return payload is SandboxReadyPayload ready
                    ? ValidateHandshakeFields(
                        ready.ProfileId,
                        ready.ProfileVersion,
                        ready.DescriptorDigest,
                        ready.SessionId,
                        limits)
                    : Mismatch();
            case SandboxFrameKind.Invoke:
                return payload is SandboxInvokePayload invoke
                    ? ValidateField(invoke.Operation, "operation", limits.MaxFieldBytes)
                    : Mismatch();
            case SandboxFrameKind.Request:
                if (payload is not SandboxRequestPayload request)
                    return Mismatch();
                var operationError = ValidateField(request.Operation, "operation", limits.MaxFieldBytes);
                if (operationError is not null)
                    return operationError;
                if (request.ResourceId is not null)
                {
                    var resourceError = ValidateField(request.ResourceId, "resource id", limits.MaxFieldBytes);
                    if (resourceError is not null)
                        return resourceError;
                }
                return ValidateBoundedString(request.Arguments, "arguments", limits.MaxStringBytes);
            case SandboxFrameKind.Response:
                return payload is SandboxResponsePayload response
                    ? ValidateBoundedString(response.Value, "response value", limits.MaxStringBytes)
                    : Mismatch();
            case SandboxFrameKind.Cancel:
                return payload is SandboxCancelPayload cancel
                    ? ValidateField(cancel.Code, "cancel code", limits.MaxFieldBytes)
                    : Mismatch();
            case SandboxFrameKind.Result:
                return payload is SandboxResultPayload result
                    ? ValidateBoundedString(result.Value, "result value", limits.MaxStringBytes)
                    : Mismatch();
            case SandboxFrameKind.Failure:
                if (payload is not SandboxFailurePayload failure)
                    return Mismatch();
                var codeError = ValidateField(failure.Code, "failure code", limits.MaxFieldBytes);
                if (codeError is not null)
                    return codeError;
                return ValidateBoundedString(failure.Message, "failure message", limits.MaxStringBytes);
            case SandboxFrameKind.Cancelled:
                return payload is SandboxCancelledPayload cancelled
                    ? ValidateField(cancelled.Code, "cancelled code", limits.MaxFieldBytes)
                    : Mismatch();
            default:
                return Mismatch();
        }
    }

    private static SandboxChannelError? ValidateHandshakeFields(
        string? profileId,
        int profileVersion,
        string? descriptorDigest,
        string? sessionId,
        SandboxChannelLimits limits)
    {
        var profileError = ValidateField(profileId, "profile id", limits.MaxFieldBytes);
        if (profileError is not null)
            return profileError;
        if (profileVersion <= 0)
            return new(SandboxChannelErrorReason.InvalidFrame, "profile version must be positive");
        var digestError = ValidateDigest(descriptorDigest, "descriptor digest", limits.MaxFieldBytes);
        if (digestError is not null)
            return digestError;
        return ValidateField(sessionId, "session id", limits.MaxFieldBytes);
    }

    private static SandboxChannelError Mismatch() =>
        new(SandboxChannelErrorReason.InvalidFrame, "payload does not match frame kind");
}

/// <summary>One guest-to-host service call carried on a Request frame. The guest must send
/// calls in strictly increasing call-id order; the host answers each with a Response carrying the
/// same call id and its per-direction sequence number.</summary>
internal sealed record SandboxHostCall(
    string Operation,
    string? ResourceId,
    string Arguments)
{
    internal SandboxChannelError? Validate(SandboxChannelLimits? limits = null)
    {
        var effective = limits ?? SandboxChannelLimits.Default;
        var operationError = SandboxFrameRules.ValidateField(
            Operation,
            "host call operation",
            effective.MaxFieldBytes);
        if (operationError is not null)
            return operationError;
        if (ResourceId is not null)
        {
            var resourceError = SandboxFrameRules.ValidateField(
                ResourceId,
                "host call resource id",
                effective.MaxFieldBytes);
            if (resourceError is not null)
                return resourceError;
        }

        return SandboxFrameRules.ValidateBoundedString(
            Arguments,
            "host call arguments",
            effective.MaxStringBytes);
    }
}

/// <summary>Typed host reply to one <see cref="SandboxHostCall"/>. Success never carries a
/// code or message; failure always carries a bounded code and never carries a value. The reply is
/// encoded into a Response frame value as a small strict JSON envelope.</summary>
internal sealed record SandboxHostCallReply(
    bool Succeeded,
    string? Value = null,
    string? Code = null,
    string? Message = null)
{
    internal static SandboxHostCallReply Success(string? value = null) =>
        new(true, Value: value);

    internal static SandboxHostCallReply Failure(string code, string? message = null) =>
        new(false, Code: code, Message: message);

    internal SandboxChannelError? Validate(SandboxChannelLimits? limits = null)
    {
        var effective = limits ?? SandboxChannelLimits.Default;
        if (Succeeded)
        {
            if (Code is not null || Message is not null)
                return new(
                    SandboxChannelErrorReason.InvalidFrame,
                    "successful host call reply must not carry a code or message");
            if (Value is not null &&
                !SandboxFieldValidation.IsBoundedString(Value, effective.MaxStringBytes))
            {
                return new(
                    SandboxChannelErrorReason.StringTooLarge,
                    "host call value exceeds the string limit or is not valid Unicode");
            }

            return null;
        }

        if (string.IsNullOrEmpty(Code))
            return new(
                SandboxChannelErrorReason.InvalidFrame,
                "failed host call reply requires a code");
        var codeError = SandboxFrameRules.ValidateField(
            Code,
            "host call code",
            effective.MaxFieldBytes);
        if (codeError is not null)
            return codeError;
        if (Value is not null)
            return new(
                SandboxChannelErrorReason.InvalidFrame,
                "failed host call reply must not carry a value");
        if (Message is not null &&
            !SandboxFieldValidation.IsBoundedString(Message, effective.MaxStringBytes))
        {
            return new(
                SandboxChannelErrorReason.StringTooLarge,
                "host call message exceeds the string limit or is not valid Unicode");
        }

        return null;
    }
}
