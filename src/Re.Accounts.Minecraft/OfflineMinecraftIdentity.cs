using System.Security.Cryptography;
using System.Text;

namespace Re.Accounts.Minecraft;

/// <summary>Creates explicit identities that require no credential vault.</summary>
public static class OfflineMinecraftIdentity
{
    /// <summary>Creates one offline account from a Minecraft username.</summary>
    public static MinecraftAccount Create(string username, string? accountId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        var profileId = OfflineUuid(username).ToString("D");
        return new MinecraftAccount
        {
            Id = accountId ?? $"offline:{profileId}",
            Provider = MinecraftAccountProviders.Offline,
            ProfileId = profileId,
            Username = username,
        };
    }

    /// <summary>Returns Java's UUID.nameUUIDFromBytes("OfflinePlayer:" + name) value.</summary>
    public static Guid OfflineUuid(string username)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        var bytes = MD5.HashData(Encoding.UTF8.GetBytes("OfflinePlayer:" + username));
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x30);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);

        Span<byte> guidBytes = stackalloc byte[16];
        guidBytes[0] = bytes[3];
        guidBytes[1] = bytes[2];
        guidBytes[2] = bytes[1];
        guidBytes[3] = bytes[0];
        guidBytes[4] = bytes[5];
        guidBytes[5] = bytes[4];
        guidBytes[6] = bytes[7];
        guidBytes[7] = bytes[6];
        bytes.AsSpan(8, 8).CopyTo(guidBytes[8..]);
        return new Guid(guidBytes);
    }
}
