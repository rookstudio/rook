using System.Security.Cryptography;

namespace Re.Application.Api;

/// <summary>Host-issued opaque operation ids (<c>op_&lt;ULID&gt;</c>). Monotonic within the process
/// so retention eviction and ordering stay deterministic even under a frozen clock.</summary>
internal static class OperationIds
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    private static readonly object Gate = new();
    private static long _lastMilliseconds;
    private static UInt128 _lastRandom;

    /// <summary>Returns a new opaque operation id that is never parsed by clients.</summary>
    public static string New() => "op_" + NewToken();

    /// <summary>Resolves a caller-supplied idempotency key or generates a fresh per-action key
    /// for direct in-process calls. Clients/proxies supply one key per logical action and reuse
    /// it only when retrying that same action.</summary>
    public static string ResolveIdempotencyKey(string? supplied) =>
        string.IsNullOrWhiteSpace(supplied) ? "act_" + NewToken() : supplied.Trim();

    private static string NewToken()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (Gate)
        {
            if (now <= _lastMilliseconds)
            {
                now = _lastMilliseconds;
                _lastRandom++;
                if (_lastRandom >= (UInt128.One << 80))
                {
                    now++;
                    _lastRandom = 0;
                }
            }
            else
            {
                _lastRandom = Random80();
            }
            _lastMilliseconds = now;
            var value = ((UInt128)(ulong)now << 80) | _lastRandom;
            Span<char> chars = stackalloc char[26];
            for (var index = 25; index >= 0; index--)
            {
                chars[index] = Alphabet[(int)(value & 31)];
                value >>= 5;
            }
            return new string(chars);
        }
    }

    private static UInt128 Random80()
    {
        Span<byte> bytes = stackalloc byte[10];
        RandomNumberGenerator.Fill(bytes);
        UInt128 value = 0;
        foreach (var item in bytes)
            value = (value << 8) | item;
        return value;
    }
}
