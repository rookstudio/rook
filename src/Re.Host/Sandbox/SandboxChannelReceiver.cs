namespace Re.Host.Sandbox;

/// <summary>Which side of the private channel a receiver belongs to.</summary>
internal enum SandboxChannelRole
{
    Host,
    Guest,
}

/// <summary>Stateful inbound validation for one direction of an invocation channel. It enforces
/// the handshake identity, the role's allowed frame transitions, exact per-direction sequence
/// ordering, monotonic request call ids and at most one terminal result.</summary>
internal sealed class SandboxChannelReceiver
{
    private readonly Stream _input;
    private readonly SandboxChannelLimits _limits;
    private readonly SandboxChannelRole _role;
    private readonly SandboxHandshake _expectedHandshake;
    private long _expectedSequence = 1;
    private long _lastRequestCallId;
    private bool _terminal;
    private ReceivePhase _phase;

    internal SandboxChannelReceiver(
        Stream input,
        SandboxChannelRole role,
        SandboxHandshake expectedHandshake,
        SandboxChannelLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(expectedHandshake);
        _input = input;
        _limits = limits ?? SandboxChannelLimits.Default;
        _role = role;
        _expectedHandshake = expectedHandshake;
        _phase = role == SandboxChannelRole.Host ? ReceivePhase.AwaitReady : ReceivePhase.AwaitHello;
    }

    internal static SandboxChannelReceiver GuestAfterHello(
        Stream input,
        SandboxHandshake handshake,
        SandboxChannelLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(handshake);
        var receiver = new SandboxChannelReceiver(input, SandboxChannelRole.Guest, handshake, limits);
        receiver._phase = ReceivePhase.AwaitInvoke;
        receiver._expectedSequence = 2;
        return receiver;
    }

    internal async ValueTask<SandboxFrameReadResult> ReadFrameAsync(CancellationToken ct)
    {
        var read = await SandboxChannelCodec.ReadFrameAsync(_input, _limits, ct).ConfigureAwait(false);
        if (!read.Succeeded)
            return read;
        var frame = read.Frame!;
        var error = Accept(frame);
        return error is null
            ? SandboxFrameReadResult.Success(frame)
            : SandboxFrameReadResult.Failure(error);
    }

    internal SandboxChannelError? Accept(SandboxFrame? frame)
    {
        var frameError = SandboxFrameRules.Validate(frame, _limits);
        if (frameError is not null)
            return frameError;
        var accepted = frame!;
        if (_terminal)
            return new(SandboxChannelErrorReason.TerminalViolation, "already received a terminal frame");

        var isHostFrame = SandboxFrameKinds.IsHostToGuest(accepted.Kind);
        var isGuestFrame = SandboxFrameKinds.IsGuestToHost(accepted.Kind);
        if (_role == SandboxChannelRole.Host ? !isGuestFrame : !isHostFrame)
            return new(
                SandboxChannelErrorReason.UnexpectedFrame,
                _role == SandboxChannelRole.Host
                    ? "host receiver accepted a host-to-guest frame"
                    : "guest receiver accepted a guest-to-host frame");
        if (!string.Equals(accepted.InvocationId, _expectedHandshake.InvocationId, StringComparison.Ordinal))
            return new(
                SandboxChannelErrorReason.HandshakeMismatch,
                "frame invocation id does not match channel binding");

        var nextPhase = _phase;
        var nextLastRequestCallId = _lastRequestCallId;
        var nextTerminal = _terminal;

        switch (_role)
        {
            case SandboxChannelRole.Host:
                switch (_phase)
                {
                    case ReceivePhase.AwaitReady:
                        if (accepted.Kind != SandboxFrameKind.Ready)
                            return new(
                                SandboxChannelErrorReason.UnexpectedFrame,
                                "guest must answer with ready before invoking");
                        var ready = (SandboxReadyPayload)accepted.Payload;
                        var readyHandshake = ValidateHandshake(
                            ready.ProfileId,
                            ready.ProfileVersion,
                            ready.DescriptorDigest,
                            ready.SessionId);
                        if (readyHandshake is not null)
                            return readyHandshake;
                        nextPhase = ReceivePhase.Active;
                        break;
                    case ReceivePhase.Active:
                        if (accepted.Kind == SandboxFrameKind.Request)
                        {
                            if (accepted.CallId is not { } callId || callId <= _lastRequestCallId)
                                return new(
                                    SandboxChannelErrorReason.SequenceOutOfOrder,
                                    "request call id is not strictly increasing");
                            nextLastRequestCallId = callId;
                        }
                        else if (SandboxFrameKinds.IsTerminal(accepted.Kind))
                        {
                            nextTerminal = true;
                        }
                        else
                        {
                            return new(
                                SandboxChannelErrorReason.UnexpectedFrame,
                                "guest frame is unexpected while invocation is active");
                        }
                        break;
                    default:
                        return new(
                            SandboxChannelErrorReason.UnexpectedFrame,
                            "host receiver phase is invalid");
                }
                break;

            case SandboxChannelRole.Guest:
                switch (_phase)
                {
                    case ReceivePhase.AwaitHello:
                        if (accepted.Kind != SandboxFrameKind.Hello)
                            return new(
                                SandboxChannelErrorReason.UnexpectedFrame,
                                "host must open with hello");
                        var hello = (SandboxHelloPayload)accepted.Payload;
                        var helloHandshake = ValidateHandshake(
                            hello.ProfileId,
                            hello.ProfileVersion,
                            hello.DescriptorDigest,
                            hello.SessionId);
                        if (helloHandshake is not null)
                            return helloHandshake;
                        nextPhase = ReceivePhase.AwaitInvoke;
                        break;
                    case ReceivePhase.AwaitInvoke:
                        if (accepted.Kind != SandboxFrameKind.Invoke)
                            return new(
                                SandboxChannelErrorReason.UnexpectedFrame,
                                "host must assign an invocation after ready");
                        nextPhase = ReceivePhase.Invoked;
                        break;
                    case ReceivePhase.Invoked:
                        if (accepted.Kind is not (SandboxFrameKind.Response or SandboxFrameKind.Cancel))
                            return new(
                                SandboxChannelErrorReason.UnexpectedFrame,
                                "host frame is unexpected after invocation assignment");
                        break;
                    default:
                        return new(
                            SandboxChannelErrorReason.UnexpectedFrame,
                            "guest receiver phase is invalid");
                }
                break;

            default:
                return new(
                    SandboxChannelErrorReason.UnexpectedFrame,
                    "receiver role is invalid");
        }

        if (accepted.Sequence != _expectedSequence)
            return new(
                SandboxChannelErrorReason.SequenceOutOfOrder,
                "frame sequence is out of order");

        _expectedSequence++;
        _phase = nextPhase;
        _lastRequestCallId = nextLastRequestCallId;
        _terminal = nextTerminal;
        return null;
    }

    private SandboxChannelError? ValidateHandshake(
        string profileId,
        int profileVersion,
        string descriptorDigest,
        string sessionId)
    {
        if (!string.Equals(profileId, _expectedHandshake.ProfileId, StringComparison.Ordinal)
            || profileVersion != _expectedHandshake.ProfileVersion
            || !string.Equals(descriptorDigest, _expectedHandshake.DescriptorDigest, StringComparison.Ordinal)
            || !string.Equals(sessionId, _expectedHandshake.SessionId, StringComparison.Ordinal))
        {
            return new(
                SandboxChannelErrorReason.HandshakeMismatch,
                "handshake does not match the bound profile, digest or session");
        }

        return null;
    }

    private enum ReceivePhase
    {
        AwaitHello,
        AwaitInvoke,
        AwaitReady,
        Active,
        Invoked,
    }
}
