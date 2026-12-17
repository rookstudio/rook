using System.Buffers.Binary;
using System.Globalization;

namespace Re.Daemon.Protocol;

/// <summary>Fixed 16-byte little-endian frame header. Layout: magic <c>RKD1</c> (4), wire version
/// (1), frame kind (1), flags (1), reserved zero byte (1), correlation/stream/call id (4,
/// little-endian), payload length (4, little-endian).</summary>
public readonly record struct DaemonFrameHeader(
    DaemonFrameKind Kind,
    uint CorrelationId,
    int PayloadLength,
    byte WireVersion = (byte)DaemonWire.WireVersion,
    byte Flags = 0,
    byte Reserved = 0)
{
    /// <summary>Encoded header size in bytes.</summary>
    public const int Size = 16;

    /// <summary>Encodes the header into <paramref name="destination"/>, validating every field and
    /// the per-kind payload bound first.</summary>
    public void Encode(Span<byte> destination)
    {
        if (destination.Length < Size)
            throw new ArgumentException("The destination must hold a complete frame header.", nameof(destination));
        Validate();
        "RKD1"u8.CopyTo(destination);
        destination[4] = WireVersion;
        destination[5] = (byte)Kind;
        destination[6] = Flags;
        destination[7] = Reserved;
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(8, 4), CorrelationId);
        BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(12, 4), PayloadLength);
    }

    /// <summary>Decodes and validates a complete 16-byte header. The span may be longer than the
    /// header; only the first <see cref="Size"/> bytes are read.</summary>
    public static DaemonFrameHeader Decode(ReadOnlySpan<byte> source)
    {
        if (source.Length < Size)
            throw DaemonProtocolException.TruncatedHeader(source.Length);
        if (!source[..4].SequenceEqual("RKD1"u8))
        {
            throw DaemonProtocolException.ProtocolMismatch(
                "The frame magic is not RKD1; the stream does not speak the typed daemon protocol.");
        }
        var kind = (DaemonFrameKind)source[5];
        var correlationId = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(8, 4));
        var payloadLength = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(12, 4));
        if (payloadLength > int.MaxValue)
        {
            var fields = new DaemonFrameHeader(kind, correlationId, 0, source[4], source[6], source[7]);
            fields.Validate();
            throw DaemonProtocolException.FrameTooLarge(
                fields.Kind, payloadLength, DaemonLimits.MaxPayloadBytes(fields.Kind));
        }
        var header = new DaemonFrameHeader(
            kind,
            correlationId,
            (int)payloadLength,
            source[4],
            source[6],
            source[7]);
        header.Validate();
        return header;
    }

    /// <summary>Non-throwing decode used when a server wants to inspect a mismatched header before
    /// replying with an error frame and closing.</summary>
    public static bool TryDecode(
        ReadOnlySpan<byte> source,
        out DaemonFrameHeader header,
        out DaemonProtocolException? error)
    {
        try
        {
            header = Decode(source);
            error = null;
            return true;
        }
        catch (DaemonProtocolException exception)
        {
            header = default;
            error = exception;
            return false;
        }
    }

    internal void Validate()
    {
        if (WireVersion != DaemonWire.WireVersion)
        {
            throw DaemonProtocolException.ProtocolMismatch(
                FormattableString.Invariant(
                    $"The frame wire version {WireVersion} is not supported; expected {DaemonWire.WireVersion}."),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["expected"] = DaemonWire.WireVersion.ToString(CultureInfo.InvariantCulture),
                    ["actual"] = WireVersion.ToString(CultureInfo.InvariantCulture),
                });
        }
        if (!DaemonWire.IsKnownFrameKind(Kind))
        {
            throw DaemonProtocolException.Malformed(
                "The frame header carries an unknown frame kind.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["frameKind"] = ((byte)Kind).ToString(CultureInfo.InvariantCulture),
                });
        }
        if (Flags != 0)
        {
            throw DaemonProtocolException.ProtocolMismatch(
                "The frame header flags must be zero.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["flags"] = Flags.ToString(CultureInfo.InvariantCulture),
                });
        }
        if (Reserved != 0)
        {
            throw DaemonProtocolException.ProtocolMismatch(
                "The frame header reserved byte must be zero.");
        }
        if (PayloadLength < 0)
        {
            throw DaemonProtocolException.Malformed(
                "The frame header payload length is negative.");
        }
        var limit = DaemonLimits.MaxPayloadBytes(Kind);
        if (PayloadLength > limit)
            throw DaemonProtocolException.FrameTooLarge(Kind, PayloadLength, limit);
        ValidateCorrelation();
    }

    private void ValidateCorrelation()
    {
        if (Kind is DaemonFrameKind.Hello or DaemonFrameKind.Ping or DaemonFrameKind.Pong)
        {
            if (CorrelationId != 0)
            {
                throw DaemonProtocolException.Malformed(
                    "Hello, Ping and Pong frames must carry correlation id 0.");
            }
            return;
        }
        if (Kind is DaemonFrameKind.Call or DaemonFrameKind.Reply
            or DaemonFrameKind.Event or DaemonFrameKind.StreamControl
            && CorrelationId == 0)
        {
            throw DaemonProtocolException.Malformed(
                "Call, Reply, Event and StreamControl frames must carry a nonzero id.");
        }
    }
}
