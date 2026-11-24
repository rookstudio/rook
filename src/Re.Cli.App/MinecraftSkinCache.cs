using System.Text.Json;
using Re.Accounts.Minecraft;

namespace Re.Cli.App;

/// <summary>Resolves an account's Minecraft skin to a local PNG for a terminal preview, cached by
/// profile id under the rebuildable cache root. Cache-first and fail-soft: a cached texture is used
/// without touching the network, and any miss — an offline identity, no connectivity, a slow or
/// unexpected response — returns null so the surface synthesizes a placeholder instead. It never
/// throws for a network condition and never blocks a listing for longer than its own short
/// deadline.</summary>
internal sealed class MinecraftSkinCache(HttpClient http, string cacheDirectory)
{
    private const string MojangProfileUrl =
        "https://sessionserver.mojang.com/session/minecraft/profile/";
    // Ely.by serves the same textures document as Mojang, but addressed by profile name.
    private const string ElyByProfileUrl = "https://skinsystem.ely.by/profile/";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(6);

    /// <summary>Returns the local path to the account's head texture, or null when none is
    /// available. An offline identity has no online texture and returns null at once.</summary>
    public async Task<string?> HeadTextureAsync(MinecraftAccount account, CancellationToken ct)
    {
        if (account.IsOffline)
            return null;
        if (SkinSource(account) is not (var cacheKey, var profileUrl))
            return null;

        var path = Path.Combine(cacheDirectory, cacheKey + ".png");
        if (File.Exists(path))
            return path;

        // A bounded deadline of our own so a launcher listing degrades to a synthesized avatar
        // rather than hanging on a stalled connection; the caller's own cancellation still wins.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(Deadline);
        try
        {
            var bytes = await FetchSkinAsync(profileUrl, budget.Token).ConfigureAwait(false);
            if (bytes is null || bytes.Length == 0)
                return null;
            Directory.CreateDirectory(cacheDirectory);
            var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                await File.WriteAllBytesAsync(temporary, bytes, budget.Token).ConfigureAwait(false);
                budget.Token.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite: true);
                return path;
            }
            finally
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best-effort cache cleanup must not hide the caller's cancellation.
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Our deadline, an offline host, a malformed response: none is a launcher failure.
            return null;
        }
    }

    // Each online provider names the textures document differently: Mojang by profile uuid, Ely.by
    // by profile name. The cache key stays provider-scoped so two providers never collide on disk.
    private static (string CacheKey, string ProfileUrl)? SkinSource(MinecraftAccount account)
    {
        if (string.Equals(account.Provider, MinecraftAccountProviders.ElyBy, StringComparison.Ordinal))
        {
            var name = account.Username;
            if (string.IsNullOrWhiteSpace(name))
                return null;
            var key = Normalize(account.ProfileId) ?? name.ToLowerInvariant();
            return ("elyby-" + key, ElyByProfileUrl + Uri.EscapeDataString(name));
        }

        var uuid = Normalize(account.ProfileId);
        return uuid is null ? null : (uuid, MojangProfileUrl + uuid);
    }

    private async Task<byte[]?> FetchSkinAsync(string profileUrl, CancellationToken ct)
    {
        var profile = await FetchBoundedAsync(profileUrl, 64 * 1024, ct).ConfigureAwait(false);
        if (profile is null)
            return null;
        using var document = JsonDocument.Parse(profile);

        var skinUrl = TextureUrl(document.RootElement);
        if (skinUrl is null)
            return null;
        return await FetchBoundedAsync(skinUrl, 4 * 1024 * 1024, ct).ConfigureAwait(false);
    }

    private async Task<byte[]?> FetchBoundedAsync(string url, int maxBytes, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > maxBytes)
            return null;

        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var contents = new MemoryStream();
        var buffer = new byte[Math.Min(81920, maxBytes + 1)];
        while (true)
        {
            // Read at most one byte past the bound, even without a trustworthy Content-Length.
            var remaining = maxBytes - (int)contents.Length;
            var read = await source.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining + 1)), ct)
                .ConfigureAwait(false);
            if (read == 0)
                return contents.ToArray();
            if (read > remaining)
                return null;
            contents.Write(buffer, 0, read);
        }
    }

    // The profile carries a base64 "textures" property whose decoded JSON points at the skin PNG.
    private static string? TextureUrl(JsonElement root)
    {
        if (!root.TryGetProperty("properties", out var properties)
            || properties.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var property in properties.EnumerateArray())
        {
            if (!property.TryGetProperty("name", out var name)
                || name.GetString() != "textures"
                || !property.TryGetProperty("value", out var value))
                continue;

            try
            {
                var decoded = Convert.FromBase64String(value.GetString() ?? string.Empty);
                using var textures = JsonDocument.Parse(decoded);
                if (textures.RootElement.TryGetProperty("textures", out var kinds)
                    && kinds.TryGetProperty("SKIN", out var skin)
                    && skin.TryGetProperty("url", out var url))
                    return url.GetString();
            }
            catch (FormatException)
            {
                return null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }

    // The session server addresses a profile by its 32 hex digits without dashes; anything else
    // (an offline synthetic id, a malformed value) has no texture to fetch.
    private static string? Normalize(string profileId)
    {
        var trimmed = profileId.Replace("-", string.Empty, StringComparison.Ordinal);
        if (trimmed.Length != 32)
            return null;
        foreach (var c in trimmed)
        {
            var hex = c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
            if (!hex)
                return null;
        }

        return trimmed.ToLowerInvariant();
    }
}
