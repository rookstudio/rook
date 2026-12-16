using System.Security.Cryptography;
using System.Text;

namespace Re.Host.Sandbox;

/// <summary>Fixed constants for the private guest channel. The defaults mirror the protocol's
/// initial test budgets: a 1 MiB frame, 64 KiB strings, bounded depth and one opaque 256-bit
/// capability token.</summary>
internal static class SandboxProtocol
{
    internal const int Version = 1;
    internal const int LengthPrefixBytes = 4;
    internal const int DefaultMaxFrameBytes = 1024 * 1024;
    internal const int DefaultMaxFieldBytes = 512;
    internal const int DefaultMaxStringBytes = 64 * 1024;
    internal const int DefaultMaxCollectionItems = 128;
    internal const int DefaultMaxDepth = 32;
    internal const int MaximumDepth = 64;
    internal const int TokenBytes = 32;

    internal static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    internal static string NewOpaqueToken(Func<int, string>? generator)
    {
        if (generator is not null)
            return generator(TokenBytes);
        Span<byte> bytes = stackalloc byte[TokenBytes];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexStringLower(bytes);
    }
}

/// <summary>Bounded channel limits, all checked before the corresponding allocation or transfer.</summary>
internal sealed record SandboxChannelLimits
{
    internal static SandboxChannelLimits Default { get; } = new();

    internal int MaxFrameBytes { get; init; } = SandboxProtocol.DefaultMaxFrameBytes;
    internal int MaxFieldBytes { get; init; } = SandboxProtocol.DefaultMaxFieldBytes;
    internal int MaxStringBytes { get; init; } = SandboxProtocol.DefaultMaxStringBytes;
    internal int MaxCollectionItems { get; init; } = SandboxProtocol.DefaultMaxCollectionItems;
    internal int MaxDepth { get; init; } = SandboxProtocol.DefaultMaxDepth;

    internal SandboxChannelError? Validate()
    {
        if (MaxFrameBytes <= 0 || MaxFieldBytes <= 0 || MaxStringBytes <= 0
            || MaxCollectionItems <= 0 || MaxDepth is <= 0 or > SandboxProtocol.MaximumDepth)
            return new(SandboxChannelErrorReason.InvalidFrame, "channel limits are invalid");
        return null;
    }
}

/// <summary>Single-channel identity negotiated by the hello/ready handshake. The supervisor binds
/// the profile, descriptor digest, invocation and session before exchanging any input.</summary>
internal sealed record SandboxHandshake(
    string ProfileId,
    int ProfileVersion,
    string DescriptorDigest,
    string InvocationId,
    string SessionId)
{
    internal bool IsWellFormed(SandboxChannelLimits limits) =>
        SandboxFieldValidation.IsField(ProfileId, limits.MaxFieldBytes)
        && ProfileVersion > 0
        && SandboxFieldValidation.IsDigest(DescriptorDigest)
        && SandboxFieldValidation.IsField(InvocationId, limits.MaxFieldBytes)
        && SandboxFieldValidation.IsField(SessionId, limits.MaxFieldBytes);
}

/// <summary>Small, allocation-free checks shared by the wire decoder, writer and broker.</summary>
internal static class SandboxFieldValidation
{
    internal static bool HasFieldCharacters(string value)
    {
        foreach (var character in value)
        {
            if (character <= '\u0020' || character == '\u007F' || char.IsControl(character))
                return false;
        }
        return true;
    }

    internal static bool TryGetByteCount(string value, out int byteCount)
    {
        try
        {
            byteCount = SandboxProtocol.StrictUtf8.GetByteCount(value);
            return true;
        }
        catch (EncoderFallbackException)
        {
            byteCount = 0;
            return false;
        }
    }

    internal static bool IsField(string? value, int maxBytes)
    {
        if (string.IsNullOrEmpty(value) || !HasFieldCharacters(value))
            return false;
        return TryGetByteCount(value, out var byteCount) && byteCount <= maxBytes;
    }

    internal static bool IsDigest(string? value)
    {
        if (value is null || value.Length != 64)
            return false;
        foreach (var character in value)
        {
            if (!(character is >= '0' and <= '9' or >= 'a' and <= 'f'))
                return false;
        }
        return true;
    }

    internal static bool IsBoundedString(string? value, int maxBytes) =>
        value is not null && TryGetByteCount(value, out var byteCount) && byteCount <= maxBytes;
}
