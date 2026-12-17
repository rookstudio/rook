using System.Security.Cryptography;

namespace Re.Localization;

internal static class LocalizationHash
{
    internal const string Prefix = "sha256:";
    private const int HexLength = 64;
    private const int FullLength = 7 + HexLength;

    internal static string Compute(ReadOnlySpan<byte> data) =>
        Prefix + Convert.ToHexStringLower(SHA256.HashData(data));

    internal static bool TryNormalize(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (value is null || value.Length != FullLength || !value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        Span<char> buffer = stackalloc char[FullLength];
        Prefix.AsSpan().CopyTo(buffer[..Prefix.Length]);
        for (var index = Prefix.Length; index < FullLength; index++)
        {
            var character = value[index];
            if (!char.IsAsciiHexDigit(character))
            {
                return false;
            }

            buffer[index] = char.ToLowerInvariant(character);
        }

        normalized = new string(buffer);
        return true;
    }
}
